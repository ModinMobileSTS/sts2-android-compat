#nullable enable
using System;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// Combat backgrounds and the ancient event backgrounds (Neow at the start of a run): hide ambient particles, freeze
// animated layers, and optionally flatten them into one image. Applied when a background is created and again when
// an option changes while it is on screen, in both directions.
internal static class CombatBackgroundRendering
{
    private const string StateMeta = "sts2mobile_bg_state";
    private const string HiddenParticleMeta = "sts2mobile_hidden_particle";
    private const string ProcessModeMeta = "sts2mobile_bg_process_mode";
    private const int Particles = 1, Frozen = 2, Flattened = 4;

    // The plain combat background root; any other script in a background means it runs its own code
    private const string PlainBackgroundType = "NCombatBackground";

    private static readonly Type? AncientEventLayout = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Events.NAncientEventLayout");
    private static WeakReference<Node>? _ancientBackground;

    public static void Apply(Harmony harmony)
    {
        // After the effect patches, so a freeze or hidden particles they set up count as the background's own state
        // and come back when the background animation is switched on again
        RenderPatches.Patch(harmony, GameTypes.CombatBackground, "Create", typeof(CombatBackgroundRendering),
            postfix: nameof(AfterCreate), priority: Priority.Last);
        RenderPatches.Patch(harmony, AncientEventLayout, "InitializeVisuals", typeof(CombatBackgroundRendering),
            postfix: nameof(AfterAncientVisuals));
    }

    // The ancient background is the last child of the layout's background container
    private static void AfterAncientVisuals(object __instance)
    {
        if (Traverse.Create(__instance).Field("_ancientBgContainer").GetValue() is not Node container
            || container.GetChildCount() == 0)
            return;
        var background = container.GetChild(container.GetChildCount() - 1);
        _ancientBackground = new WeakReference<Node>(background);
        Update(background, allowFlatten: false);
    }

    private static void AfterCreate(object __result)
    {
        if (__result is Node background)
            Update(background);
    }

    // For option changes made in the settings while a fight is open
    public static void RefreshCurrent()
    {
        var room = GameTypes.CombatRoom == null ? null : Traverse.Create(GameTypes.CombatRoom).Property("Instance").GetValue();
        if (room != null && Traverse.Create(room).Property("Background").GetValue() is Node background
            && GodotObject.IsInstanceValid(background))
            Update(background);
        if (_ancientBackground != null && _ancientBackground.TryGetTarget(out var ancient)
            && GodotObject.IsInstanceValid(ancient) && ancient.IsInsideTree())
            Update(ancient, allowFlatten: false);
    }

    // Ancient event backgrounds hold the ancient herself (Tezcatara in Act 2), drawn partly outside the
    // background rects, so they are only frozen, never flattened into a snapshot
    private static void Update(Node background, bool allowFlatten = true)
    {
        if (IsScripted(background))
        {
            PatchHelper.Log($"Background {background.Name} has a scripted part; background options skipped");
            return;
        }

        var wanted = (RenderOptions.HideBackgroundParticles ? Particles : 0)
                     | (RenderOptions.FreezeCombatBackgrounds || RenderOptions.FlattenCombatBackgrounds ? Frozen : 0)
                     | (allowFlatten && RenderOptions.FlattenCombatBackgrounds ? Flattened : 0);
        var applied = background.HasMeta(StateMeta) ? background.GetMeta(StateMeta).AsInt32() : 0;
        if (wanted == applied) return;

        // A flattened image is a one-time snapshot, so any other change needs the live layers back first
        if (BackgroundFlattener.IsFlattened(background))
            BackgroundFlattener.Restore(background);

        if ((wanted & Particles) != (applied & Particles))
            SetParticlesHidden(background, (wanted & Particles) != 0);

        if ((wanted & Frozen) != (applied & Frozen))
        {
            if ((wanted & Frozen) != 0)
            {
                // Remembered so unfreezing keeps a freeze of the game or of the effect options (Waterfall Giant)
                if (!background.HasMeta(ProcessModeMeta)) background.SetMeta(ProcessModeMeta, (int)background.ProcessMode);
                background.ProcessMode = Node.ProcessModeEnum.Disabled;
                SpineThrottle.Apply(background, SpineRate.Frozen);
            }
            else
            {
                background.ProcessMode = background.HasMeta(ProcessModeMeta)
                    ? (Node.ProcessModeEnum)background.GetMeta(ProcessModeMeta).AsInt32()
                    : Node.ProcessModeEnum.Inherit;
                if (background.HasMeta(ProcessModeMeta)) background.RemoveMeta(ProcessModeMeta);
                SpineThrottle.Restore(background);
            }
        }

        background.SetMeta(StateMeta, wanted);
        if ((wanted & Flattened) == 0) return;
        if (background.IsNodeReady())
            BackgroundFlattener.Schedule(background);
        else
            background.Connect(Node.SignalName.Ready, Callable.From(() => BackgroundFlattener.Schedule(background)),
                (uint)GodotObject.ConnectFlags.OneShot);
    }

