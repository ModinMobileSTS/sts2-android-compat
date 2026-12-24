using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using STS2Mobile;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.TestSupport;
using STS2Mobile.Android;
using STS2Mobile.Patches;

internal static class Program
{
    private static void Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "mod-alias-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string mods = Path.Combine(root, "mods");
            AppPaths.ModsDir = mods;
            Directory.CreateDirectory(mods);
            string manifest = Path.Combine(mods, "mod_manifest.json");
            foreach (string invalid in new[] { "../escaped", "..\\escaped", Path.Combine(root, "absolute"), "C:escaped", ".", ".." })
            {
                WriteManifest(manifest, invalid);
                ModLoaderPatches.GetAndroidModsDir();
                Require(File.Exists(manifest), "Unsafe manifest must not be removed");
                Require(Directory.GetFiles(mods).Length == 1, "Unsafe id created a local alias");
                Require(!File.Exists(Path.Combine(root, "escaped.json")) && !File.Exists(Path.Combine(root, "absolute.json")), "Alias escaped MOD root");
            }
            string id = "模组.Test-1";
            WriteManifest(manifest, id);
            ModLoaderPatches.GetAndroidModsDir();
            string alias = Path.Combine(mods, id + ".json");
            using (var json = JsonDocument.Parse(File.ReadAllText(alias)))
            {
                Require(json.RootElement.GetProperty("id").GetString() == id, "Valid id was changed");
                Require(json.RootElement.GetProperty("android_generated_manifest_alias").GetBoolean(), "Missing generated alias marker");
            }
            Require(!File.Exists(manifest), "Generated duplicate manifest was not removed");
            File.Delete(alias);

            string outside = Path.Combine(root, "outside.json");
            File.WriteAllText(outside, "private-data");
            WriteManifest(manifest, "linked");
            string link = Path.Combine(mods, "linked.json");
            File.CreateSymbolicLink(link, outside);
            ModLoaderPatches.GetAndroidModsDir();
            Require(File.ReadAllText(outside) == "private-data" && File.Exists(manifest), "Symlink alias changed external data or removed source");
            File.Delete(link);
            File.Delete(manifest);

