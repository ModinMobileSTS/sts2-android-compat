using System;
using Godot;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    private static ReadOnlySpan<char> CreatureId(string scene)
    {
        const string root = "res://scenes/creature_visuals/";
        return scene.StartsWith(root, StringComparison.Ordinal) && scene.EndsWith(".tscn", StringComparison.Ordinal)
            ? scene.AsSpan(root.Length, scene.Length - root.Length - 5) : default;
    }

    // Filter before walking a rig. In particular the Beast awaits Finished later,
    // and the Sludge Spinner rewrites its spray counts during the fight.
    private static bool CreatureScene(string scene) => CreatureId(scene) is
        "aeonglass" or "architect" or "axebot" or "decimillipede_segment_back" or "decimillipede_segment_front" or
        "decimillipede_segment_middle" or "devoted_sculptor" or "entomancer" or "fake_merchant_monster" or
        "fogmog" or "fool" or "fossil_stalker" or "gas_bomb" or "haunted_ship" or "hunter_killer" or
        "infested_prism" or "kin_priest" or "knowledge_demon" or "living_fog" or "magi_knight" or "mecha_knight" or
        "necrobinder" or "parafright" or "phantasmal_gardener" or "phrog_parasite" or "queen" or "regent" or
        "seapunk" or "sewer_clam" or "skulking_colony" or "slimed_berserker" or "spectral_knight" or "test_subject" or
        "the_forgotten" or "the_insatiable" or "the_lost" or "the_obscura" or "torch_head_amalgam" or "vantom" or
        "waterfall_giant" or "wuppy";

    private static Variant Creature(CanvasItem emitter, string scene, string texture)
    {
        const string fx = "res://images/vfx/";
        const string monster = fx + "monsters/";
        const string generic = "res://images/packed/vfx/generic/";
        const string smoke = fx + "shared_use/smoke_vfx.png";
        const string cloud = monster + "the_insatiable/sand_cloud.png";
        const string fire = fx + "vfx_constant_fire/fire_texture_2.png";
        const string cinder = fx + "fire/cinder_particle.png";
        const string spark = fx + "tiny_spark_particle.png";
        const string torchSpark = monster + "amalgam/amalgam_spark_particles.png";
        const string worm = monster + "phrog_parasite/phrog_parasite_worm_particles.png";
        const string glob = monster + "aeon_glass/aeonglass_glob.png";

        var id = CreatureId(scene);
        if (id.IsEmpty) return Variant.None;
        if (emitter is CpuParticles2D cpu)
        {
            if (cpu.OneShot)
            {
                if (cpu.Emitting || cpu.Explosiveness <= 0) return Variant.None;
                return id switch
                {
                    "torch_head_amalgam" when texture == monster + "amalgam/amalgam_death_particles.png" => Variant.Burst,
                    "decimillipede_segment_front" or "decimillipede_segment_middle" or "decimillipede_segment_back"
                        when texture is monster + "decimillipede/decimillipede_flipflake.png" or
                            monster + "decimillipede/decimillipede_blue_flipflake.png" => Variant.Burst,
                    _ => Variant.None
                };
            }
            if (cpu.Explosiveness != 0) return Variant.None;
            return id switch
            {
                "the_insatiable" when texture == cloud => Variant.Mist,
                "the_insatiable" when texture == fx + "dot.png" => Variant.Stream,
                "magi_knight" or "torch_head_amalgam" when texture == fire => Variant.Sparks,
                _ => Variant.None
            };
        }

        if (emitter is not GpuParticles2D gpu) return Variant.None;
        // Stock controllers set OneShot and stop the emitters in child Ready.
        // Only resize dormant bursts, before an animation event restarts them.
        if (gpu.OneShot)
        {
            if (gpu.Emitting || gpu.Explosiveness <= 0) return Variant.None;
            return id switch
            {
                "aeonglass" when texture is glob or monster + "aeon_glass/aeonglass_shard_particles.png" => Variant.Burst,
                "axebot" when texture == monster + "axebot/axebot_spark_particle.png" => Variant.Burst,
                "devoted_sculptor" when texture is monster + "devoted_sculptor/devoted_sculptor_spark_particle.png" or
                    monster + "devoted_sculptor/devoted_sculptor_voice_particle.png" => Variant.Burst,
                "gas_bomb" when texture == smoke => Variant.Burst,
                "infested_prism" or "necrobinder" when texture == spark => Variant.Burst,
                "phrog_parasite" when texture is worm or monster + "phrog_parasite/phrog_parasite_splat_particles.png" => Variant.Burst,
                "seapunk" when texture is fx + "bubble_particle.png" or monster + "seapunk/seapunk_weed_particle.png" => Variant.Burst,
                "sewer_clam" when texture == fx + "miasma_cloud.png" => Variant.Burst,
                "skulking_colony" when texture == monster + "skulking_colony/skulking_death_particles.png" => Variant.Burst,
                "test_subject" when texture is cinder or monster + "test_subject/test_subject_goop_particles.png" => Variant.Burst,
                "torch_head_amalgam" when texture is spark or torchSpark => Variant.Burst,
                "vantom" when texture == monster + "vantom/vantom_death_particle.png" => Variant.Burst,
                "wuppy" when texture == generic + "sparkle_2.png" => Variant.Accent,
                _ => Variant.None
            };
        }

        // Regent's explosion is stopped by a second Spine event, not OneShot.
        if (id is "regent" && texture == fx + "characters/regent_sparkle.png" && !gpu.Emitting)
            return gpu switch
            {
                { Explosiveness: 1, Amount: 800 } => Variant.Burst,
                { Explosiveness: 0, Amount: 30 or 80 or 140 or 200 } => Variant.Sparks,
                _ => Variant.None
            };

        if (gpu.Explosiveness != 0) return Variant.None;
        if (id is "waterfall_giant" && texture == cloud)
        {
            // The similarly textured steamLeak nodes have live amount and material writes.
            using var name = gpu.Name;
            return name.ToString() is "MistParticles" or "steamParticles1" or "steamParticles2" or "steamParticles3" or
                "steamParticles4" or "steamParticles5" or "steamParticles6" ? Variant.Mist : Variant.None;
        }
        if (id is "test_subject" && texture == cinder)
        {
            // BurnParticlesSub and BurnParticlesSubTargeted share the fountain texture.
            using var name = gpu.Name;
            return name.ToString() == "BurnParticleFountain" ? Variant.Sparks : Variant.None;
        }
        return id switch
        {
            "aeonglass" when texture == fx + "miasma_cloud.png" => Variant.Mist,
            "aeonglass" when texture is glob or generic + "square_speck.png" => Variant.Stream,
            "architect" when texture == fire => Variant.Sparks,
            "axebot" or "gas_bomb" or "living_fog" when texture == smoke => Variant.Mist,
            "entomancer" when texture == monster + "entomancer/entomancer_bug_particle.png" && gpu.Amount == 200 => Variant.Accent,
            "fake_merchant_monster" when texture == monster + "fake_merchant/fake_merchant_coin_particle.png" => Variant.Accent,
            "fogmog" when texture == monster + "fogmog/fogmog_dust_particle.png" => Variant.Mist,
            "fogmog" when texture == monster + "fogmog/fogmog_thrust_particle.png" => Variant.Stream,
            "fool" when texture == fx + "characters/fool_leaf.png" && gpu.Amount == 20 => Variant.Accent,
            "fossil_stalker" when texture == fx + "long_rice_no__glow_particle.png" => Variant.Sparks,
            "haunted_ship" when texture == fx + "bubble_particle.png" && gpu.Amount == 60 => Variant.Stream,
            "hunter_killer" when texture == fx + "spit_glob_particles.png" => Variant.Stream,
            "kin_priest" or "knowledge_demon" or "mecha_knight" or "spectral_knight" when texture == cinder => Variant.Sparks,
            "mecha_knight" when texture == fx + "light.png" => Variant.Sparks,
            "mecha_knight" when texture == fx + "fire/mecha_knight_fire_particle.png" && !gpu.Emitting && gpu.Amount == 150 => Variant.Sparks,
            "parafright" or "the_obscura" when texture == monster + "the_obscura/obscura_particle.png" => Variant.Accent,
            "phantasmal_gardener" when texture == monster + "phantasmal_gardener/phantasmal_spew_particle.png" => Variant.Stream,
            "phrog_parasite" when texture == worm => Variant.Stream,
            "queen" when texture == monster + "queen/queen_attack_particle.png" => Variant.Stream,
            "sewer_clam" when texture == fx + "miasma_cloud.png" => Variant.Mist,
            "slimed_berserker" when texture is monster + "slimed_berserker/slimed_berserker_drop_1l.png" or
                monster + "slimed_berserker/slimed_berserker_drop_1r.png" or
                monster + "slimed_berserker/slimed_berserker_drop_2.png" => Variant.Stream,
            "the_forgotten" or "the_lost" when texture == monster + "lost_and_forgotten/lost_forgotten_granule.png" => Variant.Stream,
            "the_insatiable" when texture == fx + "dot.png" => Variant.Stream,
            "torch_head_amalgam" when texture is spark or torchSpark => Variant.Sparks,
            "torch_head_amalgam" when texture == monster + "amalgam/amalgam_hit_particle.png" => Variant.Accent,
            "vantom" when texture == monster + "vantom/vantom_basic_particle.png" => Variant.Stream,
            "waterfall_giant" when texture == fx + "long_rice_no__glow_particle.png" => Variant.Stream,
            _ => Variant.None
        };
    }
}
