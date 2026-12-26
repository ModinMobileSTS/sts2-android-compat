using System;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches;

// An authored emitter is a different resource from its draw shader. In
// particular, identical artwork can represent a background or a gameplay cue.
internal static partial class PowerParticles
{
    private enum Variant { None, Mist, Stream, Sparks, Burst, Accent }

    private static class Names
    {
        internal static readonly StringName Applied = "_sts2_particle_variant";
        internal static readonly StringName Interpolate = "_sts2_interpolate_ambient";
    }

    internal static void Install(Harmony harmony)
    {
        InstallInterface(harmony);
        InstallEvents(harmony);
        InstallDynamic(harmony);
        // These are also parented outside the two combat containers.
        Hook(harmony, "Nodes.Vfx.NMonsterDeathVfx", "Create", nameof(VisitCreated), factory: true);
        Hook(harmony, "Nodes.Vfx.NThoughtBubbleVfx", "_Ready", nameof(VisitReady));
        Hook(harmony, "Nodes.Vfx.NByrdEvolutionVfx", "_Ready", nameof(VisitReady));
        Hook(harmony, "Nodes.Vfx.NDoomVfx", "Create", nameof(VisitCreated), factory: true);
    }

    private static void Hook(Harmony harmony, string type, string method, string callback, bool factory = false) =>
        ShaderCompatibilityPatches.HookArt(harmony, type, method, typeof(PowerParticles), callback, factory, callback == nameof(VisitArgument));

    private static void VisitReady(Node __instance) => ShaderCompatibilityPatches.PrepareArt(__instance);
    private static void VisitCreated(Node __result) => ShaderCompatibilityPatches.PrepareArt(__result);
    private static void VisitArgument(Node __0) => ShaderCompatibilityPatches.PrepareArt(__0);

    internal static bool ExtraHost(string scene) => CreatureScene(scene) || scene is
        "res://scenes/creature_visuals/flyconid.tscn" or "res://scenes/screens/char_select/char_select_button.tscn" ||
        scene.StartsWith("res://scenes/timeline_screen/", StringComparison.Ordinal);

    private static bool Stock(string path) => path.StartsWith("res://scenes/", StringComparison.Ordinal) &&
        path.EndsWith(".tscn", StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal) && !path.Contains('\\') &&
        PowerSavingBackgrounds.IsStock(path);

    private static bool Scripted(GodotObject value)
    {
        using var script = value.GetScript();
        return script.VariantType != Godot.Variant.Type.Nil;
    }

    private static bool FromScene(Resource material, string scene)
    {
        var path = material.ResourcePath.AsSpan();
        return path.StartsWith(scene, StringComparison.Ordinal) && path[scene.Length..].StartsWith("::", StringComparison.Ordinal);
    }

    private static bool Eligible(CanvasItem emitter, Node owner) => emitter.Owner == owner && emitter.SceneFilePath.Length == 0 && Stock(owner.SceneFilePath) &&
        emitter is GpuParticles2D { Texture: { } texture } && Valid(emitter, owner, texture);

    private static bool Valid(CanvasItem emitter, Node owner, Texture2D texture)
    {
        if (emitter.UseParentMaterial || Scripted(emitter) || emitter.HasConnections(GpuParticles2D.SignalName.Finished)) return false;
        if (texture != null && (Scripted(texture) || !PowerSavingBackgrounds.IsStock(texture.ResourcePath + ".import"))) return false;
        string scene = owner.SceneFilePath;
        if (emitter is GpuParticles2D gpu)
        {
            if (gpu.AmountRatio != 1 || gpu.SpeedScale <= 0 || !PowerSavingBackgrounds.Standard(gpu) ||
                gpu.ProcessMaterial is not ParticleProcessMaterial { ParticleFlagDisableZ: true, NextPass: null } ppm) return false;
            // A nested emitter may be overridden in its referring scene, e.g.
            // card-exhaust embers. Do not accept arbitrary external materials.
            if (!FromScene(ppm, scene) && !(owner == emitter && owner.Owner is { } outer &&
                FromScene(ppm, outer.SceneFilePath) && Stock(outer.SceneFilePath))) return false;
        }
        else if (emitter is not CpuParticles2D { SpeedScale: > 0 }) return false;
        if (emitter.Material is not { } draw) return true;
        if (draw.NextPass != null || Scripted(draw)) return false;
        if (draw is CanvasItemMaterial)
            return FromScene(draw, scene) || (owner == emitter && owner.Owner is { } host && FromScene(draw, host.SceneFilePath) && Stock(host.SceneFilePath)) ||
                draw.ResourcePath == "res://themes/canvas_item_material_additive_shared.tres" &&
                PowerSavingBackgrounds.IsStock(draw.ResourcePath);
        return draw is ShaderMaterial material && ShaderCompatibilityPatches.PowerVariant(material) != null;
    }

