#if STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Rooms;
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

            InstallBoundary(typeof(CombatRoom), "StartCombat", nameof(ScheduleCombatAttach));
            InstallBoundary(typeof(CombatManager), "SetupPlayerTurn", nameof(ScheduleHand));
            InstallBoundary(typeof(CardModel), nameof(CardModel.OnPlayWrapper), nameof(SchedulePlay));
            InstallBoundary(typeof(NCombatUi), "ShowRewards", nameof(ScheduleRewards));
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

    private static void InstallBoundary(Type type, string name, string patch)
    {
        var entry = AccessTools.DeclaredMethod(type, name);
        if (Modified(entry)) return;
        var move = AccessTools.AsyncMoveNext(entry);
        if (!Modified(move)) _harmony.Patch(move, transpiler: new HarmonyMethod(typeof(RunScenePatches), patch));
    }

    private static bool SinglePlayer() => OS.GetThreadCallerId() == OS.GetMainThreadId() &&
        RunManager.Instance.NetService?.Type == NetGameType.Singleplayer && !RunManager.Instance.IsCleaningUp &&
        !RunManager.Instance.IsAbandoned;

    // The v115 StartCombat state machine already awaits AfterRoomEntered.
    // For a fresh, active single-player room only, feed that await the entire
    // attach + setup + hook operation. All other branches retain the stock IL.
    private static IEnumerable<CodeInstruction> ScheduleCombatAttach(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var attach = AccessTools.DeclaredMethod(typeof(NRun), nameof(NRun.SetCurrentRoom));
        var setup = AccessTools.DeclaredMethod(typeof(CombatManager), nameof(CombatManager.SetUpCombat));
        var entered = AccessTools.DeclaredMethod(typeof(Hook), nameof(Hook.AfterRoomEntered));
        int at = code.FindIndex(i => i.Calls(attach));
        int end = code.FindIndex(i => i.Calls(entered));
        if (at < 3 || end <= at + 8 || end + 1 >= code.Count || Modified(attach) || Modified(setup) || Modified(entered) ||
            !code[at - 1].Calls(AccessTools.DeclaredMethod(typeof(NCombatRoom), nameof(NCombatRoom.Create))) ||
            !code[at - 2].LoadsConstant((int)CombatRoomMode.ActiveCombat) || !code[at - 3].IsLdloc() ||
            code[at + 1].operand is not System.Reflection.Emit.Label target || !code[end - 10].labels.Contains(target) ||
            !code[end - 10].Calls(AccessTools.PropertyGetter(typeof(CombatManager), nameof(CombatManager.Instance))) ||
            !code[end - 7].Calls(setup) || code[end - 3].opcode != OpCodes.Ldarg_0 ||
            code[end - 2].operand is not FieldInfo { FieldType: var stateType } runState || stateType != typeof(IRunState) ||
            !code[end - 1].IsLdloc() || !code[end + 1].Calls(AccessTools.Method(typeof(Task), nameof(Task.GetAwaiter))) ||
            code[at].labels.Count != 0 || code[at].blocks.Count != 0) return code;

        var resume = generator.DefineLabel();
        code[end + 1].labels.Add(resume);
        var loadRoom = code[end - 1];
        code.RemoveAt(at);
        code.InsertRange(at, new[] {
            new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, runState),
            new CodeInstruction(loadRoom.opcode, loadRoom.operand),
            CodeInstruction.Call(typeof(RunScenePatches), nameof(AttachOrContinue)),
            new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Brtrue, resume), new CodeInstruction(OpCodes.Pop)
        });
        return code;
    }

    private static Task AttachOrContinue(NRun run, NCombatRoom scene, IRunState state, CombatRoom room)
    {
        if (scene != null && state?.CurrentRoom == room && SinglePlayer() && run.IsInsideTree() &&
            scene.GetParent() == null && room.ParentEventId == null && !room.IsPreFinished)
            return AttachCombat(run, scene, state, room);
        run.SetCurrentRoom(scene);
        return null;
    }

    private static async Task AttachCombat(NRun run, NCombatRoom scene, IRunState state, CombatRoom room)
    {
        await RunEntryCollection.WaitForDraw();
        if (!SinglePlayer() || !GodotObject.IsInstanceValid(run) || run != NRun.Instance || !run.IsInsideTree() ||
            run.IsQueuedForDeletion() || state.CurrentRoom != room || !GodotObject.IsInstanceValid(scene) ||
            scene.IsQueuedForDeletion() || scene.GetParent() != null)
        {
            if (GodotObject.IsInstanceValid(scene) && scene.GetParent() == null && !scene.IsQueuedForDeletion()) scene.Free();
            throw new OperationCanceledException("Combat changed before its prepared scene could be attached.");
        }
        run.SetCurrentRoom(scene);
        CombatManager.Instance.SetUpCombat(room.CombatState);
        await Hook.AfterRoomEntered(state, room);
    }

    // One boundary before drawing the hand, not one at each side/turn hook.
    // SetupPlayerTurn checks the captured turn's cancellation token on resume.
    private static IEnumerable<CodeInstruction> ScheduleHand(IEnumerable<CodeInstruction> instructions) =>
        SplitCompleted(instructions, typeof(Hook), nameof(Hook.AfterModifyingHandDraw), nameof(HandBoundary));

    // The manual branch has already paid the cost, moved the card, started
    // its tween and finished the pile hooks. Do not touch autoplay or split
    // the effect itself. The action queue continues to await the same play.
    private static IEnumerable<CodeInstruction> SchedulePlay(IEnumerable<CodeInstruction> instructions) =>
        SplitCompleted(instructions, typeof(CardPileCmd), nameof(CardPileCmd.AddDuringManualCardPlay), nameof(PlayBoundary));

    private static IEnumerable<CodeInstruction> SplitCompleted(IEnumerable<CodeInstruction> instructions, Type type, string name, string boundary)
    {
        var work = AccessTools.DeclaredMethod(type, name);
        if (Modified(work) || work.ReturnType != typeof(Task)) return instructions;
        var code = instructions.ToList();
        int at = code.FindIndex(i => i.Calls(work));
        if (at >= 0 && at + 1 < code.Count && code.FindLastIndex(i => i.Calls(work)) == at &&
            code[at + 1].Calls(AccessTools.Method(typeof(Task), nameof(Task.GetAwaiter))))
            code.Insert(at + 1, CodeInstruction.Call(typeof(RunScenePatches), boundary));
        return code;
    }

    private static Task HandBoundary(Task work) => work.IsCompletedSuccessfully && SinglePlayer() &&
        NCombatRoom.Instance?.IsInsideTree() == true ? RunEntryCollection.WaitForDraw() : work;

    private static Task PlayBoundary(Task work)
    {
        if (!work.IsCompletedSuccessfully || !SinglePlayer() || !CombatManager.Instance.IsInProgress ||
            NCombatRoom.Instance?.IsInsideTree() != true) return work;
        return ResumePlay(CombatManager.Instance.CurrentCombatId);
    }

    private static async Task ResumePlay(CombatId? id)
    {
        await RunEntryCollection.WaitForDraw();
        var combat = CombatManager.Instance;
        if (combat.IsPaused && combat.IsCurrentLiveCombat(id)) await combat.WaitForUnpause();
        if (!SinglePlayer() || !combat.IsCurrentLiveCombat(id))
            throw new OperationCanceledException("Combat changed before the card effect could start.");
    }

    // A real death animation already separates victory from reward creation.
    // Only a synchronously completed delay needs a presentation boundary.
    private static IEnumerable<CodeInstruction> ScheduleRewards(IEnumerable<CodeInstruction> instructions)
    {
        var delay = AccessTools.DeclaredMethod(typeof(Cmd), nameof(Cmd.CustomScaledWait),
            new[] { typeof(float), typeof(float), typeof(bool), typeof(CancellationToken) });
        if (Modified(delay) || delay.ReturnType != typeof(Task)) return instructions;
        var replacement = AccessTools.DeclaredMethod(typeof(RunScenePatches), nameof(RewardDelay));
        return instructions.MethodReplacer(delay, replacement);
    }

    private static Task RewardDelay(float fast, float normal, bool ignoreCombatEnd, CancellationToken token)
    {
        var delay = Cmd.CustomScaledWait(fast, normal, ignoreCombatEnd, token);
        return delay.IsCompletedSuccessfully && SinglePlayer() ? AfterVictory(token) : delay;
    }

    private static async Task AfterVictory(CancellationToken token)
    {
        await RunEntryCollection.WaitForDraw();
        token.ThrowIfCancellationRequested();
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
