using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace STS2Mobile.Patches;

// These scenes draw fixed-size art outside their Control rectangles. Keep the
// original aspect framing, then cover the logical viewport, not the Android surface.
internal static class BackdropLayoutPatches
{
    private static readonly ConditionalWeakTable<Control, Layout> Layouts = new();

    private sealed class Layout
    {
        internal readonly Vector2 Offset;
        internal float Scale;
        internal bool Adjusted;

        internal Layout(Control layer)
        {
            Offset = new Vector2(layer.OffsetLeft, layer.OffsetTop);
            Scale = layer.Scale.X;
        }
    }

    internal static void Apply(Harmony harmony)
    {
        // Neither menu nor character selection calls its resize handler on entry.
        foreach (var type in new[] { typeof(NMainMenuBg), typeof(NCharacterSelectScreenBg) })
        {
            PatchHelper.Patch(harmony, type, "_Ready", postfix: PatchHelper.Method(typeof(BackdropLayoutPatches), nameof(Ready)));
            PatchHelper.Patch(harmony, type, "OnWindowChange", postfix: PatchHelper.Method(typeof(BackdropLayoutPatches), nameof(Resized)));
        }
        // Ancient backgrounds reset position, pivot and scale on every resize, including Ready.
        PatchHelper.Patch(harmony, typeof(NAncientBgContainer), "OnWindowChange",
            postfix: PatchHelper.Method(typeof(BackdropLayoutPatches), nameof(AncientResized)));
    }

    private static void Ready(Control __instance) => FitBackdrop(__instance, false);
    private static void Resized(Control __instance) => FitBackdrop(__instance, true);

    private static void FitBackdrop(Control owner, bool resized)
    {
        if (!owner.IsInsideTree()) return;
        bool menu = owner is NMainMenuBg;
        var layer = menu ? owner.GetNodeOrNull<Control>("BgContainer") : owner;
        if (layer == null) return;

        var view = owner.GetViewportRect().Size;
        if (view.X <= 0 || view.Y <= 0) return;
        var layout = Layouts.GetValue(layer, static node => new Layout(node));
        // The stock window callback writes a fresh scale but leaves our offsets intact.
        if (resized) layout.Scale = layer.Scale.X;
        var native = layout.Scale;
        bool animated = !menu && layer.AnchorLeft == 0f;
        var anchor = animated ? Vector2.Zero : view * 0.5f;
        var window = owner.GetWindow();
        if (window.ContentScaleFactor >= 1f || view.X < view.Y)
        {
            if (layout.Adjusted)
            {
                layer.Position = anchor + layout.Offset;
                layout.Adjusted = false;
            }
            // Retain the existing tall-screen menu correction in Auto mode.
            if (menu && window.ContentScaleAspect == Window.ContentScaleAspectEnum.Expand && view.X >= view.Y)
                layer.Scale = Vector2.One * Mathf.Max(native, view.Y / 1200f);
            return;
        }

        layout.Adjusted = true;
        float zoom = BackgroundZoom(view, window.ContentScaleFactor);
        var origin = anchor + (layout.Offset + layer.PivotOffset * (1f - native)) * zoom;
        Rect2 art;
        if (menu)
        {
            // The menu Spine layers extend left and above BgContainer; its pivot
            // is not the center of the painted region.
            art = new Rect2(-320, -165, 2560, 1180);
        }
        else if (animated)
        {
            // Every portrait (including random swaps) is centered in AnimatedBg.
            // Undo the extra anchor travel before magnifying the whole composition.
            origin -= view * (0.5f * native * (zoom - 1f));
            art = new Rect2(layer.Size * 0.5f - new Vector2(1140, 540), new Vector2(2340, 1080));
        }
        else
        {
            art = new Rect2(Vector2.Zero, layer.Size);
        }
        Cover(layer, view, art, origin, native * zoom);
    }

    private static void AncientResized(NAncientBgContainer __instance)
    {
        if (!__instance.IsInsideTree()) return;
        var view = __instance.Size;
        float factor = __instance.GetWindow().ContentScaleFactor;
        if (factor >= 1f || view.X < view.Y || view.Y <= 0) return;

        // Children (including the Spine-only scene) use fixed coordinates from
        // the top left. Opposite the portraits, only the pivot tracks the center.
        float zoom = BackgroundZoom(view, factor);
        float native = __instance.Scale.X;
        var origin = __instance.Position * zoom + __instance.PivotOffset * (1f - native);
        Cover(__instance, view, new Rect2(-320, -35, 2560, 1200), origin, native * zoom);
    }

    // Don't cancel an intentional UI enlargement when both scales are in use.
    private static float BackgroundZoom(Vector2 view, float factor) =>
        Mathf.Clamp(Mathf.Min(view.X / 1680f, view.Y / 1080f), 1f, 1f / factor);

    private static void Cover(Control layer, Vector2 view, Rect2 art, Vector2 origin, float scale)
    {
        // Enlarge uniformly about the art center. Move only as far as necessary
        // to cover both edges on each axis; never move the surrounding UI.
        float cover = Mathf.Max(scale, Mathf.Max(view.X / art.Size.X, view.Y / art.Size.Y));
        var corner = origin + art.GetCenter() * scale - art.Size * (cover * 0.5f);
        var min = (view - art.Size * cover).Min(Vector2.Zero);
        corner = corner.Clamp(min, Vector2.Zero);
        layer.Scale = Vector2.One * cover;
        layer.Position = corner - art.Position * cover - layer.PivotOffset * (1f - cover);
    }
}
