#if STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Runs;

namespace STS2Mobile.Patches;

// Only yield between complete operations: never split a Godot enter/ready stack,
// change SetCurrentScene ownership, or move gameplay onto a worker thread.
internal static class RunScenePatches
{
    private static Harmony _harmony;
    private static MethodInfo _stackReady;
    private static MethodInfo _settingsReady;
    private static MethodInfo _getSubmenu;

    internal static void Apply(Harmony harmony)
    {
        if (!FirstRunJitProfile.IsCompatible(typeof(NGame).Assembly)) return;
        _harmony = harmony;
        PatchHelper.Patch(harmony, typeof(NGame), "_Ready", postfix: PatchHelper.Method(typeof(RunScenePatches), nameof(Install)));
    }

    private static bool Modified(MethodBase method) => method == null ||
        Harmony.GetPatchInfo(method)?.Owners.Any(id => id != _harmony.Id) == true;

    private static void Install()
    {
        if (OS.GetName() != "Android") return;
        try
        {
            foreach (string name in new[] { "StartRun", "LoadRun" })
            {
                var original = AccessTools.DeclaredMethod(typeof(NGame), name);
                var move = AccessTools.AsyncMoveNext(original);
                if (Modified(original) || Modified(move)) continue;
                _harmony.Patch(move, transpiler: new HarmonyMethod(typeof(RunScenePatches), nameof(ScheduleAttach)));
            }

            _stackReady = AccessTools.DeclaredMethod(typeof(NRunSubmenuStack), "_Ready");
            _settingsReady = AccessTools.DeclaredMethod(typeof(NSettingsScreen), "_Ready");
            _getSubmenu = AccessTools.DeclaredMethod(typeof(NRunSubmenuStack), "GetSubmenuType", new[] { typeof(Type) });
            if (!Modified(_stackReady))
                _harmony.Patch(_stackReady, prefix: new HarmonyMethod(typeof(RunScenePatches), nameof(ShouldPrebuildSettings)));

            var wait = AccessTools.DeclaredMethod(typeof(CombatManager), "WaitForPreviousTurnLoopToFinish");
            if (!Modified(wait) && wait.ReturnType == typeof(Task))
                _harmony.Patch(wait, postfix: new HarmonyMethod(typeof(RunScenePatches), nameof(AfterTurnLoopWait)));
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Run scene scheduling unavailable: {error}");
        }
    }

    // v0.115.0 _Ready consists solely of an eager GetSubmenuType<NSettingsScreen>().
    // Keep the original stack's lazy creation, SetIsInRun, signals and reuse on open.
    private static bool ShouldPrebuildSettings(NRunSubmenuStack __instance) =>
        RunManager.Instance.NetService?.Type != NetGameType.Singleplayer ||
        NRun.Instance?.IsAncestorOf(__instance) != true || Modified(_stackReady) || Modified(_getSubmenu) || Modified(_settingsReady);

    private static IEnumerable<CodeInstruction> ScheduleAttach(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var attach = AccessTools.DeclaredMethod(typeof(NSceneContainer), nameof(NSceneContainer.SetCurrentScene));
        int at = code.FindIndex(i => i.Calls(attach));
        if (at < 1 || at + 3 >= code.Count || code.FindLastIndex(i => i.Calls(attach)) != at ||
            !code[at - 1].Calls(AccessTools.DeclaredMethod(typeof(NRun), nameof(NRun.Create))) ||
            !code[at + 1].Calls(AccessTools.PropertyGetter(typeof(RunManager), nameof(RunManager.Instance)))) return code;

        bool resume = code[at + 2].Calls(AccessTools.DeclaredMethod(typeof(RunManager), nameof(RunManager.GenerateMap)));
        int last = at + (resume ? 2 : 4);
        if (last + 1 >= code.Count || !code[last + 1].Calls(AccessTools.Method(typeof(Task), nameof(Task.GetAwaiter))) ||
            (!resume && (!code[at + 2].LoadsConstant(0) || !code[at + 3].LoadsConstant(0) ||
                !code[last].Calls(AccessTools.DeclaredMethod(typeof(RunManager), nameof(RunManager.EnterAct)))))) return code;
        for (int i = at; i <= last; i++)
            if (code[i].labels.Count != 0 || code[i].blocks.Count != 0) return code;

        // Leave the actual new node and its intended parent on the stack. The
        // enclosing state machine still awaits the entire operation and owns
        // NetLoadingHandle, exceptions and all save/drawing restoration.
        code.RemoveRange(at, last - at + 1);
        code.Insert(at, new CodeInstruction(OpCodes.Ldc_I4, resume ? 1 : 0));
        code.Insert(at + 1, CodeInstruction.Call(typeof(RunScenePatches), nameof(AttachRun)));
        return code;
    }

    private static async Task AttachRun(NSceneContainer root, NRun run, bool resume)
    {
        var service = RunManager.Instance.NetService;
        if (service?.Type == NetGameType.Singleplayer && root.CurrentScene is NMainMenu menu &&
            menu.IsInsideTree() && run != null && run.GetParent() == null && root == NGame.Instance?.RootSceneContainer)
        {
            await RunEntryCollection.WaitForDraw();
            if (!GodotObject.IsInstanceValid(root) || !root.IsInsideTree() || root.IsQueuedForDeletion() ||
                root.CurrentScene != menu || RunManager.Instance.NetService != service || !GodotObject.IsInstanceValid(run) ||
                run.IsQueuedForDeletion() || run.GetParent() != null)
            {
                if (GodotObject.IsInstanceValid(run) && run.GetParent() == null && !run.IsQueuedForDeletion()) run.Free();
                throw new OperationCanceledException("Run changed before its prepared scene could be attached.");
            }
        }
        root.SetCurrentScene(run);
        await (resume ? RunManager.Instance.GenerateMap() : RunManager.Instance.EnterAct(0, false));
    }

    // The game already captures the turn state before this wait and checks its
    // cancellation token immediately afterwards. Don't delay an existing wait.
    private static void AfterTurnLoopWait(ref Task __result)
    {
        if (__result.IsCompletedSuccessfully && OS.GetThreadCallerId() == OS.GetMainThreadId() &&
            RunManager.Instance.NetService?.Type == NetGameType.Singleplayer && NCombatRoom.Instance?.IsInsideTree() == true)
            __result = RunEntryCollection.WaitForDraw();
    }
}
#endif
