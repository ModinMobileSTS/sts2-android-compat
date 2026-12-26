using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using RS = Godot.RenderingServer;

namespace STS2Mobile.Patches;

// In ordinary Underdocks combat the first draw is animated water, followed by
// fog and stars, then a static skyline. Stop BEFORE the skyline's lights: its
// children, including the 01_a clip group, stay on the original canvas.
internal static class PowerWorldLayers
{
    private const string Directory = "res://scenes/backgrounds/underdocks/";
    private const string Layers = Directory + "layers/underdocks_bg_";
    private const string Art = "res://images/rooms/underdocks/underdocks_";
    private const string Water = "res://shaders/mobile_compat/power_water_reflection.gdshader";
    private const string WaterDigest = "B23703A2A4A14F502E072164CE2C73122BE8EDA5666771B363554575C3D145DA";
    internal static Rid Target { get; private set; }

    internal static void Prepare(Node root)
    {
        if (root is Control { SceneFilePath: Directory + "underdocks_background.tscn" } room &&
            PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly)) Observe(room);
    }

    internal static void Observe(Control room)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || ModManager.IsRunningModded() ||
            RS.GetCurrentRenderingMethod() != "gl_compatibility" || room.SceneFilePath != Directory + "underdocks_background.tscn" ||
            !PowerSavingBackgrounds.IsStock(room.SceneFilePath) || !Container(room, "MegaCrit.Sts2.Core.Nodes.Rooms.NCombatBackground")) return;
        // TreeEntered, unlike Ready, is emitted on every entry. Slot validation
        // does not depend on layout; the first pre-draw sees the final pose.
        room.TreeEntered += Enter;
        if (room.IsInsideTree()) Enter();
        void Enter()
        {
            if (Target.IsValid || ModManager.IsRunningModded() || room.GetChildCount(true) < 3 || room.SceneFilePath != Directory + "underdocks_background.tscn" ||
                !Container(room, "MegaCrit.Sts2.Core.Nodes.Rooms.NCombatBackground") ||
                !Slot(room, 0, out var back, out var water) || !Slot(room, 1, out var front, out var art) ||
                water.SceneFilePath != Layers + "00_a.tscn" || !Stock(water.Texture, Art + "00.png") ||
                water.Material is not ShaderMaterial { Shader: { ResourcePath: Water } shader, NextPass: null } material ||
                !Native(material) || !Native(shader) || ShaderCodeHash.Compute(shader.Code.ReplaceLineEndings("\n")) != WaterDigest ||
                water.GetChildCount(true) != 4 || !Skyline(art, out var lights) || room.IsPhysicsInterpolatedAndEnabled()) return;
            using var mask = material.GetShaderParameter("mask");
            using var noise = material.GetShaderParameter("noise");
            if (mask.VariantType != Variant.Type.Object || mask.AsGodotObject() != water.Texture || noise.VariantType != Variant.Type.Object ||
                noise.AsGodotObject() is not NoiseTexture2D { Width: 50, Height: 50, Seamless: true, Noise: FastNoiseLite } field ||
                !Native(field) || !Native(field.Noise)) return;
            var particles = new CanvasItem[4];
            for (int i = 0; i < particles.Length; i++)
            {
                if (water.GetChild(i, true) is not CanvasItem p || p.Owner != water || p.GetChildCount(true) != 0 ||
                    p.SceneFilePath.Length != 0 || !Native(p) || !Ambient(p, i)) return;
                particles[i] = p;
            }
            var parents = new List<CanvasItem>(12);
            for (CanvasItem item = room; item != null; item = item.TopLevel ? null : item.GetParent() as CanvasItem)
            {
                if (item is CanvasGroup || parents.Count == 24) return;
                parents.Add(item);
            }
            _ = new Pass(room, back, water, front, art, material, particles, lights, parents);
        }
    }

    private static bool Native(GodotObject obj)
    {
        using var script = obj.GetScript();
        return script.VariantType == Variant.Type.Nil;
    }

    private static bool Container(Control item, string type) => item.GetType() == typeof(Control) ? Native(item) :
        item.GetType().Assembly == typeof(NGame).Assembly && item.GetType().FullName == type;

    private static bool Slot(Control room, int index, out Control slot, out TextureRect picture)
    {
        slot = room.GetChild(index, true) as Control;
        picture = null;
        if (slot == null || slot.Owner != room || slot.SceneFilePath.Length != 0 || slot.GetChildCount(true) != 1 ||
            !Container(slot, "MegaCrit.Sts2.Core.Debug.NBgLayerDebug") || slot.HasConnections(CanvasItem.SignalName.Draw)) return false;
        using var name = slot.Name;
        picture = slot.GetChild(0, true) as TextureRect;
        return name == (index == 0 ? "Layer_00" : "Layer_01") && picture != null && picture.Owner == null &&
            Native(picture) && !picture.HasConnections(CanvasItem.SignalName.Draw) && PowerSavingBackgrounds.IsStock(picture.SceneFilePath);
    }

    private static bool Stock(Texture2D texture, string path) => texture?.ResourcePath == path && Native(texture) &&
        (texture is CompressedTexture2D imported ? PowerSavingBackgrounds.IsStock(path + ".import") &&
            PowerSavingBackgrounds.IsStock(imported.LoadPath) : texture is ImageTexture && PowerSavingBackgrounds.IsStock(path));

    private static bool Skyline(TextureRect art, out CanvasItem[] lights)
    {
        lights = null;
        var (path, count) = art.SceneFilePath switch
        {
            Layers + "01_a.tscn" => (Art + "01_a.png", 4),
            Layers + "01_b.tscn" => (Art + "01_b.png", 5),
            Layers + "01_c.tscn" => (Art + "01_c.png", 9),
            _ => (null, -1)
        };
        if (art.GetChildCount(true) != count || !Stock(art.Texture, path)) return false;
        lights = new CanvasItem[count];
        for (int i = 0; i < count; ++i)
        {
            if (art.GetChild(i, true) is not CanvasItem child || child.Owner != art || child.SceneFilePath.Length != 0 ||
                child.ShowBehindParent) return false;
            bool mask = count == 4 && i == 0;
            bool particle = count == 4 ? i is 1 or 2 : i < (count == 5 ? 2 : 5);
            if (mask ? child is not TextureRect : particle ? child is not CpuParticles2D : child is not Sprite2D) return false;
            lights[i] = child;
        }
        return true;
    }

    private static bool Ambient(CanvasItem item, int i)
    {
        using var name = item.Name;
        if (i >= 2) return name == (i == 2 ? "stars" : "stars2") && item is GpuParticles2D { Material: null, OneShot: false,
            LocalCoords: true, ProcessMaterial: ParticleProcessMaterial { ParticleFlagDisableZ: true, NextPass: null } } gpu &&
            PowerSavingBackgrounds.Standard(gpu) && Stock(gpu.Texture, "res://images/vfx/dot.png");
        return name == (i == 0 ? "floorfog3" : "floorfog2") && item is CpuParticles2D { OneShot: false, LocalCoords: true,
            Material: CanvasItemMaterial { NextPass: null, ParticlesAnimation: true, ParticlesAnimLoop: false } blend } cpu &&
            Native(blend) && blend.BlendMode == (i == 0 ? CanvasItemMaterial.BlendModeEnum.Mix : CanvasItemMaterial.BlendModeEnum.Add) &&
            blend.ParticlesAnimHFrames == (i == 0 ? 2 : 1) && blend.ParticlesAnimVFrames == (i == 0 ? 2 : 3) &&
            Stock(cpu.Texture, i == 0 ? "res://images/vfx/shared_use/smoke_vfx.png" : "res://images/vfx/fog_sheet_1.png");
    }

    private sealed class Pass
    {
        private readonly Control _room, _back, _front;
        private readonly TextureRect _water, _art;
        private readonly CanvasItem[] _particles, _lights;
        private readonly List<CanvasItem> _parents;
        private readonly ShaderMaterial _material;
        private readonly Shader _shader;
        private readonly Texture2D _sky, _skyline;
        private readonly Material _smoke, _fog, _stars, _stars2;
        private readonly Viewport _view;
        private readonly Rid _viewRid, _canvas, _picture, _quad;
        private readonly CanvasItemMaterial _blend = new() { BlendMode = CanvasItemMaterial.BlendModeEnum.PremultAlpha };
        private Vector2I _native, _size;
        private Transform2D _projection, _skylinePose;
        private Vector2 _extent;
        private ulong _next, _frame;
        private bool _active, _cleared, _closed;

        internal Pass(Control room, Control back, TextureRect water, Control front, TextureRect art,
            ShaderMaterial material, CanvasItem[] particles, CanvasItem[] lights, List<CanvasItem> parents)
        {
            _room = room;
            _back = back;
            _front = front;
            _water = water;
            _art = art;
            _material = material;
            _shader = material.Shader;
            _sky = water.Texture;
            _skyline = art.Texture;
            _particles = particles;
            _lights = lights;
            _smoke = particles[0].Material;
            _fog = particles[1].Material;
            _stars = ((GpuParticles2D)particles[2]).ProcessMaterial;
            _stars2 = ((GpuParticles2D)particles[3]).ProcessMaterial;
            _parents = parents;
            _view = room.GetViewport();
            _viewRid = _view.GetViewportRid();
            Target = RS.ViewportCreate();
            RS.ViewportSetDisable3D(Target, true);
            RS.ViewportSetTransparentBackground(Target, true);
            RS.ViewportSetParentViewport(Target, _viewRid);
            RS.ViewportSetUpdateMode(Target, RS.ViewportUpdateMode.Disabled);
            _canvas = RS.CanvasCreate();
            RS.ViewportAttachCanvas(Target, _canvas);
            _picture = RS.CanvasItemCreate();
            RS.CanvasItemSetParent(_picture, _canvas);
            RS.CanvasItemSetDrawIndex(_picture, 1);
            _quad = RS.CanvasItemCreate();
            RS.CanvasItemSetVisible(_quad, false);
            RS.CanvasItemSetParent(_quad, room.GetCanvasItem());
            RS.CanvasItemSetDrawIndex(_quad, -1);
            RS.CanvasItemSetDefaultTextureFilter(_quad, RS.CanvasItemTextureFilter.Linear);
            RS.CanvasItemSetMaterial(_quad, _blend.GetRid());
            RS.ViewportSetActive(Target, true);
            Resize();
            _view.SizeChanged += Resize;
            _room.ChildOrderChanged += Close;
            _room.ScriptChanged += Close;
            Watch(_back);
            Watch(_water);
            Watch(_front);
            Watch(_art);
            foreach (var item in particles) Watch(item);
            _shader.Changed += Close;
            _material.Changed += Close;
            _smoke.Changed += Close;
            _fog.Changed += Close;
            _art.Draw += Redrawn;
            RS.FramePreDraw += BeforeDraw;
        }

        private void Watch(CanvasItem item)
        {
            item.TreeExiting += Close;
            item.ChildOrderChanged += Close;
            item.ScriptChanged += Close;
            item.VisibilityChanged += Invalidate;
            item.ItemRectChanged += Invalidate;
        }

        private void Unwatch(CanvasItem item)
        {
            item.TreeExiting -= Close;
            item.ChildOrderChanged -= Close;
            item.ScriptChanged -= Close;
            item.VisibilityChanged -= Invalidate;
            item.ItemRectChanged -= Invalidate;
        }

        private void Resize()
        {
            _native = (Vector2I)(_view.GetVisibleRect().Size * _view.GetStretchTransform().Scale.Abs()).Round();
            Invalidate();
        }

        private void Redrawn()
        {
            // TextureRect has replaced its command. A late draw listener may
            // append more commands, which must not be cleared along with it.
            _cleared = false;
            using var listeners = (Godot.Collections.Array)_art.GetSignalConnectionList(CanvasItem.SignalName.Draw);
            if (listeners.Count != 1) Close();
            else Invalidate();
        }

        private void Invalidate() => _next = 0;

        private static bool Ordered(CanvasItem item) => !item.TopLevel && !item.ShowBehindParent && item.ZAsRelative &&
            item.ZIndex == 0 && !item.YSortEnabled && item.VisibilityLayer == 1 && !item.UseParentMaterial &&
            item.ClipChildren == CanvasItem.ClipChildrenMode.Disabled;

        private static bool Plain(Control item) => Ordered(item) && item.Modulate == Colors.White && !item.ClipContents &&
            item.TextureFilter == CanvasItem.TextureFilterEnum.ParentNode && item.TextureRepeat == CanvasItem.TextureRepeatEnum.ParentNode;

        private bool Intact()
        {
            if (_back.Material != null || _front.Material != null || _art.Material != null || _water.Material != _material ||
                _material.Shader != _shader || _material.NextPass != null || _water.Texture != _sky || _art.Texture != _skyline ||
                _art.FlipH || _art.FlipV || _art.StretchMode != TextureRect.StretchModeEnum.Scale ||
                !Plain(_back) || !Plain(_front) || !Plain(_art) || !Plain(_water) || _art.SelfModulate != Colors.White ||
                _particles[0].Material != _smoke || _particles[1].Material != _fog || _particles[2].Material != null ||
                _particles[3].Material != null || ((GpuParticles2D)_particles[2]).ProcessMaterial != _stars ||
                ((GpuParticles2D)_particles[3]).ProcessMaterial != _stars2) return false;
            foreach (var p in _particles) if (!Ordered(p)) return false;
            // A background child must not end up between the two flattened draws.
            foreach (var light in _lights) if (light.ShowBehindParent) return false;
            return true;
        }

        private bool CanRender()
        {
            if (!_water.IsVisibleInTree() || !_art.IsVisibleInTree() || (_view.CanvasCullMask & 1) == 0 ||
                _view.UseHdr2D || _view.Msaa2D != Viewport.Msaa.Disabled || _view.GuiSnapControlsToPixels ||
                _view.Snap2DTransformsToPixel || _view.Snap2DVerticesToPixel ||
                _view.CanvasItemDefaultTextureFilter != Viewport.DefaultCanvasItemTextureFilter.Linear ||
                _view.CanvasItemDefaultTextureRepeat != Viewport.DefaultCanvasItemTextureRepeat.Disabled) return false;
            foreach (var item in _parents)
                if (item.Modulate != Colors.White || item.YSortEnabled || item.ClipChildren != CanvasItem.ClipChildrenMode.Disabled ||
                    item.TextureFilter != CanvasItem.TextureFilterEnum.ParentNode || item.TextureRepeat != CanvasItem.TextureRepeatEnum.ParentNode) return false;
            return true;
        }

        private void BeforeDraw()
        {
            if (_closed) return;
            // A paused room already samples a still image of this entire plane.
            // Resubmit on the first live frame, even if its timer hasn't elapsed.
            if (_active && PowerUnderlay.Covers(_room)) { _next = 0; return; }
            if (!Intact()) { Close(); return; }
            var effective = PowerSavingScenery.EffectiveSize(_viewRid, _native);
            var size = (effective * 3 + new Vector2I(2, 2)) / 4;
            if (size.X is < 2 or > 4096 || size.Y is < 2 or > 4096 || (long)size.X * size.Y > 3 * 1024 * 1024 ||
                _native.X <= 0 || _native.Y <= 0 || !CanRender()) { Restore(); return; }
            var projection = (_room.GetViewportTransform() * _room.GetGlobalTransform()).Scaled((Vector2)size / _native);
            var pose = _front.GetTransform() * _art.GetTransform();
            if (!projection.IsFinite() || Mathf.IsZeroApprox(projection.Determinant())) { Restore(); return; }
            ulong frame = Engine.GetProcessFrames(), now = Time.GetTicksUsec();
            if (_active && projection == _projection && pose == _skylinePose && size == _size && _next != 0 &&
                (now < _next || _frame == frame)) return;
            if (_size != size)
            {
                RS.CanvasItemClear(_quad);
                RS.ViewportSetSize(Target, size.X, size.Y);
                var texture = RS.ViewportGetTexture(Target);
                if (!texture.IsValid) { Close(); return; }
                RS.CanvasItemAddTextureRect(_quad, new Rect2(Vector2.Zero, size), texture);
                _size = size;
            }
            if (_projection != projection)
            {
                RS.ViewportSetGlobalCanvasTransform(Target, projection);
                RS.CanvasItemSetTransform(_quad, projection.AffineInverse());
                _projection = projection;
            }
            if (_skylinePose != pose)
            {
                RS.CanvasItemSetTransform(_picture, pose);
                _skylinePose = pose;
            }
            if (_extent != _art.Size)
            {
                _extent = _art.Size;
                RS.CanvasItemClear(_picture);
                RS.CanvasItemAddTextureRect(_picture, new Rect2(Vector2.Zero, _extent), _skyline.GetRid());
            }
            // Move only the renderer's slot. No scene-tree change, duplication,
            // pause or visibility notification; the original draws keep updating.
            if (!_active)
            {
                RS.CanvasItemSetParent(_back.GetCanvasItem(), _canvas);
                RS.CanvasItemSetVisible(_quad, true);
                _active = true;
            }
            if (!_cleared)
            {
                RS.CanvasItemClear(_art.GetCanvasItem());
                _cleared = true;
            }
            RS.ViewportSetUpdateMode(Target, RS.ViewportUpdateMode.Once);
            const ulong period = 1_000_000 / 24;
            _next = (now >= _next && now - _next < period ? _next : now) + period;
            _frame = frame;
        }

        private void Restore()
        {
            if (!_active) return;
            _active = false;
            RS.CanvasItemSetVisible(_quad, false);
            if (!_back.TopLevel) RS.CanvasItemSetParent(_back.GetCanvasItem(), _room.GetCanvasItem());
            if (_cleared && _art.Texture is { } texture)
                RS.CanvasItemAddTextureRect(_art.GetCanvasItem(), new Rect2(Vector2.Zero, _art.Size), texture.GetRid());
            _cleared = false;
        }

        private void Close()
        {
            if (_closed) return;
            _closed = true;
            RS.FramePreDraw -= BeforeDraw;
            Restore();
            _view.SizeChanged -= Resize;
            _room.ChildOrderChanged -= Close;
            _room.ScriptChanged -= Close;
            Unwatch(_back);
            Unwatch(_water);
            Unwatch(_front);
            Unwatch(_art);
            foreach (var item in _particles) Unwatch(item);
            _shader.Changed -= Close;
            _material.Changed -= Close;
            _smoke.Changed -= Close;
            _fog.Changed -= Close;
            _art.Draw -= Redrawn;
            RS.FreeRid(_quad);
            RS.FreeRid(_picture);
            RS.FreeRid(Target);
            RS.FreeRid(_canvas);
            Target = default;
            _blend.Dispose();
        }
    }
}
