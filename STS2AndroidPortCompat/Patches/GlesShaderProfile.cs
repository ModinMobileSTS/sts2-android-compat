using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace STS2Mobile.Patches;

// Native records contain program identity, never generated source, RIDs or arbitrary assets.
internal readonly record struct GlesMiss(string Program, long Mask, string Path, long ParticleKey)
{
    internal static bool TryParse(string record, out GlesMiss miss)
    {
        miss = default;
        if (record is not { Length: > 45 and <= 576 } || record[0] is not ('P' or 'C') || record[1] != ':' || record[42] != ':') return false;
        foreach (char c in record.AsSpan(2, 40))
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        int split = record.IndexOf(':', 43);
        if (split < 0 || !long.TryParse(record.AsSpan(43, split - 43), NumberStyles.None, CultureInfo.InvariantCulture, out long mask)) return false;
        string path = record[(split + 1)..];
        long key = 0;
        const string prefix = "sts2-ppm:";
        if (path.StartsWith(prefix, StringComparison.Ordinal))
        {
            if (record[0] != 'P' || !long.TryParse(path.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out key) || key <= 0) return false;
        }
        else if (!WarmAssetPolicy.CanPin(path, false) || !path.StartsWith("res://shaders/", StringComparison.Ordinal) ||
            !path.EndsWith(".gdshader", StringComparison.Ordinal) || path.Contains("/debug/", StringComparison.OrdinalIgnoreCase) ||
            path == "res://shaders/vfx/particles_floor_collision.gdshader") return false;
        miss = new GlesMiss(record[..42], mask, path, key);
        return true;
    }
}

internal sealed class GlesShaderProfile
{
    private const int Limit = 32;
    private readonly string _file;
    private readonly string _context;
    private readonly List<string> _records;

    internal GlesShaderProfile(string file, string context)
    {
        _file = file;
        _context = context;
        try
        {
            _records = File.Exists(file) && new FileInfo(file).Length <= 128 * 1024
                ? new List<string>(LearnedWarmAssetStore.Read(file, context, Limit, value => GlesMiss.TryParse(value, out _))) : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            _records = new();
        }
    }

    internal IEnumerable<GlesMiss> Entries(GlesWarmupScope scope)
    {
        foreach (string record in _records)
            if (Admit(record, scope, out var miss)) yield return miss;
    }

    private static bool Admit(string record, GlesWarmupScope scope, out GlesMiss miss) =>
        GlesMiss.TryParse(record, out miss) && (miss.ParticleKey != 0 || !scope.External(miss.Path));

    // Resolve pack ownership on the game thread. The sole consumer waits
    // for the write before draining the next batch; only strings cross over.
    internal async Task<bool> RecordAsync(string[] batch, GlesWarmupScope scope)
    {
        bool changed = false;
        foreach (string record in batch)
        {
            if (!Admit(record, scope, out _) || _records.Contains(record)) continue;
            if (_records.Count == Limit) _records.RemoveAt(0);
            _records.Add(record);
            changed = true;
        }
        if (changed) await Task.Run(() => LearnedWarmAssetStore.Write(_file, _context, _records.ToArray()));
        return changed;
    }
}
