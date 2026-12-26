using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string MobileShaders = "res://shaders/mobile_compat/";
    private const string FlatFire = MobileShaders + "stepped_fire_flat_compat.gdshader";
    private const string DarkFire = MobileShaders + "stepped_fire_dark_compat.gdshader";
    private const string AddFire = MobileShaders + "stepped_fire_add_compat.gdshader";
    private const string EyeFire = MobileShaders + "fire_shader_1_compat.gdshader";
    private static Harmony _pendingSpine;

    private static class SpineNames
    {
        internal static readonly StringName Reduced = "_sts2_reduced_spine_art";
        internal static readonly StringName DarkCore = "dark_core";
        internal static readonly StringName Distortion1 = "Distortion1Strength", Distortion2 = "Distortion2Strength";
        internal static readonly StringName Noise = "Noise1Texture", Mask = "NoiseMask";
        internal static readonly StringName EyeNoise = "NoiseTexture1", EyeMask = "Shape_Mask", Gradient = "top_gradient";
    }

    // Called only under the startup power switch. NCreatureVisuals has native
    // static initializers; wait for the first menu and any ordinary MOD patches.
    internal static void PrepareSpineEffects(Harmony harmony)
    {
        _pendingSpine = harmony;
        PatchHelper.Patch(harmony, typeof(NMainMenu), nameof(Node._Ready),
            postfix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(InstallSpineEffects)));
    }

    private static void InstallSpineEffects()
    {
        if (_pendingSpine is not { } harmony) return;
        _pendingSpine = null;
        PowerSavingBackgrounds.EnableStockLayers();
        InstallPowerArt(harmony);
        var ready = AccessTools.DeclaredMethod(typeof(NCreatureVisuals), nameof(Node._Ready), Type.EmptyTypes);
        if (ready?.ReturnType != typeof(void) || Harmony.GetPatchInfo(ready)?.Owners.Count > 0) return;
        PatchHelper.Patch(harmony, typeof(NCreatureVisuals), nameof(Node._Ready),
            postfix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(SpineVisualsReady)));
    }

    private static void SpineVisualsReady(NCreatureVisuals __instance)
    {
        // The game's Ready has resolved the native Spine body. Its child VFX
        // controllers have already disabled their attack and death emitters.
        if (__instance.GetType() != typeof(NCreatureVisuals)) return;
        ReduceSpineArt(__instance);
        PrepareArt(__instance);
    }

    private static void ReduceSpineArt(NCreatureVisuals __instance)
    {
        if (__instance.SpineBody?.BoundObject is not Node2D body ||
            body.Owner != __instance || body.HasMeta(SpineNames.Reduced)) return;
        List<CanvasItem> leaves = null;
        if (!CollectSpineArt(__instance, body, __instance, false, ref leaves) || leaves == null) return;
        body.SetMeta(SpineNames.Reduced, true);
        foreach (var leaf in leaves)
        {
            if (leaf is CpuParticles2D or GpuParticles2D) ReduceSpineParticles(leaf);
            else ReduceSpineLight(leaf, __instance.SceneFilePath);
        }
    }

    // Inspect the authored visual once, never the room or a live scene tree.
    // Defer all writes until sibling controllers have been checked: a script
    // may cache a material that belongs to a different slot in its own Ready.
    private static bool CollectSpineArt(NCreatureVisuals owner, Node2D body, Node parent, bool inBody, ref List<CanvasItem> leaves)
    {
        for (int i = 0, count = parent.GetChildCount(); i < count; ++i)
        {
            var child = parent.GetChild(i);
            if (child is AnimationMixer) return false;
            if (child.Owner != owner || child.SceneFilePath.Length != 0) continue;
            using var script = child.GetScript();
            if (script.VariantType != Variant.Type.Nil)
            {
                var type = child.GetType();
                if (type.Assembly == typeof(NGame).Assembly && type.Namespace == "MegaCrit.Sts2.Core.Nodes.Vfx" &&
                    type.Name is "NTheInsatiableVfx" or "NAmalgamVfx" or "NArchitectVfx" or "NBasicTrail" or
                        "NIroncladVfx" or "NNecrobinderVfx" or "NQueenVfx" or "NKinPriestVfx" or
                        "NSoulNexusVfx" or "NSpectralKnightVfx" or "NKnowledgeDemonVfx") continue;
                if (child is CpuParticles2D && script.AsGodotObject() is Script { ResourcePath: PowerSavingBackgrounds.LightScript } &&
                    PowerSavingBackgrounds.IsStock(PowerSavingBackgrounds.LightScript)) continue;
                return false;
            }
            if (inBody && child is CpuParticles2D or GpuParticles2D or Sprite2D or TextureRect or ColorRect)
            {
                var item = (CanvasItem)child;
                if (item.GetChildCount(true) == 0)
                {
                    if (!item.UseParentMaterial && !item.IsQueuedForDeletion()) (leaves ??= new()).Add(item);
                    continue;
                }
            }
            // A controller under a plain Node or Control still owns its targets,
            // but only transform chains under the actual rig can contribute art.
            bool attached = child == body || inBody && child is Node2D &&
                child.GetClass() is "Node2D" or "SpineSlotNode" or "SpineBoneNode";
            if (!CollectSpineArt(owner, body, child, attached, ref leaves)) return false;
        }
        return true;
    }

    private static void ReduceSpineParticles(CanvasItem item)
    {
        if (!item.Visible || item.Material is { } draw && (draw is not CanvasItemMaterial || Scripted(draw))) return;
        var cpu = item as CpuParticles2D;
        var gpu = item as GpuParticles2D;
        if (gpu != null ? !gpu.Emitting || gpu.OneShot || gpu.Explosiveness != 0 || gpu.AmountRatio != 1 || gpu.SpeedScale <= 0 ||
                          gpu.HasConnections(GpuParticles2D.SignalName.Finished) || !PowerSavingBackgrounds.Standard(gpu)
                        : !cpu.Emitting || cpu.OneShot || cpu.Explosiveness != 0 || cpu.SpeedScale <= 0 ||
                          cpu.HasConnections(CpuParticles2D.SignalName.Finished)) return;
        int amount = gpu != null ? gpu.Amount : cpu.Amount;
        if (amount < 8) return;
        using var name = item.Name;
        if (!AmbientSpineName(name.ToString(), gpu != null ? gpu.Preprocess > 0 : cpu.Preprocess > 0)) return;
        // Reduce work per step, not step frequency. Keep every emitter, its
        // transform, seed, lifetime, visibility and event-driven playback.
        int reduced = Math.Clamp(amount / 4, 4, 16);
        if (gpu != null) gpu.Amount = reduced;
        else cpu.Amount = reduced;
        PowerParticles.Mark(item);
    }

    private static bool AmbientSpineName(ReadOnlySpan<char> name, bool preheated)
    {
        // Match complete decoration names, not e.g. AttackDust or a sand intent.
        while (!name.IsEmpty && char.IsAsciiDigit(name[^1])) name = name[..^1];
        Span<char> compact = stackalloc char[32];
        int n = 0;
        foreach (char c in name)
        {
            if (c is ' ' or '_' or '-') continue;
            if (n == compact.Length) return false;
            compact[n++] = char.ToLowerInvariant(c);
        }
        ReadOnlySpan<char> key = compact[..n];
        if (key.StartsWith("ambient", StringComparison.Ordinal)) key = key[7..];
        else if (!preheated) return false;
        if (key.EndsWith("particles", StringComparison.Ordinal)) key = key[..^9];
        return key is "sand" or "sandclouds" or "dust" or "dustmotes" or "fog" or "mist" or "smoke" or
            "ash" or "embers" or "fireflies" or "snow" or "stars" or "sparks" or "glow" or
            "firevfxbig" or "firevfxsmall" or "firevfxfrontsmall" or "firevfxbacksmall";
    }

    private static void ReduceSpineLight(CanvasItem leaf, string scene)
    {
        if (leaf.Material is not ShaderMaterial { Shader: { } shader, NextPass: null } source ||
            Scripted(source) || Scripted(shader) || string.IsNullOrEmpty(scene)) return;
        string material = source.ResourcePath;
        if (!material.StartsWith(scene, StringComparison.Ordinal) ||
            !material.AsSpan(scene.Length).StartsWith("::ShaderMaterial_", StringComparison.Ordinal)) return;

        // Reuse the audited VisualShader fingerprints, even when the optional
        // compatibility pass is off. MOD scenes may use those same game shaders.
        string program = shader.ResourcePath;
        if (!program.StartsWith(MobileShaders, StringComparison.Ordinal) && !TryResolveReplacement(source, out program)) return;
        using var key = leaf.Name;
        string name = key.ToString();
        string target;
        if (program == EyeFire && leaf is ColorRect && name is "eye_fire" or "eye_fire_inner_glow" or "eye_fire2_inner_glow")
        {
            if (!Texture(SpineNames.EyeNoise) || !Texture(SpineNames.EyeMask) || !Texture(SpineNames.Gradient)) return;
            target = MobileShaders + "spine_eye_fire_compat.gdshader";
        }
        else
        {
            if ((program, leaf, name) is not (
                (FlatFire, TextureRect { Texture: not null }, "EyeFire" or "FireTexture" or "HeadFireTexture") or
                (FlatFire, Sprite2D { Texture: not null }, "SteppedFireMix") or
                (DarkFire, Sprite2D { Texture: not null }, "SteppedFireMix_dark") or
                (AddFire, Sprite2D { Texture: not null }, "SteppedFireAdd" or "SteppedFireAdd1")) ||
                !Texture(SpineNames.Noise) || !Texture(SpineNames.Mask)) return;
            target = program == AddFire ? AddFire : MobileShaders + "spine_flame_compat.gdshader";
        }
        if (!ResourceLoader.Exists(target) || ResourceLoader.Load<Shader>(target) is not { } variant || Scripted(variant)) return;
        // A shallow copy retains the textures and authored colours. Never
        // replace a Spine slot material or detach an animation's tween target.
        var copy = (ShaderMaterial)source.Duplicate();
        copy.Shader = variant;
        if (program == DarkFire) copy.SetShaderParameter(SpineNames.DarkCore, true);
        if (program == AddFire)
        {
            // Keep additive blending, but bypass all three distortion reads.
            copy.SetShaderParameter(SpineNames.Distortion1, 0f);
            copy.SetShaderParameter(SpineNames.Distortion2, 0f);
        }
        leaf.Material = copy;

        bool Texture(StringName parameter)
        {
            using var value = source.GetShaderParameter(parameter);
            return value.VariantType == Variant.Type.Object && value.AsGodotObject() is Texture2D;
        }
    }
}
