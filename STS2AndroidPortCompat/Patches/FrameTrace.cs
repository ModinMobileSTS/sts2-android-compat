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

        public void Dispose()
        {
            if (_token == 0 || _unavailable) return;
            try { End(_token, _phase, _phase?.Length ?? 0, _detail, _detail?.Length ?? 0); }
            catch (Exception error) when (Missing(error)) { _unavailable = true; }
        }
    }
}
