#nullable enable
using System;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// Combat backgrounds: hide ambient particles, freeze animated layers, and optionally flatten them into one image
internal static class CombatBackgroundRendering
{
    public static void Apply(Harmony harmony) =>
        RenderPatches.Patch(harmony, GameTypes.CombatBackground, "Create", typeof(CombatBackgroundRendering),
            postfix: nameof(AfterCreate));

    private static void AfterCreate(object __result)
    {
        if (__result is not Node background) return;

        if (RenderOptions.HideBackgroundParticles)
        {
            foreach (var child in background.FindChildren("*", recursive: true, owned: false))
            {
                switch (child)
                {
                    case GpuParticles2D gpu:
                        gpu.Emitting = false;
                        gpu.Visible = false;
                        break;
                    case CpuParticles2D cpu:
                        cpu.Emitting = false;
                        cpu.Visible = false;
                        break;
                }
            }
        }

        if (!RenderOptions.FreezeCombatBackgrounds && !RenderOptions.FlattenCombatBackgrounds) return;
        background.ProcessMode = Node.ProcessModeEnum.Disabled;
        SpineThrottle.Apply(background, SpineRate.Frozen);

        if (RenderOptions.FlattenCombatBackgrounds)
            background.Connect(Node.SignalName.Ready, Callable.From(() => BackgroundFlattener.Schedule(background)),
                (uint)GodotObject.ConnectFlags.OneShot);
    }
}

// A frozen combat background is 6+ full-screen layers that never change. Render them once into a
// SubViewport and draw only the resulting texture from then on: one full-screen layer instead of 6+.
internal static class BackgroundFlattener
{
    public static void Schedule(Node background)
    {
        // Give layers and textures a moment to settle before taking the snapshot
        RenderPatches.After(background, 0.3, () =>
        {
            if (GodotObject.IsInstanceValid(background) && background.IsInsideTree()) Flatten(background);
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
            Name = "FlattenedBgViewport",
            Size = new Vector2I(Math.Min(Mathf.CeilToInt(bounds.Size.X), 4096), Math.Min(Mathf.CeilToInt(bounds.Size.Y), 4096)),
            TransparentBg = true,
            Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once
        };
        container.AddChild(viewport);
        // Only valid once the viewport is in the tree
        viewport.CanvasTransform = new Transform2D(0, -bounds.Position);
        container.RemoveChild(background);
        viewport.AddChild(background);

        // Sprite2D, not a Control: the background's parent may be a Container that would re-layout a Control child
        var image = new Sprite2D
        {
            Name = "FlattenedBg",
            Texture = viewport.GetTexture(),
            Centered = false,
            Position = bounds.Position
        };
        container.AddChild(image);
        container.MoveChild(image, 0);
        PatchHelper.Log($"Flattened combat background {background.Name} into a {viewport.Size} texture at local {bounds.Position}");

        if (RenderOptions.SaveFlattenSnapshot) SaveSnapshot(container, viewport);
    }

    // Union of all visible Control rects of the background, in the container's local coordinates
    private static Rect2 LocalBounds(Control container, Node background)
    {
        var toLocal = container.GetGlobalTransform().AffineInverse();
        Rect2? bounds = null;
        foreach (var node in background.FindChildren("*", recursive: true, owned: false))
        {
            if (node is not Control { Visible: true } control) continue;
            var rect = toLocal * control.GetGlobalRect();
            if (rect.Size.X < 1 || rect.Size.Y < 1) continue;
            bounds = bounds?.Merge(rect) ?? rect;
        }
        return bounds ?? new Rect2();
    }

    private static void SaveSnapshot(Node anchor, SubViewport viewport)
    {
        RenderPatches.After(anchor, 1.0, () =>
        {
            if (!GodotObject.IsInstanceValid(viewport)) return;
            var snapshot = viewport.GetTexture().GetImage();
            snapshot.SavePng("user://flatten_debug.png");
            PatchHelper.Log($"Flatten snapshot {snapshot.GetWidth()}x{snapshot.GetHeight()} saved to user://flatten_debug.png");
        });
    }
}
