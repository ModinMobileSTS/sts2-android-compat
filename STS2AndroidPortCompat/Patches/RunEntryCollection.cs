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
    private const long ManagedGrowthThreshold = 28L * 1024 * 1024;
    private const int MaxRoomsBetweenCollections = 4;
    private const long ConcurrentFinishTimeoutMs = 275;
    private const long SceneFinishTimeoutMs = 80;
    [ThreadStatic] private static bool _gameThread;
    [ThreadStatic] private static long _lastCollectionHeap;
    [ThreadStatic] private static int _roomsSinceCollection;
    [ThreadStatic] private static int _lastMajorCount;
    [ThreadStatic] private static bool _firstRoom;
    [ThreadStatic] private static int _roomsSinceTrim;
    private static bool _useConcurrent;

    internal static bool CanCollectScene => _gameThread && _useConcurrent;

    // Zero starts an opt-in collection. Positive tickets identify that exact
    // major cycle; a later, unrelated GC must never be driven by a stale poll.
    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_collect_step_v1")]
    private static extern int CollectStep(int ticket, int finish);

    internal static void Install(Harmony harmony, Type preloadManager)
    {
        _gameThread = OS.GetThreadCallerId() == OS.GetMainThreadId();
        _useConcurrent = ManagedRuntime.IsMono && OS.GetName() == "Android";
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
        if (_gameThread && !__result.IsFaulted && !__result.IsCanceled)
            __result = FinishAfterCollection(__result);
    }

    private static async Task FinishAfterCollection(Task loading)
    {
        await loading;
        if (_gameThread) await WaitForDraw();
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
        long heap = GC.GetTotalMemory(false);
        int majorCount = GC.CollectionCount(GC.MaxGeneration);
        bool majorAlreadyRan = _lastCollectionHeap != 0 && majorCount != _lastMajorCount;
        if (majorAlreadyRan)
        {
            _lastCollectionHeap = heap;
            _roomsSinceCollection = 0;
            _lastMajorCount = majorCount;
        }
        if (stage == Stage.Run)
        {
            _firstRoom = true;
            _roomsSinceCollection = 0;
            _roomsSinceTrim = 0;
        }
        else if (stage == Stage.Room) _roomsSinceCollection++;
        bool grew = _lastCollectionHeap == 0 || heap - _lastCollectionHeap >= ManagedGrowthThreshold;
        // LoadRunAssets immediately loads the initial act. A subsequent act
        // is a boundary only if no intervening major already reclaimed the room.
        bool due = stage == Stage.Act && !_firstRoom && _roomsSinceCollection != 0 ||
            _roomsSinceCollection >= MaxRoomsBetweenCollections;
        if (grew || due)
            await CollectAsync(stage switch { Stage.Run => "run", Stage.Act => "act", _ => "room" }, null);
        if (stage == Stage.Room) NoteRoomCompletion();
    }

    // InTransition and input blocking also hold during the tween. Require the
    // transition's own opaque pixels, not an unrelated startup/preview overlay.
    internal static bool Opaque(ColorRect fade, bool inTransition) => inTransition &&
        FrameMask.Read(fade, inTransition, out _, out int flags) == 3 && (flags & FrameMaskPolicy.InputBlocked) != 0 &&
        (flags & (FrameMaskPolicy.ShaderBlack | FrameMaskPolicy.SimpleBlack)) != 0;

    // Snapshot before AbstractRoom.Enter. Its successful asset load advances the
    // room count exactly once. A collection there (or any other major while the
    // scene is being built) consumes this opportunity, even on a very large room.
    internal readonly struct RoomEntry
    {
        private readonly int _major;
        private readonly int _rooms;
        internal readonly int Generation;

        internal RoomEntry(int generation)
        {
            Generation = generation;
            _major = GC.CollectionCount(GC.MaxGeneration);
            _rooms = _roomsSinceCollection;
        }

        internal bool Due(long heap) => _lastCollectionHeap != 0 && _roomsSinceCollection == _rooms + 1 &&
            _major == _lastMajorCount && _major == GC.CollectionCount(GC.MaxGeneration) &&
            heap - _lastCollectionHeap >= ManagedGrowthThreshold;

        internal Task CollectIfDue(Func<bool> covered) =>
            CanCollectScene && Due(GC.GetTotalMemory(false)) && covered()
                ? CollectAsync("room.scene", covered) : Task.CompletedTask;
    }

    private static async Task CollectAsync(string detail, Func<bool> covered)
    {
        int ticket = -1;
        if (CanCollectScene && Engine.GetMainLoop() is SceneTree tree)
        {
            long started = covered == null ? 0 : System.Environment.TickCount64;
            long timeout = covered == null ? ConcurrentFinishTimeoutMs : SceneFinishTimeoutMs;
            try
            {
                using var trace = FrameTrace.Measure("gc.start", detail);
                ticket = CollectStep(0, 0);
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                _useConcurrent = false; // Original template VM.
            }
            // Bound elapsed time, not frame count: eight frames is only 67 ms at 120 Hz.
            if (ticket > 0)
            {
                int frames = 0;
                if (covered == null) started = System.Environment.TickCount64;
                do
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    // Losing the scene/cover surrenders the ticket to normal SGen
                    // scheduling. Never drive the finishing pause over gameplay.
                    if (!_gameThread || (covered != null && !covered())) return;
                    frames++;
                    using var trace = FrameTrace.Measure("gc.step", detail);
                    ticket = CollectStep(ticket, System.Environment.TickCount64 - started >= timeout ? 1 : 0);
                } while (ticket > 0);
                PatchHelper.Log($"SGen {detail} collection completed in {frames} frame(s), elapsed_ms={System.Environment.TickCount64 - started}.");
            }
        }
        if (ticket < 0)
        {
            // Only the original asset request warrants a synchronous fallback.
            if (covered != null) return;
            using var trace = FrameTrace.Measure("gc.full", detail);
            GC.Collect();
        }
        _lastCollectionHeap = GC.GetTotalMemory(false);
        _lastMajorCount = GC.CollectionCount(GC.MaxGeneration);
        _roomsSinceCollection = 0;
        // Asset loads already yield in AfterLoad. Give a late finishing pause
        // the same black draw before RunManager can advance the reveal tween.
        if (covered != null && covered()) await WaitForDraw();
    }

    private static void NoteRoomCompletion()
    {
        if (_firstRoom)
        {
            // The outgoing menu is still attached at Run/Act.
            _firstRoom = false;
            if (_gameThread) StartupMemory.ReleaseAllocatorSlack();
        }
        else if (_roomsSinceTrim < MaxRoomsBetweenCollections) _roomsSinceTrim++;
    }

    // Only the owning single-player transition calls this after the collection
    // task succeeds and the cover is still opaque. Don't trigger another GC.
    internal static void TrimCoveredRoom(ColorRect fade)
    {
        if (_roomsSinceTrim < MaxRoomsBetweenCollections || !Opaque(fade, true)) return;
        _roomsSinceTrim = 0;
        StartupMemory.ReleaseAllocatorSlack();
    }
}
