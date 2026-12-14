using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace STS2Mobile.Patches;

// View Upgrades is already anchored. Keep the neighboring controls and their
// animation targets in the same coordinate system instead of moving the tickbox.
internal static class CardViewLayoutPatches
{
    private static readonly ConditionalWeakTable<NInspectCardScreen, InspectLayout> Inspections = new();

    internal static void Apply(Harmony harmony)
    {
        PatchHelper.Patch(harmony, typeof(NBackButton), "OnWindowChange",
            postfix: PatchHelper.Method(typeof(CardViewLayoutPatches), nameof(BackButtonResized)));
        PatchHelper.Patch(harmony, typeof(NInspectCardScreen), "_Ready",
            postfix: PatchHelper.Method(typeof(CardViewLayoutPatches), nameof(InspectReady)));
        PatchHelper.Patch(harmony, typeof(NInspectCardScreen), "Open",
            prefix: PatchHelper.Method(typeof(CardViewLayoutPatches), nameof(InspectOpening)));
    }

    private static void BackButtonResized(NBackButton __instance, ref Vector2 ____showPos,
        ref Vector2 ____hidePos, Tween ____moveTween)
    {
        if (!__instance.IsInsideTree() || __instance.GetParent() is not Control parent) return;
        if (parent is not (NCardsViewScreen or NCardLibrary or NDeckUpgradeSelectScreen or NDeckTransformSelectScreen)
            && parent.GetParent() is not (NDeckUpgradeSelectScreen or NDeckTransformSelectScreen)) return;

        // Stock code just snapped to its new position, but a previous show/hide
        // tween can still write the old absolute endpoint on the next frame.
        ____moveTween?.Kill();
        float delta = parent.Size.Y - __instance.GetWindow().ContentScaleSize.Y;
        ____showPos.Y += delta;
        ____hidePos.Y += delta;
        __instance.Position = __instance.IsEnabled ? ____showPos : ____hidePos;
    }

    private static void InspectReady(NInspectCardScreen __instance) =>
        Inspections.GetValue(__instance, static screen => new InspectLayout(screen));

    private static void InspectOpening(NInspectCardScreen __instance)
    {
        // Closing can interrupt a slide, leaving a non-neutral card offset.
        if (Inspections.TryGetValue(__instance, out var layout)) layout.Align();
    }

    // NGame reuses one inspect screen. Its card/arrow tweens read positions
    // captured at Ready, even if the screen was hidden during the resize.
    private sealed class InspectLayout
    {
        private static readonly AccessTools.FieldRef<NInspectCardScreen, Vector2> CardPosition =
            AccessTools.FieldRefAccess<NInspectCardScreen, Vector2>("_cardPosition");
        private static readonly AccessTools.FieldRef<NInspectCardScreen, float> LeftX =
            AccessTools.FieldRefAccess<NInspectCardScreen, float>("_leftButtonX");
        private static readonly AccessTools.FieldRef<NInspectCardScreen, float> RightX =
            AccessTools.FieldRefAccess<NInspectCardScreen, float>("_rightButtonX");
        private static readonly AccessTools.FieldRef<NInspectCardScreen, Tween> Motion =
            AccessTools.FieldRefAccess<NInspectCardScreen, Tween>("_openTween");

        private readonly NInspectCardScreen _screen;
        private readonly Control _card, _left, _right;
        private readonly Vector2 _cardOffset;
        private readonly float _leftOffset, _rightOffset;
        private Tween _pending;

        internal InspectLayout(NInspectCardScreen screen)
        {
            _screen = screen;
            _card = screen.GetNode<Control>("Card");
            _left = screen.GetNode<Control>("LeftArrow");
            _right = screen.GetNode<Control>("RightArrow");
            var center = screen.Size * 0.5f;
            _cardOffset = CardPosition(screen) - center;
            _leftOffset = LeftX(screen) - center.X;
            _rightOffset = RightX(screen) - center.X;
            screen.Resized += Resize;
        }

        private void Resize()
        {
            var center = _screen.Size * 0.5f;
            CardPosition(_screen) = center + _cardOffset;
            LeftX(_screen) = center.X + _leftOffset;
            RightX(_screen) = center.X + _rightOffset;
            var tween = Motion(_screen);
            if (tween != null && tween != _pending && tween.IsRunning())
            {
                // Preserve the original fades and close callback. Only a tween
                // already in flight can override the anchors after this resize.
                _pending = tween;
                tween.Connect(Tween.SignalName.Finished, Callable.From(Align), (uint)GodotObject.ConnectFlags.OneShot);
            }
        }

        internal void Align()
        {
            _pending = null;
            if (!GodotObject.IsInstanceValid(_screen) || !_screen.IsInsideTree()) return;
            _card.Position = CardPosition(_screen);
            _left.Position = new Vector2(LeftX(_screen), _left.Position.Y);
            _right.Position = new Vector2(RightX(_screen), _right.Position.Y);
        }
    }
}
