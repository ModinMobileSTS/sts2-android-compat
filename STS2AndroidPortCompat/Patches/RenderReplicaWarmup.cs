using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace STS2Mobile.Patches;

// Only native rendering nodes enter the tree. Never Duplicate() a scripted node,
// change a live emitter, or keep a temporary particle buffer alive as a cache.
internal sealed class RenderReplicaWarmup : IDisposable
{
    private const int BatchSize = 6;
    private static readonly Dictionary<ulong, Resource> PinnedResources = new();
    private static readonly HashSet<DrawKey> Submitted = new();
    private static Texture2D _white;
    private readonly Node _host;
    private readonly SceneTree _tree;
    private readonly CanvasLayer _layer;
    private readonly Node2D _surface;
    private readonly Func<bool> _isActive;
    private readonly ulong? _deadline;
    private readonly bool _includeVfx;
    private readonly HashSet<DrawKey> _submitted;
    private bool _drawUnavailable;
    private readonly List<(CanvasItem Node, DrawKey Key)> _batch = new(BatchSize);
    private readonly HashSet<DrawKey> _pending = new();
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private bool _disposed;

    internal int Drawn { get; private set; }
    internal int Skipped { get; private set; }
    internal int Failed { get; private set; }
    internal int PeakBatch { get; private set; }
    internal int PostDraws { get; private set; }
    internal int Reused { get; private set; }
    internal int Scripted { get; private set; }
    internal static int PinnedResourceCount => PinnedResources.Count;

    internal Node2D Surface => _surface;

    internal RenderReplicaWarmup(Node host, bool mask = true, Func<bool> isActive = null,
        ulong? deadline = null, bool includeVfx = true)
    {
        _host = host;
        _tree = host.GetTree();
        _isActive = isActive;
        _deadline = deadline;
        _includeVfx = includeVfx;
        _submitted = deadline.HasValue ? new HashSet<DrawKey>() : Submitted;
        _layer = new CanvasLayer { Name = "AndroidRenderReplicaWarmup", Layer = 100 };
        _surface = new Node2D();
        _layer.AddChild(_surface);
        if (mask)
        {
            // Draw replicas first, then cover them. Hidden, transparent or
            // offscreen replicas would bypass the renderer we need to exercise.
            var cover = new ColorRect
            {
                Color = Colors.Black, ZIndex = 4096,
                MouseFilter = deadline.HasValue ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Stop,
            };
            cover.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            _layer.AddChild(cover);
            FrameMask.Track(cover, FrameMaskPolicy.Replica);
            if (!deadline.HasValue)
            {
                var label = new Label
                {
                    Text = "Preparing rendering resources…",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    ZIndex = cover.ZIndex, MouseFilter = Control.MouseFilterEnum.Ignore,
                };
                label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                _layer.AddChild(label);
            }
        }
        host.AddChild(_layer);
    }

    internal bool Active => !_disposed && !_drawUnavailable && (!_deadline.HasValue || Time.GetTicksUsec() < _deadline.Value)
        && Valid(_host) && _host.IsInsideTree()
        && !_host.IsQueuedForDeletion() && Valid(_layer) && _layer.IsInsideTree()
        && (_isActive?.Invoke() ?? true);

