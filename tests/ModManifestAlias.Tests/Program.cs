using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
        public string ScannedPath { get; private set; }

        public bool DirectoryExists(string path)
        {
            ScannedPath = path;
            return false;
        }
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
