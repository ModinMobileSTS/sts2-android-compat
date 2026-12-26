using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using RS = Godot.RenderingServer;

namespace STS2Mobile.Patches;

// The grid, deck and reward screens all put NCard directly under NGridCardHolder.
// Only PortraitCanvasGroup through Frame are contiguous. The shadow and ripple
// precede them; even the portrait border comes AFTER the live description.
internal static class PowerCardFaces
{
    private const string Card = "res://scenes/cards/card.tscn";
    private const string Grid = "res://scenes/cards/holders/grid_card_holder.tscn";
    private const string Atlases = "res://images/atlases/";
    private const int MaxPixels = 2 * 1024 * 1024; // 8 MiB RGBA8 across all screens.
    private static bool? _stock;
    private static ulong _submissionFrame = ulong.MaxValue;
    private static bool _modded;
    private static int _submitted, _pixels;
    internal static int Targets { get; private set; }

    private static class Names
    {
        internal static readonly StringName H = "h", S = "s", V = "v";
        internal static readonly NodePath Body = "CardContainer", Group = "PortraitCanvasGroup", Frame = "Frame";
    }

    internal static void Apply(Harmony harmony)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || !PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly)) return;
        // Pooled cards may enter a new holder without another Ready. Do not
        // intercept model setters, card creation or the grid's incremental fill.
        ShaderCompatibilityPatches.HookArt(harmony, "Nodes.Cards.NCard", "_EnterTree", typeof(PowerCardFaces), nameof(Enter), false, false);
    }

    internal static bool KnownScenes() => PowerSavingBackgrounds.IsStock(Grid) && PowerSavingBackgrounds.IsStock(Card) &&
        FileAccess.FileExists(Grid) && FileAccess.GetSha256(Grid) == "0c539694449908a75107485b70e7c5e537360debd2bc2176e191b4bbb1f430fd" &&
        FileAccess.FileExists(Card) && FileAccess.GetSha256(Card) is
            "a1fa62d21c0d8aa07304ad24739b0b28f4c220d1454ee3adb2a71ae2f342c745" or
            "5218075de814d350373d4cf2ff6f4643a37ba90029fa8385501a9f7b4e499a98" or
            "ca8f1cf93536b0d0d03daa7e9bd00073013316abcd158a82f6bfe4dc832b9cba" or
            "381dbf1764374be0fa2f9b65c445783100352155167d5062620d123efcdc5659";

    private static void Enter(Node __instance)
    {
        if (__instance is Control card && card.GetType() == typeof(NCard) && card.GetParent() is NGridCardHolder &&
            (_stock ??= KnownScenes())) Observe(card);
    }

    private static bool Native(GodotObject item)
    {
        using var script = item.GetScript();
        return script.VariantType == Variant.Type.Nil;
    }

    internal static void Observe(Control card)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || ModManager.IsRunningModded() || !card.IsInsideTree() ||
            card.GetParent() is not NGridCardHolder { SceneFilePath: Grid } holder || holder.GetType() != typeof(NGridCardHolder) ||
            card.SceneFilePath != Card || RS.GetCurrentRenderingMethod() is not ("gl_compatibility" or "mobile" or "forward_plus") ||
            card.GetNodeOrNull<Control>(Names.Body) is not { } body || body.Owner != card || !Native(body) ||
            body.GetNodeOrNull<CanvasGroup>(Names.Group) is not { } group || group.Owner != card || !Native(group) ||
            group.GetChildCount(true) != 2 || group.GetChild(0, true) is not TextureRect portrait || portrait.Name != "Portrait" ||
            group.GetChild(1, true) is not TextureRect ancient || ancient.Name != "AncientPortrait" || ancient.Owner != card ||
            body.GetNodeOrNull<TextureRect>(Names.Frame) is not { } frame || !Leaf(portrait) || !Leaf(frame) ||
            card.IsPhysicsInterpolatedAndEnabled()) return;

        var parents = new List<CanvasItem>(16);
        for (CanvasItem item = body; item != null; item = item.TopLevel ? null : item.GetParent() as CanvasItem)
        {
            if (parents.Count == 32 || item is CanvasGroup || item.YSortEnabled) return;
            parents.Add(item);
        }
        _ = new Face(holder, body, group, portrait, ancient, frame, parents);

        bool Leaf(TextureRect item) => item.Owner == card && Native(item) && item.GetChildCount(true) == 0;
    }

    private static bool Picture(Texture2D texture, bool frame)
    {
        if (texture is not AtlasTexture { Atlas: { } image } atlas || !Native(atlas) || !Native(image) ||
            atlas.Margin != default || !new Rect2(Vector2.Zero, image.GetSize()).Encloses(atlas.Region)) return false;
        string path = atlas.ResourcePath, sheet = image.ResourcePath;
        if (frame)
        {
            if (path is not (Atlases + "ui_atlas.sprites/card/card_frame_attack_s.tres" or
                Atlases + "ui_atlas.sprites/card/card_frame_skill_s.tres" or Atlases + "ui_atlas.sprites/card/card_frame_power_s.tres") ||
                sheet is not (Atlases + "ui_atlas.png" or Atlases + "ui_atlas_0.png" or Atlases + "ui_atlas_1.png") ||
                atlas.Region.Size != new Vector2(598, 844)) return false;
        }
        else if (!path.StartsWith(Atlases + "card_atlas.sprites/", StringComparison.Ordinal) ||
            !path.EndsWith(".tres", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\') ||
            sheet is not (Atlases + "card_atlas_0.png" or Atlases + "card_atlas_1.png" or Atlases + "card_atlas_2.png") ||
            atlas.Region.Size != new Vector2(250, 190)) return false;
        return PowerSavingBackgrounds.IsStock(path) && (image is CompressedTexture2D compressed
            ? PowerSavingBackgrounds.IsStock(sheet + ".import") && PowerSavingBackgrounds.IsStock(compressed.LoadPath)
            : image is ImageTexture && PowerSavingBackgrounds.IsStock(sheet));
    }

    private static bool Hsv(Shader shader) => Native(shader) && shader.ResourcePath switch
    {
        "res://shaders/hsv.gdshader" => PowerSavingBackgrounds.IsStock(shader.ResourcePath) &&
            ShaderCodeHash.Compute(shader.Code) == "097584114FE0E90B42F2C966062490775BD1DF77FBFF472E31E7F05571291F32",
        "res://shaders/mobile_compat/hsv_compat.gdshader" =>
            ShaderCodeHash.Compute(shader.Code) == "52EBBE9C396072DBD9F581797E9809A7A69016BED47C87F7E63E599BF6D982C8",
        _ => false
    };

    // ShaderMaterial.SetShaderParameter does not emit Changed.
    private static float Uniform(ShaderMaterial material, StringName name)
    {
        using var value = material.GetShaderParameter(name);
        return value.VariantType == Variant.Type.Float ? value.AsSingle() : float.NaN;
    }

    private sealed class Face
    {
        private readonly Control _holder, _body;
        private readonly CanvasGroup _group;
        private readonly TextureRect _portrait, _ancient, _frame;
        private readonly List<CanvasItem> _parents;
        private readonly Viewport _view;
        private readonly Rid _viewRid;
        private Texture2D _art, _rim, _artSheet, _rimSheet;
        private Shader _shader;
        private ShaderMaterial _material;
        private Vector3 _tint;
        private bool _dirty = true, _approved, _pending;
        private Transform2D _projection;
        private bool _stable;
        private Rid _target, _canvas, _first, _second, _quad;
        private CanvasItemMaterial _blend;
        private int _area;

        internal Face(Control holder, Control body, CanvasGroup group, TextureRect portrait, TextureRect ancient,
            TextureRect frame, List<CanvasItem> parents)
        {
            _holder = holder;
            _body = body;
            _group = group;
            _portrait = portrait;
            _ancient = ancient;
            _frame = frame;
            _parents = parents;
            _view = holder.GetViewport();
            _viewRid = _view.GetViewportRid();
            body.TreeExiting += Close;
            body.VisibilityChanged += Invalidate;
            body.ScriptChanged += Close;
            body.ChildOrderChanged += Invalidate;
            Watch(group);
            Watch(portrait);
            Watch(frame);
            RS.FramePreDraw += Draw;
        }

        private void Watch(CanvasItem item)
        {
            item.TreeExiting += Close;
            item.ScriptChanged += Close;
            item.ChildOrderChanged += Close;
            item.VisibilityChanged += Invalidate;
        }

        private void Unwatch(CanvasItem item)
        {
            item.TreeExiting -= Close;
            item.ScriptChanged -= Close;
            item.ChildOrderChanged -= Close;
            item.VisibilityChanged -= Invalidate;
        }

        private void Invalidate()
        {
            _stable = false;
            Release();
        }

        private void Changed()
        {
            _dirty = true;
            Invalidate();
        }

        private void Unbind()
        {
            if (_art != null) _art.Changed -= Changed;
            if (_rim != null) _rim.Changed -= Changed;
            if (_artSheet != null) _artSheet.Changed -= Changed;
            if (_rimSheet != null) _rimSheet.Changed -= Changed;
            if (_shader != null) _shader.Changed -= Changed;
        }

        private void Close()
        {
            RS.FramePreDraw -= Draw;
            _body.TreeExiting -= Close;
            _body.VisibilityChanged -= Invalidate;
            _body.ScriptChanged -= Close;
            _body.ChildOrderChanged -= Invalidate;
            Unwatch(_group);
            Unwatch(_portrait);
            Unwatch(_frame);
            Unbind();
            Release();
        }

        private bool Approved()
        {
            if (_frame.Material is not ShaderMaterial { Shader: { } shader, NextPass: null } material ||
                _portrait.Texture is not { } art || _frame.Texture is not { } rim) return false;
            if (_dirty || _material != material || _shader != shader || _art != art || _rim != rim)
            {
                Invalidate();
                Unbind();
                _material = material;
                _art = art;
                _rim = rim;
                _shader = shader;
                _art.Changed += Changed;
                _rim.Changed += Changed;
                _shader.Changed += Changed;
                _dirty = false;
                _approved = Native(material) && Hsv(shader) && Picture(art, false) && Picture(rim, true);
                // AtlasTexture only forwards changes from *nested atlases*, not
                // from the imported sheet (including an in-place image upload).
                _artSheet = _approved ? ((AtlasTexture)art).Atlas : null;
                _rimSheet = _approved ? ((AtlasTexture)rim).Atlas : null;
                if (_approved)
                {
                    _artSheet.Changed += Changed;
                    _rimSheet.Changed += Changed;
                }
            }
            if (!_approved) return false;
            var tint = new Vector3(Uniform(material, Names.H), Uniform(material, Names.S), Uniform(material, Names.V));
            if (!tint.IsFinite()) return false;
            if (_tint != tint)
            {
                _tint = tint;
                Invalidate();
            }
            return true;
        }

        private static bool Plain(CanvasItem item) => !item.TopLevel && !item.ShowBehindParent && item.ZAsRelative &&
            item.ZIndex == 0 && item.VisibilityLayer == 1 && !item.UseParentMaterial && item.ClipChildren == CanvasItem.ClipChildrenMode.Disabled &&
            item.Modulate == Colors.White && item.SelfModulate == Colors.White && !item.HasConnections(CanvasItem.SignalName.Draw) &&
            item.TextureFilter == CanvasItem.TextureFilterEnum.ParentNode && item.TextureRepeat == CanvasItem.TextureRepeatEnum.ParentNode;

        private static bool Still(TextureRect item, Vector2 position) => Plain(item) && !item.ClipContents &&
            !item.FlipH && !item.FlipV && item.StretchMode == TextureRect.StretchModeEnum.KeepAspectCentered &&
            item.GetTransform() == new Transform2D(0, position);

        private bool Eligible()
        {
            if (!_portrait.IsVisibleInTree() || !_frame.IsVisibleInTree() || _ancient.Visible || _group.Material != null ||
                _portrait.Material != null ||
                _view.GuiSnapControlsToPixels || _view.Snap2DTransformsToPixel || _view.Snap2DVerticesToPixel ||
                _view.UseHdr2D || _view.Msaa2D != Viewport.Msaa.Disabled ||
                _view.CanvasItemDefaultTextureFilter != Viewport.DefaultCanvasItemTextureFilter.Linear ||
                _view.CanvasItemDefaultTextureRepeat != Viewport.DefaultCanvasItemTextureRepeat.Disabled ||
                !Plain(_group) || _group.GetTransform() != Transform2D.Identity ||
                !Still(_portrait, new Vector2(-125, -168)) || !Still(_frame, new Vector2(-150, -211)) ||
                _portrait.Size != new Vector2(250, 190) || _frame.Size != new Vector2(300, 422)) return false;
            int start = _group.GetIndex(), end = _frame.GetIndex();
            if (end - start is not (4 or 5)) return false;
            // Older revisions include a fourth Ancient layer. Glow effects
            // inserted ahead of Highlight move both indices together.
            for (int i = start + 1; i < end; i++)
                if (_body.GetChild(i) is not TextureRect { Visible: false }) return false;
            foreach (var parent in _parents)
                if (parent.Modulate != Colors.White || parent.YSortEnabled || parent.TextureFilter != CanvasItem.TextureFilterEnum.ParentNode ||
                    parent.TextureRepeat != CanvasItem.TextureRepeatEnum.ParentNode) return false;
            return Approved();
        }

        private void Draw()
        {
            if (!_body.IsVisibleInTree() || !_portrait.Visible || !_frame.Visible || _holder.Scale != new Vector2(0.8f, 0.8f))
            {
                Invalidate();
                return;
            }
            var frame = Engine.GetProcessFrames();
            if (frame != _submissionFrame)
            {
                _submissionFrame = frame;
                _submitted = 0;
                _modded = ModManager.IsRunningModded();
            }
            if (_modded) { Close(); return; }
            var native = (Vector2I)(_view.GetVisibleRect().Size * _view.GetStretchTransform().Scale.Abs()).Round();
            var size = PowerSavingScenery.EffectiveSize(_viewRid, native);
            if (native.X < 2 || native.Y < 2 || size.X < 2 || size.Y < 2) { Invalidate(); return; }
            var projection = _body.GetViewportTransform() * _body.GetGlobalTransform();
            if (native != size) projection = projection.Scaled((Vector2)size / native);
            if (_projection != projection)
            {
                Invalidate();
                _projection = projection;
                return; // No validation or extra pass while scrolling.
            }
            if (!projection.IsFinite() || projection.X.Y != 0 || projection.Y.X != 0 || projection.X.X <= 0 || projection.Y.Y <= 0 ||
                projection.X.X > 2 || projection.Y.Y > 2) return;
            var bounds = projection * new Rect2(-150, -211, 300, 422);
            if (!bounds.Intersects(new Rect2(Vector2.Zero, size)) || !Eligible()) { Invalidate(); return; }
            if (_pending)
            {
                // Keep the real face for the capture frame. This also gives the
                // premultiplied blend material its idle-time shader flush.
                if (RS.ViewportGetUpdateMode(_target) != RS.ViewportUpdateMode.Disabled ||
                    RS.ViewportGetRenderInfo(_target, RS.ViewportRenderInfoType.Canvas, RS.ViewportRenderInfo.ObjectsInFrame) < 2)
                {
                    Close();
                    return;
                }
                // Retain only the disabled render texture and the display quad.
                RS.ViewportSetActive(_target, false);
                FreeSources();
                _pending = false;
                RS.CanvasItemSetVisible(_group.GetCanvasItem(), false);
                RS.CanvasItemSetVisible(_frame.GetCanvasItem(), false);
                RS.CanvasItemSetVisible(_quad, true);
            }
            if (_target.IsValid) return;
            if (!_stable) { _stable = true; return; }
            Vector2 origin = bounds.Position.Floor();
            var extent = (Vector2I)(bounds.End.Ceil() - origin);
            if (extent.X < 2 || extent.Y < 2 || _pixels + extent.X * extent.Y > MaxPixels || Targets >= 24) return;
            if (_submitted >= 2) return;
            _submitted++;
            Capture(projection.Translated(-origin), extent);
        }

        private void Capture(Transform2D local, Vector2I extent)
        {
            _target = RS.ViewportCreate();
            RS.ViewportSetDisable3D(_target, true);
            RS.ViewportSetTransparentBackground(_target, true);
            RS.ViewportSetParentViewport(_target, _viewRid);
            RS.ViewportSetSize(_target, extent.X, extent.Y);
            _canvas = RS.CanvasCreate();
            RS.ViewportAttachCanvas(_target, _canvas);
            _first = Layer(_portrait, _art, 0);
            _second = Layer(_frame, _rim, 1);
            RS.CanvasItemSetMaterial(_second, _material.GetRid());
            // Evaluate the original HSV and atlas UVs at the final pixel centers.
            // The regular 598x844 frame is integer-fitted to 299x422 by TextureRect.
            _blend = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.PremultAlpha };
            _quad = RS.CanvasItemCreate();
            RS.CanvasItemSetVisible(_quad, false);
            RS.CanvasItemSetParent(_quad, _body.GetCanvasItem());
            RS.CanvasItemSetDrawIndex(_quad, _frame.GetIndex());
            RS.CanvasItemSetDefaultTextureFilter(_quad, RS.CanvasItemTextureFilter.Nearest);
            RS.CanvasItemSetMaterial(_quad, _blend.GetRid());
            RS.CanvasItemSetTransform(_quad, local.AffineInverse());
            RS.CanvasItemAddTextureRect(_quad, new Rect2(Vector2.Zero, extent), RS.ViewportGetTexture(_target));
            RS.ViewportSetUpdateMode(_target, RS.ViewportUpdateMode.Once);
            RS.ViewportSetActive(_target, true);
            _pending = true;
            _area = extent.X * extent.Y;
            _pixels += _area;
            Targets++;

            Rid Layer(TextureRect item, Texture2D image, int index)
            {
                var layer = RS.CanvasItemCreate();
                RS.CanvasItemSetParent(layer, _canvas);
                RS.CanvasItemSetDrawIndex(layer, index);
                RS.CanvasItemSetTransform(layer, local * item.GetTransform());
                var fitted = index == 0 ? item.Size : new Vector2(299, 422);
                image.DrawRect(layer, new Rect2((item.Size - fitted) * 0.5f, fitted), false);
                return layer;
            }
        }

        private void FreeSources()
        {
            RS.FreeRid(_first);
            RS.FreeRid(_second);
            RS.FreeRid(_canvas);
        }

        private void Release()
        {
            if (!_target.IsValid) return;
            if (_pending) FreeSources();
            else
            {
                RS.CanvasItemSetVisible(_group.GetCanvasItem(), _group.IsVisibleInTree());
                RS.CanvasItemSetVisible(_frame.GetCanvasItem(), _frame.IsVisibleInTree());
            }
            _pending = false;
            RS.FreeRid(_quad);
            RS.FreeRid(_target);
            _target = default;
            _blend.Dispose();
            _pixels -= _area;
            Targets--;
        }
    }
}
