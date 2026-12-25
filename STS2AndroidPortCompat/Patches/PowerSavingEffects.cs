using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string CombatRoomScene = "res://scenes/rooms/combat_room.tscn";
    private const string Vfx = "res://scenes/vfx/";
    private const string RadialShader = "res://shaders/radial_blur.gdshader";
    private const string DistortionShader = "res://shaders/vfx/distortion/vfx_screen_distortion_outward_shader.gdshader";
    private const string ScreamShader = "res://shaders/vfx/scream/vfx_scream_distortion_polar_shader.gdshader";
    private const string ChromaticShader = "res://shaders/vfx/common/vfx_screen_chromatic_aberration_shader.gdshader";
    private const string WaterShader = "res://shaders/vfx/vfx_water_reflection.gdshader";
    private const string WaterPostShader = "res://shaders/vfx/vfx_water_reflection_post.gdshader";
    private const string SandPostShader = "res://shaders/vfx/the_insatiable_sand_fall_2.gdshader";

    private static class EffectNames
    {
        internal static readonly StringName Culled = "_sts2_culled_screen_effect";
        internal static readonly NodePath Copy = new("BackBufferCopy");
        internal static readonly NodePath Laser = new("laser/BackBufferCopy");
        internal static readonly NodePath End = new("end/BackBufferCopy");
        internal static readonly NodePath Impact = new("impact_vfx_container/pivot/BackBufferCopy");
        internal static readonly NodePath Finale = new("hit_center_container/BackBufferCopy");
        internal static readonly NodePath Passive = new("passive_activated_particles/BackBufferCopy");
    }

    private static void InstallPowerEffects(Harmony harmony)
    {
        PatchHelper.Patch(harmony, typeof(NCombatRoom), nameof(Node._Ready),
            postfix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(ObserveCombatEffects)));
        var orbs = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Orbs.NOrbVfx");
        if (orbs != null)
            PatchHelper.Patch(harmony, orbs, nameof(Node._Ready),
                postfix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(GlassOrbReady)));
    }

    // Both the explicit copy and the draw that requests hint_screen_texture
    // must go away. Visible is owned by the game's playback (including laser
    // restarts); a zero layer culls only this leaf without changing its signals.
    private static void Cull(CanvasItem leaf)
    {
        leaf.VisibilityLayer = 0;
        leaf.SetMeta(EffectNames.Culled, true);
    }

    private static bool Culled(CanvasItem item) => item.VisibilityLayer == 0 && item.HasMeta(EffectNames.Culled);

    private static bool Scripted(GodotObject obj)
    {
        using var script = obj.GetScript();
        return script.VariantType != Variant.Type.Nil;
    }

    private static bool IsScreenLeaf(CanvasItem leaf, string materialPath, string shaderPath) =>
        leaf.GetChildCount(true) == 0 && !leaf.UseParentMaterial && !Scripted(leaf) &&
        leaf.Material is ShaderMaterial { Shader: { } shader } material && material.ResourcePath == materialPath &&
        shader.ResourcePath == shaderPath && !Scripted(material) && !Scripted(shader) && PowerSavingBackgrounds.IsStock(shaderPath);

    // Run before the game caches Rect.Material. The tween still runs on an
    // isolated material, and compatibility refreshes must not change its target.
    private static void PrepareRadialBlur(NRadialBlurVfx __instance)
    {
        if (__instance.GetType() != typeof(NRadialBlurVfx) || __instance.CopyMode != BackBufferCopy.CopyModeEnum.Viewport ||
            __instance.GetParent() is not NCombatRoom { SceneFilePath: CombatRoomScene } room || room.GetType() != typeof(NCombatRoom) ||
            __instance.Owner != room ||
            __instance.GetChildCount(true) != 1 || __instance.GetNodeOrNull<ColorRect>(Names.Rect) is not { } rect ||
            rect.Owner != room || !IsScreenLeaf(rect, CombatRoomScene + "::ShaderMaterial_0pvaj", RadialShader) ||
            !PowerSavingBackgrounds.IsStock(CombatRoomScene)) return;
        rect.Material = (ShaderMaterial)rect.Material.Duplicate();
        Cull(rect);
        __instance.CopyMode = BackBufferCopy.CopyModeEnum.Disabled;
    }

    // Watch direct children of the stock combat hosts only. No SceneTree
    // subscription, global AddChild patch or scan when shader compatibility is off.
    private static void ObserveCombatEffects(NCombatRoom __instance)
    {
        if (__instance.GetType() != typeof(NCombatRoom) || __instance.SceneFilePath != CombatRoomScene ||
            !PowerSavingBackgrounds.IsStock(CombatRoomScene)) return;
        Observe(__instance.CombatVfxContainer);
        Observe(__instance.BackCombatVfxContainer);

        void Observe(Control host)
        {
            if (host == null || host.Owner != __instance || Scripted(host)) return;
            var callback = Callable.From<Node>(CombatEffectEntered);
            if (host.IsConnected(Node.SignalName.ChildEnteredTree, callback)) return;
            host.Connect(Node.SignalName.ChildEnteredTree, callback);
            for (int i = 0, count = host.GetChildCount(); i < count; i++) CombatEffectEntered(host.GetChild(i));
        }
    }

    private static void GlassOrbReady(Node __instance)
    {
        const string scene = "res://scenes/orbs/orb_visuals/glass_orb.tscn";
        if (__instance.GetType().Assembly == typeof(NGame).Assembly && __instance.SceneFilePath == scene &&
            NCombatRoom.Instance is { SceneFilePath: CombatRoomScene } room && room.IsAncestorOf(__instance) &&
            PowerSavingBackgrounds.IsStock(scene))
            ReduceCopy(__instance, EffectNames.Passive, ChromaticShader);
    }

    private static void CombatEffectEntered(Node node)
    {
        if (node is not Node2D || node.GetType().Assembly != typeof(NGame).Assembly) return;
        string scene = node.SceneFilePath;
        switch (scene)
        {
            case Vfx + "vfx_heavy_blunt.tscn":
            case Vfx + "vfx_starry_impact.tscn":
            case Vfx + "orbs/plasma/vfx_plasma_orb_evoke.tscn":
                if (PowerSavingBackgrounds.IsStock(scene)) ReduceCopy(node, EffectNames.Copy, DistortionShader);
                break;
            case Vfx + "vfx_grand_finale_impact.tscn":
                if (PowerSavingBackgrounds.IsStock(scene)) ReduceCopy(node, EffectNames.Finale, DistortionShader);
                break;
            case Vfx + "vfx_large_magic_missile.tscn":
                if (PowerSavingBackgrounds.IsStock(scene)) ReduceCopy(node, EffectNames.Impact, DistortionShader);
                break;
            case Vfx + "vfx_hyperbeam.tscn":
                if (!PowerSavingBackgrounds.IsStock(scene)) return;
                ReduceCopy(node, EffectNames.Laser, DistortionShader);
                ReduceCopy(node, EffectNames.End, DistortionShader);
                break;
            case Vfx + "vfx_scream.tscn":
            case Vfx + "vfx_spooky_scream.tscn":
                if (PowerSavingBackgrounds.IsStock(scene)) ReduceCopy(node, EffectNames.Copy, ScreamShader);
                break;
            case Vfx + "orbs/glass/vfx_glass_orb_evoke.tscn":
            case Vfx + "orbs/glass/vfx_glass_orb_evoke_impact.tscn":
                if (PowerSavingBackgrounds.IsStock(scene)) ReduceCopy(node, EffectNames.Copy, ChromaticShader);
                break;
        }
    }

    private static void ReduceCopy(Node root, NodePath path, string shader)
    {
        var copy = root.GetNodeOrNull<BackBufferCopy>(path);
        if (copy == null || copy.Owner != root || copy.CopyMode != BackBufferCopy.CopyModeEnum.Viewport ||
            Scripted(copy) || copy.GetChildCount(true) != 1 || copy.GetChild(0, true) is not GpuParticles2D leaf ||
            leaf.Owner != root) return;
        string scene = leaf.SceneFilePath;
        string material = (shader, scene) switch
        {
            (DistortionShader, Vfx + "distortions/vfx_outward_screen_distortion.tscn") => "res://materials/vfx/distortion/vfx_screen_distortion_ring.tres",
            (ScreamShader, Vfx + "scream/vfx_scream_distortion_polar.tscn") => "res://materials/vfx/scream/vfx_scream_distortion_polar.tres",
            (ScreamShader, Vfx + "scream/vfx_scream_squiggly_distortion_polar.tscn") => "res://materials/vfx/scream/vfx_scream_squiggly_distortion_polar.tres",
            (ChromaticShader, Vfx + "common/vfx_screen_chromatic_aberration.tscn") => "res://materials/vfx/common/vfx_screen_chromatic_aberration.tres",
            _ => null,
        };
        if (material == null || !IsScreenLeaf(leaf, material, shader) ||
            !PowerSavingBackgrounds.IsStock(scene) || !PowerSavingBackgrounds.IsStock(material)) return;
        Cull(leaf);
        copy.CopyMode = BackBufferCopy.CopyModeEnum.Disabled;
    }

    // Called only by the audited background walk. The local water shader
    // distorts its own artwork; the post passes are separate refraction sheets.
    internal static void ReduceBackgroundRefraction(CanvasItem item)
    {
        if (!PowerSavingEnabled || item is not (Sprite2D or TextureRect)) return;
        if (item.Material is not ShaderMaterial { Shader: { } shader } material)
        {
            if (item is TextureRect { ClipChildren: CanvasItem.ClipChildrenMode.AndDraw } mask) ReduceDockLights(mask);
            return;
        }
        string path = shader.ResourcePath;
        if (path is not (WaterShader or WaterPostShader or SandPostShader) || item.UseParentMaterial ||
            Scripted(item) || Scripted(material) || Scripted(shader) || !PowerSavingBackgrounds.IsStock(path)) return;
        string scene = item.SceneFilePath;
        if (scene.Length == 0) scene = item.Owner?.SceneFilePath;
        string source = material.ResourcePath;
        if (string.IsNullOrEmpty(scene) || !source.StartsWith(scene, StringComparison.Ordinal) ||
            !source.AsSpan(scene.Length).StartsWith("::ShaderMaterial_", StringComparison.Ordinal)) return;
        if (path == WaterShader && item is TextureRect && WaterLayer(scene))
            item.Material = null;
        else if (item is Sprite2D && item.GetChildCount(true) == 0 && (path, scene) is
            (WaterPostShader, "res://scenes/events/background_scenes/neow.tscn") or
            (SandPostShader, "res://scenes/backgrounds/the_insatiable_boss/the_insatiable_boss_background.tscn" or
                "res://scenes/backgrounds/waterfall_giant_boss/layers/waterfall_giant_boss_bg_00_a.tscn"))
            Cull(item);
    }

    private static bool WaterLayer(string scene)
    {
        if (scene is "res://scenes/events/background_scenes/orobas.tscn" or "res://scenes/events/background_scenes/tanx.tscn" or
            "res://scenes/rest_site/underdocks_rest_site.tscn") return true;
        // Stock battle layers repeat the zone: glory/layers/glory_bg_03_a.tscn.
        const string backgrounds = "res://scenes/backgrounds/";
        const string layers = "/layers/";
        if (!scene.StartsWith(backgrounds, StringComparison.Ordinal)) return false;
        var path = scene.AsSpan(backgrounds.Length);
        int slash = path.IndexOf(layers, StringComparison.Ordinal);
        if (slash < 0) return false;
        var zone = path[..slash];
        var file = path[(slash + layers.Length)..];
        if (!file.StartsWith(zone, StringComparison.Ordinal)) return false;
        var suffix = file[zone.Length..];
        if (suffix is "_bg_00_a.tscn") return zone is "lagavulin_matriarch_boss" or "soul_fysh_boss" or "underdocks";
        return suffix is "_bg_03_a.tscn" or "_bg_03_b.tscn" or "_bg_03_c.tscn" &&
            zone is "glory" or "kaiser_crab_boss" or "knowledge_demon_boss" or "lagavulin_matriarch_boss" or
                "queen_boss" or "soul_fysh_boss" or "test_subject_boss" or "underdocks";
    }
}