    // Reduce actual allocated/simulated slots, not AmountRatio (which skips
    // births but still transforms every slot). Preserve small identifying cues.
    private static int Count(int amount, Variant variant)
    {
        if (amount < 4) return amount;
        return variant switch
        {
            Variant.Mist => Math.Min(32, (amount + 2) / 3),
            Variant.Stream => Math.Max(3, (amount + 3) / 4),
            Variant.Sparks => (amount + 1) / 2,
            Variant.Burst => Math.Max(3, amount > 128 ? (amount + 2) / 3 : (amount + 1) / 2),
            Variant.Accent => amount - amount / 4,
            _ => amount,
        };
    }

    internal static void Mark(CanvasItem item) => item.SetMeta(Names.Applied, true);

    // The caller already verified the original root and every owner boundary.
    internal static bool Apply(CanvasItem item, Node owner, bool world = false)
    {
        if (item.HasMeta(Names.Applied)) return true;
        int amount;
        Texture2D sprite;
        switch (item)
        {
            case GpuParticles2D gpu:
                if (gpu.OneShot && gpu.Emitting) return false;
                amount = gpu.Amount;
                sprite = gpu.Texture;
                break;
            case CpuParticles2D cpu:
                if (cpu.OneShot && cpu.Emitting) return false;
                amount = cpu.Amount;
                sprite = cpu.Texture;
                break;
            default: return false;
        }
        if (amount < 4) return false;
        string scene = owner.SceneFilePath;
        string texture = sprite?.ResourcePath ?? "";
        Variant variant;
        if (world) variant = World(item, scene, texture);
        else if (scene.StartsWith("res://scenes/creature_visuals/", StringComparison.Ordinal)) variant = Creature(item, scene, texture);
        else if (scene.StartsWith("res://scenes/vfx/", StringComparison.Ordinal))
        {
            variant = Combat(item, scene, texture);
            if (variant == Variant.None) variant = Events(item, scene, texture);
            if (variant == Variant.None) variant = Interface(item, scene, texture);
        }
        else variant = Interface(item, scene, texture);
        if (variant == Variant.None || !Valid(item, owner, sprite)) return false;

        int reduced = Count(amount, variant);
        if (world && variant == Variant.Mist && texture is "res://images/vfx/fog_sheet_1.png" or "res://images/vfx/fog_sheet_2.png" or
            "res://images/rooms/glory/cloud_sheet.png" or "res://images/rooms/architect_victory/cloud_sheet_architect.png" or
            "res://images/rooms/architect_victory/cloud_sheet_architect_2.png") reduced = Math.Min(2, reduced);
        // One-shot completion, world-space trails and short hits keep their
        // original time step. Interpolation smooths positions, not age or color.
        if (item is GpuParticles2D particles)
        {
            var source = (ParticleProcessMaterial)particles.ProcessMaterial;
            if (source.TurbulenceEnabled && Motion(source, texture, particles.Lifetime) is { } light)
                particles.ProcessMaterial = light;
            particles.Amount = reduced;
            if (world && particles.Lifetime >= 0.25 && particles.FractDelta && variant != Variant.Accent)
            {
                int limit = particles.Lifetime >= 3 && variant is Variant.Mist or Variant.Sparks ? 20 : 30;
                if (particles.FixedFps == 0 || particles.FixedFps > limit) particles.FixedFps = limit;
                particles.Interpolate = true;
            }
        }
        else
        {
            var cpu = (CpuParticles2D)item;
            cpu.Amount = reduced;
            if (world && cpu.Lifetime >= 0.25 && cpu.Explosiveness == 0)
            {
                Interpolate(cpu);
                // No live particles can be older than one lifetime. Keep the
                // same fractional point in the emission cycle at first draw.
                double pre = cpu.Preprocess;
                if (!cpu.IsInsideTree() && pre > 2 * cpu.Lifetime)
                    cpu.Preprocess = cpu.Lifetime + pre % cpu.Lifetime;
            }
        }
        Mark(item);
        return true;
    }

    internal static void Interpolate(CpuParticles2D cpu)
    {
        if (cpu.FixedFps is > 0 and <= 30 || !cpu.HasMethod(Names.Interpolate)) return;
        cpu.Call(Names.Interpolate).Dispose();
        cpu.FixedFps = 30;
    }
}
