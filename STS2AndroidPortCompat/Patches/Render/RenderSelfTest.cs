#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using STS2Mobile.Android;

namespace STS2Mobile.Patches.Render;

// Scenario tests for the Performance options, run inside the real game so no save files are needed. When
// launcher/render_selftest.flag exists, the game starts throwaway runs (never saved) after the main menu appears,
// jumps to each scenario with the game's own debug console (fight, ancient, room, card, energy) and checks it under
// every graphics preset: no logged errors or unhandled exceptions, the scenario reaches its state in time, Spine
// characters are drawn, cards are dealt, played cards finish. Results and screenshots go to launcher/render_selftest/,
// the player's settings are restored and the flag is removed. The flag may list presets and scenarios to run, one per
// line ("preset potato", "scenario kaiser-crab"), and "quit" to close the game when done. The same runner works on
// the PC game through tests/PcSmoke.
internal static class RenderSelfTest
{
    private const string FlagRelativePath = "launcher/render_selftest.flag";
    private const string OutputRelativeDir = "launcher/render_selftest";

    private static readonly List<string> CapturedErrors = new();
    private static readonly StringBuilder Report = new();
    private static string _outputDir = "";
    private static bool _started;

    private static string FlagPath => Path.Combine(AppPaths.DataDir, FlagRelativePath);

    public static bool Enabled => File.Exists(FlagPath);

    private static Harmony? _harmony;

    // Only remembers Harmony: patching the game's Log class here, during early init, loads it before Godot is
    // ready and crashes the game (JNI "invalid jobject"), so error capture starts in Hook()
    public static void Apply(Harmony harmony)
    {
        if (!Enabled) return;
        _harmony = harmony;
        PatchHelper.Log("[selftest] render self-test armed");
    }

    private static void CaptureErrors()
    {
        var log = AccessTools.TypeByName("MegaCrit.Sts2.Core.Logging.Log");
        var error = log == null ? null : AccessTools.Method(log, "Error", new[] { typeof(string), typeof(int) });
        if (error != null && _harmony != null)
            _harmony.Patch(error, prefix: new HarmonyMethod(typeof(RenderSelfTest), nameof(BeforeLogError)));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Capture("unhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Capture("unobserved task: " + e.Exception?.GetBaseException());
    }

    private static void BeforeLogError(string text) => Capture(text);

    private static void Capture(string text)
    {
        lock (CapturedErrors)
            CapturedErrors.Add(text.Length > 600 ? text.Substring(0, 600) : text);
    }

    public static void Hook()
    {
        if (!Enabled || _started) return;
        _started = true;
        CaptureErrors();
        _ = RunAll();
    }

    private sealed record Scenario(string Name, Func<Task<string?>> Run);

    private static async Task RunAll()
    {
        string? settingsBackup = null;
        var quit = false;
        try
        {
            _outputDir = Path.Combine(AppPaths.DataDir, OutputRelativeDir);
            Directory.CreateDirectory(_outputDir);
            foreach (var old in Directory.GetFiles(_outputDir)) File.Delete(old);
            var filter = File.ReadAllLines(FlagPath).Select(line => line.Trim().ToLowerInvariant()).Where(line => line.Length > 0).ToList();
            quit = filter.Contains("quit");
            var presets = Pick(filter, "preset") ?? new List<string> { "potato", "low", "balanced", "default" };
            var names = Pick(filter, "scenario");
            var scenarios = AllScenarios().Where(s => names == null || names.Contains(s.Name)).ToList();

            await WaitUntil(() => Tree.Root.GetNodeOrNull("Game/RootSceneContainer/MainMenu") != null, 180);
            await Seconds(3);
            if (AndroidSettingsBridge.TryReadRaw(out var raw)) settingsBackup = raw;
            Line($"Render self-test {DateTime.Now:yyyy-MM-dd HH:mm:ss}, presets: {string.Join(", ", presets)}");

            int passed = 0, failed = 0;
            foreach (var preset in presets)
            {
                RenderPerformancePatches.ApplyPreset(preset);
                RenderPerformancePatches.ApplyLive();
                foreach (var scenario in scenarios)
                {
                    lock (CapturedErrors) CapturedErrors.Clear();
                    string? failure;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        var run = scenario.Run();
                        failure = await Task.WhenAny(run, Seconds(90)) == run ? await run : "scenario timed out";
                    }
                    catch (Exception exception)
                    {
                        failure = "exception: " + exception.GetBaseException().Message;
                    }
                    var fps = Engine.GetFramesPerSecond();
                    await Screenshot($"{preset}-{scenario.Name}");
                    List<string> errors;
                    lock (CapturedErrors) errors = CapturedErrors.ToList();
                    if (failure == null && errors.Count > 0) failure = $"{errors.Count} error(s) logged";
                    if (failure == null) passed++; else failed++;
                    Line($"{(failure == null ? "PASS" : "FAIL")} {preset,-8} {scenario.Name,-22} {fps,3} fps {watch.Elapsed.TotalSeconds,5:0.0}s {failure}");
                    foreach (var error in errors.Take(5)) Line("      error: " + error.Replace('\n', ' '));
                }
                await EndRun();
            }
            Line($"Done: {passed} passed, {failed} failed");
        }
        catch (Exception exception)
        {
            Line("Self-test aborted: " + exception);
        }
        finally
        {
            if (settingsBackup != null) AndroidSettingsBridge.TryWriteRaw(settingsBackup);
            RenderPerformancePatches.ReloadSettings();
            RenderPerformancePatches.ApplyLive();
            try { File.Delete(FlagPath); } catch { }
            try { File.WriteAllText(Path.Combine(_outputDir, "report.txt"), Report.ToString()); } catch { }
            PatchHelper.Log("[selftest] finished, report in " + _outputDir);
            // "quit" in the flag: close the game when done, for runs started from a script
            if (quit) Tree.Quit();
        }
    }

