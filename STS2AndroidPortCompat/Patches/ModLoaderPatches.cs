using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.TestSupport;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

// Mirrors the reference launcher startup path while avoiding Harmony transpiler
// emission on ModManager.Initialize. The old ldstr/Path.Combine transpiler worked
// on older builds but can trip MonoMod/Cecil/Godot StringName lifetime bugs on
// Godot 4.5 Android. A prefix replacement calls the game's own private scanner,
// dependency sorter and loader through reflection instead.
public static class ModLoaderPatches
{
    private static readonly PropertyInfo StateProperty = typeof(ModManager).GetProperty("State", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
    private static Harmony _loaderHarmony;

    public static void Apply(Harmony harmony)
    {
        _loaderHarmony = harmony;
        PatchInitialize(harmony);
        PatchReadSteamMods(harmony);
        PatchHelper.Log("Mod loader compatibility patches enabled: Android local-mod scan + no Steam Workshop scan.");
    }

    private static void PatchInitialize(Harmony harmony)
    {
        try
        {
            var target = typeof(ModManager).GetMethod("Initialize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (target == null)
            {
                PatchHelper.Log($"SKIPPED {typeof(ModManager).FullName}.Initialize: method not found");
                return;
            }

            var prefix = typeof(Task).IsAssignableFrom(target.ReturnType)
                ? PatchHelper.Method(typeof(ModLoaderPatches), nameof(InitializeAsyncPrefix))
                : PatchHelper.Method(typeof(ModLoaderPatches), nameof(InitializePrefix));
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            PatchHelper.Log($"Patched {typeof(ModManager).FullName}.Initialize (return={target.ReturnType.Name})");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"FAILED {typeof(ModManager).FullName}.Initialize: {exception}");
        }
    }

    private static void PatchReadSteamMods(Harmony harmony)
    {
        try
        {
            var target = typeof(ModManager).GetMethod("ReadSteamMods", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (target == null)
            {
                PatchHelper.Log($"SKIPPED {typeof(ModManager).FullName}.ReadSteamMods: method not found");
                return;
            }

            var prefix = typeof(Task).IsAssignableFrom(target.ReturnType)
                ? PatchHelper.Method(typeof(ModLoaderPatches), nameof(ReadSteamModsAsyncPrefix))
                : PatchHelper.Method(typeof(ModLoaderPatches), nameof(ReadSteamModsPrefix));
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            PatchHelper.Log($"Patched {typeof(ModManager).FullName}.ReadSteamMods (return={target.ReturnType.Name})");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"FAILED {typeof(ModManager).FullName}.ReadSteamMods: {exception}");
        }
    }

    public static bool InitializePrefix(IModManagerFileIo fileIo, ModSettings settings, object[] __args = null)
    {
        RunAndroidModInitializationSafely(fileIo, settings, __args, canYield: false).GetAwaiter().GetResult();
        return false;
    }

    public static bool InitializeAsyncPrefix(IModManagerFileIo fileIo, ModSettings settings, ref Task __result, object[] __args = null)
    {
        __result = RunAndroidModInitializationSafely(fileIo, settings, __args, canYield: true);
        return false;
    }

    private static async Task RunAndroidModInitializationSafely(IModManagerFileIo fileIo, ModSettings settings, object[] args, bool canYield)
    {
        try
        {
            if (!TryBeginAndroidModInitialization(fileIo, settings, args))
                return;

            // Earlier Task-based targets with _initialized did not yield here.
            if (canYield && StateProperty != null && Godot.OS.IsDebugBuild())
                await Task.Yield();

            CompleteAndroidModInitialization(settings);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[Mods] Android ModManager.Initialize replacement failed: {exception}");
        }
    }

    private static bool TryBeginAndroidModInitialization(IModManagerFileIo fileIo, ModSettings settings, object[] args)
    {
        using var trace = FrameTrace.Measure("startup.mods");
        // v0.115.0 records the original Godot log path before even a skipped startup.
        // Share the game's guard so its ResetForTests also resets this replacement.
        typeof(ModHelper).GetMethod("RecordLogPath", BindingFlags.NonPublic | BindingFlags.Static)?.Invoke(null, null);
        var initializeCalled = typeof(ModManager).GetField("_initializeCalled", BindingFlags.NonPublic | BindingFlags.Static);
        if (initializeCalled != null)
        {
            if (initializeCalled.GetValue(null) is true)
            {
                PatchHelper.Log("[Mods] ModManager.Initialize was called again; MODs are only read at startup.");
                return false;
            }
            initializeCalled.SetValue(null, true);
        }

        SetField("_settings", settings);
        SetField("_fileIo", fileIo);
        if (args?.Length > 2)
        {
            SetField("_gameVersion", args[2]);
            if (args[2] == null)
                PatchHelper.Log("[Mods] No release version available; skipping MOD version compatibility checks.");
        }
        if (CommandLineHelper.HasArg("nomods"))
        {
            PatchHelper.Log("[Mods] 'nomods' passed as executable argument, skipping MOD initialization.");
            TrySetModManagerState("Skipped");
            return false;
        }
        if (TestMode.IsOn && GetField("_allowInitForTests") is not true)
        {
            TrySetModManagerState("Skipped");
            return false;
        }
        SetField("_allowInitForTests", false);
        AppDomain.CurrentDomain.AssemblyResolve += InvokeAssemblyResolve;

        // Register VANILLA model placeholders in a shadow registry before any
        // mod is loaded. The canonical ModelDb content dictionary must stay empty
        // during MOD initialization: ModHelper.AddModelToPool and similar APIs
        // use that state to decide whether content registration is still open.
        //
        // On Android/Mono, Harmony-patching a member (e.g. HextechRunes patches
        // the UnlockState.Relics getter) eagerly runs the declaring type's static
        // constructor. UnlockState..cctor walks ModelDb.AllEncounters -> Act<Overgrowth>
        // and other vanilla models, which throws KeyNotFound if _contentById is
        // empty. ModelDbInitPatch patches the closed vanilla GetById lookups so
        // those early reads resolve shadow objects without changing canonical
        // initialization state. The shadow objects are published atomically at
        // the PC-equivalent ModelDb phase 1 boundary.
        //
        // We must NOT compute ids for MOD model types yet: mods such as
        // YuWanCard/BaseLib postfix ModelDb.GetEntry to add a namespace prefix
        // and permanently cache the first GetEntry result per type. Calling
        // GetId for a mod type before that mod's PatchAll runs would poison the
        // cache with the un-prefixed id. Mod model placeholders are registered
        // later, in ModelDb.Init phase 1, where all mod GetEntry patches are
        // already applied (PC parity).
        ModelDbInitPatch.EnsureVanillaModelPlaceholdersPreRegistered();

        string path = GetAndroidModsDir();
        if (fileIo.DirectoryExists(path))
        {
            InvokeStatic("ReadModsInDirRecursive", path, ModSource.ModsDirectory, null);
        }
        return true;
    }

    private static void CompleteAndroidModInitialization(ModSettings settings)
    {
        using var trace = FrameTrace.Measure("startup.mods");
        var mods = GetMods();
        if (mods.Count == 0)
        {
            TrySetModManagerState("Initialized");
            PatchHelper.Log("[Mods] No Android mods detected.");
            return;
        }

        InvokeStaticIfExists("RemoveDisabledMods");
        InvokeStatic("SortModList", settings?.ModList ?? new List<SettingsSaveMod>());
        // Keep the no-MOD path free of loader IL work. Only the game's file
        // probes, after its enablement/dependency checks, can resolve entries.
        if (_loaderHarmony != null && ModManager.PlayerAgreedToModLoading && !TestMode.IsOn)
        {
            ModLoadEvidence.Install(_loaderHarmony);
            _loaderHarmony = null;
        }
        foreach (var mod in GetMods().ToArray())
        {
            using (ModelDbInitPatch.BeginModInitializationContainsShield())
            using (DeferredModPatchQueue.BeginModInitialization(GetModId(mod)))
            using (new ModLoadEvidence(mod))
            {
                InvokeStatic("TryLoadMod", mod);
            }
        }

        if (ModManager.IsRunningModded())
        {
            PatchHelper.Log($"[Mods] Android mod initialization loaded {ModManager.GetLoadedMods().Count()} mods ({GetMods().Count} total).");
        }
        SetModManagerInitializedState();

        if (settings != null)
        {
            var list = new List<SettingsSaveMod>();
            foreach (var mod in GetMods())
            {
                var settingsSaveMod = new SettingsSaveMod(mod);
                bool isEnabled = settings.ModList.FirstOrDefault(m => m.Id == mod.manifest?.id)?.IsEnabled ?? true;
                settingsSaveMod.IsEnabled = isEnabled;
                list.Add(settingsSaveMod);
            }
            settings.ModList = list;
        }
    }

    private static List<Mod> GetMods()
    {
        return (List<Mod>)GetField("_mods");
    }

    private static string GetModId(Mod mod)
    {
        try
        {
            return mod?.manifest?.id;
        }
        catch
        {
            return null;
        }
    }

    private static object GetField(string name)
    {
        return typeof(ModManager).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
    }

    private static void SetField(string name, object value)
    {
        var field = typeof(ModManager).GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
        field?.SetValue(null, value);
    }

    private static void SetModManagerInitializedState()
    {
        TrySetModManagerState("Initialized");
        SetField("_initialized", true);
    }

    private static void TrySetModManagerState(string stateName)
    {
        try
        {
            if (StateProperty?.PropertyType.IsEnum != true)
                return;

            var enumValue = Enum.Parse(StateProperty.PropertyType, stateName);
            if (StateProperty.SetMethod != null)
            {
                StateProperty.SetValue(null, enumValue);
                return;
            }

            var backingField = typeof(ModManager).GetField("<State>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static);
            backingField?.SetValue(null, enumValue);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[Mods] Failed to update ModManager.State to {stateName}: {exception.Message}");
        }
    }

    private static object InvokeStatic(string name, params object[] args)
    {
        var method = typeof(ModManager).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
        if (method == null)
            throw new MissingMethodException(typeof(ModManager).FullName, name);
        return method.Invoke(null, args);
    }

    private static object InvokeStaticIfExists(string name, params object[] args)
    {
        var method = typeof(ModManager).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
        return method == null ? null : method.Invoke(null, args);
    }

    private static Assembly InvokeAssemblyResolve(object sender, ResolveEventArgs args)
    {
        try
        {
            return InvokeStatic("HandleAssemblyResolveFailure", sender, args) as Assembly;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[Mods] Assembly resolve fallback failed for {args?.Name}: {exception.Message}");
            return null;
        }
    }

    public static string GetAndroidModsDir()
    {
        var path = AppPaths.ModsDir;
        try
        {
            Directory.CreateDirectory(path);
            NormalizeManifestAliases(path);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[Mods] Failed to prepare Android mods directory '{path}': {exception.Message}");
        }
        return path;
    }

    private static void NormalizeManifestAliases(string modsRoot)
    {
        if (!Directory.Exists(modsRoot) || (File.GetAttributes(modsRoot) & FileAttributes.ReparsePoint) != 0)
            return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var manifestPath in Directory.EnumerateFiles(modsRoot, "mod_manifest.json", options))
        {
            TryCopyManifestAlias(manifestPath);
        }
    }

    private static void TryCopyManifestAlias(string manifestPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(manifestPath);
            if (string.IsNullOrEmpty(dir))
                return;
            RequireManifestSibling(dir, Path.GetFileName(manifestPath));
            var modId = ReadManifestId(manifestPath)?.Trim();
            if (string.IsNullOrWhiteSpace(modId))
                modId = Path.GetFileName(dir);
            if (!IsSafeModBaseName(modId))
                throw new IOException("Invalid MOD id: " + modId);
            var alias = RequireManifestSibling(dir, modId + ".json");
            if (Path.GetFullPath(alias).Equals(Path.GetFullPath(manifestPath), StringComparison.OrdinalIgnoreCase))
                return;
            if (!File.Exists(alias))
            {
                WriteManifestAlias(manifestPath, alias);
                PatchHelper.Log($"[Mods] Added runtime manifest alias {Path.GetFileName(alias)} for reference scanner.");
            }
            if (File.Exists(alias) && string.Equals(ReadManifestId(alias), modId, StringComparison.Ordinal) && IsGeneratedManifestAlias(alias))
            {
                File.Delete(RequireManifestSibling(dir, Path.GetFileName(manifestPath)));
                PatchHelper.Log($"[Mods] Removed duplicate mod_manifest.json after aliasing {Path.GetFileName(alias)}.");
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[Mods] Manifest alias normalization failed for {manifestPath}: {exception.Message}");
        }
    }

    // Existing entries use the game's ModIdValidator rules, not the stricter
    // portable names required when creating a new manifest alias.
    private static bool IsSafeModBaseName(string name) => !string.IsNullOrWhiteSpace(name)
        && IsValidEntryName(name) && name.AsSpan().IndexOfAny("*?\"<>|") < 0;

    internal static bool IsValidEntryName(string name)
    {
        if (string.IsNullOrEmpty(name) || name == "." || name == "..")
            return false;
        foreach (var c in name)
        {
            if (char.IsControl(c) || c is '/' or '\\' or ':')
                return false;
        }
        return true;
    }

    private static string RequireManifestSibling(string directory, string name)
    {
        if (!IsSafeModBaseName(name))
            throw new IOException("Invalid MOD file name: " + name);
        var parent = Path.GetFullPath(directory);
        var path = Path.GetFullPath(Path.Combine(parent, name));
        if (!string.Equals(Path.GetDirectoryName(path), parent, StringComparison.Ordinal)
            || new FileInfo(path).LinkTarget != null)
            throw new IOException("MOD file escapes manifest directory: " + name);
        return path;
    }

    private static void WriteManifestAlias(string sourcePath, string aliasPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(sourcePath));
            using var stream = File.Create(aliasPath);
            using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
                property.WriteTo(writer);
            writer.WriteBoolean("android_generated_manifest_alias", true);
            writer.WriteEndObject();
        }
        catch
        {
            File.Copy(sourcePath, aliasPath, overwrite: true);
        }
    }

    private static bool IsGeneratedManifestAlias(string manifestPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return document.RootElement.TryGetProperty("android_generated_manifest_alias", out var generated)
                && generated.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadManifestId(string manifestPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                return id.GetString();
            if (root.TryGetProperty("mod_id", out var modId) && modId.ValueKind == JsonValueKind.String)
                return modId.GetString();
            if (root.TryGetProperty("modId", out var camelModId) && camelModId.ValueKind == JsonValueKind.String)
                return camelModId.GetString();
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[Mods] Failed to read manifest id from {manifestPath}: {exception.Message}");
        }
        return null;
    }

    public static bool ReadSteamModsPrefix() => false;

    public static bool ReadSteamModsAsyncPrefix(ref Task __result)
    {
        __result = Task.CompletedTask;
        return false;
    }
}
