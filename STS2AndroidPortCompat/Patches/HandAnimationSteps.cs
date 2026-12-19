#if STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;

namespace STS2Mobile.Patches;

internal static class HandAnimationSteps
{
    [ThreadStatic] private static bool _installing;
    private static MethodInfo[] _dependencies;
    private static bool _disabled;

    internal static bool TryInstall(Harmony harmony)
    {
        var holder = typeof(NHandCardHolder);
        if (!FirstRunJitProfile.IsCompatible(holder.Assembly)) return false;
        var wait = AccessTools.DeclaredMethod(typeof(NodeUtil), nameof(NodeUtil.AwaitProcessFrameNonThrowing));
        _dependencies = [wait, MoveNext(wait),
            AccessTools.DeclaredMethod(typeof(GodotObject), nameof(GodotObject.ToSignal)),
            AccessTools.DeclaredMethod(typeof(SignalAwaiter), nameof(SignalAwaiter.GetAwaiter)),
            AccessTools.DeclaredMethod(typeof(SignalAwaiter), nameof(SignalAwaiter.GetResult))];
        _disabled = false;
        if (Patched()) return false;

        var moves = new List<MethodInfo>(3);
        foreach (string target in new[] { "Position", "Scale", "Angle" })
        {
            var entry = AccessTools.DeclaredMethod(holder, "Anim" + target, [typeof(CancellationTokenSource)]);
            var move = MoveNext(entry);
            if (entry?.ReturnType != typeof(Task) || Blocked(entry) || Blocked(move) ||
                Blocked(AccessTools.DeclaredMethod(holder, "SetTarget" + target))) return false;
            moves.Add(move);
        }
        try
        {
            _installing = true;
            var patch = new HarmonyMethod(typeof(HandAnimationSteps), nameof(InlineWait)) { priority = Priority.First };
            foreach (var move in moves) harmony.Patch(move, transpiler: patch);
            return true;
        }
        finally { _installing = false; }

        static MethodInfo MoveNext(MethodInfo entry) =>
            entry?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is { IsValueType: true } type
                ? AccessTools.DeclaredMethod(type, nameof(IAsyncStateMachine.MoveNext)) : null;
    }

    private static bool Blocked(MethodInfo method) => method == null || Harmony.GetPatchInfo(method)?.Owners.Count > 0;

    // A late MOD can hook the skipped helper without rebuilding the animations.
    // Stop probing once detected: Harmony deserializes patch info for owned methods.
    private static bool Patched()
    {
        if (_disabled) return true;
        foreach (var method in _dependencies)
            if (Blocked(method)) return _disabled = true;
        return false;
    }

    private static IEnumerable<CodeInstruction> InlineWait(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
    {
        var code = instructions.ToList();
        int wait = code.FindIndex(c => c.Calls(_dependencies[0]));
        var type = original.DeclaringType;
        var state = AccessTools.DeclaredField(type, "<>1__state");
        var builder = AccessTools.DeclaredField(type, "<>t__builder");
        var token = AccessTools.DeclaredField(type, "cancelToken");
        if (wait < 12 || wait + 33 >= code.Count || code.FindLastIndex(c => c.Calls(_dependencies[0])) != wait ||
            !code[1].LoadsField(state) || code[2].opcode != OpCodes.Stloc_0 || code[6].opcode != OpCodes.Ldloc_0 ||
            code[7].opcode != OpCodes.Brfalse || code[8].opcode != OpCodes.Br ||
            code[wait - 3].opcode != OpCodes.Ldloc_1 || code[wait - 2].opcode != OpCodes.Ldarg_0 || !code[wait - 1].LoadsField(token) ||
            !code[wait + 1].Calls(AccessTools.DeclaredMethod(typeof(Task), nameof(Task.GetAwaiter))) ||
            !code[wait + 7].LoadsConstant(0) || !code[wait + 10].StoresField(state) || !code[wait + 15].LoadsField(builder, true) ||
            code[wait + 18].operand is not MethodInfo { Name: nameof(AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted) } ||
            code[wait + 19].opcode != OpCodes.Leave && code[wait + 19].opcode != OpCodes.Leave_S ||
            !code[wait + 32].Calls(AccessTools.DeclaredMethod(typeof(TaskAwaiter), nameof(TaskAwaiter.GetResult))))
        {
            if (!_installing) return code;
            throw new InvalidOperationException("Unrecognized hand animation await.");
        }

        // Keep the compiler's state 0 and Task await intact for CancelAsync and MODs.
        // A later Harmony rebuild must still resume a frame already in flight, but
        // all new waits then use the original call, not our fast path.
        var awaitTask = generator.DefineLabel();
        code[wait + 1].labels.Add(awaitTask);
        if (_installing)
        {
            code[wait].operand = AccessTools.DeclaredMethod(typeof(HandAnimationSteps), nameof(Begin)).MakeGenericMethod(type);
            code.InsertRange(wait + 1, [new(OpCodes.Dup), new(OpCodes.Brtrue, awaitTask), new(OpCodes.Pop),
                new(OpCodes.Leave, code[wait + 19].operand)]);
            code.InsertRange(wait, [new(OpCodes.Ldarg_0), new(OpCodes.Ldflda, state), new(OpCodes.Ldarg_0),
                new(OpCodes.Ldflda, builder), new(OpCodes.Ldarg_0)]);
        }
        code[8].opcode = OpCodes.Bne_Un;
        code.InsertRange(9, [new(OpCodes.Ldarg_0), new(OpCodes.Ldc_I4_M1), new(OpCodes.Stfld, state),
            new(OpCodes.Ldloc_1), new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, token),
            CodeInstruction.Call(typeof(HandAnimationSteps), nameof(AfterFrame)), new(OpCodes.Br, awaitTask)]);
        code.InsertRange(8, [new(OpCodes.Ldloc_0), new(OpCodes.Ldc_I4_1)]);
        return code;
    }

    private static Task Begin<T>(Node node, CancellationTokenSource token, ref int state,
        ref AsyncTaskMethodBuilder builder, ref T machine) where T : struct, IAsyncStateMachine
    {
        // Only the scene thread can inline the original Task continuation here.
        if (SynchronizationContext.Current is not GodotSynchronizationContext context ||
            context != Dispatcher.SynchronizationContext || Patched())
            return node.AwaitProcessFrameNonThrowing(token);
        if (token.IsCancellationRequested) return Task.CompletedTask;
        var tree = node.GetTreeOrNull();
        if (tree == null) return token.CancelAsync();

        // ProcessFrame carries no arguments; the stock GetResult only returns
        // the discarded array. The signal connection itself roots the awaiter.
        var signal = tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame).GetAwaiter();
        if (signal.IsCompleted)
        {
            signal.GetResult();
            return AfterFrame(node, token);
        }
        state = 1;
        builder.AwaitOnCompleted(ref signal, ref machine);
        return null;
    }

    private static Task AfterFrame(Node node, CancellationTokenSource token) =>
        !token.IsCancellationRequested && (!node.IsValid() || !node.IsInsideTree())
            ? token.CancelAsync() : Task.CompletedTask;
}
#endif
