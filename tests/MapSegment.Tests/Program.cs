using System.Diagnostics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using STS2Mobile.Patches;

// Compare exactly the segment groups fed to vanilla's RNG, including ordering
// inside each group and point identity. No game assemblies are redistributed.
var roots = Enumerable.Range(0, 64).Select(Graph).Append(DeepFork()).ToArray();
var expected = roots.Select(Find).ToArray();
if (!expected.Any(groups => groups.Count > 1)) throw new Exception("No groups to order");
var before = Measure();
var harmony = new Harmony("test.map.index");
MapSegmentPatches.Apply(harmony);
if (!harmony.GetPatchedMethods().Any()) throw new Exception("Unrecognized reference");
for (int i = 0; i < roots.Length; i++)
{
    var actual = Find(roots[i]);
    if (actual.Count != expected[i].Count) throw new Exception($"Group count on map {i}");
    for (int j = 0; j < actual.Count; j++)
    {
        var group = actual[j];
        if (group.Count != expected[i][j].Count) throw new Exception($"Overlap on map {i} group {j}");
        for (int k = 0; k < group.Count; k++)
            if (!group[k].SequenceEqual(expected[i][j][k], ReferenceEqualityComparer.Instance))
                throw new Exception($"Path order on map {i} group {j} segment {k}");
    }
}
var after = Measure();
if (after.bytes >= before.bytes) throw new Exception("Segment scan did not reduce allocation");
var mod = new Harmony("test.map.custom");
mod.Patch(AccessTools.Method(typeof(MapPathPruning), "GetDuplicateSegments"),
    postfix: new HarmonyMethod(typeof(CustomMap), nameof(CustomMap.RemoveDuplicates)));
if (Find(roots[Array.FindIndex(expected, x => x.Count > 1)]).Count != 0)
    throw new Exception("Bypassed another owner's private helper");
Console.WriteLine($"{roots.Length} map comparisons and mod opt-out passed. Vanilla {before}; indexed {after} (ms, bytes).");

(long ms, long bytes) Measure()
{
    var clock = Stopwatch.StartNew();
    var start = GC.GetAllocatedBytesForCurrentThread();
    foreach (var root in roots) Find(root);
    return (clock.ElapsedMilliseconds, GC.GetAllocatedBytesForCurrentThread() - start);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static List<List<MapPoint[]>> Find(MapPoint root) => MapPathPruning.FindMatchingSegments(root);

// Cross the traversal buffer boundary. The first branch doesn't reach a boss;
// the two complete paths must still register their shared prefix exactly once.
static MapPoint DeepFork()
{
    var root = new MapPoint(0, -1) { PointType = MapPointType.Ancient };
    var fork = root;
    for (int row = 0; row < 34; row++)
    {
        var next = new MapPoint(1, row) { PointType = MapPointType.Monster };
        fork.AddChildPoint(next);
        fork = next;
    }
    var boss = new MapPoint(2, 36) { PointType = MapPointType.Boss };
    var join = new MapPoint(2, 35) { PointType = MapPointType.Unknown };
    join.AddChildPoint(boss);
    for (int col = 0; col < 3; col++)
    {
        var point = new MapPoint(col, 34) { PointType = MapPointType.Monster };
        fork.AddChildPoint(point);
        if (col != 0) point.AddChildPoint(join);
    }
    return root;
}

static MapPoint Graph(int seed)
{
    var random = new Random(seed);
    var root = new MapPoint(0, -1) { PointType = MapPointType.Ancient };
    var previous = new[] { root };
    // More than one row-zero start, crossing and rejoining paths, coordinate
    // 10 vs 2, nodes shared by some but not all otherwise matching segments.
    for (int row = 0; row < 12; row++)
    {
        var points = new[] { 2, 5, 10 }.Select(col => new MapPoint(col, row)
        {
            PointType = seed % 4 != 0 && random.Next(4) == 0 ? MapPointType.Unknown : MapPointType.Monster
        }).ToArray();
        for (int i = 0; i < previous.Length; i++)
        {
            previous[i].AddChildPoint(points[i]);
            if (row == 0 || random.Next(3) == 0) previous[i].AddChildPoint(points[(i + 1) % 3]);
            if (row == 0) previous[i].AddChildPoint(points[2]);
        }
        previous = points;
    }
    var boss = new MapPoint(4, 12) { PointType = MapPointType.Boss };
    foreach (var point in previous) point.AddChildPoint(boss);
    return root;
}

static class CustomMap
{
    public static void RemoveDuplicates(List<List<MapPoint[]>> __result) => __result.Clear();
}
