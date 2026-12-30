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
        var layout = typeof(NAncientBgContainer).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Events.NAncientEventLayout");
        if (layout != null)
            PatchHelper.Patch(harmony, layout, "InitializeVisuals",
                postfix: PatchHelper.Method(typeof(BackdropLayoutPatches), nameof(AncientMounted)));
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

    // The container runs Ready before the event instantiates its art. Check the
    // mounted picture even if that first direct resize call missed the detour.
    private static void AncientMounted(Node __instance) => CheckAncient(__instance, 0);

    private static void CheckAncient(Node layout, ulong mountedId)
    {
        if (!layout.IsInsideTree() || layout.GetWindow().ContentScaleFactor >= 1f ||
            layout.GetNodeOrNull<NAncientBgContainer>("%AncientBgContainer") is not { } layer ||
            layer.GetChildCount() != 1 || layer.GetChild(0) is not Control scene ||
            (mountedId != 0 && scene.GetInstanceId() != mountedId)) return;

        var view = layer.GetViewportRect().Size;
        if (view.X <= view.Y || view.Y <= 0 || !view.IsEqualApprox(layer.Size) ||
            layer.GetParent() != layout || layer.GetType() != typeof(NAncientBgContainer) ||
            layout is not Control host || !host.GetGlobalTransform().IsEqualApprox(Transform2D.Identity) ||
            scene.TopLevel || !scene.GetTransform().IsEqualApprox(Transform2D.Identity) ||
            scene.GetNodeOrNull<TextureRect>("TextureRect") is not { } art || art.Owner != scene ||
            !StockAncientArt(scene, art)) return;

        // A later initializer can restore the stock framing after our postfix.
        // Recheck once before drawing, retaining neither the room nor its art.
        if (mountedId == 0)
        {
            ulong layoutId = layout.GetInstanceId(), sceneId = scene.GetInstanceId();
            RenderingServer.Singleton.Connect(RenderingServer.SignalName.FramePreDraw, Callable.From(() =>
            {
                if (GodotObject.InstanceFromId(layoutId) is Node current) CheckAncient(current, sceneId);
            }), (uint)GodotObject.ConnectFlags.OneShot);
        }

        var bounds = art.GetGlobalRect();
        if (bounds.Position.X <= 0 && bounds.Position.Y <= 0 && bounds.End.X >= view.X && bounds.End.Y >= view.Y) return;
        if (!StockAncientFraming(layer, view)) return;
        AncientResized(layer);
        PatchHelper.Log($"Ancient backdrop recovered at {(mountedId == 0 ? "mount" : "pre-draw")}: {scene.SceneFilePath}, view={view}, art={bounds} -> {art.GetGlobalRect()}");
    }

    private static bool StockAncientFraming(Control layer, Vector2 view)
    {
        if (layer.Rotation != 0 || !layer.PivotOffset.IsEqualApprox(view * 0.5f)) return false;
        float ratio = Mathf.Clamp(view.X / view.Y, 1.3333f, 2.3333f);
        bool narrow = ratio < 1.7777f;
        float weight = narrow ? Mathf.InverseLerp(1.3333f, 1.7777f, ratio) : Mathf.InverseLerp(1.7777f, 2.3333f, ratio);
        var normal = new Vector2(0, 40);
        var position = narrow ? new Vector2(-140, 110).Lerp(normal, weight) : normal.Lerp(new Vector2(330, 40), weight);
        float scale = narrow ? Mathf.Lerp(1f, 0.89f, weight) : Mathf.Lerp(0.89f, 1f, weight);
        return layer.Position.IsEqualApprox(position) && layer.Scale.IsEqualApprox(Vector2.One * scale);
    }

    private static bool StockAncientArt(Control scene, TextureRect art)
    {
        if (!art.Visible || art.TopLevel || art.Rotation != 0 || art.Scale != Vector2.One || art.Texture is not { } texture) return false;
        const string scenes = "res://scenes/events/background_scenes/";
        const string images = "res://images/ancients/";
        string path = texture.ResourcePath;
        var bounds = scene.SceneFilePath switch
        {
            scenes + "neow.tscn" when path == "res://animations/backgrounds/neow_room/neow_bg.png" => new Rect2(-330, -49, 2582, 1221),
            scenes + "orobas.tscn" when path == images + "orobas_placeholder.png" => new Rect2(-330, -49, 2582, 1221),
            scenes + "darv.tscn" when path == images + "darv_placeholder.png" => new Rect2(-329, -49, 2582, 1221),
            scenes + "nonupeipe.tscn" when path == images + "nonupeipe_placeholder.png" => new Rect2(-332, -39, 2582, 1220),
            scenes + "pael.tscn" when path == images + "pael_placeholder.png" => new Rect2(-332, -39, 2582, 1221),
            scenes + "tanx.tscn" when path == images + "tanx_placeholder.png" => new Rect2(-331, -39, 2582, 1221),
            scenes + "vakuu.tscn" when path == images + "vakuu_placeholder.png" || path == images + "vakuu_angry.png" => new Rect2(-332, -41, 2582, 1221),
            _ => default, // No measurable base texture in the Spine-only scene.
        };
        if (!bounds.HasArea() || art.GetRect() != bounds) return false;
        using var sceneScript = scene.GetScript();
        using var artScript = art.GetScript();
        return sceneScript.VariantType == Variant.Type.Nil && artScript.VariantType == Variant.Type.Nil &&
            PowerSavingBackgrounds.IsStock(scene.SceneFilePath) &&
            (texture is CompressedTexture2D imported
                ? PowerSavingBackgrounds.IsStock(path + ".import") && PowerSavingBackgrounds.IsStock(imported.LoadPath)
                : texture is ImageTexture && PowerSavingBackgrounds.IsStock(path));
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
