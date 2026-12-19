using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches;

// Both StartRun and LoadRun immediately await LoadActAssets after LoadRunAssets.
// Coalesce only the first adjacent pair of explicit collections, never room GC.
internal static class RunEntryCollection
{
    [ThreadStatic] private static long _expiry;
    [ThreadStatic] private static int _young;
    [ThreadStatic] private static int _old;

    internal static void Install(Harmony harmony, Type preloadManager)
    {
        MethodInfo run = StateMachine("LoadRunAssets"), act = StateMachine("LoadActAssets");
        if (run == null || act == null || Harmony.GetPatchInfo(run)?.Owners.Count > 0 || Harmony.GetPatchInfo(act)?.Owners.Count > 0)
            return;
        harmony.Patch(run, transpiler: new HarmonyMethod(typeof(RunEntryCollection), nameof(ReplaceRun)));
        harmony.Patch(act, transpiler: new HarmonyMethod(typeof(RunEntryCollection), nameof(ReplaceAct)));
        // AssetLoadingSession can complete inline in NAssetLoader._Process, and
        // cache hits can complete the async method synchronously. Keep every
        // successful preload boundary ahead of map/room scene construction.
        foreach (string name in new[] { "LoadRunAssets", "LoadActAssets", "LoadRoomAssets" })
        {
            var method = AccessTools.DeclaredMethod(preloadManager, name);
            if (method?.ReturnType == typeof(Task) && Harmony.GetPatchInfo(method)?.Owners.Count is not > 0)
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(RunEntryCollection), nameof(AfterLoad)));
        }

        MethodInfo StateMachine(string name)
        {
            var loader = preloadManager.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly);
            var state = loader?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
            return state == null ? null : AccessTools.DeclaredMethod(state, nameof(IAsyncStateMachine.MoveNext));
        }
    }

    private static void AfterLoad(ref Task __result)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId() || __result.IsFaulted || __result.IsCanceled)
            return;
        // Do not special-case an already completed task: cache hits otherwise let
        // synchronous room setup share the frame with the final preload/GC.
        __result = FinishAfterCollection(__result);
    }

    private static async Task FinishAfterCollection(Task loading)
    {
        await loading;
        if (Engine.GetMainLoop() is not SceneTree tree)
            return;

        // Mono's dispatcher can resume a loader *after* draw. The first
        // ProcessFrame then precedes the first visible draw, so retain the
        // existing draw-boundary check while also covering synchronous cache hits.
        var drawn = Engine.GetFramesDrawn();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (drawn == Engine.GetFramesDrawn())
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static IEnumerable<CodeInstruction> ReplaceRun(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, nameof(CollectRun));

    private static IEnumerable<CodeInstruction> ReplaceAct(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, nameof(CollectAct));

    private static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, string target)
    {
        var code = instructions.ToList();
        var collect = typeof(GC).GetMethod(nameof(GC.Collect), Type.EmptyTypes);
        int index = code.FindIndex(i => i.Calls(collect));
        if (index >= 0 && code.FindLastIndex(i => i.Calls(collect)) == index)
            code[index].operand = AccessTools.DeclaredMethod(typeof(RunEntryCollection), target);
        return code;
    }

    private static void CollectRun()
    {
        GC.Collect();
        _young = GC.CollectionCount(0);
        _old = GC.CollectionCount(GC.MaxGeneration);
        _expiry = System.Environment.TickCount64 + 500;
    }

    private static void CollectAct()
    {
        long expiry = _expiry;
        _expiry = 0;
        if (expiry != 0 && System.Environment.TickCount64 < expiry && GC.CollectionCount(0) == _young
            && GC.CollectionCount(GC.MaxGeneration) == _old)
        {
            PatchHelper.Log("Coalesced adjacent run/act collection.");
            return;
        }
        GC.Collect();
    }
}
