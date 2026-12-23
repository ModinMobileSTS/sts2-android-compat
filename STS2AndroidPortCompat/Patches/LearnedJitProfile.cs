using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace STS2Mobile.Patches;

// Only tokens in the registered game image: MethodDefs, or the state-machine
// TypeDef of a closed CoreLib async helper. Never persist process handles.
internal sealed class LearnedJitProfile(string path, string context, Guid gameId = default)
{
    // Keep at least two thirds of the CoreCLR startup budget available for
    // stable first-turn roots, compatibility methods and their call edges.
    private static readonly int Limit = ManagedRuntime.IsMono ? 2560 : 1024;
    internal static string FileName => ManagedRuntime.IsMono ? "preload-jit.json" : "preload-jit-coreclr.json";
    private readonly Dictionary<int, int> _cost = new();
    private readonly long[] _samples = new long[4096];
    private sealed record Snapshot(int Schema, string Context, long[] Samples, Guid GameId);
    private bool _rankOnly;

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_jit_profile_v1")]
    private static extern int Profile(IntPtr anchor, [Out] long[] samples, int capacity);

    internal void Begin(RuntimeMethodHandle anchor) => Profile(anchor.Value, null, 0);
    internal int Drain() => Profile(IntPtr.Zero, _samples, _samples.Length);
    internal int Drain(CoreClrJitLearning learning) => learning.Drain(_samples);
    internal int Capacity => _samples.Length;
    internal int Cost(int token) => _cost.GetValueOrDefault(token);
    internal IEnumerable<int> Tokens => _rankOnly ? Array.Empty<int>() : _cost.Keys;

    internal int Count => _cost.Count;

    internal string Load()
    {
        if (!File.Exists(path)) return "missing";
        if (new FileInfo(path).Length > 128 * 1024) return "oversized";
        var data = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(path));
        if (data is not { Schema: 1 or 2, Samples: not null } || data.Samples.Length > Limit) return "invalid";
        if (data.Schema == 2 && data.GameId != gameId) return "context_changed";
        if (data.Context != context)
        {
            if (gameId == Guid.Empty || data.Schema != 2) return "context_changed";
            // Same stock assembly, different profile/compat/mods: only adjust
            // the order of independently admitted startup methods. Never resolve
            // cold content from a stale context or publish it under the new one.
            _rankOnly = true;
        }
        Merge(data.Samples);
        return _rankOnly ? "core_ranking" : "loaded";
    }

    internal void FinishRanking()
    {
        if (!_rankOnly) return;
        _cost.Clear();
        _rankOnly = false;
    }

    private bool Merge(ReadOnlySpan<long> samples)
    {
        bool changed = false;
        foreach (long sample in samples)
        {
            int token = unchecked((int)sample), ticks = (int)(sample >> 32);
            if ((token >> 24) is not (6 or 2) || ticks <= Cost(token)) continue;
            _cost[token] = ticks;
            changed = true;
        }
        return changed;
    }

    internal bool Save(int count) => Save(_samples.AsSpan(0, count));

    internal bool Save(ReadOnlySpan<long> samples)
    {
        // Keep prior hits even if this run warmed them all before first use.
        if (!Merge(samples)) return false;
        long[] top = _cost.Select(item => ((long)item.Value << 32) | (uint)item.Key)
            .OrderDescending().Take(Limit).ToArray();
        if (_cost.Count > Limit)
        {
            _cost.Clear();
            Merge(top);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new Snapshot(2, context, top, gameId)));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return true;
    }
}
