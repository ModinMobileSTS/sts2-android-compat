using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using RS = Godot.RenderingServer;

namespace STS2Mobile.Patches;

// Overgrowth 00–02 are leaves. Only the artwork of 03 belongs in the same
// pass: its particle child must retain its live canvas, transform and order.
internal static class PowerSavingScenery
{
    private const string Directory = "res://scenes/backgrounds/overgrowth/";
    private const string Layers = Directory + "layers/overgrowth_bg_";
    private const string Art = "res://images/rooms/overgrowth/overgrowth_";

    // At most one color attachment, up to 20 MiB of RGBA8. No scene or window pin.
    internal static Rid Target { get; private set; }
    private static Rid _window;
    private static Vector2I _attachment, _effective;

    // Dynamic display scaling is renderer-only and invisible to Window.GetVisibleRect().
    internal static void SetRenderTarget(Window window, Vector2I nativeSize, Vector2I effectiveSize)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled) return;
        _window = window.GetViewportRid();
        _attachment = nativeSize;
        _effective = effectiveSize;
    }

    internal static Vector2I EffectiveSize(Rid viewport, Vector2I nativeSize) =>
        viewport == _window && nativeSize == _attachment ? _effective : nativeSize;

    internal static void Prepare(Node root)
    {
        if (root is not Control { SceneFilePath: Directory + "overgrowth_background.tscn" } background ||
            RS.GetCurrentRenderingMethod() != "gl_compatibility") return;
        if (background.IsInsideTree() && background.IsNodeReady()) Attach(background);
        else background.Connect(Node.SignalName.Ready, Callable.From(() => Attach(background)), (uint)GodotObject.ConnectFlags.OneShot);
    }

    private static bool Native(GodotObject item)
    {
        using var script = item.GetScript();
        return script.VariantType == Variant.Type.Nil;
    }

    // NCombatBackground only fills the slots. NBgLayerDebug's preview runs in
    // the editor only. Never admit another script, including on a stock path.
    private static bool Container(Control item, string type) => item.GetType() == typeof(Control)
        ? Native(item) : item.GetType().Assembly == typeof(NGame).Assembly && item.GetType().FullName == type;

    private readonly record struct Plane(Control Host, TextureRect Picture, string Path);

    private static bool StaticTexture(Texture2D texture, string path) => texture != null && texture.ResourcePath == path && Native(texture) &&
        (texture is CompressedTexture2D imported
            ? PowerSavingBackgrounds.IsStock(path + ".import") && PowerSavingBackgrounds.IsStock(imported.LoadPath)
            : texture is ImageTexture && PowerSavingBackgrounds.IsStock(path));

    private static Plane ReadPlane(Control root, int i)
    {
        if (root.GetChild(i, true) is not Control host || host.Owner != root || host.SceneFilePath.Length != 0 ||
            !Container(host, "MegaCrit.Sts2.Core.Debug.NBgLayerDebug") || host.GetChildCount(true) != 1 ||
            host.GetChild(0, true) is not TextureRect picture || picture.Owner != null || picture.GetChildCount(true) != (i == 3 ? 1 : 0) ||
            !Native(picture) || host.HasConnections(CanvasItem.SignalName.Draw) || picture.HasConnections(CanvasItem.SignalName.Draw)) return default;
        using var name = host.Name;
        if (name.ToString() != $"Layer_{i:D2}") return default;
        string scene = picture.SceneFilePath;
        string path = (i, scene) switch
        {
            (0, Layers + "00_a.tscn") => Art + "00.png",
            (1, Layers + "01_a.tscn") => Art + "01_a.png",
            (1, Layers + "01_b.tscn") => Art + "01_b.png",
            (2, Layers + "02_a.tscn") => Art + "02_a.png",
            (2, Layers + "02_b.tscn") => Art + "02_b.png",
            (3, Layers + "03_a.tscn") => Art + "03_a.png",
            (3, Layers + "03_b.tscn") => Art + "03_b.png",
            _ => null
        };
        return path != null && PowerSavingBackgrounds.IsStock(scene) ? new Plane(host, picture, path) : default;
    }

    private static CpuParticles2D LiveFog(Plane plane)
    {
        if (plane.Picture == null || plane.Picture.GetChild(0, true) is not CpuParticles2D fog || fog.Owner != plane.Picture ||
            fog.SceneFilePath.Length != 0 || fog.GetChildCount(true) != 0 || !Native(fog) ||
            fog.Material is not CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.Add, ParticlesAnimation: true,
                ParticlesAnimHFrames: 1, ParticlesAnimVFrames: 3, ParticlesAnimLoop: false } material || !Native(material) ||
            !StaticTexture(fog.Texture, "res://images/vfx/fog_sheet_1.png")) return null;
        using var name = fog.Name;
        return name.ToString() == (plane.Path == Art + "03_a.png" ? "fog2" : "fog") ? fog : null;
    }

    private static void Attach(Control root)
    {
        if (Target.IsValid || root.GetChildCount(true) < 3 || root.IsPhysicsInterpolatedAndEnabled() ||
            !Container(root, "MegaCrit.Sts2.Core.Nodes.Rooms.NCombatBackground")) return;
        var view = root.GetViewport();
        if (view.GuiSnapControlsToPixels || view.Snap2DTransformsToPixel || view.Snap2DVerticesToPixel ||
            view.UseHdr2D || view.Msaa2D != Viewport.Msaa.Disabled) return;
        var planes = new Plane[3];
        for (int i = 0; i < planes.Length; ++i)
        {
            planes[i] = ReadPlane(root, i);
            if (planes[i].Picture == null) return;
        }

        var parents = new List<CanvasItem>(12);
        for (CanvasItem item = root; item != null; item = item.TopLevel ? null : item.GetParent() as CanvasItem)
        {
            if (parents.Count == 24 || item is CanvasGroup || item.YSortEnabled) return;
            parents.Add(item);
        }
        _ = new Cache(root, planes, parents, view);
    }

    private sealed class Cache
    {
        private readonly Control _root;
        private readonly Plane[] _planes;
        private Plane _fourth;
        private CpuParticles2D _fog;
        private Transform2D _fourthTransform;
        private bool _cleared;
        private readonly List<CanvasItem> _parents;
        private readonly Viewport _view;
        private readonly Rid _viewRid, _canvas, _source, _quad;
        private readonly CanvasItemMaterial _blend = new() { BlendMode = CanvasItemMaterial.BlendModeEnum.PremultAlpha };
        private Vector2I _native, _candidate, _allocated;
        private Transform2D _projection;
        private bool _dirty = true, _showing, _closed;

        internal Cache(Control root, Plane[] planes, List<CanvasItem> parents, Viewport view)
        {
            _root = root;
            _planes = planes;
            _parents = parents;
            _view = view;
            _viewRid = view.GetViewportRid();
            Target = RS.ViewportCreate();
            RS.ViewportSetDisable3D(Target, true);
            RS.ViewportSetTransparentBackground(Target, true);
            RS.ViewportSetParentViewport(Target, _viewRid);
            RS.ViewportSetUpdateMode(Target, RS.ViewportUpdateMode.Disabled);
            _canvas = RS.CanvasCreate();
            RS.ViewportAttachCanvas(Target, _canvas);
            _source = RS.CanvasItemCreate();
            RS.CanvasItemSetParent(_source, _canvas);
            _quad = RS.CanvasItemCreate();
            RS.CanvasItemSetVisible(_quad, false);
            RS.CanvasItemSetParent(_quad, root.GetCanvasItem());
            RS.CanvasItemSetDrawIndex(_quad, -1);
            RS.CanvasItemSetVisibilityLayer(_quad, 1);
            RS.CanvasItemSetDefaultTextureFilter(_quad, RS.CanvasItemTextureFilter.Nearest);
            RS.CanvasItemSetMaterial(_quad, _blend.GetRid());
            RS.ViewportSetActive(Target, true);
            Resize();
            view.SizeChanged += Resize;
            root.ChildOrderChanged += Close;
            root.ScriptChanged += Close;
            foreach (var plane in planes)
            {
                Watch(plane.Host);
                Watch(plane.Picture);
            }
            if (root.GetChildCount(true) > 3)
            {
                var fourth = ReadPlane(root, 3);
                if (LiveFog(fourth) is { } fog)
                {
                    _fourth = fourth;
                    _fog = fog;
                    Watch(fourth.Host);
                    Watch(fourth.Picture);
                    fog.TreeExiting += DropFourth;
                    fog.ScriptChanged += DropFourth;
                    fog.ChildOrderChanged += DropFourth;
                }
            }
            RS.FramePreDraw += BeforeDraw;
        }

        private void Watch(Control item)
        {
            System.Action stop = item == _fourth.Host || item == _fourth.Picture ? DropFourth : Close;
            item.TreeExiting += stop;
            item.ChildOrderChanged += stop;
            item.ScriptChanged += stop;
            item.PropertyListChanged += Invalidate;
            item.VisibilityChanged += Invalidate;
            item.ItemRectChanged += Invalidate;
            item.Draw += item == _fourth.Picture ? FourthRedrawn : Invalidate;
        }

        private void Unwatch(Control item)
        {
            System.Action stop = item == _fourth.Host || item == _fourth.Picture ? DropFourth : Close;
            item.TreeExiting -= stop;
            item.ChildOrderChanged -= stop;
            item.ScriptChanged -= stop;
            item.PropertyListChanged -= Invalidate;
            item.VisibilityChanged -= Invalidate;
            item.ItemRectChanged -= Invalidate;
            item.Draw -= item == _fourth.Picture ? FourthRedrawn : Invalidate;
        }

        private void FourthRedrawn()
        {
            // TextureRect has already replaced its commands before emitting Draw.
            _cleared = false;
            Invalidate();
        }

        private void DropFourth()
        {
            if (_fog == null) return;
            if (!_dirty) Invalidate();
            Unwatch(_fourth.Picture);
            Unwatch(_fourth.Host);
            _fog.TreeExiting -= DropFourth;
            _fog.ScriptChanged -= DropFourth;
            _fog.ChildOrderChanged -= DropFourth;
            _fog = null;
            _fourth = default;
        }

        private void Resize() => _native = (Vector2I)(_view.GetVisibleRect().Size * _view.GetStretchTransform().Scale.Abs()).Round();

        private void Invalidate()
        {
            _dirty = true;
            _candidate = default;
            Present(false);
        }

        private void Present(bool cached)
        {
            if (_showing == cached) return;
            _showing = cached;
            RS.CanvasItemSetVisible(_quad, cached);
            foreach (var plane in _planes)
                RS.CanvasItemSetVisible(plane.Picture.GetCanvasItem(), !cached && plane.Picture.IsVisibleInTree());
            if (_fog == null) return;
            // Never change visibility on a branch. Clear just the verified Scale
            // command, and restore it synchronously: FramePreDraw is too late to
            // QueueRedraw when a camera change needs the originals this frame.
            var picture = _fourth.Picture;
            if (cached) RS.CanvasItemClear(picture.GetCanvasItem());
            else if (_cleared && picture.Texture is { } texture)
                RS.CanvasItemAddTextureRect(picture.GetCanvasItem(), new Rect2(Vector2.Zero, picture.Size), texture.GetRid());
            _cleared = cached;
        }

        // These rendering properties have no change signals. Only examine the
        // fixed pairs and their already indexed alpha chain, never walk the VFX.
        private static bool DefaultOrder(Control item) => !item.TopLevel && !item.ShowBehindParent &&
            item.ZIndex == 0 && item.ZAsRelative && item.VisibilityLayer == 1 && item.Modulate == Colors.White &&
            !item.UseParentMaterial && item.ClipChildren == CanvasItem.ClipChildrenMode.Disabled;

        private static bool CanShow(Plane plane) => plane.Picture.IsVisibleInTree() && DefaultOrder(plane.Host) &&
            DefaultOrder(plane.Picture) && plane.Picture.SelfModulate == Colors.White && !plane.Host.ClipContents &&
            plane.Picture.Material == null && plane.Host.Material == null;

        private bool CanShow()
        {
            if (!_root.IsVisibleInTree() || _view.CanvasItemDefaultTextureFilter != Viewport.DefaultCanvasItemTextureFilter.Linear ||
                _view.CanvasItemDefaultTextureRepeat != Viewport.DefaultCanvasItemTextureRepeat.Disabled) return false;
            foreach (var item in _parents)
                if (item.Modulate.A != 1 || item.YSortEnabled) return false; // Fading each plane != fading a flattened image.
            foreach (var plane in _planes)
                if (!CanShow(plane)) return false;
            if (_fog != null)
            {
                if (!CanShow(_fourth) || _fourth.Picture.ClipContents || _fog.ShowBehindParent || _fog.TopLevel ||
                    !_fog.ZAsRelative || _fog.ZIndex != 0 || _fog.UseParentMaterial) DropFourth();
                else if (!_dirty && _fourthTransform != _fourth.Host.GetTransform() * _fourth.Picture.GetTransform()) Invalidate();
            }
            return true;
        }

        private void BeforeDraw()
        {
            if (_closed) return;
            var size = EffectiveSize(_viewRid, _native);
            if (size.X is < 2 or > 4096 || size.Y is < 2 or > 4096 || (long)size.X * size.Y > 5 * 1024 * 1024 || !CanShow())
            {
                Present(false);
                return;
            }
            var projection = _root.GetViewportTransform() * _root.GetGlobalTransform();
            if (size != _native) projection = projection.Scaled((Vector2)size / _native);
            if (_candidate != size || _projection != projection)
            {
                // Use the original draws throughout camera motion / screen shake.
                // Do not render another full-size pass until two poses agree.
                _candidate = size;
                _projection = projection;
                Present(false);
                return;
            }
            if (_showing) return;
            if (!projection.IsFinite() || Mathf.IsZeroApprox(projection.Determinant()) || _dirty && !Bind())
            {
                Close();
                return;
            }
            if (_allocated != size)
            {
                _allocated = size;
                RS.CanvasItemClear(_quad);
                RS.ViewportSetSize(Target, size.X, size.Y);
                RS.CanvasItemAddTextureRect(_quad, new Rect2(Vector2.Zero, size), RS.ViewportGetTexture(Target));
            }
            RS.CanvasItemSetTransform(_source, projection);
            RS.CanvasItemSetTransform(_quad, projection.AffineInverse());
            // Child viewports render first. Once resets to Disabled after this
            // submission; all subsequent steady frames sample the same GPU texture.
            RS.ViewportSetUpdateMode(Target, RS.ViewportUpdateMode.Once);
            Present(true);
        }

        private bool Bind()
        {
            foreach (var item in _parents)
                if (item.TextureFilter != CanvasItem.TextureFilterEnum.ParentNode || item.TextureRepeat != CanvasItem.TextureRepeatEnum.ParentNode) return false;
            RS.CanvasItemClear(_source);
            foreach (var plane in _planes)
                if (!Append(plane, out _)) return false;
            if (_fog != null)
            {
                using var listeners = (Godot.Collections.Array)_fourth.Picture.GetSignalConnectionList(CanvasItem.SignalName.Draw);
                if (listeners.Count != 1 || !Append(_fourth, out _fourthTransform)) DropFourth();
            }
            _dirty = false;
            return true;
        }

        private bool Append(Plane plane, out Transform2D transform)
        {
            var picture = plane.Picture;
            var texture = picture.Texture;
            transform = plane.Host.GetTransform() * picture.GetTransform();
            if (!StaticTexture(texture, plane.Path) || picture.FlipH || picture.FlipV || picture.StretchMode != TextureRect.StretchModeEnum.Scale ||
                picture.TextureFilter != CanvasItem.TextureFilterEnum.ParentNode || plane.Host.TextureFilter != CanvasItem.TextureFilterEnum.ParentNode ||
                picture.TextureRepeat != CanvasItem.TextureRepeatEnum.ParentNode || plane.Host.TextureRepeat != CanvasItem.TextureRepeatEnum.ParentNode) return false;
            RS.CanvasItemAddSetTransform(_source, transform);
            RS.CanvasItemAddTextureRect(_source, new Rect2(Vector2.Zero, picture.Size), texture.GetRid());
            return true;
        }

        private void Close()
        {
            if (_closed) return;
            _closed = true;
            RS.FramePreDraw -= BeforeDraw;
            Present(false);
            DropFourth();
            _view.SizeChanged -= Resize;
            _root.ChildOrderChanged -= Close;
            _root.ScriptChanged -= Close;
            foreach (var plane in _planes)
            {
                Unwatch(plane.Picture);
                Unwatch(plane.Host);
            }
            RS.FreeRid(_quad);
            RS.FreeRid(_source);
            RS.FreeRid(Target);
            RS.FreeRid(_canvas);
            Target = default;
            _blend.Dispose();
        }
    }
}
