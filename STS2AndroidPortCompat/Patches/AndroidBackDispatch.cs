namespace STS2Mobile.Patches;

// Godot 4.5.1 Android enqueues one deferred go-back request per physical
// KEYCODE_BACK down (including repeats). OS_Android flushes key input before
// Main::iteration drains that queue. SceneTree.GetFrame() can advance in
// between, but the process iteration does not end until after both callbacks.
internal struct AndroidBackDispatch
{
    private ulong _processFrame;
    private int _pendingRequests;

    internal bool ShouldDispatchKeyDown(ulong processFrame, bool echo)
    {
        if (_processFrame != processFrame)
        {
            _processFrame = processFrame;
            _pendingRequests = 0;
        }
        ++_pendingRequests;
        return !echo;
    }

    internal bool ShouldDispatchWindowRequest(ulong processFrame)
    {
        // GodotLib.back() also supplies standalone requests, without a key.
        if (processFrame != _processFrame || _pendingRequests == 0)
            return true;
        --_pendingRequests;
        return false;
    }
}