    internal async Task WarmAsync(Node source, int maxNodes = int.MaxValue)
    {
        if (!Active || !Valid(source))
            return;
        var nodes = new Stack<Node>();
        nodes.Push(source);
        int visited = 0;
        while (nodes.Count != 0 && visited < maxNodes && Active)
        {
            Node node = nodes.Pop();
            if (!Valid(node) || node.IsQueuedForDeletion() || node == _layer
                || (!_includeVfx && (node is GpuParticles2D or CpuParticles2D || node.SceneFilePath.Contains("/vfx/", StringComparison.OrdinalIgnoreCase))))
                continue;
            for (int i = node.GetChildCount() - 1; i >= 0; i--)
                nodes.Push(node.GetChild(i));
            if (!_deadline.HasValue)
            {
                using var script = node.GetScript();
                if (script.VariantType != Variant.Type.Nil) Scripted++;
            }
            if (node is CanvasItem item)
            {
                CanvasItem replica = null;
                try
                {
                    if (_deadline.HasValue && item is GpuParticles2D { ProcessMaterial: ShaderMaterial process }
                        && process.Shader?.ResourcePath == "res://shaders/vfx/particles_floor_collision.gdshader") continue;
                    if (item is GpuParticles2D emitter && !emitter.SubEmitter.IsEmpty)
                        Report("subemitter_chain_not_replayed", item);
                    replica = CreateReplica(item, out string reason);
                    if (replica == null)
                    {
                        if (reason != null)
                        {
                            Skipped++;
                            Report(reason, item);
                        }
                    }
                    else
                    {
                        Enqueue(replica);
                        replica = null;
                        if (_batch.Count == BatchSize)
                            await FlushAsync();
                    }
                }
                catch (Exception exception)
                {
                    Failed++;
                    if (Valid(replica))
                        replica.Free();
                    Report("extraction_failed:" + exception.GetType().Name, item);
                }
            }
            // Bound even scans consisting entirely of containers/cache hits.
            if (++visited % 32 == 0 && visited < maxNodes && Active)
                await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
        }
        await FlushAsync();
    }

    // Inspect serialized values only. Even off-tree PackedScene.Instantiate()
    // would run constructors, _init and local-to-scene setup on game scripts.
    internal async Task QueueResourceAsync(Resource resource)
    {
        if (!Active || !Valid(resource)) return;
        if (resource is PackedScene scene)
        {
            var pending = new Stack<PackedScene>();
            var visited = new HashSet<ulong>();
            pending.Push(scene);
            int scanned = 0;
            while (pending.Count > 0 && Active && scanned < 128)
            {
                var current = pending.Pop();
                if (!visited.Add(current.GetInstanceId())) continue;
                var state = current.GetState();
                string path = FrameTrace.Active ? current.ResourcePath : null;
                int count = state.GetNodeCount();
                for (int i = 0; i < count && scanned < 128 && Active; i++)
                {
                    if (state.GetNodeInstance(i) is PackedScene nested) pending.Push(nested);
                    using (FrameTrace.Measure("room.visual.extract", path)) QueueSceneNode(state, i);
                    if (_batch.Count == BatchSize) await FlushAsync();
                    if (++scanned % 32 == 0 && Active)
                        await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
                }
            }
            return;
        }
        if (resource is Shader shader)
        {
            if (shader.GetMode() is not (Shader.Mode.CanvasItem or Shader.Mode.Particles)) return;
            resource = new ShaderMaterial { Shader = shader };
        }
        if (resource is Texture2D texture) QueueVisual(texture, null, null);
        else if (resource is Material material)
        {
            if (material is ParticleProcessMaterial || material is ShaderMaterial sm && sm.Shader?.GetMode() == Shader.Mode.Particles)
                QueueVisual(null, null, material);
            else QueueVisual(null, material, null);
        }
        if (_batch.Count == BatchSize) await FlushAsync();
    }

    private void QueueSceneNode(SceneState state, int index)
    {
        Texture2D texture = null;
        SpriteFrames frames = null;
        string animation = "default";
        Material canvas = null, process = null;
        int count = state.GetNodePropertyCount(index);
        for (int p = 0; p < count; p++)
        {
            using var name = state.GetNodePropertyName(index, p);
            switch (name.ToString())
            {
                case "texture":
                    using (var value = state.GetNodePropertyValue(index, p)) texture = value.AsGodotObject() as Texture2D;
                    break;
                case "sprite_frames":
                    using (var value = state.GetNodePropertyValue(index, p)) frames = value.AsGodotObject() as SpriteFrames;
                    break;
                case "animation":
                    using (var value = state.GetNodePropertyValue(index, p))
                        if (value.VariantType is Variant.Type.StringName or Variant.Type.String) animation = value.AsString();
                    break;
                case "material":
                    using (var value = state.GetNodePropertyValue(index, p)) canvas = value.AsGodotObject() as Material;
                    break;
                case "process_material":
                    using (var value = state.GetNodePropertyValue(index, p)) process = value.AsGodotObject() as Material;
                    break;
            }
        }
        if (frames == null && texture == null && canvas == null && process == null) return;
        using var type = state.GetNodeType(index);
        if (type == "AnimatedSprite2D")
        {
            using var name = new StringName(animation);
            texture = FirstFrame(frames, name);
            if (texture == null) return;
        }
        QueueVisual(texture, canvas, process, type.ToString());
    }

