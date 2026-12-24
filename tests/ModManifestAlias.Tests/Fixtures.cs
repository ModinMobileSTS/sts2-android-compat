using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;

#if !ORIGINAL
// Synthetic game API shapes; the loader regression uses real Harmony and IO.
namespace Godot
{
    public static class ProjectSettings
    {
        internal static readonly List<string> Loaded = new();
        public static bool LoadResourcePack(string path, bool replaceFiles = true, int offset = 0)
        {
            Loaded.Add(path);
            return replaceFiles && offset == 0 && File.ReadAllText(path) == "pack";
        }
    }
    public static class OS
    {
        public static bool DebugBuild;
        public static bool IsDebugBuild() => DebugBuild;
    }
}
namespace MegaCrit.Sts2.Core.Helpers
{
    public static class CommandLineHelper
    {
        public static bool NoMods;
        public static bool HasArg(string key) => key == "nomods" && NoMods;
    }
}
namespace MegaCrit.Sts2.Core.TestSupport
{
    public static class TestMode { public static bool IsOn; }
}
namespace MegaCrit.Sts2.Core.Modding
{
    public interface IModManagerFileIo
    {
        bool DirectoryExists(string path);
        bool FileExists(string path);
    }
    public enum ModSource { ModsDirectory }
    public enum ModManagerState { None, Initialized, Skipped }
    public enum ModLoadState { None, Disabled, Loaded, Failed }
    public class ModManifest
    {
        public string id, version;
        public bool hasDll, hasPck;
        public string[] extraDlls = Array.Empty<string>(), extraPcks = Array.Empty<string>();
    }
    public class Mod
    {
        public ModManifest manifest;
        public string path;
        public ModLoadState state;
        public List<string> errors = new();
        public Assembly assembly;
    }
    public class ModSettings
    {
        public bool PlayerAgreedToModLoading;
        public List<SettingsSaveMod> ModList = new();
    }
    public class SettingsSaveMod
    {
        public string Id;
        public bool IsEnabled;
        public SettingsSaveMod(Mod mod) => throw new NotSupportedException();
    }
    public static class ModHelper
    {
        private static string _logPath;
        public static string ConfiguredLogPath;
        internal static void RecordLogPath() => _logPath ??= ConfiguredLogPath;
        public static string GetLogText() => _logPath == null ? null : File.ReadAllText(_logPath);
    }
    public static class ModManager
    {
        private static readonly List<Mod> _mods = new();
        private static bool _initializeCalled;
        private static bool _allowInitForTests;
        private static ModSettings _settings;
        private static IModManagerFileIo _fileIo;
        internal static readonly Queue<bool> Initializers = new();
        internal static void Load(Mod mod, IModManagerFileIo io)
        {
            _fileIo = io;
            TryLoadMod(mod);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TryLoadMod(Mod mod)
        {
            if (mod.state != ModLoadState.None) return;
            try
            {
                LoadExtraDlls(mod);
                var dll = Path.Combine(mod.path, mod.manifest.id + ".dll");
                if (mod.manifest.hasDll && _fileIo.FileExists(dll))
                    mod.assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
                var pack = Path.Combine(mod.path, mod.manifest.id + ".pck");
                if (mod.manifest.hasPck && _fileIo.FileExists(pack) && !Godot.ProjectSettings.LoadResourcePack(pack))
                    throw new InvalidDataException();
                LoadExtraPcks(mod);
                if (mod.assembly != null)
                {
                    if (Initializers.Count == 0) new Harmony("test.default").PatchAll(mod.assembly);
                    while (Initializers.Count > 0)
                        if (!CallModInitializer(typeof(Mod))) mod.errors.Add("initializer");
                }
                mod.state = ModLoadState.Loaded;
            }
            catch (Exception exception)
            {
                mod.state = ModLoadState.Failed;
                mod.errors.Add(exception.GetType().Name);
            }
        }

        private static bool CallModInitializer(Type type) => Initializers.Dequeue();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LoadExtraDlls(Mod mod)
        {
            foreach (var name in mod.manifest.extraDlls)
            {
                string path = Path.Combine(mod.path, name);
                if (_fileIo.FileExists(path)) AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LoadExtraPcks(Mod mod)
        {
            foreach (var name in mod.manifest.extraPcks)
            {
                string path = Path.Combine(mod.path, name);
                if (_fileIo.FileExists(path) && !Godot.ProjectSettings.LoadResourcePack(path))
                    throw new InvalidDataException();
            }
        }

        public static ModManagerState State { get; private set; }
        public static bool PlayerAgreedToModLoading => _settings?.PlayerAgreedToModLoading == true;

        public static void ResetForTests()
        {
            _mods.Clear();
            _initializeCalled = false;
            _allowInitForTests = true;
            _settings = null;
            State = ModManagerState.None;
        }

        private static Assembly HandleAssemblyResolveFailure(object sender, ResolveEventArgs args) => null;
        public static bool IsRunningModded() => throw new NotSupportedException();
        public static IEnumerable<Mod> GetLoadedMods() => throw new NotSupportedException();
    }
}
#endif
namespace STS2Mobile.Android { public static class AppPaths { public static string ModsDir; } }
namespace STS2Mobile.Patches
{
    public static class ModelDbInitPatch
    {
        public static void EnsureVanillaModelPlaceholdersPreRegistered() { }
        public static IDisposable BeginModInitializationContainsShield() => throw new NotSupportedException();
    }
    public static class DeferredModPatchQueue
    {
        public static IDisposable BeginModInitialization(string id) => throw new NotSupportedException();
    }
}
