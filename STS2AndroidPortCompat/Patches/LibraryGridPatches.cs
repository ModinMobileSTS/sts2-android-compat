using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
#endif

namespace STS2Mobile.Patches;

internal static partial class LibraryGridPatches
{
    internal static void Install(Harmony harmony)
    {
#if STS2_TARGET_1130 || STS2_TARGET_1110
        if (_installed || _deckOwner != null || PerformanceGameBuild.Series(typeof(NCardGrid).Assembly) < 111) return;
        try
        {
            var grid = typeof(NCardGrid);
            var library = typeof(NCardLibraryGrid);
            var screen = typeof(NCardLibrary);
            var init = AccessTools.DeclaredMethod(grid, "InitGrid", Type.EmptyTypes);
            var change = AccessTools.DeclaredMethod(grid, "InitGrid", [typeof(Task)]);
            var refresh = AccessTools.DeclaredMethod(library, "InitGrid", Type.EmptyTypes);
            var enter = AccessTools.DeclaredMethod(grid, "AnimateIn");
            var leave = AccessTools.DeclaredMethod(grid, "AnimateOut");
            var allocate = AccessTools.DeclaredMethod(grid, "AllocateCardHolders");
            var display = AccessTools.DeclaredMethod(library, "DisplayCards");
            var opened = AccessTools.DeclaredMethod(screen, "OnSubmenuOpened");
            var closed = AccessTools.DeclaredMethod(screen, "OnSubmenuClosed");
            bool Modified(MethodBase method) => method == null || Harmony.GetPatchInfo(method)?.Owners.Any(id => id != harmony.Id) == true;
            if (Modified(init) || Modified(change) || Modified(AccessTools.AsyncMoveNext(change)) ||
                Modified(enter) || Modified(AccessTools.AsyncMoveNext(enter)) || Modified(leave) || Modified(allocate) ||
                Modified(AccessTools.DeclaredMethod(grid, "_ExitTree")) ||
                Modified(AccessTools.DeclaredMethod(grid, "SetCards")) || Modified(AccessTools.DeclaredMethod(grid, "ClearGrid")) ||
                Modified(AccessTools.DeclaredMethod(typeof(NGridCardHolder), "_ExitTree")) ||
                Modified(AccessTools.DeclaredMethod(typeof(NGridCardHolder), "Create")) || Modified(AccessTools.DeclaredMethod(typeof(NCard), "Create"))) return;

            bool libraryAvailable = !Modified(refresh) && !Modified(display) && !Modified(opened) && !Modified(closed);
            _rows = AccessTools.FieldRefAccess<NCardGrid, List<List<NGridCardHolder>>>("_cardRows");
            _scroll = AccessTools.FieldRefAccess<NCardGrid, Control>("_scrollContainer");
            _resize = AccessTools.FieldRefAccess<NCardGrid, bool>("_needsReinit");
            _columns = AccessTools.DeclaredPropertyGetter(grid, "Columns").CreateDelegate<Func<NCardGrid, int>>();
            _rowCount = AccessTools.DeclaredPropertyGetter(grid, "DisplayedRows").CreateDelegate<Func<NCardGrid, int>>();
            var patch = typeof(LibraryGridPatches);
            harmony.Patch(init, transpiler: new HarmonyMethod(patch, nameof(SplitRows)));
            if (!_split) return;
            _allocate = allocate.CreateDelegate<Action<NCardGrid>>();
            harmony.Patch(allocate, prefix: new HarmonyMethod(patch, nameof(CanRecycle)));
            if (_deckSplit) InstallDeck(harmony, init, change, allocate);
            if (!libraryAvailable) return;
            var holderExit = AccessTools.DeclaredMethod(typeof(NGridCardHolder), "_ExitTree");
            harmony.Patch(holderExit, transpiler: new HarmonyMethod(patch, nameof(RecycleCardCall)));
            // Gate the scheduling call before any synchronous trace prefix. The
            // actual call for each row still goes through that traced method.
            harmony.Patch(refresh, prefix: new HarmonyMethod(patch, nameof(Initialize)) { priority = Priority.First },
                transpiler: new HarmonyMethod(patch, nameof(RowStats)));
            if (!_stats) return;
            harmony.Patch(enter, prefix: new HarmonyMethod(patch, nameof(AnimateIn)));
            harmony.Patch(leave, prefix: new HarmonyMethod(patch, nameof(AnimateOut)));
            harmony.Patch(display, prefix: new HarmonyMethod(patch, nameof(CanDisplay)));
            harmony.Patch(closed, prefix: new HarmonyMethod(patch, nameof(Close)));
            harmony.Patch(opened, prefix: new HarmonyMethod(patch, nameof(Open)));
            _init = refresh.CreateDelegate<Action<NCardLibraryGrid>>();
            _animate = enter.CreateDelegate<Func<NCardGrid, Task>>();
            _installed = true;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Library grid scheduling unavailable: {error.Message}");
        }
#endif
    }

#if STS2_TARGET_1130 || STS2_TARGET_1110
    private static bool _installed, _split, _stats;
    private static AccessTools.FieldRef<NCardGrid, List<List<NGridCardHolder>>> _rows;
    private static AccessTools.FieldRef<NCardGrid, Control> _scroll;
    private static AccessTools.FieldRef<NCardGrid, bool> _resize;
    private static Func<NCardGrid, int> _columns, _rowCount;
    private static Action<NCardLibraryGrid> _init;
    private static Func<NCardGrid, Task> _animate;
    private static Action<NCardGrid> _allocate;
    private static readonly ConditionalWeakTable<NCardLibraryGrid, Page> Pages = new();
    [ThreadStatic] private static Page _step;

