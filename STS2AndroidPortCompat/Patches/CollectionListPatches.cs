using HarmonyLib;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.PotionLab;
using MegaCrit.Sts2.Core.Nodes.Screens.RelicCollection;
using MegaCrit.Sts2.Core.Unlocks;
#endif

namespace STS2Mobile.Patches;

// Keep the original async method, including its unlock snapshot, mask, final layout
// frame and scroll/focus reset. Its one await now also covers populating the grids.
internal static class CollectionListPatches
{
    internal static void Install(Harmony harmony)
    {
#if STS2_TARGET_1130 || STS2_TARGET_1110
        if (PerformanceGameBuild.Series(typeof(NRelicCollection).Assembly) < 111) return;
        _owner = harmony.Id;
        InstallPage(harmony, typeof(NRelicCollection), typeof(NRelicCollectionCategory), typeof(NRelicCollectionEntry), "Relics");
        InstallPage(harmony, typeof(NPotionLab), typeof(NPotionLabCategory), typeof(NLabPotionHolder), "Potions");
#endif
    }

#if STS2_TARGET_1130 || STS2_TARGET_1110
    private static readonly ConditionalWeakTable<NSubmenu, Page> Pages = new();
    private static readonly List<IReadOnlyList<Control>> NoRows = new();
    private static readonly long Slice = Stopwatch.Frequency / 400; // 2.5 ms
    private static string _owner;
    private static MethodInfo[] _relicMethods, _potionMethods;
    private static Action<NRelicCollection> _clearRelics;
    private static Action<NPotionLab> _clearPotions;
    private static Action<NRelicCollectionCategory, RelicRarity, NRelicCollection, LocString, HashSet<RelicModel>, UnlockState, HashSet<RelicModel>> _loadRelics;
    private static Action<NPotionLabCategory, PotionRarity, LocString, HashSet<PotionModel>, UnlockState, HashSet<PotionModel>, PotionRarity?> _loadPotions;
    private static Func<NRelicCollectionCategory, List<IReadOnlyList<Control>>> _relicRows;
    private static Func<NPotionLabCategory, List<IReadOnlyList<Control>>> _potionRows;
    private static MethodInfo _pressed;
    private static Func<NControllerManager, bool> _directional;
    [ThreadStatic] private static Page _collecting;

    private static bool Modified(MethodInfo method) => method == null || Harmony.GetPatchInfo(method)?.Owners.Any(id => id != _owner) == true;

