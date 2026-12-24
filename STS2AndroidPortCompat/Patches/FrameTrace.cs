using System;
using System.Runtime.InteropServices;

namespace STS2Mobile.Patches;

// Scopes are synchronous and render-thread local. Never hold one over an await.
internal static class FrameTrace
{
    private const string Library = "libsts2_frame_trace.so";
    private static volatile bool _unavailable;

    [DllImport(Library, EntryPoint = "sts2_trace_active_v1")]
    private static extern int IsActive();

    [DllImport(Library, EntryPoint = "sts2_trace_begin_v1")]
    private static extern ulong Begin();

    // Pass UTF-16 by value (pinned for the duration of the call). Only a new
    // slowest occurrence requires a bounded detail copy in the collector.
    [DllImport(Library, EntryPoint = "sts2_trace_end_v1", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void End(ulong token, string phase, int length, string detail, int detailLength);

    [DllImport(Library, EntryPoint = "sts2_trace_context_v1", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SetContext(string phase, int length, string detail, int detailLength);

    [DllImport(Library, EntryPoint = "sts2_trace_draw_v1", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SetDraw(ulong frame, int mask, int progress, int maskFlags, int floor, int round,
        int gameFlags, int act, string room, int roomLength, string screen, int screenLength, string action, int actionLength);

    [DllImport(Library, EntryPoint = "sts2_trace_alloc_v1")]
    private static extern void SetAllocations(long threadBytes, long totalBytes, int gen0, int gen1);

    [DllImport(Library, EntryPoint = "sts2_trace_coreclr_v1")]
    private static extern void SetCoreClr(long jitNs, long methods, long pauseNs, int gen2);

    [DllImport(Library, EntryPoint = "sts2_trace_selection_v1")]
    private static extern void SetSelection(long visibleUs, long interactiveUs);

    private static bool _selectionUnavailable;
    internal static void Selection(long visibleUs, long interactiveUs)
    {
        if (_selectionUnavailable) return;
        try { SetSelection(visibleUs, interactiveUs); }
        catch (Exception error) when (Missing(error)) { _selectionUnavailable = true; }
    }

    private static bool _allocationsUnavailable;
    private static bool _coreClrUnavailable;

    // Called only inside the active render thread's pre-draw hook. On SGen the
    // approximate total is a cached GC snapshot; precise:true stops the world.
    internal static void SampleAllocations()
    {
        if (_allocationsUnavailable) return;
        try
        {
            SetAllocations(GC.GetAllocatedBytesForCurrentThread(), GC.GetTotalAllocatedBytes(precise: false),
                GC.CollectionCount(0), GC.CollectionCount(1));
        }
        catch (Exception error) when (Missing(error)) { _allocationsUnavailable = true; }
        if (ManagedRuntime.IsMono || _coreClrUnavailable) return;
        try
        {
            SetCoreClr(System.Runtime.JitInfo.GetCompilationTime(true).Ticks * 100,
                System.Runtime.JitInfo.GetCompiledMethodCount(true), GC.GetTotalPauseDuration().Ticks * 100,
                GC.CollectionCount(2));
        }
        catch (Exception error) when (Missing(error)) { _coreClrUnavailable = true; }
    }

    internal static long ThreadBytes()
    {
        if (_allocationsUnavailable) return 0;
        try { return GC.GetAllocatedBytesForCurrentThread(); }
        catch (Exception error) when (Missing(error)) { _allocationsUnavailable = true; return 0; }
    }

    // A newer pack on an older launcher can still record scopes and context.
    internal static bool DrawUnavailable { get; private set; }

    internal static void Draw(ulong frame, int mask, int progress, int maskFlags, int floor, int round,
        int gameFlags, int act, string room, string screen, string action)
    {
        try
        {
            SetDraw(frame, mask, progress, maskFlags, floor, round, gameFlags, act, room, room?.Length ?? 0,
                screen, screen?.Length ?? 0, action, action?.Length ?? 0);
        }
        catch (Exception error) when (Missing(error)) { DrawUnavailable = true; }
    }

    private static bool Missing(Exception error) =>
        error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    internal static bool Active
    {
        get
        {
            if (_unavailable) return false;
            try { return IsActive() != 0; }
            catch (Exception error) when (Missing(error)) { _unavailable = true; return false; }
        }
    }

    internal static Scope Measure(string phase, string detail = null)
    {
        if (_unavailable) return default;
        try
        {
            ulong token = Begin();
            return token == 0 ? default : new Scope(token, phase, detail);
        }
        catch (Exception error) when (Missing(error)) { _unavailable = true; return default; }
    }

    internal static void Context(string phase, string detail = null)
    {
        if (!Active) return;
        try { SetContext(phase, phase?.Length ?? 0, detail, detail?.Length ?? 0); }
        catch (Exception error) when (Missing(error)) { _unavailable = true; }
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly ulong _token;
        private readonly string _phase, _detail;

        internal Scope(ulong token, string phase, string detail)
        {
            _token = token;
            _phase = phase;
            _detail = detail;
        }

        public void Dispose() => Finish(_detail);

        internal void Finish(string detail)
        {
            if (_token == 0 || _unavailable) return;
            try { End(_token, _phase, _phase?.Length ?? 0, detail, detail?.Length ?? 0); }
            catch (Exception error) when (Missing(error)) { _unavailable = true; }
        }
    }
}