    private static void Open(NCardLibrary __instance, NCardLibraryGrid ____grid)
    {
        if (!_installed || !_split || !_stats || ____grid?.GetType() != typeof(NCardLibraryGrid) ||
            ____grid.GetParent() != __instance || !_scroll(____grid).IsNodeReady()) return;
        var page = Pages.GetValue(____grid, static grid => new Page(grid));
        page.Open = true;
    }

    private static void Close(NCardLibraryGrid ____grid, CancellationTokenSource ____displayCardsShortDelayCancelToken,
        ref Control ____lastHoveredControl)
    {
        if (!Pages.TryGetValue(____grid, out var page)) return;
        page.Close();
        ____displayCardsShortDelayCancelToken?.Cancel();
        if (____lastHoveredControl is NGridCardHolder) ____lastHoveredControl = null;
        // Leave ClearGrid and its outgoing tween intact. Removing the published
        // holders invokes NGridCardHolder._ExitTree, the sole owner of NCard's return.
    }

    // DisplayCards may resume from Task.Yield after the cached submenu was popped.
    private static bool CanDisplay(NCardLibraryGrid __instance) => !Pages.TryGetValue(__instance, out var page) || page.Open;

    private static bool Initialize(NCardLibraryGrid __instance)
    {
        if (!Pages.TryGetValue(__instance, out var page) || OS.GetThreadCallerId() != OS.GetMainThreadId()) return true;
        if (_step == page && page.Entering)
        {
            page.Entering = false;
            return true;
        }
        page.Stop();
        if (!page.Alive) return false;
        if (!__instance.VisibleCards.Any() || !_split || !_stats)
        {
            page.Partial = false;
            page.Reveal();
            return true;
        }
        if (!page.Open || __instance.IsAnimatingOut) return false;
        page.Start();
        return false;
    }

    private static void AnimateOut(NCardGrid __instance)
    {
        // Search starts its outgoing tween *before* the debounced SetCards.
        if (__instance is NCardLibraryGrid grid && Pages.TryGetValue(grid, out var page)) page.Stop();
    }

    private static bool AnimateIn(NCardGrid __instance, ref Task __result)
    {
        if (__instance is not NCardLibraryGrid grid || !Pages.TryGetValue(grid, out var page) || !page.Building) return true;
        page.Animate = true;
        __result = page.Pending;
        return false;
    }

    // The stock recycler indexes a second row and assumes a complete window.
    // Continue to process drag, wheel and scrollbar input while the window fills.
    private static bool CanRecycle(NCardGrid __instance) => __instance is NCardLibraryGrid grid
        ? !Pages.TryGetValue(grid, out var page) || !page.Partial
        : !Decks.TryGetValue(__instance, out var deck) || !deck.More;

