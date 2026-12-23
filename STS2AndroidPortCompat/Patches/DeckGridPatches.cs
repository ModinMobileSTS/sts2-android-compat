#if STS2_TARGET_1110 || STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace STS2Mobile.Patches;

internal static partial class LibraryGridPatches
{
    private static bool _deckSplit;
    private static Harmony _deckOwner;
    private static MethodBase[] _deckMethods;
    private static Action<NCardGrid> _deckInit;
    private static AccessTools.FieldRef<NCardGrid, int> _windowStart;
    private static AccessTools.FieldRef<NCardGrid, List<CardModel>> _cards;
    private static AccessTools.FieldRef<NCardGrid, bool> _changing;
    private static readonly ConditionalWeakTable<NCardGrid, DeckPage> Decks = new();
    [ThreadStatic] private static NDeckCardSelectScreen _opening;
    [ThreadStatic] private static DeckPage _deckStep;

    private static void InstallDeck(Harmony harmony, MethodInfo init, MethodInfo change, MethodInfo allocate)
    {
        try
        {
            var screen = typeof(NDeckCardSelectScreen);
            var grid = typeof(NCardGrid);
            var holder = typeof(NGridCardHolder);
            var ready = AccessTools.DeclaredMethod(screen, "_Ready");
            var focus = AccessTools.DeclaredPropertyGetter(screen, "DefaultFocusedControl");
            var fromTop = AccessTools.DeclaredPropertyGetter(screen, "FocusedControlFromTopBar");
            var lookup = AccessTools.DeclaredMethod(grid, "GetCardHolder", [typeof(CardModel)]);
            var displayed = AccessTools.DeclaredPropertyGetter(grid, "CurrentlyDisplayedCardHolders");
            var topRow = AccessTools.DeclaredMethod(grid, "GetTopRowOfCardNodes", Type.EmptyTypes);
            _deckMethods = [ready, init, change, AccessTools.AsyncMoveNext(change), allocate, focus, fromTop, lookup, displayed, topRow,
                AccessTools.DeclaredMethod(grid, "UpdateGridPositions", [typeof(int)]),
                AccessTools.DeclaredMethod(screen, "Create"), AccessTools.DeclaredMethod(screen, "OnCardClicked"),
                AccessTools.DeclaredMethod(typeof(NCardGridSelectionScreen), "ConnectSignalsAndInitGrid"),
                AccessTools.DeclaredMethod(grid, "SetCards"), AccessTools.DeclaredMethod(grid, "ClearGrid"),
                AccessTools.DeclaredMethod(grid, "UpdateGridNavigation"), AccessTools.DeclaredMethod(grid, "_ExitTree"),
                AccessTools.DeclaredMethod(holder, "Create"), AccessTools.DeclaredMethod(holder, "_Ready"),
                AccessTools.DeclaredMethod(holder, "_ExitTree"), AccessTools.DeclaredMethod(holder, "UpdateCardModel"),
                AccessTools.DeclaredMethod(holder, "SetIsPreviewingUpgrade"), AccessTools.DeclaredMethod(typeof(NCard), "Create"),
                AccessTools.DeclaredMethod(typeof(NCard), "_Ready"), AccessTools.DeclaredMethod(typeof(NCard), "UpdateVisuals")];
            if (_deckMethods.Any(m => !CardSelectionPolicy.Clean(m, harmony))) return;
            _cards = AccessTools.FieldRefAccess<NCardGrid, List<CardModel>>("_cards");
            _changing = AccessTools.FieldRefAccess<NCardGrid, bool>("_cardsAnimatingOutForSetCards");
            _windowStart = AccessTools.FieldRefAccess<NCardGrid, int>("_slidingWindowCardIndex");
            var patch = typeof(LibraryGridPatches);
            harmony.Patch(lookup, prefix: new HarmonyMethod(patch, nameof(BeforeLookup)));
            harmony.Patch(displayed, prefix: new HarmonyMethod(patch, nameof(BeforeEnumeration)));
            harmony.Patch(topRow, prefix: new HarmonyMethod(patch, nameof(BeforeEnumeration)));
            harmony.Patch(focus, prefix: new HarmonyMethod(patch, nameof(CanFocusDeck)));
            harmony.Patch(fromTop, prefix: new HarmonyMethod(patch, nameof(CanFocusDeck)));
            harmony.Patch(init, prefix: new HarmonyMethod(patch, nameof(BeginDeck)),
                finalizer: new HarmonyMethod(patch, nameof(EndDeck)));
            _deckInit = init.CreateDelegate<Action<NCardGrid>>();
            harmony.Patch(ready, prefix: new HarmonyMethod(patch, nameof(EnterDeck)),
                finalizer: new HarmonyMethod(patch, nameof(LeaveDeck)));
            _deckOwner = harmony;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Deck selection scheduling unavailable: {error.Message}");
        }
    }

