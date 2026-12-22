using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace STS2Mobile.Patches;

// The VM emits (elapsed 100 ns ticks, MethodDef) only for the registered
// thread and module. Learned methods must pass the same safety and patch gates.
internal sealed class LearnedJitProfile(string path, string context)
{
    private const int Limit = 2560;
    private readonly Dictionary<int, int> _cost = new();
    private readonly long[] _samples = new long[4096];
    private sealed record Snapshot(int Schema, string Context, long[] Samples);

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_jit_profile_v1")]
    private static extern int Profile(IntPtr anchor, [Out] long[] samples, int capacity);

    internal void Begin(RuntimeMethodHandle anchor) => Profile(anchor.Value, null, 0);
    internal int Drain() => Profile(IntPtr.Zero, _samples, _samples.Length);
    internal int Cost(int token) => _cost.GetValueOrDefault(token);
    internal IEnumerable<int> Tokens => _cost.Keys;

    internal int Count => _cost.Count;

    internal string Load()
    {
        if (!File.Exists(path)) return "missing";
        if (new FileInfo(path).Length > 128 * 1024) return "oversized";
        var data = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(path));
        if (data is not { Schema: 1, Samples.Length: <= Limit }) return "invalid";
        if (data.Context != context) return "context_changed";
        Merge(data.Samples);
        return "loaded";
    }

    private bool Merge(ReadOnlySpan<long> samples)
    {
        bool changed = false;
        foreach (long sample in samples)
        {
            int token = unchecked((int)sample), ticks = (int)(sample >> 32);
            if ((token >> 24) != 6 || ticks <= Cost(token)) continue;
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
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new Snapshot(1, context, top)));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return true;
    }
}
