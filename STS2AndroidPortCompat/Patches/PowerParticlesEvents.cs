using System;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    private static void InstallEvents(Harmony harmony)
    {
        // Both EventModel.CreateVfx and Trial's replacement portraits pass just
        // the new effect here before it enters the tree. Never visit the layout.
        Hook(harmony, "Nodes.Events.NEventLayout", "AddVfxAnchoredToPortrait", nameof(VisitArgument));
        Hook(harmony, "Nodes.Vfx.NRestSmokeVfx", "Create", nameof(VisitCreated), factory: true);
    }

    private static Variant Events(CanvasItem emitter, string scene, string texture)
    {
        const string effects = "res://scenes/vfx/";
        const string portraits = effects + "events/";
        const string monsters = effects + "monsters/";
        const string vines = monsters + "vine_shambler_vines/vine_shambler_vines";
        const string art = "res://images/vfx/";
        const string generic = "res://images/packed/vfx/generic/";
        const string eventArt = "res://images/packed/vfx/event/";

        // These enter through the creature visual or combat VFX visitor. The
        // spore controller selects one colour and restarts both on cast_start.
        if (scene == monsters + "flyconid_spores_vfx.tscn")
        {
            if (texture != art + "monsters/spore_particle.png" ||
                emitter is not CpuParticles2D { Amount: 500, Lifetime: 2, OneShot: false, Visible: false }) return Variant.None;
            using var spore = emitter.Name;
            return spore.ToString() is "VulnerableSpores" or "FrailSpores" ? Variant.Stream : Variant.None;
        }
        if (emitter is not GpuParticles2D gpu) return Variant.None;
        switch (scene)
        {
            // Smoke and grenade cleanup use timers, not particle completion.
            case effects + "rest_smoke_vfx.tscn":
                return texture == art + "shared_use/smoke_vfx.png" &&
                    gpu is { Amount: 144, Lifetime: 3, OneShot: true, Emitting: false } ? Variant.Mist : Variant.None;
            case monsters + "kin_priest_grenade_vfx.tscn":
                return texture == art + "monsters/kin_priest/kin_crypto_particles.png" &&
                    gpu is { Amount: 40, Lifetime: 2, OneShot: true, Emitting: false, Explosiveness: 1 } ? Variant.Burst : Variant.None;
            // The front controller arms all four dirt bursts in _Ready; Spine
            // events drive Restart and animation completion removes the effect.
            case vines + "_vfx.tscn":
            case vines + "_back_vfx.tscn":
                return texture == art + "monsters/vine_shambler/vine_shambler_vine_dirt.png" &&
                    gpu is { Amount: 8, Explosiveness: 1, OneShot: false } ? Variant.Accent : Variant.None;
        }

        // Only direct, prewarmed portrait decorations, never background_scenes,
        // one-shot portrait changes, nested eye animations or the slice effect.
        if (!scene.StartsWith(portraits, StringComparison.Ordinal) || !scene.EndsWith("_vfx.tscn", StringComparison.Ordinal) ||
            scene.AsSpan(portraits.Length).Contains('/') || gpu.GetParent() != gpu.Owner ||
            gpu is not { Emitting: true, OneShot: false, Explosiveness: 0, Preprocess: > 0, Amount: >= 5 }) return Variant.None;

        using var key = gpu.Name;
        ReadOnlySpan<char> name = key.ToString();
        // Tea has two complete sets of decorations; Ranwid has three fires.
        if (name.EndsWith("2", StringComparison.Ordinal) || name.EndsWith("3", StringComparison.Ordinal)) name = name[..^1];
        int amount = gpu.Amount;
        return texture switch
        {
            "res://animations/vfx/vfx_sandy_impact/vfx_ash_dust.png" when amount is 20 or 30 or 40 or 50 &&
                name is "tea_pot_vapor" or "fog_bg" or "fog_foreground" or "fog_vignette" => Variant.Mist,
            art + "vfx_molten_fist/ground_spark.png" when amount is 15 or 20 or 30 && name is "idle_specks" or "light_specks" => Variant.Sparks,
            generic + "square_speck.png" when amount is 30 or 50 && name is "square_specks" or "square_specks_up" or
                "square_specks_down" or "square_specks_red" or "square_specks_green" or "square_specks_blue" => Variant.Sparks,
            generic + "twinkle_star.png" when amount is 30 or 50 && name is "twinkle_star_specks" => Variant.Sparks,
            generic + "round_glow.png" when amount == 10 && name is "specks_foreground" or "subtle_flies" => Variant.Sparks,
            art + "short_grain_rice_particle.png" when amount is 8 or 12 && name is "blue particles" or "particles" or "idle_light_bugs" => Variant.Sparks,
            art + "shared_use/ash_particle.png" when amount == 8 && name is "foreground_smoke" => Variant.Mist,
            art + "shared_use/blur_diamond_vfx.png" when amount == 8 && name is "foreground_fire" => Variant.Accent,
            art + "vfx_blood_wall/tear_drop.png" when amount is 8 or 10 && name is "water_drop" or "water_drop_l" => Variant.Accent,
            art + "vfx_heal_osty/falloff_asset.png" when amount == 10 && name is "nectar_bits" => Variant.Accent,
            eventArt + "infested_automaton_flies.png" when amount == 8 && name is "idle_flies" or "idle_flies_foreground" => Variant.Accent,
            eventArt + "byrdonis_feathers.png" when amount == 10 && name is "feathers_foreground" => Variant.Accent,
            eventArt + "doll_room_whispers.png" when amount == 8 && name is "whispers" => Variant.Accent,
            generic + "twinkle_star.png" when amount is 5 or 8 && name is "sparkle" or "sparkle_horn" or "sparkle_01" => Variant.Accent,
            generic + "sparkle_2.png" when amount == 5 && name is "sparkle_coin" => Variant.Accent,
            generic + "leaf.png" when amount == 5 && name is "leaf_falling" => Variant.Accent,
            _ => Variant.None,
        };
    }
}
