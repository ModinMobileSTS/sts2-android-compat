using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;

public partial class Main
{
    // The desktop template lacks the Android O(1) tail probe. Read the same
    // live, ordered slots from Godot here, never from the scheduler's state.
    private static bool IsHandFrameTail(SceneTree tree, Variant[] args)
    {
        var listeners = tree.GetSignalConnectionList(SceneTree.SignalName.ProcessFrame);
        using var storage = (Godot.Collections.Array)listeners;
        if (listeners.Count == 0) return false;
        using var last = listeners[listeners.Count - 1];
        using var flags = last["flags"];
        using var callback = last["callable"];
        return flags.AsInt32() == (int)GodotObject.ConnectFlags.OneShot &&
            callback.AsCallable().Delegate == args[0].AsCallable().Delegate;
    }

    private async Task CheckPowerTweenCpu(NGame game)
    {
        var tree = GetTree();
        bool StockPower() => ShaderCompatibilityPatches.PowerSavingEnabled && !ModManager.IsRunningModded();
        var frames = PowerTweenCpu.TryCreate(StockPower) ?? new PowerTweenCpu(tree, StockPower, IsHandFrameTail);
        var holder = new NHandCardHolder();
        var custom = new ModdedHandCardHolder();
        var card = new NCard();
        game.AddChild(holder);
        game.AddChild(custom);
        game.AddChild(card);
        try
        {
            ModManager.Modded = true;
            Require(frames.Reserve(holder, tree) == null, "Hand scheduling accepted a modded game");
            ModManager.Modded = false;
            Require(frames.Reserve(custom, tree) == null && frames.Reserve(card, tree) == null,
                "Custom holders or native card tweens were routed through the hand clock");

            void Signal(Action step) => tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame).GetAwaiter().OnCompleted(step);
            void Wait(Action step)
            {
                if (frames.Reserve(holder, tree) is { } slot) slot.OnCompleted(step);
                else Signal(step);
            }
            int Listeners()
            {
                using var list = (Godot.Collections.Array)tree.GetSignalConnectionList(SceneTree.SignalName.ProcessFrame);
                return list.Count;
            }

            var order = new List<int>();
            using var click = new CancellationTokenSource();
            using var cancelled = click.Token.Register(() => order.Add(3));
            int before = Listeners();
            Signal(() =>
            {
                order.Add(1);
                // All old one-shots have been disconnected, but neither batch
                // has run. This wait cannot join either emission snapshot.
                Wait(() => order.Add(7));
            });
            Wait(() =>
            {
                order.Add(2);
                click.Cancel();
                game.RemoveChild(holder);
                game.AddChild(holder);
                Wait(() => order.Add(8));
            });
            Wait(() => order.Add(click.IsCancellationRequested ? 4 : -1));
            Signal(() => order.Add(5));
            Wait(() => order.Add(6));
            Require(Listeners() - before == (ExpectPowerSaving ? 4 : 5), "Hand waits crossed an unrelated signal or were not coalesced");
            await Frame();
            Require(order.SequenceEqual(new[] { 1, 2, 3, 4, 5, 6 }), "Click cancellation or interleaved continuation order changed");
            await Frame();
            Require(order.SequenceEqual(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }), "Reentrant hand wait resumed on the wrong frame");

            // Real, paused native tweens with a deterministic 120 Hz input.
            // Replace the first on tick two, before its delayed callback.
            const double delta = 1.0 / 120;
            int tick = 0;
            var fired = new List<int>();
            Tween Delayed()
            {
                var tween = card.CreateTween();
                tween.Pause();
                tween.TweenCallback(Callable.From(() => fired.Add(tick))).SetDelay(2.5 * delta);
                return tween;
            }
            var active = Delayed();
            void Step()
            {
                if (++tick == 2)
                {
                    active.Kill();
                    active = Delayed();
                }
                active.CustomStep(delta);
                if (tick < 4) Wait(Step);
            }
            Wait(Step);
            for (int frame = 1; frame <= 4; ++frame)
            {
                await Frame();
                Require(tick == frame, "Hand continuation skipped or advanced twice in one process frame");
            }
            await Frame();
            Require(fired.SequenceEqual(new[] { 4 }) && tick == 4, "Interrupted or delayed tween callback changed at 120 Hz");
            GD.Print($"PASS: shared hand waits saving={ExpectPowerSaving}, signal order, cancellation, tree reentry and 120 Hz replacement.");
        }
        finally
        {
            ModManager.Modded = false;
            holder.Free();
            custom.Free();
            card.Free();
        }
    }
}
