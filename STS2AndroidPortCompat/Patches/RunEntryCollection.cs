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
        // AssetLoadingSession completes inline in NAssetLoader._Process. Avoid
        // building the map or combat scene in the same frame as a full GC.
        foreach (string name in new[] { "LoadActAssets", "LoadRoomAssets" })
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
        if (!__result.IsCompleted && OS.GetThreadCallerId() == OS.GetMainThreadId())
            __result = FinishAfterCollection(__result, GC.CollectionCount(GC.MaxGeneration));
    }

    private static async Task FinishAfterCollection(Task loading, int before)
    {
        await loading;
        if (before == GC.CollectionCount(GC.MaxGeneration) || Engine.GetMainLoop() is not SceneTree tree)
            return;

        // Mono's dispatcher can resume a loader *after* draw. In that case
        // the next ProcessFrame still precedes the first draw since GC.
        // Bound the extra yield so suppressed rendering cannot stall a load.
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
