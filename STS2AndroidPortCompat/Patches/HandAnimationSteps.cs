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
    private static Func<Node, SceneTree> _getTree;
    private static PowerTweenCpu _frames;
    private static bool _disabled;

    internal static bool TryInstall(Harmony harmony, Func<bool> stockPower = null)
    {
        var holder = typeof(NHandCardHolder);
        // 0.103 already awaits ProcessFrame directly. There is no helper task to remove.
        if (PerformanceGameBuild.Series(holder.Assembly) < 106) return false;
        var wait = AccessTools.DeclaredMethod(typeof(NodeUtil), "AwaitProcessFrameNonThrowing", [typeof(Node), typeof(CancellationTokenSource)]);
        var tree = AccessTools.DeclaredMethod(typeof(NodeUtil), "GetTreeOrNull", [typeof(Node)]);
        if (wait?.ReturnType != typeof(Task) || !wait.IsStatic || tree?.ReturnType != typeof(SceneTree) || !tree.IsStatic) return false;
        _dependencies = [wait, MoveNext(wait), tree,
            AccessTools.DeclaredMethod(typeof(GodotObject), nameof(GodotObject.ToSignal)),
            AccessTools.DeclaredMethod(typeof(SignalAwaiter), nameof(SignalAwaiter.GetAwaiter)),
            AccessTools.DeclaredMethod(typeof(SignalAwaiter), nameof(SignalAwaiter.GetResult))];
        _disabled = false;
        if (Patched()) return false;
        _getTree = tree.CreateDelegate<Func<Node, SceneTree>>();

        var moves = new List<MethodInfo>(3);
        foreach (string target in new[] { "Position", "Scale", "Angle" })
        {
            var entry = AccessTools.DeclaredMethod(holder, "Anim" + target, [typeof(CancellationTokenSource)]);
            var move = MoveNext(entry);
            if (entry?.ReturnType != typeof(Task) || Blocked(entry) || Blocked(move) ||
                Blocked(AccessTools.DeclaredMethod(holder, "SetTarget" + target))) return false;
            moves.Add(move);
        }
        _frames = PowerTweenCpu.TryCreate(stockPower);
        try
        {
            _installing = true;
            var patch = new HarmonyMethod(typeof(HandAnimationSteps), nameof(InlineWait)) { priority = Priority.First };
            foreach (var move in moves) harmony.Patch(move, transpiler: patch);
            return true;
        }
        finally { _installing = false; }

        static MethodInfo MoveNext(MethodInfo entry) =>
            entry?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is { } type &&
                type.DeclaringType == entry.DeclaringType && typeof(IAsyncStateMachine).IsAssignableFrom(type)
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
        var holder = AccessTools.DeclaredField(type, "<>4__this");
        // The 0.106.1 reference has a class state machine: the holder stays
        // in its field and the builder receives a reference to a local copy.
        bool boxed = !type.IsValueType;
        int jump = boxed ? 5 : 8;
        int leave = wait + (boxed ? 22 : 19);
        if (wait < 12 || leave + 14 >= code.Count || code.FindLastIndex(c => c.Calls(_dependencies[0])) != wait ||
            state?.FieldType != typeof(int) || builder?.FieldType != typeof(AsyncTaskMethodBuilder) ||
            token?.FieldType != typeof(CancellationTokenSource) || holder?.FieldType != typeof(NHandCardHolder) ||
            !code[1].LoadsField(state) || code[2].opcode != OpCodes.Stloc_0 || code[jump - 2].opcode != OpCodes.Ldloc_0 ||
            code[jump - 1].opcode != (boxed ? OpCodes.Brfalse_S : OpCodes.Brfalse) ||
            code[jump].opcode != (boxed ? OpCodes.Br_S : OpCodes.Br) ||
            (boxed ? code[wait - 4].opcode != OpCodes.Ldarg_0 || !code[wait - 3].LoadsField(holder) :
                !code[4].LoadsField(holder) || code[5].opcode != OpCodes.Stloc_1 || code[wait - 3].opcode != OpCodes.Ldloc_1) ||
            code[wait - 2].opcode != OpCodes.Ldarg_0 || !code[wait - 1].LoadsField(token) ||
            !code[wait + 1].Calls(AccessTools.DeclaredMethod(typeof(Task), nameof(Task.GetAwaiter))) ||
            !code[wait + 7].LoadsConstant(0) || !code[wait + 10].StoresField(state) ||
            !code[wait + (boxed ? 17 : 15)].LoadsField(builder, true) ||
            code[wait + (boxed ? 20 : 18)].operand is not MethodInfo { Name: nameof(AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted) } ||
            code[leave].opcode != OpCodes.Leave && code[leave].opcode != OpCodes.Leave_S ||
            !code[leave + 13].Calls(AccessTools.DeclaredMethod(typeof(TaskAwaiter), nameof(TaskAwaiter.GetResult))))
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
            // Branch to the game's original call (not a cached delegate) if a
            // later owner patches the helper, or if we are off the scene thread.
            var stock = generator.DefineLabel();
            code[wait].labels.Add(stock);
            var inline = new List<CodeInstruction> {
                CodeInstruction.Call(typeof(HandAnimationSteps), nameof(CanInline)), new(OpCodes.Brfalse, stock),
                new(OpCodes.Ldarg_0), new(OpCodes.Ldflda, state), new(OpCodes.Ldarg_0), new(OpCodes.Ldflda, builder), new(OpCodes.Ldarg_0)
            };
            if (boxed)
            {
                var machine = generator.DeclareLocal(type);
                inline.Add(new(OpCodes.Stloc, machine));
                inline.Add(new(OpCodes.Ldloca, machine));
            }
            inline.AddRange([new(OpCodes.Call, AccessTools.DeclaredMethod(typeof(HandAnimationSteps), nameof(Begin)).MakeGenericMethod(type)),
                new(OpCodes.Dup), new(OpCodes.Brtrue, awaitTask), new(OpCodes.Pop), new(OpCodes.Leave, code[leave].operand)]);
            code.InsertRange(wait, inline);
        }
        code[jump].opcode = OpCodes.Bne_Un;
        code.InsertRange(jump + 1, [new(OpCodes.Ldarg_0), new(OpCodes.Ldc_I4_M1), new(OpCodes.Stfld, state),
            new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, holder), new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, token),
            CodeInstruction.Call(typeof(HandAnimationSteps), nameof(AfterFrame)), new(OpCodes.Br, awaitTask)]);
        code.InsertRange(jump, [new(OpCodes.Ldloc_0), new(OpCodes.Ldc_I4_1)]);
        return code;
    }

    private static bool CanInline() => SynchronizationContext.Current is GodotSynchronizationContext context &&
        context == Dispatcher.SynchronizationContext && !Patched();

    private static Task Begin<T>(Node node, CancellationTokenSource token, ref int state,
        ref AsyncTaskMethodBuilder builder, ref T machine) where T : IAsyncStateMachine
    {
        if (token.IsCancellationRequested) return Task.CompletedTask;
        var tree = _getTree(node);
        if (tree == null) return token.CancelAsync();
        if (_frames?.Reserve(node, tree) is { } frame)
        {
            // The normal state-1 resume still owns token, tree and hitbox checks.
            state = 1;
            builder.AwaitOnCompleted(ref frame, ref machine);
            return null;
        }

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