    // Consumers (including overlay mods) can synchronously inspect the complete
    // window after Ready. Finish through the original loop before such a read.
    // Highlighting an already published card in response to a tap need not wait.
    private static void BeforeLookup(NCardGrid __instance, CardModel __0)
    {
        if (_deckStep != null || !Decks.TryGetValue(__instance, out var page)) return;
        foreach (var row in _rows(__instance))
            foreach (var holder in row)
                if (ReferenceEquals(holder.CardModel, __0)) return;
        page.CompleteForRead();
    }

    private static void BeforeEnumeration(NCardGrid __instance)
    {
        if (_deckStep == null && Decks.TryGetValue(__instance, out var page)) page.CompleteForRead();
    }

    // Only the synchronous first SetCards made by this screen's Ready is
    // eligible. In particular, later calls from other consumers stay synchronous.
    private static void EnterDeck(NDeckCardSelectScreen __instance, out NDeckCardSelectScreen __state)
    {
        __state = _opening;
        _opening = __instance;
    }

    private static void LeaveDeck(NDeckCardSelectScreen __state) => _opening = __state;

    // The game's context manager releases focus when the screen returns null,
    // just as in its confirmation overlay. Do not GrabFocus on a disabled row.
    private static bool CanFocusDeck(NCardGrid ____grid) => ____grid == null || !Decks.TryGetValue(____grid, out _);

    private static void BeginDeck(NCardGrid __instance, out DeckPage __state)
    {
        __state = null;
        if (_deckStep != null || __instance.GetType() != typeof(NCardGrid)) return;
        // A new InitGrid owns cleanup of all published rows. Do not let a
        // pending slice put old cards back after SetCards, ClearGrid or resize.
        if (Decks.TryGetValue(__instance, out var pending))
        {
            pending.Close();
            return;
        }
        var screen = _opening;
        if (screen == null || !_deckSplit || _deckOwner == null || !CardSelectionPolicy.Solo() ||
            NControllerManager.Instance?.IsUsingDirectionalNavigation == true ||
            __instance.GetParent() != screen || __instance.IsShowingUpgrades || _rows(__instance).Count != 0 ||
            screen.SceneFilePath != "res://scenes/screens/card_selection/deck_card_select_screen.tscn" ||
            __instance.SceneFilePath != "res://scenes/cards/card_grid.tscn") return;
        _opening = null;
        var scroll = _scroll(__instance);
        var cards = _cards(__instance);
        if (cards.Count < 2 || scroll?.GetType() != typeof(Control) || !scroll.IsNodeReady() ||
            scroll.GetParent() != __instance || scroll.GetChildCount() != 0 || !scroll.Visible ||
            scroll.MouseBehaviorRecursive != Control.MouseBehaviorRecursiveEnum.Inherited ||
            scroll.FocusBehaviorRecursive != Control.FocusBehaviorRecursiveEnum.Inherited) return;
        foreach (var method in _deckMethods)
            if (!CardSelectionPolicy.Clean(method, _deckOwner)) return;
        // No lazy card pool queries; a modded entry anywhere in a deck retains
        // the stock synchronous contract, even if it starts below the viewport.
        foreach (var card in cards)
            if (!CardSelectionPolicy.Stock(card)) return;
        int columns = _columns(__instance);
        if (columns <= 0) return;
        __state = _deckStep = new DeckPage(__instance, screen, scroll, columns);
    }

