using Godot;
using STS2Mobile.Patches;

public partial class Main
{
    private void CheckPoolSignals()
    {
        var owner = new Node();
        var target = new Node();
        AddChild(owner);
        var signal = Node.SignalName.TreeExiting;
        var callback = new Callable(target, Node.MethodName.QueueFree);
        var visit = PoolSignalVisitor.Create(disconnectDelegates: true);
        void Visit(Callable c)
        {
            using var result = visit.Call(c, new Signal(owner, signal));
            Require(result.AsBool(), "Signal visitor failed in the native callback trampoline.");
        }
        owner.Connect(signal, callback);
        Visit(callback);
        Require(owner.IsConnected(signal, callback), "A detached pool target must retain its connection.");
        AddChild(target);
        target.Connect(signal, callback);
        Visit(callback);
        Require(!target.IsConnected(signal, callback) && owner.IsConnected(signal, callback),
            "Target cleanup must take priority and must not disconnect both sides.");
        Visit(callback);
        Require(!owner.IsConnected(signal, callback), "The owner connection must be removed on the next visit.");

        int fired = 0;
        var closure = Callable.From(() => { fired++; });
        owner.Connect(signal, closure);
        var legacy = PoolSignalVisitor.Create(disconnectDelegates: false);
        using (var result = legacy.Call(closure, new Signal(owner, signal)))
            Require(result.AsBool() && owner.IsConnected(signal, closure) && fired == 0,
                "Before 0.111 a targetless managed delegate must stay connected.");
        owner.Disconnect(signal, closure);
        owner.Connect(signal, closure, (uint)GodotObject.ConnectFlags.ReferenceCounted);
        owner.Connect(signal, closure, (uint)GodotObject.ConnectFlags.ReferenceCounted);
        Visit(closure);
        Require(owner.IsConnected(signal, closure), "A single visit must decrement only one reference.");
        Visit(closure);
        Require(!owner.IsConnected(signal, closure) && fired == 0, "A managed callback must be removed without invocation.");
        // Reuse the engine's names: the trampoline must dispose only its copies.
        Require(owner.HasSignal(signal) && target.HasMethod(callback.Method), "Borrowed Godot names must remain valid.");
        target.Free();
        owner.Free();
        GD.Print("PASS: native pool signal visitor, detached target, target priority, closure and reference counts.");
    }
}
