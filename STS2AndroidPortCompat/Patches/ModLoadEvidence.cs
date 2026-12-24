using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.TestSupport;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

// Only instrument the game's synchronous loader call sites. In particular,
// never intercept global file IO, assembly resolution or MOD-initiated loads.
internal sealed class ModLoadEvidence : IDisposable
{
    [ThreadStatic] private static ModLoadEvidence _current;
    private static readonly ConditionalWeakTable<Mod, List<string>> AdditionalFiles = new();
    private readonly ModLoadEvidence _previous;
    private readonly Mod _mod;
    private readonly string _directory;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly Entry _dll, _pck;
    private List<Entry> _extras;
    private Entry _probe;
    private int _attempts, _succeeded;
    private string _patchAll = "unobserved";

    internal ModLoadEvidence(Mod mod)
    {
        _mod = mod;
        AdditionalFiles.Remove(mod);
        _directory = mod.path;
        _dll = new Entry(mod.manifest?.hasDll == true);
        _pck = new Entry(mod.manifest?.hasPck == true);
        _previous = _current;
        _current = this;
    }

    internal static void Install(Harmony harmony)
    {
        var transpiler = PatchHelper.Method(typeof(ModLoadEvidence), nameof(Transpile));
        PatchHelper.Patch(harmony, typeof(ModManager), "TryLoadMod", transpiler: transpiler);
        // v115+ validates these declarations and decides when to probe them.
        foreach (var name in new[] { "LoadExtraDlls", "LoadExtraPcks" })
            if (PatchHelper.Method(typeof(ModManager), name) != null)
                PatchHelper.Patch(harmony, typeof(ModManager), name, transpiler: transpiler);
    }

    // Change the path local *at* FileExists, not when Path.Combine is called:
    // the game computes paths even for undeclared files. All downstream users
    // (including AssemblyName, the original ALC and Godot) see the same path.
    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var code = instructions.ToList();
        bool main = __originalMethod.Name == "TryLoadMod";
        int probes = 0, dlls = 0, packs = 0, initializers = 0, patchAll = 0;
        for (int i = 1; i < code.Count; ++i)
        {
            var call = code[i];
            if (call.operand is not MethodInfo method || call.opcode != OpCodes.Call && call.opcode != OpCodes.Callvirt)
                continue;
            var owner = method.DeclaringType;
            string replacement;
            if (owner == typeof(IModManagerFileIo) && method.Name == nameof(IModManagerFileIo.FileExists))
            {
                var path = code[i - 1];
                if (path.opcode == OpCodes.Ldloc || path.opcode == OpCodes.Ldloc_S)
                    path.opcode = OpCodes.Ldloca;
                else if (path.opcode.Value >= OpCodes.Ldloc_0.Value && path.opcode.Value <= OpCodes.Ldloc_3.Value)
                {
                    path.operand = (byte)(path.opcode.Value - OpCodes.Ldloc_0.Value);
                    path.opcode = OpCodes.Ldloca_S;
                }
                else throw new InvalidOperationException($"Unknown file probe in {__originalMethod}");
                replacement = main ? nameof(CheckEntry) : nameof(CheckExtra);
                ++probes;
            }
            else if (owner == typeof(AssemblyLoadContext) && method.Name == nameof(AssemblyLoadContext.LoadFromAssemblyPath))
            {
                replacement = nameof(LoadAssembly);
                ++dlls;
            }
            else if (owner == typeof(Godot.ProjectSettings) && method.Name == nameof(Godot.ProjectSettings.LoadResourcePack))
            {
                replacement = nameof(LoadPack);
                ++packs;
            }
            else if (owner == typeof(ModManager) && method.Name == "CallModInitializer")
            {
                // Leave the private call intact, including any other patches.
                code.Insert(i++, new CodeInstruction(OpCodes.Call, Helper(nameof(BeginInitializer))).MoveLabelsFrom(call));
                code.Insert(++i, new CodeInstruction(OpCodes.Call, Helper(nameof(EndInitializer))));
                ++initializers;
                continue;
            }
            else if (owner == typeof(Harmony) && method.Name == nameof(Harmony.PatchAll))
            {
                replacement = nameof(ApplyAll);
                ++patchAll;
            }
            else continue;
            call.opcode = OpCodes.Call;
            call.operand = Helper(replacement);
        }
        if (probes != (main ? 2 : 1) || dlls != (__originalMethod.Name == "LoadExtraPcks" ? 0 : 1)
            || packs != (__originalMethod.Name == "LoadExtraDlls" ? 0 : 1) || initializers != (main ? 1 : 0) || patchAll != initializers)
            throw new InvalidOperationException($"Unknown MOD loading contract in {__originalMethod}");
        return code;

