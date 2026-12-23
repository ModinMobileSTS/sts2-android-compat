#if STS2_TARGET_1110 || STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace STS2Mobile.Patches;

// Only installed when recording. Time actual calls, not an entire await or the
// animation. In particular the stock reward screen deliberately blocks taps for 350 ms.
internal static class CardSelectionTrace
{
    private static WeakReference<Control> _view;
    private static AccessTools.FieldRef<NCardHolder, bool> _clickable;
    private static AccessTools.FieldRef<NCardRewardSelectionScreen, Control> _row;
    private static AccessTools.FieldRef<NCardGridSelectionScreen, NCardGrid> _grid;
    private static ulong _opened;
    private static bool _partial, _visible;
    [ThreadStatic] internal static bool Painting;

    internal static void Install(Harmony harmony)
    {
        var reward = typeof(NCardRewardSelectionScreen);
        var deck = typeof(NDeckCardSelectScreen);
        if (PerformanceGameBuild.Series(deck.Assembly) < 111) return;
        _clickable = AccessTools.FieldRefAccess<NCardHolder, bool>("_isClickable");
        _row = AccessTools.FieldRefAccess<NCardRewardSelectionScreen, Control>("_cardRow");
        _grid = AccessTools.FieldRefAccess<NCardGridSelectionScreen, NCardGrid>("_grid");
        var probes = typeof(CardSelectionTrace);
        foreach (var screen in new[] { reward, deck })
        {
            var ready = AccessTools.DeclaredMethod(screen, "_Ready");
            if (CardSelectionPolicy.Clean(ready, harmony))
                harmony.Patch(ready, prefix: new HarmonyMethod(probes, nameof(Opened)));
        }
        foreach (var method in new[] { AccessTools.DeclaredMethod(reward, "RefreshOptions"),
            AccessTools.DeclaredMethod(typeof(NCardGrid), "InitGrid", Type.EmptyTypes) })
            if (CardSelectionPolicy.Clean(method, harmony))
                harmony.Patch(method, transpiler: new HarmonyMethod(probes, nameof(ObserveCalls)));
    }

    private static void Opened(Control __instance)
    {
        if (!FrameTrace.Active) return;
        _view = new(__instance);
        _opened = Godot.Time.GetTicksUsec();
        _partial = _visible = false;
    }

    internal static void FirstRow(Node grid)
    {
        if (_view != null && _view.TryGetTarget(out var owner) && grid.GetParent() == owner) _partial = true;
    }

    internal static void Interactive(Node grid)
    {
        if (_partial && _view.TryGetTarget(out var owner) && grid.GetParent() == owner) _partial = false;
    }

    internal static void Reset()
    {
        _view = null;
        _partial = false;
    }

    internal static void BeforeDraw(string screen, int mask)
    {
        if (_view == null) return;
        if (!_view.TryGetTarget(out var owner) || !GodotObject.IsInstanceValid(owner) ||
            owner.IsQueuedForDeletion() || !owner.IsInsideTree()) { Reset(); return; }
        if (mask != 1 || screen != owner.GetType().Name || !owner.IsVisibleInTree() || _visible && _partial) return;
        NGridCardHolder first = null;
        if (owner is NDeckCardSelectScreen deck)
        {
            if (_grid(deck) is not { } grid || !grid.IsVisibleInTree()) return;
            first = grid.CurrentlyDisplayedCardHolders.FirstOrDefault();
        }
        else if (owner is NCardRewardSelectionScreen reward && _row(reward) is { } row && row.GetChildCount() > 0)
            first = row.GetChild(0) as NGridCardHolder;
        if (!GodotObject.IsInstanceValid(first) || first.IsQueuedForDeletion() || !first.IsVisibleInTree() ||
            !GodotObject.IsInstanceValid(first.CardNode) || !first.CardNode.IsVisibleInTree()) return;
        bool interactive = !_partial && _clickable(first);
        if (_visible && !interactive) return;
        long elapsed = (long)(Godot.Time.GetTicksUsec() - _opened);
        FrameTrace.Selection(_visible ? -1 : elapsed, interactive ? elapsed : -1);
        _visible = true;
        if (interactive) Reset();
    }

    // Wrap only calls inside the two hot loops. Global probes on NCard.UpdateVisuals
    // or GodotTreeExtensions would also perturb combat and reapply other mods' IL.
    private static IEnumerable<CodeInstruction> ObserveCalls(IEnumerable<CodeInstruction> instructions)
    {
        var add = AccessTools.DeclaredMethod(typeof(GodotTreeExtensions), "AddChildSafely", [typeof(Node), typeof(Node)]);
        var paint = AccessTools.DeclaredMethod(typeof(NCard), "UpdateVisuals", [typeof(PileType), typeof(CardPreviewMode)]);
        foreach (var instruction in instructions)
        {
            if (add?.ReturnType == typeof(void) && add.IsStatic && instruction.Calls(add))
                instruction.operand = AccessTools.DeclaredMethod(typeof(CardSelectionTrace), nameof(Attach));
            else if (paint?.ReturnType == typeof(void) && !paint.IsStatic && instruction.Calls(paint))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.DeclaredMethod(typeof(CardSelectionTrace), nameof(Paint));
            }
            yield return instruction;
        }
    }

    private static void Attach(Node parent, Node child)
    {
        using var trace = FrameTrace.Measure("cards.attach_tree");
        parent.AddChildSafely(child);
    }

    private static void Paint(NCard card, PileType pile, CardPreviewMode preview)
    {
        using var trace = FrameTrace.Measure("cards.update_visuals");
        bool previous = Painting;
        Painting = true;
        try { card.UpdateVisuals(pile, preview); }
        finally { Painting = previous; }
    }
}
#endif