    private static void InstallPage(Harmony harmony, Type screen, Type category, Type entry, string kind)
    {
        try
        {
            bool relic = screen == typeof(NRelicCollection);
            var load = AccessTools.DeclaredMethod(screen, "Load" + kind, Type.EmptyTypes);
            var move = load == null ? null : AccessTools.AsyncMoveNext(load) as MethodInfo;
            var clear = AccessTools.DeclaredMethod(screen, "Clear" + kind, Type.EmptyTypes);
            var close = AccessTools.DeclaredMethod(screen, nameof(NSubmenu.OnSubmenuClosed));
            var focus = AccessTools.DeclaredPropertyGetter(screen, "InitialFocusedControl");
            var populate = AccessTools.DeclaredMethod(category, "Load" + kind);
            var grid = AccessTools.DeclaredMethod(category, "GetGridItems", Type.EmptyTypes);
            var nodes = relic ? AccessTools.DeclaredMethod(category, "LoadRelicNodes",
                [typeof(IEnumerable<RelicModel>), typeof(HashSet<RelicModel>), typeof(HashSet<RelicModel>)]) : populate;
            var navigation = AccessTools.DeclaredPropertyGetter(typeof(NControllerManager), "IsUsingDirectionalNavigation");
            var tween = AccessTools.DeclaredMethod(screen, "TweenAfterLoading");
            MethodInfo[] methods = [load, move, clear, close, focus, populate, nodes, navigation, tween,
                tween == null ? null : AccessTools.AsyncMoveNext(tween) as MethodInfo, AccessTools.DeclaredMethod(screen, nameof(NSubmenu.OnSubmenuOpened)),
                AccessTools.DeclaredMethod(screen, "OnSubmenuShown"), grid,
                AccessTools.DeclaredMethod(category, "Clear" + kind), AccessTools.DeclaredMethod(entry, "Create"),
                AccessTools.DeclaredMethod(entry, "_Ready"), AccessTools.DeclaredMethod(category, "_Ready")];
            if (methods.Any(Modified) || load.ReturnType != typeof(Task) || populate.ReturnType != typeof(void) ||
                JobConstructor(relic, category, populate) == null ||
                AccessTools.DeclaredField(screen, "_screenContents")?.FieldType != typeof(NScrollableContainer) ||
                AccessTools.DeclaredField(category, relic ? "_relicsContainer" : "_potionContainer")?.FieldType != typeof(GridContainer)) return;

            _directional ??= navigation.CreateDelegate<Func<NControllerManager, bool>>();
            if (relic)
            {
                _pressed = AccessTools.DeclaredMethod(category, "OnRelicEntryPressed", [entry]);
                methods = [.. methods, _pressed, AccessTools.DeclaredMethod(category, "LoadSubcategory"),
                    AccessTools.DeclaredMethod(screen, nameof(NRelicCollection.AddRelics))];
                if (methods.Any(Modified)) return;
                _clearRelics = clear.CreateDelegate<Action<NRelicCollection>>();
                _loadRelics = populate.CreateDelegate<Action<NRelicCollectionCategory, RelicRarity, NRelicCollection, LocString,
                    HashSet<RelicModel>, UnlockState, HashSet<RelicModel>>>();
                _relicRows = grid.CreateDelegate<Func<NRelicCollectionCategory, List<IReadOnlyList<Control>>>>();
                harmony.Patch(nodes, prefix: Patch(nameof(CollectRelics)));
            }
            else
            {
                _clearPotions = clear.CreateDelegate<Action<NPotionLab>>();
                _potionRows = grid.CreateDelegate<Func<NPotionLabCategory, List<IReadOnlyList<Control>>>>();
                harmony.Patch(nodes, transpiler: Patch(nameof(DeferPotionLoop)));
                _loadPotions = populate.CreateDelegate<Action<NPotionLabCategory, PotionRarity, LocString,
                    HashSet<PotionModel>, UnlockState, HashSet<PotionModel>, PotionRarity?>>();
            }
            harmony.Patch(close, prefix: Patch(nameof(Closing)));
            harmony.Patch(focus, prefix: Patch(nameof(CanFocus)));
            harmony.Patch(move, transpiler: Patch(nameof(Schedule)));
            if (relic) _relicMethods = methods;
            else _potionMethods = methods;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Using original {kind} collection loader: {error}");
        }
    }

    private static HarmonyMethod Patch(string name) => new(typeof(CollectionListPatches), name);

    private static ConstructorInfo JobConstructor(bool relic, Type category, MethodInfo populate) =>
        (relic ? typeof(RelicJob) : typeof(PotionJob)).GetConstructor([category, .. populate.GetParameters().Select(p => p.ParameterType)]);