            string externalDir = Path.Combine(root, "external");
            Directory.CreateDirectory(externalDir);
            WriteManifest(Path.Combine(externalDir, "mod_manifest.json"), "External");
            string dirLink = Path.Combine(mods, "external-link");
            Directory.CreateSymbolicLink(dirLink, externalDir);
            ModLoaderPatches.GetAndroidModsDir();
            Require(!File.Exists(Path.Combine(externalDir, "External.json")), "Scanner followed a symlink directory");
            Directory.Delete(dirLink);
            Console.WriteLine("PASS: traversal, rooted paths, Unicode alias, symlink file and symlink directory boundaries");
            VerifyModStartup(root);
            VerifyLoader(root);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void VerifyModStartup(string root)
    {
        AppPaths.ModsDir = Path.Combine(root, "startup-mods");
        ModHelper.ConfiguredLogPath = Path.Combine(root, "startup.log");
        File.WriteAllText(ModHelper.ConfiguredLogPath, "game startup");
        var fileIo = new EmptyModDirectory();

        TestMode.IsOn = true;
        Initialize(fileIo, new ModSettings()).GetAwaiter().GetResult();
        Require(ModManager.State == ModManagerState.Skipped && !Directory.Exists(AppPaths.ModsDir),
            "Test mode without ResetForTests touched the Android mods directory");
        Require(ModHelper.GetLogText() == "game startup", "The startup log was not available when MOD loading was skipped");

        TestMode.IsOn = false;
        var enabled = new ModSettings { PlayerAgreedToModLoading = true };
        Initialize(fileIo, enabled).GetAwaiter().GetResult();
        Require(ModManager.State == ModManagerState.Skipped && !Directory.Exists(AppPaths.ModsDir)
            && !ModManager.PlayerAgreedToModLoading, "Repeated startup changed active MOD settings or scanned the directory");

        TestMode.IsOn = true;
        ModManager.ResetForTests();
        CommandLineHelper.NoMods = true;
        Initialize(fileIo, enabled).GetAwaiter().GetResult();
        Require(ModManager.State == ModManagerState.Skipped && !Directory.Exists(AppPaths.ModsDir),
            "nomods touched the Android mods directory even though the test gate was open");

        CommandLineHelper.NoMods = false;
        ModManager.ResetForTests();
        Godot.OS.DebugBuild = true;
        var previousContext = SynchronizationContext.Current;
        var context = new StartupContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var startup = Initialize(fileIo, enabled);
            Require(fileIo.ScannedPath == AppPaths.ModsDir && ModManager.PlayerAgreedToModLoading,
                "Reset did not allow the next startup to use the Android directory and settings");
            Require(!startup.IsCompleted, "The public startup Task completed before the debug continuation");
            context.Resume();
            Require(startup.IsCompletedSuccessfully && ModManager.State == ModManagerState.Initialized,
                "Awaiting startup did not reach Initialized with an empty Android mods directory");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            TestMode.IsOn = false;
            Godot.OS.DebugBuild = false;
        }
        Console.WriteLine("PASS: skipped MOD startup, v115 once-only guard, test reset, and debug Task completion");
    }

    private static Task Initialize(IModManagerFileIo fileIo, ModSettings settings)
    {
        Task startup = null;
        ModLoaderPatches.InitializeAsyncPrefix(fileIo, settings, ref startup);
        return startup;
    }

    private sealed class EmptyModDirectory : IModManagerFileIo
    {
        public bool FileExists(string path) => throw new InvalidOperationException("Unexpected probe during startup");
        public string ScannedPath { get; private set; }

        public bool DirectoryExists(string path)
        {
            ScannedPath = path;
            return false;
        }
    }

    private sealed class ProbeIo : IModManagerFileIo
    {
        internal readonly List<string> Probes = new();
        internal bool Reject;
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path)
        {
            Probes.Add(path);
            return !Reject && File.Exists(path);
        }
    }

    private static void VerifyLoader(string root)
    {
        string mods = AppPaths.ModsDir = Path.Combine(root, "loader");
        var dir = Directory.CreateDirectory(Path.Combine(mods, "nested", "one")).FullName;
        var io = new ProbeIo();
        var manifest = new ModManifest { id = "mixed", version = "0.01", hasDll = true, hasPck = true };
        var mod = new Mod { path = dir, manifest = manifest };
        var dll = Path.Combine(dir, "MiXeD.Dll");
        var pack = Path.Combine(dir, "Mixed.PCK");
        File.Copy(typeof(Program).Assembly.Location, dll);
        File.WriteAllText(pack, "pack");
        var extra = Path.Combine(dir, "EXTRA.pck");
        File.WriteAllText(extra, "pack");
        manifest.extraPcks = new[] { "extra.pck" };
        manifest.extraDlls = new[] { "support.dll" };
        var support = Path.Combine(dir, "Support.DLL");
        File.Copy(typeof(Program).Assembly.Location, support);
        ModLoadEvidence.Install(new Harmony("tests.entry"));
        string line = null;
        void Capture(string log)
        {
            if (log.StartsWith("[ModLoad] ", StringComparison.Ordinal)) line = log[10..];
        }
        JsonElement Load(ModLoadState initial = ModLoadState.None, params bool[] results)
        {
            line = null;
            io.Probes.Clear();
            Godot.ProjectSettings.Loaded.Clear();
            ModManager.Initializers.Clear();
            foreach (var result in results) ModManager.Initializers.Enqueue(result);
            mod.state = initial;
            mod.assembly = null;
            mod.errors.Clear();
            using (new ModLoadEvidence(mod)) ModManager.Load(mod, io);
            Require(line != null && !line.Contains(root), "Missing or unsanitized MOD evidence");
            using var parsed = JsonDocument.Parse(line);
            return parsed.RootElement.Clone();
        }

        PatchHelper.LogEmitted += Capture;
        try
        {
            var result = Load(ModLoadState.None, true);
            Require(io.Probes.SequenceEqual(new[] { support, dll, pack, extra }) && mod.assembly != null
                && Godot.ProjectSettings.Loaded.SequenceEqual(new[] { pack, extra }), "Loader lost the actual case or original order");
            Require(Directory.GetFiles(dir).Length == 4 && result.GetProperty("dll").GetProperty("file").GetString() == "MiXeD.Dll"
                && result.GetProperty("pck").GetProperty("load").GetString() == "loaded" && result.GetProperty("extras")[1].GetProperty("file").GetString() == "EXTRA.pck"
                && result.GetProperty("initializer").GetString() == "succeeded" && !result.GetProperty("degraded").GetBoolean(), "Resolved entries or initializer misreported");
            List<string> Identity()
            {
                var stamps = new List<string>();
                ModLoadEvidence.AppendFileIdentity(mod, stamps);
                return stamps;
            }
            var before = Identity();
            File.SetLastWriteTimeUtc(pack, File.GetLastWriteTimeUtc(pack).AddMinutes(-1));
            var changed = Identity();
            File.SetLastWriteTimeUtc(extra, File.GetLastWriteTimeUtc(extra).AddMinutes(-1));
            Require(!before.SequenceEqual(changed) && !changed.SequenceEqual(Identity()),
                "Changing a case-resolved or extra pack reused stale learning");
            manifest.extraPcks = manifest.extraDlls = Array.Empty<string>();
            result = Load(ModLoadState.None, true, false, true);
            var withoutExtras = Identity();
            File.SetLastWriteTimeUtc(extra, File.GetLastWriteTimeUtc(extra).AddMinutes(-1));
            Require(withoutExtras.SequenceEqual(Identity()), "A previous load polluted the new MOD identity");
            Require(mod.state == ModLoadState.Loaded && result.GetProperty("registered").GetBoolean() && result.GetProperty("degraded").GetBoolean()
                && result.GetProperty("initializerFailed").GetInt32() == 1 && result.GetProperty("initializerSucceeded").GetInt32() == 2,
                "Registration concealed an initializer failure");
            result = Load();
            Require(result.GetProperty("patchAll").GetString() == "succeeded" && result.GetProperty("initializer").GetString() == "unobserved", "PatchAll misreported as an initializer");
            result = Load(ModLoadState.Disabled);
            Require(io.Probes.Count == 0 && result.GetProperty("degraded").ValueKind == JsonValueKind.Null
                && result.GetProperty("dll").GetProperty("resolution").GetString() == "unobserved", "Probed a disabled MOD");
            manifest.hasDll = manifest.hasPck = false;
            result = Load();
            Require(io.Probes.Count == 0 && result.GetProperty("dll").GetProperty("resolution").GetString() == "undeclared"
                && result.GetProperty("degraded").ValueKind == JsonValueKind.Null, "Undeclared files were probed or silently counted as success");
            manifest.hasDll = manifest.hasPck = true;
            var second = Path.Combine(dir, "MIXED.dll");
            File.WriteAllText(second, "bad");
            result = Load();
            Require(mod.state == ModLoadState.Loaded && mod.assembly == null && io.Probes.SequenceEqual(new[] { pack })
                && result.GetProperty("dll").GetProperty("resolution").GetString() == "ambiguous" && result.GetProperty("degraded").GetBoolean(),
                "Picked an ambiguous assembly or mistook registration for DLL success");
            string exact = Path.Combine(dir, "mixed.dll");
            File.WriteAllText(exact, "bad");
            result = Load();
            Require(mod.state == ModLoadState.Failed && io.Probes.SequenceEqual(new[] { exact })
                && result.GetProperty("dll").GetProperty("load").GetString() == "failed" && result.GetProperty("pck").GetProperty("load").GetString() == "unobserved",
                "Retried after a bad exact DLL or swallowed original failure");
            File.Delete(exact);
            File.Delete(second);
            File.Delete(dll);
            result = Load();
            Require(mod.state == ModLoadState.Loaded && result.GetProperty("dll").GetProperty("resolution").GetString() == "missing"
                && result.GetProperty("initializer").GetString() == "unobserved" && result.GetProperty("degraded").GetBoolean(), "Missing DLL mistaken for successful load");
            File.CreateSymbolicLink(exact, support);
            File.CreateSymbolicLink(dll, support);
            result = Load();
            Require(result.GetProperty("dll").GetProperty("resolution").GetString() == "unsafe" && mod.assembly == null, "Loaded an exact link");
            File.Delete(exact);
            result = Load();
            Require(result.GetProperty("dll").GetProperty("resolution").GetString() == "unsafe" && mod.assembly == null, "Loaded a fallback link");
            manifest.hasDll = false;
            io.Reject = true;
            result = Load();
            Require(io.Probes.SequenceEqual(new[] { pack }) && Godot.ProjectSettings.Loaded.Count == 0
                && result.GetProperty("degraded").GetBoolean(), "Bypassed the game's file IO rejection");
            io.Reject = false;
            manifest.id = "模 组?";
            var unicode = Path.Combine(dir, manifest.id + ".pck");
            File.WriteAllText(unicode, "pack");
            File.WriteAllText(Path.Combine(dir, manifest.id + ".PCK"), "invalid");
            result = Load();
            Require(Godot.ProjectSettings.Loaded.SequenceEqual(new[] { unicode }) && result.GetProperty("pck").GetProperty("resolution").GetString() == "exact",
                "Rejected a valid Android entry or ignored its exact spelling");
            manifest.id = "mixed";
            File.WriteAllText(pack, "invalid");
            result = Load();
            Require(mod.state == ModLoadState.Failed && result.GetProperty("pck").GetProperty("load").GetString() == "failed", "Ignored Godot's pack rejection");
            var sibling = Directory.CreateDirectory(Path.Combine(root, "loader-other")).FullName;
            File.WriteAllText(Path.Combine(sibling, "Mixed.PCK"), "pack");
            string link = Path.Combine(mods, "link");
            Directory.CreateSymbolicLink(link, sibling);
            foreach (string unsafeDir in new[] { link, sibling, Path.Combine(dir, "..", "one") })
            {
                mod.path = unsafeDir;
                result = Load();
                Require(io.Probes.Count == 0 && result.GetProperty("pck").GetProperty("resolution").GetString() == "unsafe", "MOD directory escaped its root");
            }
            mod.path = dir;
            manifest.id = "../mixed";
            result = Load();
            Require(io.Probes.Count == 0 && result.GetProperty("pck").GetProperty("resolution").GetString() == "unsafe", "Traversal escaped the manifest directory");
        }
        finally { PatchHelper.LogEmitted -= Capture; }
        Console.WriteLine("PASS: original loader probes, exact precedence, case fallback, containment, load and initializer evidence");
    }
    private sealed class StartupContext : SynchronizationContext
    {
        private SendOrPostCallback _continuation;
        private object _state;

        public override void Post(SendOrPostCallback callback, object state) => (_continuation, _state) = (callback, state);
        public void Resume() => _continuation(_state);
    }

    private static void WriteManifest(string path, string id) => File.WriteAllText(path, JsonSerializer.Serialize(new { id }));
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
