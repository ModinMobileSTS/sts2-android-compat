namespace STS2Mobile.Patches;

// The wall deadline covers yields as well as work. A single synchronous Godot
// load cannot be preempted; only decide whether to start another one.
internal struct WarmupSlice(ulong start, ulong deadline)
{
    private ulong _slice = start;
    private int _items;

    internal readonly bool NeedsFrame(ulong now) => _items != 0 && (_items >= 8 || now - _slice >= 2_000);

    internal void Restart(ulong now)
    {
        _slice = now;
        _items = 0;
    }

    internal bool Take(ulong now)
    {
        if (now >= deadline) return false;
        _items++;
        return true;
    }
}
