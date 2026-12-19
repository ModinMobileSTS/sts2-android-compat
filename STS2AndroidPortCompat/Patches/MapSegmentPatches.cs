#if STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;

namespace STS2Mobile.Patches;

// Keep the game's traversal order, pruning, repairs and RNG. Walk one path at
// a time instead of materializing every suffix of every complete path.
internal static class MapSegmentPatches
{
    private static string _owner;
    private static MethodInfo[] _guarded;
    private static Func<IReadOnlyList<MapPoint>, string> _sortKey;

    internal static void Apply(Harmony harmony)
    {
        // The launcher also allows explicitly mismatched payloads. Method names
        // alone cannot establish ordering and equality rules for a new version.
        Guid module = typeof(MapPoint).Module.ModuleVersionId;
        if (module != new Guid("9d417b39-1d40-4fc7-b993-28acdc29e151")  // 0.113.1
            && module != new Guid("5ea39e07-070b-4c4e-a0a4-4ba0e29ff9a5")  // 0.114.0
            && module != new Guid("6672e056-6803-48b0-bd60-8036a84e7fbd")) // 0.115.0
            return;
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var type = typeof(MapPathPruning);
        _sortKey = type.GetMethod("GenerateSegmentKey", flags).CreateDelegate<Func<IReadOnlyList<MapPoint>, string>>();
        _guarded = type.GetMethods(flags);
        _owner = harmony.Id;
        harmony.Patch(type.GetMethod(nameof(MapPathPruning.FindMatchingSegments), flags),
            prefix: new HarmonyMethod(typeof(MapSegmentPatches), nameof(FindMatches)));
        PatchHelper.Log("Map segment indexing enabled; original path and RNG order retained.");
    }

    private static bool FindMatches(MapPoint __0, ref List<List<MapPoint[]>> __result)
    {
        // Mods can be loaded after the compatibility layer, including patches on
        // private helpers that the indexed implementation would otherwise bypass.
        foreach (var method in _guarded)
            if (Harmony.GetPatchInfo(method)?.Owners.Any(owner => owner != _owner) == true)
                return true;

        var groups = new Dictionary<Segment, List<MapPoint[]>>();
        var path = new MapPoint[32];
        Visit(__0, 0, 0);
        // Only duplicate groups reach the shuffle. Use the original ordinal
        // key even for multi-digit coordinates; numeric order would change RNG.
        __result = groups.Values.Where(group => group.Count > 1)
            .OrderBy(group => _sortKey(group[0]), StringComparer.Ordinal).ToList();
        return false;

        bool Visit(MapPoint point, int depth, int firstNew)
        {
            if (depth == path.Length) Array.Resize(ref path, path.Length * 2);
            path[depth] = point;
            if (point.PointType == MapPointType.Boss)
            {
                IndexPath(depth + 1, firstNew);
                return true;
            }
            bool reachedBoss = false;
            foreach (MapPoint child in point.Children)
            {
                if (!Visit(child, depth + 1, firstNew)) continue;
                reachedBoss = true;
                // Shared prefix segments have already been indexed or rejected
                // for overlap. A dead end never marks its prefix as visited.
                firstNew = depth + 1;
            }
            return reachedBoss;
        }

        void IndexPath(int length, int firstNew)
        {
            for (int start = 0; start + 2 < length; start++)
            {
                MapPoint first = path[start];
                if (first.coord.row != 0 && first.Children.Count < 2)
                    continue;
                int hash = 0;
                for (int end = start; end < length; end++)
                {
                    MapPoint last = path[end];
                    hash = unchecked(hash * 31 + (int)last.PointType);
                    if (end < firstNew || end - start < 2 || last.parents.Count < 2)
                        continue;
                    var key = new Segment(path, start, end, hash);
                    if (groups.TryGetValue(key, out var group) && key.Overlaps(group))
                        continue;
                    var copy = new MapPoint[end - start + 1];
                    Array.Copy(path, start, copy, 0, copy.Length);
                    // Never put the mutable traversal buffer into a dictionary key.
                    if (group == null)
                        groups.Add(new Segment(copy, 0, copy.Length - 1, hash), group = new List<MapPoint[]>(1));
                    group.Add(copy);
                }
            }
        }
    }

    private readonly struct Segment : IEquatable<Segment>
    {
        private readonly MapPoint[] _path;
        private readonly int _start, _end, _hash;

        internal Segment(MapPoint[] path, int start, int end, int typesHash)
        {
            _path = path;
            _start = start;
            _end = end;
            _hash = HashCode.Combine(typesHash, path[end].coord.col, path[end].coord.row, path[start].coord.row);
        }

        public bool Equals(Segment other)
        {
            if (_end - _start != other._end - other._start || _path[_end].coord != other._path[other._end].coord)
                return false;
            var first = _path[_start].coord;
            var second = other._path[other._start].coord;
            if (first.row != second.row || (first.row != 0 && first.col != second.col))
                return false;
            for (int i = _start, j = other._start; i <= _end; i++, j++)
                if (_path[i].PointType != other._path[j].PointType)
                    return false;
            return true;
        }

        public override bool Equals(object obj) => obj is Segment other && Equals(other);
        public override int GetHashCode() => _hash;

        internal bool Overlaps(List<MapPoint[]> group)
        {
            foreach (var existing in group)
                for (int i = 1; i < existing.Length - 1; i++)
                    if (object.Equals(existing[i], _path[_start + i]))
                        return true;
            return false;
        }
    }
}
#endif
