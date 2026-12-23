using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;

public partial class Main
{
    private async Task CheckCardInterop(Harmony harmony)
    {
        var hand = new HandInteropProbe();
        var first = new NHandCardHolder();
        var second = new ModdedHandCardHolder();
        hand.AddChild(new NHandCardHolder(), false, Node.InternalMode.Front);
        hand.AddChild(first);
        hand.AddChild(new Control());
        hand.AddChild(second);
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
        using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false };
        try
        {
            long SnapshotBytes()
            {
                _ = hand.Snapshot();
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; ++i) _ = hand.Snapshot();
                return GC.GetAllocatedBytesForCurrentThread() - start;
            }
            long SignalBytes()
            {
                hand.Send(press);
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; ++i) hand.Send(press);
                return GC.GetAllocatedBytesForCurrentThread() - start;
            }
            long stockSnapshots = SnapshotBytes(), stockSignals = SignalBytes();
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HandInteropProbe), nameof(HandInteropProbe.Snapshot)),
                transpiler: new HarmonyMethod(typeof(CardInterop), nameof(CardInterop.HolderSnapshot)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HandInteropProbe), nameof(HandInteropProbe.Send)),
                transpiler: new HarmonyMethod(typeof(CardInterop), nameof(CardInterop.ObjectSignals)));
            long snapshots = SnapshotBytes(), signals = SignalBytes();
            Require(snapshots < stockSnapshots && signals < stockSignals,
                $"Native hand snapshot/signal allocations did not shrink: {stockSnapshots}->{snapshots}, {stockSignals}->{signals}.");

            var before = hand.Snapshot();
            hand.MoveChild(second, 0);
            var after = hand.Snapshot();
            Require(before.Count == 2 && before[0] == first && before[1] == second &&
                after.Count == 2 && after[0] == second && after[1] == first,
                "Reordered modded holders must not mutate earlier snapshots or include internal children.");

            var received = new List<InputEvent>();
            var deferred = new List<InputEvent>();
            hand.GuiInput += input =>
            {
                received.Add(input);
                if (input == press) hand.Send(release);
            };
            hand.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(deferred.Add), (uint)GodotObject.ConnectFlags.Deferred);
            Require(hand.Send(press) == Error.Ok && received.SequenceEqual(new InputEvent[] { press, release }) && deferred.Count == 0,
                "Nested signals must keep input identity and dispatch synchronously.");
            // This fixture can start at FramePostDraw, after the message queue
            // has already drained. Allow a complete process cycle for callbacks.
            await Frame();
            await Frame();
            Require(deferred.SequenceEqual(new InputEvent[] { release, press }) && press.Pressed && !release.Pressed,
                "Deferred connections must keep their own payload after the synchronous call returns.");
            GD.Print($"PASS: hand snapshots and reentrant/deferred GUI signals ({stockSnapshots}->{snapshots}, {stockSignals}->{signals} bytes).");
        }
        finally { hand.Free(); }
    }
}

// Same call shapes as the game. Godot owns the live tree, object wrappers,
// signal dispatch and deferred argument lifetime.
public partial class HandInteropProbe : Control
{
    private Control Container => this;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IReadOnlyList<NHandCardHolder> Snapshot() => Container.GetChildren().OfType<NHandCardHolder>().ToList();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Error Send(InputEvent input) => EmitSignal(Control.SignalName.GuiInput, new Variant[] { input });
}

namespace MegaCrit.Sts2.Core.Nodes.Cards.Holders
{
    public partial class NHandCardHolder : Control { }
    public partial class ModdedHandCardHolder : NHandCardHolder { }
}