    private static List<string>? Pick(List<string> filter, string kind)
    {
        var picked = filter.Where(line => line.StartsWith(kind + " ")).Select(line => line.Substring(kind.Length + 1).Trim()).ToList();
        return picked.Count > 0 ? picked : null;
    }

    private static void Line(string text)
    {
        Report.AppendLine(text);
        PatchHelper.Log("[selftest] " + text);
    }

    // ---- Scenarios -------------------------------------------------------------------------------------------

    private static IEnumerable<Scenario> AllScenarios() => new[]
    {
        // A new run opens on Neow; its Spine character must be drawn even when frozen at load
        new Scenario("neow", async () =>
        {
            await StartRun("IRONCLAD");
            var layout = await WaitForNode("NAncientEventLayout", 30);
            if (layout == null) return "Neow event did not open";
            await Seconds(3);
            return SpinesDrawn(layout, "Neow");
        }),
        // The Kaiser Crab's arms live in its background, which must stay untouched and drawn
        new Scenario("kaiser-crab", async () =>
        {
            await EnsureRun("IRONCLAD");
            await Console("fight KAISER_CRAB_BOSS");
            var room = await WaitForNode("NCombatRoom", 30);
            if (room == null) return "fight did not start";
            await Seconds(3);
            if (Find(room, node => node.Name == "FlattenedBgViewport") != null) return "Kaiser Crab background was flattened";
            return SpinesDrawn(room, "Kaiser Crab") ?? await HandDealt();
        }),
        // Tezcatara stands inside her event background
        new Scenario("tezcatara", async () =>
        {
            await EnsureRun("IRONCLAD");
            await Console("ancient TEZCATARA");
            var layout = await WaitForNode("NAncientEventLayout", 30);
            if (layout == null) return "Tezcatara event did not open";
            await Seconds(3);
            return SpinesDrawn(layout, "Tezcatara");
        }),
        // Slime splash and Slimed cards; cards must still be dealt
        new Scenario("slimes", async () =>
        {
            await EnsureRun("IRONCLAD");
            await Console("fight SLIMES_NORMAL");
            if (await WaitForNode("NCombatRoom", 30) == null) return "fight did not start";
            await Seconds(2);
            return await HandDealt();
        }),
        new Scenario("gremlin-merc", async () =>
        {
            await EnsureRun("IRONCLAD");
            await Console("fight GREMLIN_MERC_NORMAL");
            if (await WaitForNode("NCombatRoom", 30) == null) return "fight did not start";
            await Seconds(2);
            return await HandDealt();
        }),
        // Charge Battery plays the Defect's Power Up animation, which "Fewer character animations" skips
        new Scenario("defect-charge-battery", async () =>
        {
            await StartRun("DEFECT");
            await Console("fight SLIMES_WEAK");
            if (await WaitForNode("NCombatRoom", 30) == null) return "fight did not start";
            var dealt = await HandDealt();
            if (dealt != null) return dealt;
            await Console("energy 5");
            await Console("card CHARGE_BATTERY");
            await Seconds(1);
            var card = HandCards().FirstOrDefault(c => Entry(c) == "CHARGE_BATTERY");
            if (card == null) return "Charge Battery did not reach the hand";
            var play = AccessTools.Method(card.GetType(), "TryManualPlay");
            if (play?.Invoke(card, new object?[] { null }) is not true) return "Charge Battery could not be played";
            var finished = await WaitUntil(() => !HandCards().Contains(card) && !ActionsRunning(), 10);
            return finished ? null : "Charge Battery did not finish (game stuck)";
        }),
        // The shop item list, with the shop behind it hidden or not
        new Scenario("shop", async () =>
        {
            await EnsureRun("IRONCLAD");
            await Console("room SHOP");
            var room = await WaitForNode("NMerchantRoom", 30);
            if (room == null) return "shop did not open";
            await Seconds(2);
            var inventory = Traverse.Create(room).Property("Inventory").GetValue();
            if (inventory == null) return "shop inventory not found";
            AccessTools.Method(inventory.GetType(), "Open")?.Invoke(inventory, null);
            await Seconds(3);
            return null;
        }),
    };