        static MethodInfo Helper(string name) => PatchHelper.Method(typeof(ModLoadEvidence), name);
    }

    private static bool CheckEntry(IModManagerFileIo io, ref string path) => Check(io, ref path, extra: false);
    private static bool CheckExtra(IModManagerFileIo io, ref string path) => Check(io, ref path, extra: true);

    private static bool Check(IModManagerFileIo io, ref string path, bool extra)
    {
        var scope = _current;
        if (scope == null || TestMode.IsOn) return io.FileExists(path);
        var name = Path.GetFileName(path);
        var file = scope._probe = extra ? new Entry(true, name)
            : name.EndsWith(".dll", StringComparison.Ordinal) ? scope._dll : scope._pck;
        if (extra) (scope._extras ??= new()).Add(file);
        try
        {
            file.Resolution = scope.Resolve(ref path, name, extra);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            file.Resolution = "io_error";
        }
        if (file.Resolution is not ("exact" or "case_fallback")) return false;
        file.Name = Path.GetFileName(path);
        // Preserve the game's IO decision and exception handling.
        file.Exists = io.FileExists(path);
        if (file.Exists.Value && (extra || file.Resolution == "case_fallback"))
            AdditionalFiles.GetOrCreateValue(scope._mod).Add(file.Name);
        return file.Exists.Value;
    }

    // Identity for asset, JIT and GLES learning. The nominal path can be
    // missing even when the loader successfully opened a different spelling.
    internal static void AppendFileIdentity(Mod mod, List<string> identity)
    {
        string id = mod.manifest?.id;
        Stamp(id + ".dll");
        Stamp(id + ".pck");
        Stamp(id + ".json");
        if (!AdditionalFiles.TryGetValue(mod, out var names)) return;
        foreach (string name in names)
        {
            identity.Add(name);
            Stamp(name);
        }

        void Stamp(string name)
        {
            var file = new FileInfo(Path.Combine(mod.path, name));
            identity.Add(file.Exists ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}" : "missing");
        }
    }

    private string Resolve(ref string path, string name, bool extra)
    {
        var root = Path.TrimEndingDirectorySeparator(AppPaths.ModsDir);
        if (!ModLoaderPatches.IsValidEntryName(name) || !extra && !ModLoaderPatches.IsValidEntryName(_mod.manifest.id)
            || Path.GetDirectoryName(path) != _directory || Path.GetFullPath(path) != path
            || !path.StartsWith(root, StringComparison.Ordinal) || path.Length <= root.Length || path[root.Length] != Path.DirectorySeparatorChar)
            return "unsafe";

        // Check components from the trusted root down, before accessing any
        // child. Include broken links and directories in ambiguity detection.
        for (int end = root.Length; end >= 0; end = path.IndexOf(Path.DirectorySeparatorChar, end + 1))
            if ((File.GetAttributes(path[..end]) & FileAttributes.ReparsePoint) != 0) return "unsafe";
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1)) return Regular(attributes) ? "exact" : "unsafe";

        string match = null;
        foreach (var candidate in Directory.EnumerateFileSystemEntries(_directory))
        {
            if (!Path.GetFileName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return "ambiguous";
            match = candidate;
        }
        if (match == null) return "missing";
        if (!Regular(File.GetAttributes(match))) return "unsafe";
        path = match;
        return "case_fallback";

        static bool Regular(FileAttributes attributes) => (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }

    // Record a failure if the original call throws. Do not catch it: the
    // game's per-MOD catch and continuation rules differ between versions.
    private static Assembly LoadAssembly(AssemblyLoadContext context, string path)
    {
        var file = _current?._probe;
        if (file != null) file.Load = "failed";
        var assembly = context.LoadFromAssemblyPath(path);
        if (file != null && assembly != null) file.Load = "loaded";
        return assembly;
    }

    private static bool LoadPack(string path, bool replaceFiles, int offset)
    {
        var file = _current?._probe;
        if (file != null) file.Load = "failed";
        bool loaded = Godot.ProjectSettings.LoadResourcePack(path, replaceFiles, offset);
        if (file != null && loaded) file.Load = "loaded";
        return loaded;
    }

    private static Type BeginInitializer(Type type)
    {
        if (_current != null) ++_current._attempts;
        return type;
    }

    private static bool EndInitializer(bool result)
    {
        if (result && _current != null) ++_current._succeeded;
        return result;
    }

    private static void ApplyAll(Harmony harmony, Assembly assembly)
    {
        if (_current != null) _current._patchAll = "failed";
        harmony.PatchAll(assembly);
        if (_current != null) _current._patchAll = "succeeded";
    }

    private sealed class Entry(bool declared, string requested = null)
    {
        internal string Resolution = declared ? "unobserved" : "undeclared";
        internal string Name;
        internal bool? Exists;
        internal string Load = "unobserved";
        internal bool Failed => Load == "failed" || Exists == false || Resolution is "unsafe" or "ambiguous" or "missing" or "io_error";
        internal bool Unknown => declared && Load == "unobserved";

        internal void Write(Utf8JsonWriter json)
        {
            json.WriteStartObject();
            if (requested != null) json.WriteString("requested", requested);
            json.WriteString("resolution", Resolution);
            json.WriteString("file", Name);
            json.WriteString("load", Load);
            if (Exists.HasValue) json.WriteBoolean("exists", Exists.Value);
            json.WriteEndObject();
        }
    }

    public void Dispose()
    {
        _current = _previous;
        var elapsed = Stopwatch.GetElapsedTime(_start);
        bool registered = _mod.state == ModLoadState.Loaded;
        int failed = _attempts - _succeeded;
        bool degraded = _mod.state == ModLoadState.Failed || _dll.Failed || _pck.Failed || failed > 0 || _patchAll == "failed";
        bool unknown = !registered || _dll.Unknown || _pck.Unknown || _dll.Load == "loaded" && _attempts == 0 && _patchAll == "unobserved";
        bool loaded = _dll.Load == "loaded" || _pck.Load == "loaded";
        var buffer = new ArrayBufferWriter<byte>(512);
        using var json = new Utf8JsonWriter(buffer);
        json.WriteStartObject();
        var id = _mod.manifest?.id;
        json.WriteString("id", ModLoaderPatches.IsValidEntryName(id) ? id : null);
        json.WriteString("version", _mod.manifest?.version);
        json.WriteString("state", _mod.state.ToString());
        json.WriteBoolean("registered", registered);
        json.WriteNumber("errors", _mod.errors?.Count ?? 0);
        json.WritePropertyName("dll");
        _dll.Write(json);
        json.WritePropertyName("pck");
        _pck.Write(json);
        json.WriteStartArray("extras");
        if (_extras != null)
            foreach (var entry in _extras)
            {
                entry.Write(json);
                degraded |= entry.Failed;
                unknown |= entry.Unknown;
                loaded |= entry.Load == "loaded";
            }
        json.WriteEndArray();
        json.WriteString("initializer", failed > 0 ? "failed" : _succeeded > 0 ? "succeeded" : "unobserved");
        json.WriteNumber("initializerSucceeded", _succeeded);
        json.WriteNumber("initializerFailed", failed);
        json.WriteString("patchAll", _patchAll);
        if (degraded || loaded && !unknown) json.WriteBoolean("degraded", degraded);
        else json.WriteNull("degraded");
        json.WriteNumber("elapsedMs", (long)elapsed.TotalMilliseconds);
        json.WriteEndObject();
        json.Flush();
        PatchHelper.Log("[ModLoad] " + Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
