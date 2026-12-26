using System;
using Godot;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    private static Variant Combat(CanvasItem emitter, string scene, string texture)
    {
        const string scenes = "res://scenes/vfx/";
        const string art = "res://images/vfx/";
        const string sand = "res://animations/vfx/vfx_sandy_impact/";
        if (!scene.StartsWith(scenes, StringComparison.Ordinal)) return Variant.None;

        if (emitter is CpuParticles2D cpu)
        {
            if (scene == scenes + "vfx_monster_death.tscn" && cpu.OneShot && !cpu.Emitting &&
                texture == art + "monsters/decimillipede/decimillipede_blue_flipflake.png") return Variant.Burst;
            if (scene != scenes + "vfx_constant_fire.tscn" || cpu.OneShot) return Variant.None;
            return texture switch
            {
                art + "vfx_constant_fire/fire_spark.png" => Variant.Sparks,
                art + "vfx_constant_fire/fire_texture_2.png" => Variant.Accent,
                _ => Variant.None
            };
        }

        // Single flipbooks and small groups carry the actual strike, projectile or status cue.
        // Only reduce the extra layers. Never restart an already playing burst.
        if (emitter is not GpuParticles2D { Amount: >= 4 } gpu || gpu.OneShot && gpu.Emitting) return Variant.None;
        ReadOnlySpan<char> effect = scene.AsSpan(scenes.Length, scene.Length - scenes.Length - ".tscn".Length);
        // The same particle scene also supplies the Maleoon energy fix. Only
        // the card factories install this texture and a local process override.
        if (effect is "fire_impact/vfx_fire_embers_straight" && texture == art + "fire_impact/fire_burst_ember_straight_no_glow.png" &&
            gpu.Owner?.SceneFilePath is scenes + "ui/card/vfx_card_exhaust.tscn" or scenes + "ui/card/vfx_card_exhaust_quick.tscn" or
                scenes + "ui/card/vfx_card_remove.tscn")
            return gpu.OneShot ? Variant.Burst : Variant.Sparks;
        if (effect is "common/vfx_common_clouds" && texture == art + "shared_use/smoke_vfx.png" &&
            gpu.Owner?.SceneFilePath is scenes + "forms/demon/vfx_demon_form_idle_vfx.tscn" or "res://scenes/orbs/orb_visuals/frost_orb.tscn" or
                scenes + "orbs/frost/vfx_frost_orb_evoke.tscn" or scenes + "orbs/frost/vfx_frost_orb_evoke_shield.tscn" or
                scenes + "orbs/frost/vfx_frost_orb_passive_shield.tscn") return Variant.Mist;
        if (effect is "common/vfx_common_specks" && texture == art + "common/common_glow_speck.png" && gpu.OneShot &&
            gpu.Owner?.SceneFilePath is { } host && host.StartsWith(scenes, StringComparison.Ordinal))
        {
            // Never include hit/block sparks (await Finished), the energy
            // counter, or the three older ReduceSpecks hosts a second time.
            return host.AsSpan(scenes.Length) switch
            {
                "vfx_sweeping_beam.tscn" or "vfx_hyperbeam.tscn" or "vfx_minion_dive_bomb.tscn" or "vfx_shiv_throw.tscn" or
                "vfx_hyperbeam_impact.tscn" or "vfx_starry_impact.tscn" or "vfx_scratch_impact.tscn" or "vfx_big_slash_impact.tscn" or
                "vfx_large_magic_missile.tscn" or "vfx_small_magic_missile.tscn" or "vfx_fire_burning.tscn" or "vfx_grand_finale.tscn" or
                "vfx_attack_blunt.tscn" or "vfx_dagger_spray_flurry.tscn" or "vfx_dagger_spray_impact.tscn" or
                "vfx_spore_impact.tscn" or "vfx_gaseous_impact.tscn" or "vfx_poison_impact.tscn" => Variant.Burst,
                _ => Variant.None,
            };
        }
        if (!gpu.OneShot)
        {
            switch (effect)
            {
                case "vfx_doom":
                    // NDoomSubEmitterVfx adjusts the two outer fill layers to the creature's width.
                    if (texture == art + "vfx_doom/foom_glob_particles.png") return Variant.Sparks;
                    return texture == art + "vfx_doom/doom_fill_particle.png" && gpu.Name == "doom_floor_globs_inner"
                        ? Variant.Accent : Variant.None;
                case "fires/vfx_additive_step_fire" or "fires/vfx_stepped_fire" when texture == art + "fire/cinder_particle.png":
                case "vfx_power_up/vfx_power_up_2d_front" or "vfx_ghostly_power_up/vfx_ghostly_power_up_2d_front"
                    when texture == art + "vfx_power_up/sparkle.png":
                    return Variant.Sparks;
                case "vfx_thought_bubble" when texture == art + "shared_use/smoke_vfx_flat.png" && gpu.Amount >= 32:
                case "byrd_evolution_vfx" when texture == art + "shared_use/motion_line.png":
                    return Variant.Accent;
                // Shared instance roots also appear in forms and orb visuals. Match the outer host.
                case "common/vfx_common_hit_flare" when texture == art + "common/common_impact_flare_flipbook.png" &&
                    gpu.Owner?.SceneFilePath is scenes + "vfx_hyperbeam.tscn" or scenes + "vfx_sweeping_beam.tscn":
                    return Variant.Accent;
                case "scream/vfx_scream_ring_polar" or "scream/vfx_scream_squiggly_ring_polar"
                    when texture is art + "scream/scream_ring_polar.png" or art + "scream/scream_squiggly_ring_polar.png" &&
                    gpu.Owner?.SceneFilePath is scenes + "vfx_scream.tscn" or scenes + "vfx_spooky_scream.tscn":
                    return Variant.Accent;
                case "scream/vfx_scream_streaks" or "scream/vfx_scream_squiggly_streaks"
                    when texture is art + "scream/scream_streak.png" or art + "scream/scream_squiggly_streak.png":
                    return Variant.Sparks;
                default:
                    return Variant.None;
            }
        }

        // Dormant, timer/tween-driven bursts. No hit/block sparks, ground-fire
        // Ember or line burst: their callers can wait for particle completion.
        return effect switch
        {
            "vfx_smoke_puff" or "vfx_fire_smoke_puff" when texture is art + "shared_use/smoke_vfx.png" or
                art + "shared_use/ash_particle.png" => Variant.Burst,
            "vfx_kin_poof" when texture == art + "miasma_cloud.png" => Variant.Burst,
            "vfx_sandy_impact" when texture is sand + "vfx_ash_dust.png" or sand + "vfx_puff.png" or
                sand + "coin_impact_puffs.png" => Variant.Burst,
            "vfx_rock_shatter" or "vfx_molten_fist" when texture == art + "vfx_rock_shatter/vfx_rock_shatter_shine_01.png" => Variant.Burst,
            "vfx_rolling_boulder" or "vfx_molten_fist" when texture == art + "vfx_molten_fist/vfx_rock_light_ver.png" => Variant.Burst,
            "vfx_molten_fist" when texture is art + "vfx_molten_fist/ground_spark.png" or
                art + "vfx_rock_shatter/vfx_rock_shatter_rock.png" => Variant.Burst,
            // The fist also feeds glow_falloffs as a sub-emitter using this texture.
            "vfx_molten_fist" when texture == art + "vfx_heal_osty/falloff_asset.png" && gpu.Name == "glow_explosion" => Variant.Burst,
            "vfx_heal_osty" when texture == art + "vfx_heal_osty/beam_necro_asset.png" => Variant.Accent,
            "vfx_heal_osty" when texture == art + "vfx_heal_osty/spirit_asset.png" && gpu.Name == "spirits_black" => Variant.Accent,
            "vfx_thrash" when texture == art + "vfx_thrash/sparkle.png" => Variant.Burst,
            "vfx_dramatic_stab" when texture is art + "vfx_dramatic_stab/flash.png" or art + "vfx_dramatic_stab/sparks.png" => Variant.Burst,
            "vfx_dramatic_entrance_fullscreen" when texture is art + "vfx_confetti/confetti.png" or
                art + "vfx_confetti/confetti_explosion_flash.png" or art + "vfx_confetti/confetti_explosion_sparkles.png" => Variant.Burst,
            "vfx_coin_explosion_regular" when texture == art + "vfx_coin_explosion/coin_explosion_sparkles.png" => Variant.Burst,
            "vfx_coin_explosion_small" or "vfx_coin_explosion_jumbo" when texture.Length == 0 && gpu.Name == "Sparks" => Variant.Burst,
            "fool/ki_vfx" when texture == art + "vfx_thrash/sparkle_circle.png" => Variant.Burst,
            "fool/wah_vfx" when texture == art + "short_grain_rice_particle.png" => Variant.Burst,
            "wuppy_revive_vfx" when texture == "res://images/packed/vfx/generic/sparkle_2.png" => Variant.Burst,
            "vfx_grand_finale" when texture == art + "shared_use/motion_line.png" => Variant.Burst,
            "grand_finale/vfx_grand_finale_petals" when texture == art + "grand_finale/grand_finale_petals.png" => Variant.Burst,
            "liquid/vfx_liquid_droplets" when texture == art + "potion/potion_droplet.png" => Variant.Burst,
            "starry_impact/vfx_starry_impact_small_stars" when texture == art + "starry_impact/starry_impact_small_star.png" &&
                gpu.Owner?.SceneFilePath is scenes + "vfx_starry_impact.tscn" or scenes + "vfx_minion_dive_bomb.tscn" => Variant.Accent,
            "common/vfx_common_hit_flare" when texture == art + "common/common_impact_flare_flipbook.png" &&
                gpu.Owner?.SceneFilePath == scenes + "vfx_dagger_spray_impact.tscn" => Variant.Accent,
            "dagger/vfx_dagger_impact_core" when texture == art + "big_slash/big_slash_impact_core_flipbook.png" => Variant.Accent,
            _ => Variant.None
        };
    }
}