    private sealed class Page
    {
        internal readonly NCardLibraryGrid Grid;
        internal readonly List<List<NGridCardHolder>> Stats = new(1);
        internal bool Open, Building, Animate, Partial, Entering;
        internal Task Pending;
        internal int First;
        private int _generation;
        private int _draw = -1;
        private bool _hidden;

        internal Page(NCardLibraryGrid grid)
        {
            Grid = grid;
            grid.TreeExiting += Close;
        }

        internal bool Alive => GodotObject.IsInstanceValid(Grid) && Grid.IsInsideTree() && !Grid.IsQueuedForDeletion();

        internal void Close()
        {
            Open = false;
            Stop();
            Reveal();
        }

        internal void Stop()
        {
            _generation++;
            Building = Animate = false;
            Pending = null;
        }

        internal void Reveal()
        {
            if (!_hidden) return;
            _hidden = false;
            _scroll(Grid).Visible = true;
        }

        internal void Start()
        {
            _resize(Grid) = false;
            Building = Partial = true;
            int generation = _generation;
            var task = Fill(generation, _columns(Grid));
            if (task.IsCompletedSuccessfully) return;
            if (generation == _generation) Pending = task;
            TaskHelper.RunSafely(task);
        }

        private async Task Fill(int generation, int columns)
        {
            try
            {
                First = 0;
                do
                {
                    while (_draw == Engine.GetFramesDrawn())
                    {
                        await RunEntryCollection.WaitForDraw();
                        if (generation != _generation || !Alive || _resize(Grid)) return;
                    }
                    _draw = Engine.GetFramesDrawn();
                    var previous = _step;
                    _step = this;
                    Entering = true;
                    try { _init(Grid); }
                    finally
                    {
                        Entering = false;
                        _step = previous;
                        // UpdateVisuals can fail after AddChild but before the
                        // stock loop publishes this list. Only those orphans
                        // need explicit removal; published rows belong to Grid.
                        if (Stats.Count != 0)
                        {
                            var row = Stats[0];
                            Stats.Clear();
                            var rows = _rows(Grid);
                            if (rows.Count == 0 || rows[^1] != row)
                                foreach (var holder in row)
                                    if (GodotObject.IsInstanceValid(holder) && holder.GetParent() == _scroll(Grid))
                                        holder.QueueFreeSafely();
                        }
                    }
                    if (generation != _generation || !Alive) return;
                    int built = _rows(Grid).Count;
                    if (built >= _rowCount(Grid)) break;
                    First = built * columns;
                    // Keep partial rows out of hit testing until the original
                    // navigation links and staggered entrance can run together.
                    if (_scroll(Grid).Visible)
                    {
                        _hidden = true;
                        _scroll(Grid).Visible = false;
                    }
                } while (true);

                Building = Partial = false;
                Reveal();
                if (_scroll(Grid).Position.Y != 0f) _allocate(Grid);
                if (Animate) await _animate(Grid);
            }
            finally
            {
                if (generation == _generation)
                {
                    Building = false;
                    Pending = null;
                    if (Alive) Reveal();
                }
            }
        }
    }