    // A background that runs its own code can take part in what happens on screen: the Kaiser Crab's arms
    // (Crusher and Rocket) are animated inside its background, and a mod's background may hold its own creatures.
    // Freezing or flattening those would stop or hide them, so any script (C# or GDScript) below the plain
    // background root means hands off. Plain layers are scenes of textures and particles without scripts.
    private static bool IsScripted(Node background)
    {
        if (HasScript(background) && background.GetType().Name != PlainBackgroundType) return true;
        foreach (var child in background.FindChildren("*", recursive: true, owned: false))
        {
            if (HasScript(child)) return true;
        }
        return false;
    }

    private static bool HasScript(Node node) => node.GetScript().VariantType != Variant.Type.Nil;

    private static void SetParticlesHidden(Node background, bool hidden)
    {
        foreach (var child in background.FindChildren("*", recursive: true, owned: false))
        {
            if (child is not (GpuParticles2D or CpuParticles2D)) continue;
            var item = (CanvasItem)child;
            if (hidden && item.Visible)
            {
                item.SetMeta(HiddenParticleMeta, true);
                SetEmitting(item, false);
                item.Visible = false;
            }
            else if (!hidden && item.HasMeta(HiddenParticleMeta))
            {
                item.RemoveMeta(HiddenParticleMeta);
                item.Visible = true;
                SetEmitting(item, true);
            }
        }
    }

    private static void SetEmitting(CanvasItem particles, bool emitting)
    {
        if (particles is GpuParticles2D gpu) gpu.Emitting = emitting;
        else if (particles is CpuParticles2D cpu) cpu.Emitting = emitting;
    }
}

// A frozen combat background is 6+ full-screen layers that never change. Render them once into a
// SubViewport and draw only the resulting texture from then on: one full-screen layer instead of 6+.
internal static class BackgroundFlattener
{
    private const string ViewportName = "FlattenedBgViewport";
    private const string ImageName = "FlattenedBg";
    private const string IndexMeta = "sts2mobile_bg_index";

    public static bool IsFlattened(Node background) => background.GetParent()?.Name == ViewportName;

    public static void Schedule(Node background)
    {
        // Give layers and textures a moment to settle before taking the snapshot
        RenderPatches.After(background, 0.3, () =>
        {
            if (GodotObject.IsInstanceValid(background) && background.IsInsideTree()
                && RenderOptions.FlattenCombatBackgrounds && !IsFlattened(background))
                Flatten(background);
        });
    }

    private static void Flatten(Node background)
    {
        if (background.GetParent() is not Control container) return;

        // Capture in the container's own coordinates rather than screen space, so camera zoom (elites/bosses)
        // and screen shake keep applying to the flattened image exactly as they did to the original layers.
        var bounds = LocalBounds(container, background);
        if (bounds.Size.X < 1 || bounds.Size.Y < 1) return;

        var viewport = new SubViewport
        {
            Name = ViewportName,
            Size = new Vector2I(Math.Min(Mathf.CeilToInt(bounds.Size.X), 4096), Math.Min(Mathf.CeilToInt(bounds.Size.Y), 4096)),
            TransparentBg = true,
            Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once
        };
        var index = background.GetIndex();
        background.SetMeta(IndexMeta, index);
        container.AddChild(viewport);
        // Only valid once the viewport is in the tree
        viewport.CanvasTransform = new Transform2D(0, -bounds.Position);
        container.RemoveChild(background);
        viewport.AddChild(background);

        // Sprite2D, not a Control: the background's parent may be a Container that would re-layout a Control child
        var image = new Sprite2D
        {
            Name = ImageName,
            Texture = viewport.GetTexture(),
            Centered = false,
            Position = bounds.Position
        };
        container.AddChild(image);
        // In the background's own place, so it draws in the same order among the container's children
        container.MoveChild(image, index);
        PatchHelper.Log($"Flattened combat background {background.Name} into a {viewport.Size} texture at local {bounds.Position}");
    }

    // Puts the live layers back where they were and drops the snapshot
    public static void Restore(Node background)
    {
        if (background.GetParent() is not SubViewport viewport || viewport.GetParent() is not Node container) return;
        // Drop the image first, so the background goes back to exactly its old index
        if (container.GetNodeOrNull(ImageName) is { } image)
        {
            container.RemoveChild(image);
            image.QueueFree();
        }
        viewport.RemoveChild(background);
        container.AddChild(background);
        if (background.HasMeta(IndexMeta))
            container.MoveChild(background, Math.Min(background.GetMeta(IndexMeta).AsInt32(), container.GetChildCount() - 1));
        viewport.QueueFree();
        PatchHelper.Log($"Restored combat background {background.Name} from its flattened image");
    }

    // Union of all visible Control rects of the background, in the container's local coordinates
    private static Rect2 LocalBounds(Control container, Node background)
    {
        var toLocal = container.GetGlobalTransform().AffineInverse();
        Rect2? bounds = null;
        var nodes = background.FindChildren("*", recursive: true, owned: false);
        nodes.Add(background);
        foreach (var node in nodes)
        {
            if (node is not Control { Visible: true } control) continue;
            var rect = toLocal * control.GetGlobalRect();
            if (rect.Size.X < 1 || rect.Size.Y < 1) continue;
            bounds = bounds?.Merge(rect) ?? rect;
        }
        return bounds ?? new Rect2();
    }
}