    // ---- Run control -----------------------------------------------------------------------------------------

    private static string? _runCharacter;

    private static async Task EnsureRun(string character)
    {
        if (_runCharacter != null && RunInProgress()) return;
        await StartRun(character);
    }

    // A fresh singleplayer run that is never saved, with every act unlocked
    private static async Task StartRun(string character)
    {
        await EndRun();
        var characters = (IEnumerable)Traverse.Create(Type("MegaCrit.Sts2.Core.Models.ModelDb")).Property("AllCharacters").GetValue()!;
        var model = characters.Cast<object>().First(c => Entry(c) == character);
        var rng = Activator.CreateInstance(Type("MegaCrit.Sts2.Core.Random.Rng"), 20261225UL, "act_selection")!;
        var unlockAll = Traverse.Create(Type("MegaCrit.Sts2.Core.Unlocks.UnlockState")).Field("all").GetValue();
        var actModel = Type("MegaCrit.Sts2.Core.Models.ActModel");
        var randomActs = (IEnumerable)AccessTools.Method(actModel, "GetRandomList").Invoke(null, new[] { rng, unlockAll, false })!;
        var acts = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(actModel))!;
        foreach (var act in randomActs) acts.Add(act);
        var modifiers = Array.CreateInstance(Type("MegaCrit.Sts2.Core.Models.ModifierModel"), 0);
        var standard = Enum.Parse(Type("MegaCrit.Sts2.Core.Runs.GameMode"), "Standard");
        var game = Traverse.Create(Type("MegaCrit.Sts2.Core.Nodes.NGame")).Property("Instance").GetValue()!;
        var start = AccessTools.Method(game.GetType(), "StartNewSingleplayerRun");
        var task = (Task)start.Invoke(game, new[] { model, false, acts, modifiers, "SELFTEST", standard, 0, null })!;
        await WithTimeout(task, 60, "run did not start");
        _runCharacter = character;
        await WaitUntil(RunInProgress, 30);
        await Seconds(2);
    }

    private static async Task EndRun()
    {
        _runCharacter = null;
        if (!RunInProgress()) return;
        var game = Traverse.Create(Type("MegaCrit.Sts2.Core.Nodes.NGame")).Property("Instance").GetValue();
        if (game != null && AccessTools.Method(game.GetType(), "ReturnToMainMenu")?.Invoke(game, null) is Task back)
            await WithTimeout(back, 30, "could not return to the main menu");
        await WaitUntil(() => !RunInProgress(), 30);
        await Seconds(2);
    }

    private static object? RunManager => Traverse.Create(Type("MegaCrit.Sts2.Core.Runs.RunManager")).Property("Instance").GetValue();

    private static bool RunInProgress() => RunManager is { } manager && Traverse.Create(manager).Property("IsInProgress").GetValue() is true;

    private static bool ActionsRunning()
    {
        var executor = RunManager == null ? null : Traverse.Create(RunManager).Property("ActionExecutor").GetValue();
        return executor != null && Traverse.Create(executor).Property("CurrentlyRunningAction").GetValue() != null;
    }

    // Runs a debug console command as the local player and waits for the task it starts
    private static async Task Console(string command)
    {
        // DevConsole(bool shouldAllowDebugCommands); the argument goes in an array, a bare bool means "nonPublic"
        var console = Activator.CreateInstance(Type("MegaCrit.Sts2.Core.DevConsole.DevConsole"), new object[] { true })!;
        var result = AccessTools.Method(console.GetType(), "ProcessCommand", new[] { typeof(string) }).Invoke(console, new object[] { command })!;
        if (Traverse.Create(result).Field("success").GetValue() is not true)
            throw new InvalidOperationException($"console '{command}' failed: {Traverse.Create(result).Field("msg").GetValue()}");
        if (Traverse.Create(result).Field("task").GetValue() is Task task)
            await WithTimeout(task, 30, $"console '{command}' did not finish");
    }

    private static List<object> HandCards()
    {
        var manager = RunManager;
        var state = manager == null ? null : AccessTools.Method(manager.GetType(), "DebugOnlyGetState")?.Invoke(manager, null);
        if (state == null) return new();
        var getMe = Type("MegaCrit.Sts2.Core.Context.LocalContext").GetMethods()
            .FirstOrDefault(m => m.Name == "GetMe" && m.GetParameters()[0].ParameterType.IsInstanceOfType(state));
        var me = getMe?.Invoke(null, new[] { state });
        var combat = me == null ? null : Traverse.Create(me).Property("PlayerCombatState").GetValue();
        var hand = combat == null ? null : Traverse.Create(combat).Property("Hand").GetValue();
        return hand == null ? new() : ((IEnumerable)Traverse.Create(hand).Property("Cards").GetValue()!).Cast<object>().ToList();
    }

    private static async Task<string?> HandDealt() =>
        await WaitUntil(() => HandCards().Count > 0, 15) ? null : "no cards dealt to the hand";

    // ---- Checks ----------------------------------------------------------------------------------------------

    // Every visible Spine sprite under root must have a pose (non-empty skeleton bounds); a sprite frozen before its
    // first update has none and is not drawn at all
    private static string? SpinesDrawn(Node root, string what)
    {
        var sprites = AllNodes(root).Where(n => n.GetClass() == "SpineSprite" && n is CanvasItem { } item && item.IsVisibleInTree()).ToList();
        foreach (var sprite in sprites)
        {
            var skeleton = sprite.Call("get_skeleton").AsGodotObject();
            if (skeleton == null) return $"{what}: Spine sprite {sprite.Name} has no skeleton";
            var bounds = skeleton.Call("get_bounds");
            if (bounds.VariantType == Variant.Type.Rect2 && bounds.AsRect2().Size == Vector2.Zero)
                return $"{what}: Spine sprite {sprite.Name} has no pose (not drawn)";
        }
        return null;
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------

    private static SceneTree Tree => (SceneTree)Engine.GetMainLoop();

    private static Type Type(string name) => AccessTools.TypeByName(name) ?? throw new InvalidOperationException("game type not found: " + name);

    private static string? Entry(object model) =>
        Traverse.Create(Traverse.Create(model).Property("Id").GetValue()).Property("Entry").GetValue() as string;

    private static IEnumerable<Node> AllNodes(Node root) => root.FindChildren("*", recursive: true, owned: false).Prepend(root);

    private static Node? Find(Node root, Func<Node, bool> match) => AllNodes(root).FirstOrDefault(match);

    private static async Task<Node?> WaitForNode(string typeName, double seconds)
    {
        Node? found = null;
        await WaitUntil(() => (found = Find(Tree.Root, n => n.GetType().Name == typeName && n.IsInsideTree())) != null, seconds);
        return found;
    }

    private static async Task Seconds(double seconds) => await Tree.ToSignal(Tree.CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);

    private static async Task<bool> WaitUntil(Func<bool> condition, double seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try { if (condition()) return true; } catch { }
            await Tree.ToSignal(Tree, SceneTree.SignalName.ProcessFrame);
        }
        return false;
    }

    private static async Task WithTimeout(Task task, double seconds, string message)
    {
        if (await Task.WhenAny(task, Seconds(seconds)) != task) throw new TimeoutException(message);
        await task;
    }

    private static async Task Screenshot(string name)
    {
        await Tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        try
        {
            Tree.Root.GetTexture().GetImage().SavePng(Path.Combine(_outputDir, name + ".png"));
        }
        catch (Exception exception)
        {
            PatchHelper.Log("[selftest] screenshot failed: " + exception.Message);
        }
    }
}
