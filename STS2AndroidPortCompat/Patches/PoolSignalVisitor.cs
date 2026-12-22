using Godot;

namespace STS2Mobile.Patches;

// Only the matched engine enumerates the subtree. Keep callable conversion in
// GodotSharp: bound/custom native callables need not have a managed equivalent.
internal static class PoolSignalVisitor
{
    internal static Callable Create(bool disconnectDelegates) => disconnectDelegates
        ? Callable.From<Callable, Signal, bool>(static (callable, signal) => Visit(callable, signal, true))
        : Callable.From<Callable, Signal, bool>(static (callable, signal) => Visit(callable, signal, false));

    private static bool Visit(Callable callable, Signal signal, bool disconnectDelegates)
    {
        // The trampoline owns fresh StringName copies for both arguments, not
        // the original names, delegate or the target/owner object wrappers.
        using var name = signal.Name;
        using var method = callable.Method;
        var target = callable.Target;
        if (target == null ? method == null && (!disconnectDelegates || callable.Delegate == null)
            : !GodotObject.IsInstanceValid(target))
            return true;
        var node = target as Node;
        if (node != null && !node.IsInsideTree() || !GodotObject.IsInstanceValid(signal.Owner))
            return true;

        // The game's target-side connection takes priority over the owner.
        if (node != null && node.HasSignal(name) && node.IsConnected(name, callable))
            node.Disconnect(name, callable);
        else if (signal.Owner is Node owner && owner.HasSignal(name) && owner.IsConnected(name, callable))
            owner.Disconnect(name, callable);
        return true;
    }
}
