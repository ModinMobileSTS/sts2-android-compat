using System;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;

namespace STS2Mobile.Patches;

// Only the three audited HandAnimationSteps continuations use this queue.
// Each uninterrupted run of waits shares one signal slot; no persistent
// ProcessFrame subscriber, replacement clock, timer or tween is involved.
internal sealed class PowerTweenCpu
{
    private readonly SceneTree _tree;
    private readonly Func<bool> _stockPower;
    private readonly Func<SceneTree, Variant[], bool> _isTail;
    private readonly Batch[] _slots = new Batch[4];
    private Batch _last;

    private static class Names
    {
        internal static readonly StringName Tail = "_sts2_hand_frame_tail_v1";
        internal static readonly StringName Connect = "connect";
    }

    internal PowerTweenCpu(SceneTree tree, Func<bool> stockPower, Func<SceneTree, Variant[], bool> isTail)
    {
        _tree = tree;
        _stockPower = stockPower;
        _isTail = isTail;
    }

    internal static PowerTweenCpu TryCreate(Func<bool> stockPower)
    {
        if (stockPower?.Invoke() != true || Engine.GetMainLoop() is not SceneTree tree ||
            tree.GetType() != typeof(SceneTree) || !tree.HasMethod(Names.Tail)) return null;
        return new PowerTweenCpu(tree, stockPower, static (source, args) =>
        {
            using var result = source.Call(Names.Tail, args);
            return result.VariantType == Variant.Type.Bool && result.AsBool();
        });
    }

    // Called synchronously from Begin, immediately followed by AwaitOnCompleted.
    // If another listener registered in between, joining the old slot would
    // run before it. If all groups are occupied, use the original signal wait.
    internal INotifyCompletion Reserve(Node node, SceneTree tree)
    {
        if (tree != _tree || node.GetType() != typeof(NHandCardHolder) || !_stockPower()) return null;
        if (_last is { CanJoin: true } && _isTail(tree, _last.Probe)) return _last;
        for (int i = 0; i < _slots.Length; i++)
        {
            var batch = _slots[i] ??= new Batch();
            if (batch.Busy) continue;
            if (!batch.Connect(tree)) return null;
            return _last = batch;
        }
        return null;
    }

    private sealed class Batch : INotifyCompletion
    {
        private readonly Action[] _steps = new Action[36]; // Three axes for a dozen holders.
        private readonly Variant[] _connect;
        internal readonly Variant[] Probe;
        private int _count;
        private bool _dispatching;
        internal bool Busy => _count != 0;
        internal bool CanJoin => !_dispatching && _count > 0 && _count < _steps.Length;

        internal Batch()
        {
            // Keep one native callable per bounded slot. Converting the delegate
            // again via tree.Connect would allocate a distinct CallableCustom.
            Probe = [Variant.From(Callable.From(Dispatch))];
            _connect = [SceneTree.SignalName.ProcessFrame, Probe[0], (int)GodotObject.ConnectFlags.OneShot];
        }

        internal bool Connect(SceneTree tree)
        {
            using var result = tree.Call(Names.Connect, _connect);
            return result.VariantType == Variant.Type.Int && result.AsInt32() == (int)Error.Ok;
        }

        public void OnCompleted(Action continuation) => _steps[_count++] = continuation;

        private void Dispatch()
        {
            // Keep this slot busy until the last MoveNext returns. A new wait
            // from inside any of these continuations belongs to the next emission.
            _dispatching = true;
            for (int i = 0; i < _count; ++i)
            {
                var step = _steps[i];
                _steps[i] = null;
                step();
            }
            _count = 0;
            _dispatching = false;
        }
    }
}