    private static void EndDeck(DeckPage __state, Exception __exception)
    {
        if (__state == null || __state != _deckStep) return;
        _deckStep = null;
        if (__exception != null) __state.FreeUnpublished();
        else if (__state.More) TaskHelper.RunSafely(__state.Fill());
    }

    // Preserve the original inner loop. Reuse the last (already published)
    // list and start j at its length; only a fresh row needs _cardRows.Add.
    private static void SplitColumns(List<CodeInstruction> code, ILGenerator generator, int start, int publish)
    {
        var patch = typeof(LibraryGridPatches);
        var published = generator.DefineLabel();
        code[publish + 1].labels.Add(published);
        code.InsertRange(publish - 3, [new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[publish - 3]),
            CodeInstruction.Call(patch, nameof(ResumedRow)), new CodeInstruction(OpCodes.Brtrue, published)]);
        code.InsertRange(publish - 4, [new CodeInstruction(OpCodes.Ldarg_0), CodeInstruction.Call(patch, nameof(ColumnLimit))]);
        code[start + 7] = new CodeInstruction(OpCodes.Ldarg_0);
        code.Insert(start + 8, CodeInstruction.Call(patch, nameof(StartColumn)));
        var existing = generator.DefineLabel();
        code[start + 6].labels.Add(existing);
        code.InsertRange(start + 5, [new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[start + 5]),
            CodeInstruction.Call(patch, nameof(ResumeRow)), new CodeInstruction(OpCodes.Dup),
            new CodeInstruction(OpCodes.Brtrue, existing), new CodeInstruction(OpCodes.Pop)]);
    }

    private static List<NGridCardHolder> ResumeRow(NCardGrid grid) =>
        _deckStep?.Grid == grid ? _deckStep.Window.ResumeRow(_rows(grid)) : null;

    private static bool SkipNavigation(NCardGrid grid) => _deckStep?.Grid == grid && _deckStep.SkipNavigation();

    private static int StartColumn(NCardGrid grid) => _deckStep?.Grid == grid ? _deckStep.Window.Column : 0;
    private static bool ResumedRow(NCardGrid grid) => StartColumn(grid) != 0;
    private static int ColumnLimit(int columns, NCardGrid grid) => _deckStep?.Grid == grid
        ? _deckStep.Window.ColumnLimit(_deckStep.Row.Count, Stopwatch.GetTimestamp()) : columns;

    internal struct DeckWindow(int columns, float refresh)
    {
        // About one quarter of a frame, bounded on displays reporting no rate.
        internal readonly long Budget = (long)(Stopwatch.Frequency * Math.Clamp(0.24 / (refresh > 0 ? refresh : 60), 0.0015, 0.004));
        internal int First, Column;
        private long _deadline;
        private bool _paused;

        internal void Start(int first, long now, bool synchronous = false)
        {
            First = first;
            _deadline = synchronous ? long.MaxValue : now + Budget;
            _paused = false;
        }

        internal List<NGridCardHolder> ResumeRow(List<List<NGridCardHolder>> rows)
        {
            Column = rows.Count != 0 && rows[^1].Count < columns ? rows[^1].Count : 0;
            return Column == 0 ? null : rows[^1];
        }

        internal int ColumnLimit(int count, long now)
        {
            // Even an expensive first card must make progress. Test only at
            // the stock loop back-edge after AddChild, visuals and preview.
            _paused = count > Column && now >= _deadline;
            return _paused ? 0 : columns;
        }

        internal readonly int RowLimit(int rows) => _paused ? 0 : rows - First / columns;
        internal readonly int Cursor(int rows, int tail) => (rows - 1) * columns + tail;
        internal readonly bool More(int rows, int tail, int visibleRows, int cards) =>
            rows < visibleRows || tail < columns && Cursor(rows, tail) < cards;
    }

    private sealed class DeckPage
    {
        internal readonly NCardGrid Grid;
        internal DeckWindow Window;
        internal List<NGridCardHolder> Row;
        internal bool More;
        private readonly NDeckCardSelectScreen _screen;
        private readonly Control _contents;
        private readonly int _width;
        private bool _closed;

        internal DeckPage(NCardGrid grid, NDeckCardSelectScreen screen, Control contents, int columns)
        {
            Grid = grid;
            _screen = screen;
            _contents = contents;
            _width = columns;
            Window = new(columns, DisplayServer.ScreenGetRefreshRate(DisplayServer.WindowGetCurrentScreen()));
            Window.Start(0, Stopwatch.GetTimestamp());
        }

        internal bool SkipNavigation()
        {
            var rows = _rows(Grid);
            More = Window.More(rows.Count, Row.Count, _rowCount(Grid), _cards(Grid).Count);
            if (More) return true;
            // The original positioner already ran. A pending downward scroll
            // may now move the window; that path links its own final graph.
            if (_contents.Position.Y >= 0f || rows[0][0].GlobalPosition.Y >= 0f) return false;
            _allocate(Grid);
            return _windowStart(Grid) != 0;
        }

        internal void FreeUnpublished()
        {
            if (_closed || Row == null || !GodotObject.IsInstanceValid(Grid)) return;
            var rows = _rows(Grid);
            if (rows.Count != 0 && rows[^1] == Row) return;
            foreach (var holder in Row)
                if (GodotObject.IsInstanceValid(holder) && holder.GetParent() == _contents)
                    holder.QueueFreeSafely();
        }

        internal void Close()
        {
            if (_closed) return;
            _closed = true;
            Decks.Remove(Grid);
            if (GodotObject.IsInstanceValid(Grid)) Grid.TreeExiting -= Close;
            if (!GodotObject.IsInstanceValid(_contents)) return;
            _contents.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Inherited;
        }

        internal void CompleteForRead()
        {
            if (_closed || !More || _changing(Grid) || !Grid.IsInsideTree() || Grid.IsQueuedForDeletion()) return;
            try { Continue(true); }
            finally { Close(); }
        }

        private void Continue(bool synchronous)
        {
            if (!_deckSplit || _resize(Grid) || _columns(Grid) != _width || !CardSelectionPolicy.Solo() ||
                !CardSelectionPolicy.Clean(_deckInit.Method, _deckOwner))
            {
                _deckInit(Grid); // owner of the replacement grid also owns cleanup
                return;
            }
            Window.Start(Window.Cursor(_rows(Grid).Count, Row.Count), Stopwatch.GetTimestamp(), synchronous);
            _deckStep = this;
            try { _deckInit(Grid); }
            finally
            {
                _deckStep = null;
                FreeUnpublished();
            }
        }

        internal async Task Fill()
        {
            Decks.Add(Grid, this);
            try
            {
                Grid.TreeExiting += Close;
                // Already-painted cards accept taps immediately. Only directional
                // focus and sliding the window require a complete navigation graph.
                _contents.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
                do
                {
                    var draw = Engine.GetFramesDrawn();
                    do { await RunEntryCollection.WaitForDraw(); }
                    while (!_closed && draw == Engine.GetFramesDrawn());
                    if (_closed || !GodotObject.IsInstanceValid(Grid) || !Grid.IsInsideTree() || Grid.IsQueuedForDeletion() ||
                        !GodotObject.IsInstanceValid(_screen) || _screen.IsQueuedForDeletion() || Grid.GetParent() != _screen) return;
                    if (_changing(Grid)) continue; // SetCards is awaiting its caller's task.
                    Continue(NControllerManager.Instance?.IsUsingDirectionalNavigation == true);
                    if (_closed) return;
                } while (More);

                Close();
                // A keyboard/controller takeover during a yield had no target.
                // Restore it only for the active screen, without stealing focus.
                if (NControllerManager.Instance?.IsUsingDirectionalNavigation == true && Grid.IsVisibleInTree() &&
                    ActiveScreenContext.Instance.IsCurrent(_screen) && Grid.GetViewport().GuiGetFocusOwner() == null)
                    ActiveScreenContext.Instance.FocusOnDefaultControl();
            }
            finally { Close(); }
        }
    }
}
#endif