    private void QueueVisual(Texture2D texture, Material canvas, Material process, string type = null)
    {
        if (HasScript(texture) || HasScript(canvas) || HasScript(process)) return;
        if (canvas is not (null or CanvasItemMaterial) && !(canvas is ShaderMaterial draw && draw.Shader?.GetMode() == Shader.Mode.CanvasItem)) return;
        if (process != null && (!_includeVfx || !(process is ParticleProcessMaterial || process is ShaderMaterial particles
            && particles.Shader?.GetMode() == Shader.Mode.Particles
            && particles.Shader.ResourcePath != "res://shaders/vfx/particles_floor_collision.gdshader"))) return;
        if (type == "GPUParticles2D" && process == null || type == "CPUParticles2D" && !_includeVfx) return;
        var material = ShaderCompatibilityPatches.ResolveWarmupMaterial(canvas);
        CanvasItem replica;
        if (process != null)
        {
            // The setter normalizes a default 3D process resource in place.
            if (process is ParticleProcessMaterial original && !original.ParticleFlagDisableZ && original.Gravity == new Vector3(0, -9.8f, 0))
                process = (ParticleProcessMaterial)original.Duplicate(false);
            replica = new GpuParticles2D
            {
                Amount = 2, Lifetime = 0.1, Explosiveness = 1, FixedFps = 0,
                VisibilityRect = new Rect2(-1024, -1024, 2048, 2048),
                Texture = texture ?? WhiteTexture(), ProcessMaterial = process,
            };
        }
        else if (type == "CPUParticles2D")
            replica = new CpuParticles2D { Amount = 2, Lifetime = 0.1, Explosiveness = 1, Texture = texture ?? WhiteTexture() };
        else if (type == "ColorRect" || texture == null)
            replica = new ColorRect { Size = new Vector2(64, 64), MouseFilter = Control.MouseFilterEnum.Ignore };
        else
        {
            var sprite = new Sprite2D { Texture = texture };
            Fit(sprite, sprite.GetRect());
            replica = sprite;
        }
        replica.Material = material;
        Enqueue(replica);
    }

    private static Texture2D FirstFrame(SpriteFrames frames, StringName animation)
    {
        if (frames == null || HasScript(frames) || !frames.HasAnimation(animation) || frames.GetFrameCount(animation) == 0) return null;
        var texture = frames.GetFrameTexture(animation, 0);
        return HasScript(texture) ? null : texture;
    }

    private static bool HasScript(Resource resource)
    {
        if (resource == null) return false;
        using var script = resource.GetScript();
        return script.VariantType != Variant.Type.Nil;
    }

    private void Enqueue(CanvasItem replica)
    {
        var key = KeyFor(replica);
        if (_submitted.Contains(key) || !_pending.Add(key))
        {
            Reused++;
            replica.Free();
            return;
        }
        _batch.Add((replica, key));
    }

    // A paused or minimized renderer can stop emitting FramePostDraw while
    // SceneTree keeps ticking. Never make room entry depend on that signal.
    internal async Task WaitForDrawAsync()
    {
        if (!Active) return;
        bool drawn = false;
        void AfterDraw() => drawn = true;
        RenderingServer.FramePostDraw += AfterDraw;
        try
        {
            for (int frame = 0; frame < 2 && !drawn && Active; frame++)
                await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
            if (drawn) PostDraws++;
            else _drawUnavailable = true;
        }
        finally { RenderingServer.FramePostDraw -= AfterDraw; }
    }

