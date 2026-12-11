using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

// Synthetic game API shapes; no commercial game assemblies are needed.
namespace HarmonyLib
{
    public sealed class Harmony { public void Patch(MethodInfo target, HarmonyMethod prefix) => throw new NotSupportedException(); }
    public sealed class HarmonyMethod { public HarmonyMethod(MethodInfo method) => throw new NotSupportedException(); }
}
namespace Godot
{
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
    public interface IModManagerFileIo { bool DirectoryExists(string path); }
    public enum ModSource { ModsDirectory }
    public enum ModManagerState { None, Initialized, Skipped }
    public class ModManifest { public string id; }
    public class Mod { public ModManifest manifest; }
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
namespace STS2Mobile.Android { public static class AppPaths { public static string ModsDir; } }
namespace STS2Mobile.Patches
{
    public static class PatchHelper
    {
        public static void Log(string message) => Console.WriteLine(message);
        public static MethodInfo Method(Type type, string name) => throw new NotSupportedException();
    }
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