    // Keep vanilla's exact factories, signal bindings, upgrade handling, and
    // AddChild/Ready stack. On continuation only, enter AFTER the cleanup loop
    // and seed the card cursor. Even a short deck row is published before yielding.
    private static IEnumerable<CodeInstruction> SplitRows(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        _split = _deckSplit = false;
        var code = instructions.ToList();
        var type = typeof(NCardGrid);
        var focus = AccessTools.DeclaredField(type, "_lastFocusedHolder");
        var cards = AccessTools.DeclaredField(type, "_cards");
        var count = AccessTools.DeclaredPropertyGetter(type, "DisplayedRows");
        var rows = typeof(List<List<NGridCardHolder>>);
        var add = rows.GetMethod("Add");
        // 111–114 go straight from _cardRows.Clear() to the card count.
        // 115 also clears the last focused holder before it can be rented again.
        var clearRows = rows.GetMethod("Clear");
        int clear = code.FindIndex(i => i.Calls(clearRows));
        if (clear < 2 || clear + 8 >= code.Count || !code[clear - 2].IsLdarg(0) ||
            !code[clear - 1].LoadsField(AccessTools.DeclaredField(type, "_cardRows")) || focus?.FieldType != typeof(NCardHolder)) return code;
        bool resetsFocus = code[clear + 1].IsLdarg(0) && code[clear + 2].opcode == OpCodes.Ldnull && code[clear + 3].StoresField(focus);
        int start = clear + (resetsFocus ? 8 : 5);
        int end = code.FindIndex(i => i.Calls(count));
        int publish = code.FindIndex(i => i.Calls(add));
        var position = AccessTools.DeclaredMethod(type, "UpdateGridPositions");
        var resize = AccessTools.DeclaredField(type, "_needsReinit");
        int layout = code.FindIndex(i => i.Calls(position)) - 2;
        int reset = code.FindIndex(i => i.StoresField(resize)) - 2;
        if (end + 2 >= code.Count || publish <= start + 6 || end <= publish ||
            !code[start - 4].IsLdarg(0) || !code[start - 3].LoadsField(cards) ||
            !code[start - 2].Calls(AccessTools.DeclaredPropertyGetter(cards.FieldType, "Count")) || code[start - 1].opcode != OpCodes.Brfalse ||
            !code[start].LoadsConstant(0) || !code[start + 2].LoadsConstant(0) ||
            code[start + 5].opcode != OpCodes.Newobj || code[start + 5].operand is not ConstructorInfo row ||
            row.DeclaringType != typeof(List<NGridCardHolder>) ||
            code[end + 1].opcode != OpCodes.Blt || code[start - 1].operand is not System.Reflection.Emit.Label size ||
            !code[end + 2].labels.Contains(size) || layout <= end || reset != layout + 5 ||
            !code[layout + 4].Calls(AccessTools.DeclaredMethod(type, "UpdateGridNavigation")) ||
            code.FindLastIndex(i => i.Calls(add)) != publish || code.FindLastIndex(i => i.Calls(count)) != end) return code;

        // Decks can also stop at the next column test. Require the stock
        // column initializer, back-edge and row publication, independently
        // of the less restrictive library shape.
        _deckSplit = code[start + 7].LoadsConstant(0) && code[publish - 5].Calls(AccessTools.DeclaredPropertyGetter(type, "Columns")) &&
            code[publish - 4].opcode == OpCodes.Blt && code[publish - 3].IsLdarg(0) &&
            code[publish - 2].LoadsField(AccessTools.DeclaredField(type, "_cardRows")) &&
            code[publish - 1].IsLdloc() && code[publish + 1].IsLdloc() && code[layout + 3].IsLdarg(0) &&
            code[end + 1].operand is System.Reflection.Emit.Label next && code[start + 5].labels.Contains(next);

        // Publish the full scroll extent at once, but compute GetPath focus
        // neighbors only once, when all the rows are present.
        var finish = generator.DefineLabel();
        code[reset].labels.Add(finish);
        if (_deckSplit)
            code.InsertRange(layout + 3, [new CodeInstruction(OpCodes.Ldarg_0),
                CodeInstruction.Call(typeof(LibraryGridPatches), nameof(SkipNavigation)), new CodeInstruction(OpCodes.Brtrue, finish)]);
        code.InsertRange(layout, [new CodeInstruction(OpCodes.Ldarg_0), CodeInstruction.Call(typeof(LibraryGridPatches), nameof(Incomplete)),
            new CodeInstruction(OpCodes.Brtrue, finish)]);
        var resume = generator.DefineLabel();
        code.InsertRange(end + 1, [new CodeInstruction(OpCodes.Ldarg_0), CodeInstruction.Call(typeof(LibraryGridPatches), nameof(Limit))]);
        var storeRow = code[start + 6];
        if (_deckSplit) SplitColumns(code, generator, start, publish);
        int track = code.IndexOf(storeRow, start + 6);
        code.InsertRange(track, [new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(code[track]), new CodeInstruction(OpCodes.Ldarg_0),
            CodeInstruction.Call(typeof(LibraryGridPatches), nameof(TrackRow))]);
        code[start] = new CodeInstruction(OpCodes.Ldarg_0).WithLabels(resume);
        code.Insert(start + 1, CodeInstruction.Call(typeof(LibraryGridPatches), nameof(Cursor)));
        if (!resetsFocus)
        {
            // DefaultFocusedControl otherwise returns a stale, now recycled holder.
            // Only reset library grids, and only on the initial cleanup pass.
            var skip = generator.DefineLabel();
            code[clear + 1].labels.Add(skip);
            code.InsertRange(clear + 1, [new(OpCodes.Ldarg_0), new(OpCodes.Isinst, typeof(NCardLibraryGrid)),
                new(OpCodes.Brfalse, skip), new(OpCodes.Ldarg_0), new(OpCodes.Ldnull), new(OpCodes.Stfld, focus)]);
        }
        code.InsertRange(0, [new CodeInstruction(OpCodes.Ldarg_0), CodeInstruction.Call(typeof(LibraryGridPatches), nameof(Appending)),
            new CodeInstruction(OpCodes.Brtrue, resume)]);
        foreach (var instruction in code)
        {
            if (instruction.operand is MethodInfo method && method.Name == "QueueFreeSafely" &&
                method.DeclaringType?.Name == "GodotTreeExtensions")
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.DeclaredMethod(typeof(LibraryGridPatches), nameof(RecycleGridHolder));
            }
        }
        _split = true;
        return code;
    }

    private static IEnumerable<CodeInstruction> RecycleCardCall(IEnumerable<CodeInstruction> instructions)
    {
        var recycle = AccessTools.DeclaredMethod(typeof(LibraryGridPatches), nameof(RecycleCard));
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.Name == "QueueFreeSafely" &&
                method.DeclaringType?.Name == "GodotTreeExtensions")
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = recycle;
            }
            yield return instruction;
        }
    }

    private static void RecycleGridHolder(NGridCardHolder holder)
    {
        if (holder == null || !GodotObject.IsInstanceValid(holder)) return;
        if (_step == null) { holder.QueueFreeSafely(); return; }
        holder.GetParent()?.RemoveChild(holder);
        NodePool.Free(holder);
    }

    private static void RecycleCard(NCard card)
    {
        if (card == null || !GodotObject.IsInstanceValid(card)) return;
        if (_step == null) { card.QueueFreeSafely(); return; }
        card.GetParent()?.RemoveChild(card);
        NodePool.Free(card);
    }

    private static bool Incomplete(NCardGrid grid) => _step?.Grid == grid && _rows(grid).Count < _rowCount(grid);
    private static bool Appending(NCardGrid grid) => Cursor(grid) != 0;
    private static int Cursor(NCardGrid grid) => _deckStep?.Grid == grid ? _deckStep.Window.First : _step?.Grid == grid ? _step.First : 0;
    private static int Limit(int rows, NCardGrid grid) => _deckStep?.Grid == grid
        ? _deckStep.Window.RowLimit(rows) : _step?.Grid == grid ? 1 : rows;

    private static IEnumerable<CodeInstruction> RowStats(IEnumerable<CodeInstruction> instructions)
    {
        _stats = false;
        var code = instructions.ToList();
        if (code.Count < 5 || !code[1].Calls(AccessTools.DeclaredMethod(typeof(NCardGrid), "InitGrid", Type.EmptyTypes)) ||
            code[2].opcode != OpCodes.Ldarg_0 || !code[3].LoadsField(AccessTools.DeclaredField(typeof(NCardGrid), "_cardRows"))) return code;
        code[3] = CodeInstruction.Call(typeof(LibraryGridPatches), nameof(RowsToRefresh));
        _stats = true;
        return code;
    }

    private static void TrackRow(List<NGridCardHolder> row, NCardGrid grid)
    {
        if (_step?.Grid == grid) _step.Stats.Add(row);
        if (_deckStep?.Grid == grid) _deckStep.Row = row;
    }

    private static List<List<NGridCardHolder>> RowsToRefresh(NCardLibraryGrid grid) =>
        _step?.Grid == grid ? _step.Stats : _rows(grid);
#endif
}