    internal async Task FlushAsync()
    {
        if (_batch.Count == 0)
            return;
        try
        {
            if (!Active)
                return;
            Vector2 size = _host.GetViewport().GetVisibleRect().Size;
            for (int i = 0; i < _batch.Count; i++)
            {
                var node = _batch[i].Node;
                _surface.AddChild(node);
                Vector2 position = size * 0.5f + new Vector2((i % 3 - 1) * 80, (i / 3) * 80 - 40);
                if (node is Node2D node2D)
                    node2D.Position += position;
                else if (node is Control control)
                    control.Position += position - control.Size * 0.5f;
                if (node is GpuParticles2D gpu)
                {
                    gpu.Restart();
                    // Force a simulation step even on a fast/high-refresh frame.
                    gpu.RequestParticlesProcess(1.0f / 30.0f);
                }
                else if (node is CpuParticles2D cpu)
                    cpu.Restart();
            }
            PeakBatch = Math.Max(PeakBatch, _batch.Count);
            // A complete process iteration before each post-draw avoids accepting
            // the tail of the frame that was already in progress when we attached.
            // This is render submission evidence, NOT a GPU fence/cache flush.
            for (int frame = 0; frame < 2 && Active; frame++)
            {
                if (_deadline.HasValue)
                    await WaitForDrawAsync();
                else
                {
                    await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
                    if (!Active)
                        return;
                    await _tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    PostDraws++;
                }
            }
            if (!Active)
                return;
            foreach (var entry in _batch)
            {
                if (!_deadline.HasValue) PinVisual(entry.Node);
                _submitted.Add(entry.Key);
                Drawn++;
            }
        }
        finally
        {
            foreach (var entry in _batch)
                if (Valid(entry.Node))
                    entry.Node.Free();
            _batch.Clear();
            _pending.Clear();
        }
    }

