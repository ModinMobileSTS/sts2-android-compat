using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches;

internal static class RunEntryCollection
{
    private enum Stage { Run, Act, Room }
    [ThreadStatic] private static long _expiry;
    [ThreadStatic] private static int _young;
    [ThreadStatic] private static int _old;
    [ThreadStatic] private static bool _firstRoom;
    private static bool _useConcurrent;

    // Zero starts an opt-in collection. Positive tickets identify that exact
    // major cycle; a later, unrelated GC must never be driven by a stale poll.
    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_collect_step_v1")]
    private static extern int CollectStep(int ticket, int finish);

    internal static void Install(Harmony harmony, Type preloadManager)
    {
        _useConcurrent = OS.GetName() == "Android";
        foreach (var (name, replacement) in new[]
        {
            ("LoadRunAssets", nameof(ReplaceRun)), ("LoadActAssets", nameof(ReplaceAct)), ("LoadRoomAssets", nameof(ReplaceRoom))
        })
        {
            var loader = AccessTools.DeclaredMethod(preloadManager, name);
            var state = loader?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
            if (state == null || loader.ReturnType != typeof(Task) || Harmony.GetPatchInfo(loader)?.Owners.Count > 0) continue;
            var move = AccessTools.DeclaredMethod(state, nameof(IAsyncStateMachine.MoveNext));
            if (move == null || Harmony.GetPatchInfo(move)?.Owners.Count > 0) continue;
            harmony.Patch(move, transpiler: new HarmonyMethod(typeof(RunEntryCollection), replacement));
            harmony.Patch(loader, postfix: new HarmonyMethod(typeof(RunEntryCollection), nameof(AfterLoad)));
        }
    }

    private static void AfterLoad(ref Task __result)
    {
        if (OS.GetThreadCallerId() == OS.GetMainThreadId() && !__result.IsFaulted && !__result.IsCanceled)
            __result = FinishAfterCollection(__result);
    }

    private static async Task FinishAfterCollection(Task loading)
    {
        await loading;
        await WaitForDraw();
    }

    internal static async Task WaitForDraw()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        // Mono may resume a continuation after draw. In that case the first
        // ProcessFrame belongs to the same visible frame as the previous work.
        var drawn = Engine.GetFramesDrawn();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (drawn == Engine.GetFramesDrawn())
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static IEnumerable<CodeInstruction> ReplaceRun(IEnumerable<CodeInstruction> instructions) => Replace(instructions, Stage.Run);
    private static IEnumerable<CodeInstruction> ReplaceAct(IEnumerable<CodeInstruction> instructions) => Replace(instructions, Stage.Act);
    private static IEnumerable<CodeInstruction> ReplaceRoom(IEnumerable<CodeInstruction> instructions) => Replace(instructions, Stage.Room);

    // Replace exactly `await session.WaitForCompletion(); GC.Collect();` with
    // one awaited operation. There is no global "pending GC" slot and no
    // change to the test-mode early return or unsuccessful asset sessions.
    private static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, Stage stage)
    {
        var code = instructions.ToList();
        var collect = typeof(GC).GetMethod(nameof(GC.Collect), Type.EmptyTypes);
        int gc = code.FindIndex(i => i.Calls(collect));
        int wait = code.FindIndex(IsWait);
        if (gc <= 0 || wait < 0 || wait + 1 >= gc || code.FindLastIndex(IsWait) != wait ||
            code.FindLastIndex(i => i.Calls(collect)) != gc || code[gc].labels.Count != 0 || code[gc].blocks.Count != 0 ||
            !code[wait + 1].Calls(AccessTools.Method(typeof(Task), nameof(Task.GetAwaiter)))) return code;
        int result = gc - 1;
        // The 0.106.1 class state machine clears the hoisted session after
        // GetResult. Keep that store and require the very same receiver field.
        if (wait > 0 && result >= wait + 4 && code[result].opcode == OpCodes.Stfld && code[result].operand is FieldInfo session &&
            code[wait - 1].LoadsField(session) && code[result - 1].opcode == OpCodes.Ldnull &&
            code[result - 2].opcode == OpCodes.Ldarg_0 && code[result].labels.Count == 0 &&
            code[result - 1].labels.Count == 0 && code[result - 2].labels.Count == 0)
            result -= 3;
        while (result > wait && code[result].opcode == OpCodes.Nop) result--;
        if (!code[result].Calls(AccessTools.Method(typeof(TaskAwaiter), nameof(TaskAwaiter.GetResult)))) return code;
        code.RemoveAt(gc);
        code.Insert(wait + 1, new CodeInstruction(OpCodes.Ldc_I4, (int)stage));
        code.Insert(wait + 2, CodeInstruction.Call(typeof(RunEntryCollection), nameof(CollectAfter)));
        return code;

        static bool IsWait(CodeInstruction instruction) => instruction.operand is MethodInfo method &&
            method.Name == "WaitForCompletion" && method.ReturnType == typeof(Task) && method.GetParameters().Length == 0;
    }

    private static async Task CollectAfter(Task loading, Stage stage)
    {
        await loading;
        long expiry = _expiry;
        _expiry = 0;
        if (stage == Stage.Act && expiry != 0 && System.Environment.TickCount64 < expiry &&
            GC.CollectionCount(0) == _young && GC.CollectionCount(GC.MaxGeneration) == _old)
        {
            PatchHelper.Log("Coalesced adjacent run/act collection.");
            return;
        }

        int ticket = -1;
        string detail = stage switch { Stage.Run => "run", Stage.Act => "act", _ => "room" };
        if (_useConcurrent && OS.GetThreadCallerId() == OS.GetMainThreadId() && Engine.GetMainLoop() is SceneTree tree)
        {
            try
            {
                using var trace = FrameTrace.Measure("gc.start", detail);
                ticket = CollectStep(0, 0);
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                _useConcurrent = false; // Original template VM.
            }
            // Use SGen's own concurrent mark workers. A busy collector can be
            // finished by allocation pressure before the next frame. Bound the
            // number of polling frames, not the amount of reachable live data.
            if (ticket > 0)
            {
                int frames = 0;
                do
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    using var trace = FrameTrace.Measure("gc.step", detail);
                    ticket = CollectStep(ticket, ++frames >= 8 ? 1 : 0);
                } while (ticket > 0);
                PatchHelper.Log($"SGen {stage} asset collection completed in {frames} frame(s).");
            }
        }
        if (ticket < 0)
        {
            using var trace = FrameTrace.Measure("gc.full", detail);
            GC.Collect();
        }
        if (stage == Stage.Run)
        {
            _firstRoom = true;
            _young = GC.CollectionCount(0);
            _old = GC.CollectionCount(GC.MaxGeneration);
            _expiry = System.Environment.TickCount64 + 500;
        }
        else if (stage == Stage.Room && _firstRoom)
        {
            // The outgoing menu is still attached at Run/Act. Only the first
            // room collection can release its tree and unused character art.
            _firstRoom = false;
            StartupMemory.ReleaseAllocatorSlack();
        }
    }
}