    // Only replace the three kinds of calls on the initial path. The page local
    // never crosses the state machine's await; the returned Task owns it instead.
    private static IEnumerable<CodeInstruction> Schedule(IEnumerable<CodeInstruction> instructions, MethodBase original, ILGenerator generator)
    {
        var code = instructions.ToList();
        var self = AccessTools.DeclaredField(original.DeclaringType, "<>4__this");
        var screen = self?.FieldType;
        bool relic = screen == typeof(NRelicCollection);
        if (!relic && screen != typeof(NPotionLab)) return code;
        var category = relic ? typeof(NRelicCollectionCategory) : typeof(NPotionLabCategory);
        var populate = AccessTools.DeclaredMethod(category, relic ? "LoadRelics" : "LoadPotions");
        var grid = AccessTools.DeclaredMethod(category, "GetGridItems");
        var wait = AccessTools.DeclaredMethod(typeof(NodeUtil), nameof(NodeUtil.AwaitProcessFrame));
        var job = JobConstructor(relic, category, populate);
        int count = relic ? 7 : 4;
        int first = code.FindIndex(i => i.Calls(populate));
        int end = code.FindIndex(i => i.Calls(wait));
        if (job == null || grid.ReturnType != typeof(List<IReadOnlyList<Control>>) || wait.ReturnType != typeof(Task<float>) ||
            first < 0 || end <= first || code.FindLastIndex(i => i.Calls(wait)) != end ||
            code.Count(i => i.Calls(populate)) != count || code.Count(i => i.Calls(grid)) != count ||
            code.FindLastIndex(i => i.Calls(populate)) >= code.FindIndex(i => i.Calls(grid)) || code.FindLastIndex(i => i.Calls(grid)) >= end)
            return code;

        var page = generator.DeclareLocal(typeof(Page));
        for (int i = end; i >= first; i--)
        {
            var call = code[i];
            bool enqueue = call.Calls(populate);
            if (!enqueue && !call.Calls(grid) && i != end) continue;
            if (call.labels.Count != 0 || call.blocks.Count != 0) throw new InvalidOperationException("Unexpected collection branch");
            code[i] = CodeInstruction.Call(typeof(CollectionListPatches), enqueue ? nameof(Enqueue) : i == end ? nameof(Build) : nameof(Rows));
            code.Insert(i, new CodeInstruction(OpCodes.Ldloc, page));
            if (enqueue) code.Insert(i, new CodeInstruction(OpCodes.Newobj, job));
        }
        code.InsertRange(first, [new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, self), new(OpCodes.Dup),
            new(OpCodes.Ldfld, AccessTools.DeclaredField(screen, "_screenContents")),
            CodeInstruction.Call(typeof(CollectionListPatches), nameof(Begin)), new(OpCodes.Stloc, page)]);
        return code;
    }

    private interface IJob { void Populate(); }

    private sealed class RelicJob(NRelicCollectionCategory category, RelicRarity rarity, NRelicCollection screen, LocString header,
        HashSet<RelicModel> seen, UnlockState unlocks, HashSet<RelicModel> available) : IJob
    {
        public void Populate() => _loadRelics(category, rarity, screen, header, seen, unlocks, available);
    }

    private sealed class PotionJob(NPotionLabCategory category, PotionRarity rarity, LocString header, HashSet<PotionModel> seen,
        UnlockState unlocks, HashSet<PotionModel> available, PotionRarity? extra) : IJob
    {
        public void Populate() => _loadPotions(category, rarity, header, seen, unlocks, available, extra);
    }

    private static Page Begin(NSubmenu screen, NScrollableContainer contents)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return null;
        var methods = screen is NRelicCollection ? _relicMethods : _potionMethods;
        if (Pages.TryGetValue(screen, out var old))
        {
            old.Close();
            if (screen is NRelicCollection relics) _clearRelics(relics);
            else _clearPotions((NPotionLab)screen);
        }
        if (methods == null || methods.Any(Modified) || screen.GetType() != methods[0].DeclaringType ||
            !screen.IsNodeReady() || !GodotObject.IsInstanceValid(contents) || !contents.IsNodeReady() ||
            contents.GetParent() != screen || NControllerManager.Instance == null) return null;

        bool relic = screen is NRelicCollection;
        var root = contents.GetNodeOrNull(relic ? "Content/Relics" : "Content/PotionsContainer");
        int count = relic ? 7 : 4;
        if (root is not VBoxContainer || root.GetChildCount() != count) return null;
        for (int i = 0; i < count; i++)
        {
            var category = root.GetChild(i);
            if (category.GetType() != (relic ? typeof(NRelicCollectionCategory) : typeof(NPotionLabCategory)) ||
                category.GetNodeOrNull(relic ? "MarginContainer/RelicsContainer" : "MarginContainer/PotionsContainer") is not GridContainer grid)
                return null;
            // Only a just-closed menu can still have entries at this point. A
            // populated custom grid must retain the game's own clear/load path.
            for (int child = grid.GetChildCount() - 1; child >= 0; --child)
                if (!grid.GetChild(child).IsQueuedForDeletion()) return null;
        }
        return new Page(screen, contents);
    }

    private static void Enqueue(IJob job, Page page)
    {
        if (page == null) job.Populate();
        else page.Jobs.Add(job);
    }

    private static List<IReadOnlyList<Control>> Rows(VBoxContainer category, Page page) => page != null ? NoRows :
        category is NRelicCollectionCategory relic ? _relicRows(relic) : _potionRows((NPotionLabCategory)category);

    private static Task<float> Build(Node screen, CancellationToken token, Page page) =>
        page == null ? screen.AwaitProcessFrame(token) : page.Populate(token);

    private static bool CanFocus(NSubmenu __instance) => !Pages.TryGetValue(__instance, out var page) ||
        (page.Ready && __instance.IsVisibleInTree());

    private static void Closing(NSubmenu __instance)
    {
        if (Pages.TryGetValue(__instance, out var page)) page.Close();
    }

    // The original categories still choose, sort, label and register their models,
    // including upgraded starters, ancient subgroups and secondary potion rarity.
    private static bool CollectRelics(NRelicCollectionCategory __instance, IEnumerable<RelicModel> __0, HashSet<RelicModel> __1,
        HashSet<RelicModel> __2, GridContainer ____relicsContainer)
    {
        var page = _collecting;
        if (page == null || !page.Contents.IsAncestorOf(____relicsContainer)) return true;
        var pressed = Callable.From(_pressed.CreateDelegate<Action<NRelicCollectionEntry>>(__instance));
        page.Add(____relicsContainer, RelicEntries(____relicsContainer, __0, __1, __2, pressed));
        return false;
    }

    private static IEnumerable<Control> RelicEntries(GridContainer grid, IEnumerable<RelicModel> models, HashSet<RelicModel> seen,
        HashSet<RelicModel> unlocked, Callable pressed)
    {
        foreach (var model in models)
        {
            var entry = NRelicCollectionEntry.Create(model, Visibility(model, seen, unlocked));
            grid.AddChildSafely(entry);
            entry.Connect(NClickableControl.SignalName.Released, pressed);
            yield return entry;
        }
    }

    // Potions have no separate node factory loop method. Interpose on just the
    // ordered enumerable, immediately before the stock foreach takes its enumerator.
    private static IEnumerable<CodeInstruction> DeferPotionLoop(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        static bool Ordered(CodeInstruction i) => i.operand is MethodInfo m && m.DeclaringType == typeof(Enumerable) &&
            m.Name == nameof(Enumerable.Concat) && m.ReturnType == typeof(IEnumerable<PotionModel>);
        int at = code.FindIndex(Ordered);
        if (at < 0 || at != code.FindLastIndex(Ordered) || at + 1 >= code.Count ||
            code[at + 1].operand is not MethodInfo { Name: "GetEnumerator" })
            throw new InvalidOperationException("Unrecognized potion category loop");
        code.InsertRange(at + 1, [new(OpCodes.Ldarg_0),
            new(OpCodes.Ldfld, AccessTools.DeclaredField(typeof(NPotionLabCategory), "_potionContainer")),
            new(OpCodes.Ldarg_3), new(OpCodes.Ldarg_S, (byte)5), CodeInstruction.Call(typeof(CollectionListPatches), nameof(CollectPotions))]);
        return code;
    }

    private static IEnumerable<PotionModel> CollectPotions(IEnumerable<PotionModel> models, GridContainer grid,
        HashSet<PotionModel> seen, HashSet<PotionModel> unlocked)
    {
        var page = _collecting;
        if (page == null || !page.Contents.IsAncestorOf(grid)) return models;
        page.Add(grid, PotionEntries(grid, models, seen, unlocked));
        return Array.Empty<PotionModel>();
    }

    private static IEnumerable<Control> PotionEntries(GridContainer grid, IEnumerable<PotionModel> models,
        HashSet<PotionModel> seen, HashSet<PotionModel> unlocked)
    {
        foreach (var model in models)
        {
            var entry = NLabPotionHolder.Create(model.ToMutable(), Visibility(model, seen, unlocked));
            grid.AddChildSafely(entry);
            yield return entry;
        }
    }

    private static ModelVisibility Visibility<T>(T model, HashSet<T> seen, HashSet<T> unlocked) =>
        !unlocked.Contains(model) ? ModelVisibility.Locked : seen.Contains(model) ? ModelVisibility.Visible : ModelVisibility.NotSeen;

    private sealed class Page(NSubmenu screen, NScrollableContainer contents)
    {
        internal readonly List<IJob> Jobs = new(7);
        internal NScrollableContainer Contents => contents;
        private string Phase => screen is NRelicCollection ? "relic_collection.load" : "potion_lab.load";
        internal bool Ready { get; private set; }
        private readonly List<GridContainer> _grids = new();
        private readonly List<IEnumerable<Control>> _batches = new();
        private readonly Control.MouseBehaviorRecursiveEnum _mouse = contents.MouseBehaviorRecursive;
        private readonly Control.FocusBehaviorRecursiveEnum _focus = contents.FocusBehaviorRecursive;
        private NControllerManager _controller;
        private bool _closed;

        internal void Add(GridContainer grid, IEnumerable<Control> entries)
        {
            _grids.Add(grid);
            _batches.Add(entries);
        }

        internal async Task<float> Populate(CancellationToken token)
        {
            Pages.Add(screen, this);
            try
            {
                screen.TreeExiting += Close;
                // Transparent controls are still clickable. Keep the back button
                // live, but block interaction with partially populated grids.
                contents.MouseBehaviorRecursive = Control.MouseBehaviorRecursiveEnum.Disabled;
                contents.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
                // Flush queued frees from a same-frame pop/push of a cached menu.
                await RunEntryCollection.WaitForDraw();
                Check(token);
                using var slices = Slices(token).GetEnumerator();
                while (true)
                {
                    // The game probes cover the enclosing MoveNext only. Never
                    // charge a frame wait or a previous slice to this scope.
                    using (FrameTrace.Measure(Phase))
                        if (!slices.MoveNext()) break;
                    await RunEntryCollection.WaitForDraw();
                    Check(token);
                }
                float delta = await screen.AwaitProcessFrame(token);
                Check(token);
                if (_grids.Count != 0)
                {
                    _controller = NControllerManager.Instance;
                    _controller.ControllerDetected += OnDirectional;
                    OnDirectional();
                }
                RestoreInput();
                Ready = true;
                return delta;
            }
            finally
            {
                if (!Ready) Close();
            }
        }

        private IEnumerable<bool> Slices(CancellationToken token)
        {
            long start = Stopwatch.GetTimestamp();
            foreach (var job in Jobs)
            {
                var previous = _collecting;
                _collecting = this;
                try { job.Populate(); }
                finally { _collecting = previous; }
                Check(token);
                if (Stopwatch.GetTimestamp() - start >= Slice)
                {
                    yield return true;
                    start = Stopwatch.GetTimestamp();
                }
                foreach (var batch in _batches)
                {
                    foreach (var entry in batch)
                    {
                        if (_closed) throw new OperationCanceledException();
                        if (Stopwatch.GetTimestamp() - start < Slice) continue;
                        yield return true;
                        start = Stopwatch.GetTimestamp();
                    }
                }
                _batches.Clear();
            }
            Jobs.Clear();
            // Navigation may have changed during a yield. For an already
            // active controller, budget the graph along with the entries.
            if (!_directional(NControllerManager.Instance)) yield break;
            foreach (var row in ConnectRows(_grids))
            {
                if (Stopwatch.GetTimestamp() - start < Slice) continue;
                yield return true;
                start = Stopwatch.GetTimestamp();
            }
            _grids.Clear();
        }

        private void Check(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_closed || !screen.IsValid() || !screen.IsInsideTree() || !contents.IsValid() || !contents.IsInsideTree())
                throw new OperationCanceledException();
        }

        private void RestoreInput()
        {
            if (!GodotObject.IsInstanceValid(contents)) return;
            contents.MouseBehaviorRecursive = _mouse;
            contents.FocusBehaviorRecursive = _focus;
        }

        internal void Close()
        {
            if (_closed) return;
            _closed = true;
            Pages.Remove(screen);
            if (GodotObject.IsInstanceValid(screen)) screen.TreeExiting -= Close;
            if (!Ready) RestoreInput();
            DetachController();
        }

        private void DetachController()
        {
            if (GodotObject.IsInstanceValid(_controller)) _controller.ControllerDetected -= OnDirectional;
            _controller = null;
        }

        // Both controller and keyboard-only navigation raise ControllerDetected.
        // The switching input is consumed by the game, so the next move must see
        // a complete graph. Pointer-only visits never request any NodePaths.
        private void OnDirectional()
        {
            if (_closed || _controller == null || !_directional(_controller)) return;
            DetachController();
            using var trace = FrameTrace.Measure(Phase);
            using var rows = ConnectRows(_grids).GetEnumerator();
            while (rows.MoveNext()) { }
            _grids.Clear();
        }
    }

    private static IEnumerable<int> ConnectRows(List<GridContainer> grids)
    {
        var rows = new List<(int Start, int Count)>();
        var cells = new List<(Control Node, NodePath Path)>();
        try
        {
            foreach (var grid in grids)
            {
                int count = grid.GetChildCount(), columns = grid.Columns;
                cells.EnsureCapacity(cells.Count + count);
                for (int i = 0; i < count; i++)
                {
                    if (i % columns == 0) rows.Add((cells.Count, Math.Min(count - i, columns)));
                    var control = grid.GetChild<Control>(i);
                    cells.Add((control, control.GetPath()));
                    if ((i + 1) % columns == 0 || i + 1 == count) yield return rows.Count;
                }
            }
            for (int i = 0; i < rows.Count; i++)
            {
                var (start, width) = rows[i];
                var above = rows[Math.Max(0, i - 1)];
                var below = rows[Math.Min(rows.Count - 1, i + 1)];
                for (int j = 0; j < width; j++)
                {
                    var node = cells[start + j].Node;
                    node.FocusNeighborLeft = cells[start + (j + width - 1) % width].Path;
                    node.FocusNeighborRight = cells[start + (j + 1) % width].Path;
                    node.FocusNeighborTop = cells[above.Start + Math.Min(j, above.Count - 1)].Path;
                    node.FocusNeighborBottom = cells[below.Start + Math.Min(j, below.Count - 1)].Path;
                }
                yield return i;
            }
        }
        finally
        {
            foreach (var cell in cells) cell.Path.Dispose();
        }
    }
#endif
}