    internal static CanvasItem CreateReplica(CanvasItem source, out string reason)
    {
        reason = null;
        CanvasItem replica;
        switch (source)
        {
            case GpuParticles2D gpu:
                if (gpu.ProcessMaterial == null)
                {
                    reason = "gpu_process_material_missing";
                    return null;
                }
                Material processMaterial = gpu.ProcessMaterial;
                ParticleProcessMaterial isolatedProcess = null;
                if (processMaterial is ParticleProcessMaterial originalProcess && !originalProcess.ParticleFlagDisableZ
                    && originalProcess.Gravity == new Vector3(0, -9.8f, 0))
                {
                    // GPUParticles2D.set_process_material auto-normalizes this
                    // exact shape in-place. Isolate only that case, then restore
                    // its actual shader shape after assigning the copy.
                    isolatedProcess = (ParticleProcessMaterial)originalProcess.Duplicate(false);
                    processMaterial = isolatedProcess;
                }
                replica = new GpuParticles2D
                {
                    Amount = 2, AmountRatio = 1, OneShot = false, Emitting = true,
                    Lifetime = 0.1, Explosiveness = 1, Preprocess = 0, SpeedScale = 1,
                    FixedFps = 0, LocalCoords = true,
                    VisibilityRect = new Rect2(-1024, -1024, 2048, 2048),
                    Texture = gpu.Texture ?? WhiteTexture(), ProcessMaterial = processMaterial,
                    DrawOrder = gpu.DrawOrder, TrailEnabled = gpu.TrailEnabled,
                    TrailLifetime = Math.Min(gpu.TrailLifetime, 0.1),
                    TrailSections = gpu.TrailSections, TrailSectionSubdivisions = gpu.TrailSectionSubdivisions,
                    // Never copy a NodePath that could target a live sub-emitter.
                };
                if (isolatedProcess != null)
                {
                    isolatedProcess.ParticleFlagDisableZ = false;
                    isolatedProcess.Gravity = new Vector3(0, -9.8f, 0);
                }
                break;
            case CpuParticles2D cpu:
                replica = new CpuParticles2D
                {
                    Amount = 2, OneShot = false, Emitting = true, Lifetime = 0.1,
                    Explosiveness = 1, Preprocess = 0, SpeedScale = 1, FixedFps = 0,
                    LocalCoords = true, Gravity = Vector2.Zero,
                    Texture = cpu.Texture ?? WhiteTexture(), DrawOrder = cpu.DrawOrder,
                };
                break;
            case Line2D line:
                var copy = new Line2D
                {
                    Texture = line.Texture, TextureMode = line.TextureMode, Width = 10,
                    JointMode = line.JointMode, BeginCapMode = line.BeginCapMode,
                    EndCapMode = line.EndCapMode, Antialiased = line.Antialiased,
                };
                copy.AddPoint(new Vector2(-24, -16));
                copy.AddPoint(new Vector2(8, -16));
                copy.AddPoint(new Vector2(24, 16));
                replica = copy;
                break;
            case AnimatedSprite2D animated:
            {
                using var animation = animated.Animation;
                var first = FirstFrame(animated.SpriteFrames, animation);
                if (first == null || HasScript(EffectiveMaterial(animated)))
                {
                    reason = "animated_sprite_no_safe_frame";
                    return null;
                }
                // Snapshot only. No playback, frame-change signals or scripted node.
                replica = new Sprite2D
                {
                    Texture = first, Transform = animated.Transform, Centered = animated.Centered,
                    Offset = animated.Offset, FlipH = animated.FlipH, FlipV = animated.FlipV,
                    Modulate = animated.Modulate, SelfModulate = animated.SelfModulate,
                };
                break;
            }
            case Sprite2D sprite:
                var spriteCopy = new Sprite2D
                {
                    Texture = sprite.Texture ?? WhiteTexture(), Centered = true,
                    Hframes = sprite.Hframes, Vframes = sprite.Vframes, Frame = sprite.Frame,
                    RegionEnabled = sprite.RegionEnabled, RegionRect = sprite.RegionRect,
                    RegionFilterClipEnabled = sprite.RegionFilterClipEnabled,
                    FlipH = sprite.FlipH, FlipV = sprite.FlipV,
                };
                Fit(spriteCopy, spriteCopy.GetRect());
                replica = spriteCopy;
                break;
            case MeshInstance2D mesh:
                if (mesh.Mesh == null)
                {
                    reason = "mesh_generated_at_runtime";
                    return null;
                }
                var meshCopy = new MeshInstance2D { Mesh = mesh.Mesh, Texture = mesh.Texture };
                var aabb = mesh.Mesh.GetAabb();
                Fit(meshCopy, new Rect2(aabb.Position.X, aabb.Position.Y, aabb.Size.X, aabb.Size.Y));
                replica = meshCopy;
                break;
            case MultiMeshInstance2D multi:
                if (multi.Multimesh?.Mesh == null || multi.Multimesh.TransformFormat != MultiMesh.TransformFormatEnum.Transform2D)
                {
                    reason = "multimesh_missing_or_non2d";
                    return null;
                }
                var buffer = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
                    UseColors = multi.Multimesh.UseColors, UseCustomData = multi.Multimesh.UseCustomData,
                    Mesh = multi.Multimesh.Mesh, InstanceCount = 1,
                };
                buffer.SetInstanceTransform2D(0, Transform2D.Identity);
                if (buffer.UseColors) buffer.SetInstanceColor(0, Colors.White);
                if (buffer.UseCustomData) buffer.SetInstanceCustomData(0, Colors.White);
                replica = new MultiMeshInstance2D { Multimesh = buffer, Texture = multi.Texture };
                break;
            case Polygon2D polygon:
                if (!polygon.Skeleton.IsEmpty)
                {
                    reason = "skinned_polygon_requires_skeleton";
                    return null;
                }
                Vector2[] points = polygon.Polygon;
                if (points.Length < 3)
                {
                    reason = "polygon_generated_at_runtime";
                    return null;
                }
                var polygonCopy = new Polygon2D { Polygon = points, UV = polygon.UV, Texture = polygon.Texture };
                var bounds = new Rect2(points[0], Vector2.Zero);
                foreach (Vector2 point in points)
                    bounds = bounds.Expand(point);
                Fit(polygonCopy, bounds);
                replica = polygonCopy;
                break;
            case CanvasGroup group:
                var groupCopy = new CanvasGroup { FitMargin = group.FitMargin, ClearMargin = group.ClearMargin, UseMipmaps = group.UseMipmaps };
                groupCopy.AddChild(new ColorRect { Position = new Vector2(-32, -32), Size = new Vector2(64, 64), Color = Colors.White });
                replica = groupCopy;
                break;
            case ColorRect:
                replica = new ColorRect { Size = new Vector2(64, 64), Color = Colors.White };
                break;
            case NinePatchRect patch:
                replica = new NinePatchRect
                {
                    Texture = patch.Texture ?? WhiteTexture(), Size = new Vector2(64, 64),
                    RegionRect = patch.RegionRect, DrawCenter = patch.DrawCenter,
                    PatchMarginLeft = patch.PatchMarginLeft, PatchMarginTop = patch.PatchMarginTop,
                    PatchMarginRight = patch.PatchMarginRight, PatchMarginBottom = patch.PatchMarginBottom,
                    AxisStretchHorizontal = patch.AxisStretchHorizontal, AxisStretchVertical = patch.AxisStretchVertical,
                };
                break;
            case TextureRect texture:
                replica = new TextureRect
                {
                    Texture = texture.Texture ?? WhiteTexture(), Size = new Vector2(64, 64),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                };
                break;
            case Label label:
                var labelCopy = new Label { Text = "Ag0123456789", Size = new Vector2(128, 64), LabelSettings = label.LabelSettings };
                labelCopy.AddThemeFontOverride("font", label.GetThemeFont("font"));
                labelCopy.AddThemeFontSizeOverride("font_size", label.GetThemeFontSize("font_size"));
                replica = labelCopy;
                break;
            default:
                // Plain containers do not draw. Native extensions/custom _Draw
                // cannot be safely impersonated by a rectangle or a particle.
                string nativeClass = source.GetClass();
                if (nativeClass != "Node2D" && nativeClass != "Control")
                    reason = "unsupported_draw_type:" + nativeClass;
                return null;
        }
        replica.Material = ShaderCompatibilityPatches.ResolveWarmupMaterial(EffectiveMaterial(source));
        replica.UseParentMaterial = false;
        replica.Visible = true;
        replica.LightMask = source.LightMask;
        replica.TextureFilter = source.TextureFilter;
        replica.TextureRepeat = source.TextureRepeat;
        for (CanvasItem parent = ParentItem(source); parent != null; parent = ParentItem(parent))
        {
            if (replica.TextureFilter == CanvasItem.TextureFilterEnum.ParentNode)
                replica.TextureFilter = parent.TextureFilter;
            if (replica.TextureRepeat == CanvasItem.TextureRepeatEnum.ParentNode)
                replica.TextureRepeat = parent.TextureRepeat;
            if (replica.TextureFilter != CanvasItem.TextureFilterEnum.ParentNode
                && replica.TextureRepeat != CanvasItem.TextureRepeatEnum.ParentNode)
                break;
        }
        if (replica is Control control)
            control.MouseFilter = Control.MouseFilterEnum.Ignore;
        return replica;
    }

    private static Material EffectiveMaterial(CanvasItem source)
    {
        CanvasItem current = source;
        // Godot stops inheritance at top-level items, CanvasLayer and ordinary
        // non-CanvasItem parents. With no parent item, the local material wins.
        while (current.UseParentMaterial && ParentItem(current) is CanvasItem parent)
            current = parent;
        return current.Material;
    }

    private static CanvasItem ParentItem(CanvasItem item) => item.TopLevel ? null : item.GetParent() as CanvasItem;

    private static void Fit(Node2D node, Rect2 bounds)
    {
        float side = Math.Max(Math.Abs(bounds.Size.X), Math.Abs(bounds.Size.Y));
        float scale = side > 0 ? 64 / side : 1;
        node.Scale = new Vector2(scale, scale);
        node.Position = -(bounds.Position + bounds.Size * 0.5f) * scale;
    }

    private static Texture2D WhiteTexture()
    {
        if (_white == null)
        {
            using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
            image.Fill(Colors.White);
            _white = ImageTexture.CreateFromImage(image);
        }
        return _white;
    }

    private static DrawKey KeyFor(CanvasItem item)
    {
        Material material = item.Material;
        ulong identity = material is ShaderMaterial shader ? Id(shader.Shader) : Id(material);
        int flags = ((int)item.TextureFilter << 16) | ((int)item.TextureRepeat << 20);
        Resource process = null, texture = null, geometry = null;
        switch (item)
        {
            case GpuParticles2D gpu:
                process = gpu.ProcessMaterial; texture = gpu.Texture;
                flags |= gpu.TrailEnabled ? 1 : 0;
                flags |= (int)gpu.DrawOrder << 4;
                break;
            case CpuParticles2D cpu: texture = cpu.Texture; flags |= (int)cpu.DrawOrder << 4; break;
            case Line2D line:
                texture = line.Texture;
                flags |= (int)line.TextureMode | ((int)line.JointMode << 2) | ((int)line.BeginCapMode << 4)
                    | ((int)line.EndCapMode << 6) | (line.Antialiased ? 256 : 0);
                break;
            case Sprite2D sprite: texture = sprite.Texture; break;
            case MeshInstance2D mesh: texture = mesh.Texture; geometry = mesh.Mesh; break;
            case MultiMeshInstance2D multi:
                texture = multi.Texture; geometry = multi.Multimesh.Mesh;
                flags |= (multi.Multimesh.UseColors ? 1 : 0) | (multi.Multimesh.UseCustomData ? 2 : 0);
                break;
            case Polygon2D polygon: texture = polygon.Texture; break;
            case NinePatchRect patch: texture = patch.Texture; break;
            case TextureRect rect: texture = rect.Texture; break;
            case Label label: texture = label.GetThemeFont("font"); break;
            case CanvasGroup group: flags |= group.UseMipmaps ? 1 : 0; break;
        }
        // Shader identity (not merely source text) is intentional: a newly
        // created shader has a different native program/cache lifetime.
        return new DrawKey(item.GetType(), identity, Id(process), Id(texture), flags, Id(geometry), item.LightMask);
    }

    private static void PinVisual(CanvasItem item)
    {
        PinMaterial(item.Material);
        switch (item)
        {
            case GpuParticles2D gpu: PinMaterial(gpu.ProcessMaterial); Pin(gpu.Texture); break;
            case CpuParticles2D cpu: Pin(cpu.Texture); break;
            case Sprite2D sprite: Pin(sprite.Texture); break;
            case Line2D line: Pin(line.Texture); break;
            case MeshInstance2D mesh: Pin(mesh.Mesh); Pin(mesh.Texture); break;
            // Keep the mesh, not the throwaway MultiMesh instance buffer.
            case MultiMeshInstance2D multi: Pin(multi.Multimesh.Mesh); Pin(multi.Texture); break;
            case Polygon2D polygon: Pin(polygon.Texture); break;
            case TextureRect rect: Pin(rect.Texture); break;
            case NinePatchRect patch: Pin(patch.Texture); break;
            case Label label: Pin(label.GetThemeFont("font")); Pin(label.LabelSettings); break;
        }
    }

    private static void PinMaterial(Material material)
    {
        Pin(material);
        if (material is ShaderMaterial shader)
            Pin(shader.Shader);
    }

    private static void Pin(Resource resource)
    {
        if (Valid(resource))
            PinnedResources.TryAdd(resource.GetInstanceId(), resource);
    }

    private void Report(string reason, CanvasItem source)
    {
        if (!_deadline.HasValue && _reported.Add(reason))
            PatchHelper.Log($"Render replica coverage gap: reason={reason} node={source.Name}; static extraction only.");
    }

    internal void LogSummary(string scope)
    {
        PatchHelper.Log($"Render replica warmup: scope={scope} submitted={Drawn} reused={Reused} skipped={Skipped} failed={Failed} scripted_static_only={Scripted} peak_batch={PeakBatch} post_draws={PostDraws} pinned_resources={PinnedResourceCount}; submission is not GPU completion or disk-cache proof.");
    }

    private static bool Valid(GodotObject value) => value != null && GodotObject.IsInstanceValid(value);
    private static ulong Id(GodotObject value) => Valid(value) ? value.GetInstanceId() : 0;
    private readonly record struct DrawKey(Type Kind, ulong Material, ulong Process, ulong Texture, int Flags, ulong Geometry, int LightMask);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var entry in _batch)
            if (Valid(entry.Node))
                entry.Node.Free();
        _batch.Clear();
        _pending.Clear();
        if (Valid(_layer))
        {
            if (_deadline.HasValue) _layer.Free();
            else _layer.QueueFree();
        }
    }
}
