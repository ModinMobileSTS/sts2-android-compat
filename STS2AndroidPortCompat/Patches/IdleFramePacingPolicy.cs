namespace STS2Mobile.Patches;

internal sealed class IdleFramePacingPolicy
{
    internal const int DelayMs = 5000;
    internal const int IdleCap = 30;

    private long _deadline;
    private int _activeCap;
    private int _settingAtEntry;

    internal bool IsCapped { get; private set; }

    // Coalesce continuous input without restarting a native timer on every drag event.
    internal bool RecordActivity(long nowMs)
    {
        bool needsTimer = _deadline == 0;
        _deadline = nowMs + DelayMs;
        return needsTimer;
    }

    internal long RemainingMs(long nowMs)
    {
        if (nowMs < _deadline)
            return _deadline - nowMs;
        _deadline = 0;
        return 0;
    }

    internal void CancelCountdown() => _deadline = 0;

    internal bool TryCap(int current, int setting)
    {
        if (IsCapped || (current != 0 && current <= IdleCap))
            return false;
        _activeCap = current;
        _settingAtEntry = setting;
        IsCapped = true;
        return true;
    }

    internal int? Release(int current, int setting)
    {
        if (!IsCapped)
            return null;
        IsCapped = false;
        // Another writer already replaced our limit. Never undo its change.
        if (current != IdleCap)
            return null;
        int target = setting != _settingAtEntry ? setting : _activeCap;
        return target == current ? null : target;
    }
}
