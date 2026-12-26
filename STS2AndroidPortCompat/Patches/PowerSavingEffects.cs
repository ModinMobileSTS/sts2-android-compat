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
        internal static readonly StringName Art = "_sts2_power_art", Noise2 = "noise_tex2";
        internal static readonly NodePath Copy = new("BackBufferCopy");
        internal static readonly NodePath Laser = new("laser/BackBufferCopy");
        internal static readonly NodePath End = new("end/BackBufferCopy");
        internal static readonly NodePath Impact = new("impact_vfx_container/pivot/BackBufferCopy");
        internal static readonly NodePath Finale = new("hit_center_container/BackBufferCopy");
        internal static readonly NodePath Passive = new("passive_activated_particles/BackBufferCopy");
    }

    private static void InstallPowerEffects(Harmony harmony)
    {
        InstallPowerUi(harmony);
        InstallPowerScreens(harmony);
        PowerMapDrawings.Apply(harmony);
        PowerCardIntent.Apply(harmony);
        PowerCardFaces.Apply(harmony);
        PowerUnderlay.Apply(harmony);
        PatchHelper.Patch(harmony, typeof(NCombatRoom), nameof(Node._Ready),
            postfix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(ObserveCombatEffects)));
        var orbs = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Orbs.NOrbVfx");
        if (orbs != null)
            PatchHelper.Patch(harmony, orbs, nameof(Node._Ready),
                postfix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(OrbReady)));
    }

    // The game's visibility and animation signals must remain untouched.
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

    // Never disable the copy without replacing its sole consumer, and never
    // replace a reader under an unfamiliar copy. Source paths establish
    // ownership; the code, including any helpers, selects the implementation.
    private static void ReplaceScreenLeaf(BackBufferCopy copy, CanvasItem leaf, string name)
    {
        if (leaf.GetChildCount(true) != 0 || leaf.UseParentMaterial || Scripted(leaf) ||
            leaf.Material is not ShaderMaterial source || !TryPowerMaterial(source, name, out var replacement)) return;
        leaf.Material = replacement;
        copy.CopyMode = BackBufferCopy.CopyModeEnum.Disabled;
    }

    // Run before the game caches Rect.Material. The tween still runs on an
    // isolated material, and compatibility refreshes must not change its target.
    private static void PrepareRadialBlur(NRadialBlurVfx __instance)
    {
        if (__instance.GetType() != typeof(NRadialBlurVfx) || __instance.CopyMode != BackBufferCopy.CopyModeEnum.Viewport ||
            __instance.GetParent() is not NCombatRoom { SceneFilePath: CombatRoomScene } room || room.GetType() != typeof(NCombatRoom) ||
            __instance.Owner != room ||
            __instance.GetChildCount(true) != 1 || __instance.GetNodeOrNull<ColorRect>(Names.Rect) is not { } rect ||
            rect.Owner != room || __instance.Material != null || !PowerSavingBackgrounds.IsStock(CombatRoomScene)) return;
        ReplaceScreenLeaf(__instance, rect, "radial");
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

    private static void OrbReady(Node __instance)
    {
        if (__instance.GetType().Assembly != typeof(NGame).Assembly || NCombatRoom.Instance is not { SceneFilePath: CombatRoomScene } room ||
            !room.IsAncestorOf(__instance)) return;
        PrepareArt(__instance);
        const string scene = "res://scenes/orbs/orb_visuals/glass_orb.tscn";
        if (__instance.SceneFilePath == scene && PowerSavingBackgrounds.IsStock(scene))
            ReduceCopy(__instance, EffectNames.Passive, ChromaticShader);
    }

    private static void CombatEffectEntered(Node node)
    {
        if (node is BackBufferCopy)
        {
            PowerDoom(node);
            return;
        }
        PrepareArt(node);
        if (node.GetType().Assembly != typeof(NGame).Assembly) return;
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
        string name = (shader, scene) switch
        {
            (DistortionShader, Vfx + "distortions/vfx_outward_screen_distortion.tscn") => "distortion",
            (ScreamShader, Vfx + "scream/vfx_scream_distortion_polar.tscn" or Vfx + "scream/vfx_scream_squiggly_distortion_polar.tscn") => "scream_distortion",
            (ChromaticShader, Vfx + "common/vfx_screen_chromatic_aberration.tscn") => "chromatic",
            _ => null,
        };
        if (name == null || copy.Material != null || !PowerSavingBackgrounds.IsStock(scene)) return;
        ReplaceScreenLeaf(copy, leaf, name);
    }
}
