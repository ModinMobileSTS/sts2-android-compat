using System;
using Godot;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    // Layers has already checked the background allowlist and culled redundant planes.
    // Match the remaining continuous emitters, not scripted lights or timed splashes.
    private static Variant World(CanvasItem emitter, string scene, string texture)
    {
        const string backgrounds = "res://scenes/backgrounds/";
        const string ancient = "res://scenes/events/background_scenes/";
        const string rest = "res://scenes/rest_site/";
        const string vfx = "res://images/vfx/";
        const string packed = "res://images/packed/vfx/";
        const string rooms = "res://images/rooms/";

        ReadOnlySpan<char> family;
        if (scene.StartsWith(backgrounds, StringComparison.Ordinal))
        {
            family = scene.AsSpan(backgrounds.Length);
            int slash = family.IndexOf('/');
            if (slash >= 0) family = family[..slash];
        }
        else if (scene.StartsWith(ancient, StringComparison.Ordinal)) family = "ancient";
        else if (scene.StartsWith(rest, StringComparison.Ordinal)) family = "rest";
        else return Variant.None;

        using var key = emitter.Name;
        string label = key.ToString();
        var name = label.AsSpan().TrimEnd("0123456789_ ");
        if (emitter is CpuParticles2D { Emitting: true, OneShot: false, Explosiveness: 0 })
        {
            return texture switch
            {
                vfx + "fog_sheet_1.png" when name is "fog" or "floorfog" or "topfog" => Variant.Mist,
                vfx + "shared_use/smoke_vfx.png" when name is "floorfog" => Variant.Mist,
                rooms + "glory/cloud_sheet.png" or rooms + "architect_victory/cloud_sheet_architect.png" or
                    rooms + "architect_victory/cloud_sheet_architect_2.png" when name is "clouds" => Variant.Mist,
                vfx + "dot.png" when name is "stars" or "ash" or "CPUParticles2D" => Variant.Sparks,
                vfx + "short_grain_rice_particle.png" or vfx + "short_rice_no_glow_particle.png"
                    when family is "ancient" && name is "ash" or "stars" => Variant.Sparks,
                vfx + "light.png" when name is "fireflies" or "light" or "light_small" => Variant.Sparks,
                vfx + "uplight.png" when name is "water_light" => Variant.Accent,
                vfx + "vfx_constant_fire/fire_spark.png" when name is "fire_spark_small" => Variant.Sparks,
                vfx + "vfx_constant_fire/fire_texture_2.png" when name is "fire_vfx_back_small" &&
                    family is "glory" or "queen_boss" or "test_subject_boss" => Variant.Sparks,
                _ => Variant.None
            };
        }
        if (emitter is not GpuParticles2D { Emitting: true, OneShot: false, Explosiveness: 0 } gpu) return Variant.None;

        // The same cloud is an ancient's fog bank, a waterfall's spray or a dense sand stream.
        const string cloud = vfx + "monsters/the_insatiable/sand_cloud.png";
        return texture switch
        {
            cloud when name is "fog" && family is "waterfall_giant_boss" or "ancient" => Variant.Mist,
            cloud when family is "waterfall_giant_boss" && name is "waterfall bottom" => Variant.Stream,
            cloud when family is "the_insatiable_boss" && name is "base sand clouds" or "base_sand_cloud" or "sand clouds" => Variant.Stream,
            vfx + "fog_sheet_1.png" when family is "the_insatiable_boss" && name is "fog" => Variant.Mist,
            vfx + "fog_sheet_2.png" when family is "main_menu_bg.tscn" && name is "clouds" => Variant.Mist,
            vfx + "monsters/the_insatiable/sand_vfx.png" when family is "the_insatiable_boss" &&
                name is "ground sand" or "sand pit" or "sand_drag" => Variant.Accent,
            vfx + "dot.png" when family is "the_insatiable_boss" && name is "sand" or "base_sand" or "top_sand" or
                "ground sand" or "foreground_dark_sand" or "foregrounf_dark_sand" => Variant.Stream,
            vfx + "long_rice_no__glow_particle.png" when family is "waterfall_giant_boss" && name is "water bits" => Variant.Stream,
            vfx + "dot.png" when family is "waterfall_giant_boss" && name is "waterfall sparkles" => Variant.Stream,
            packed + "generic/ripple_vfx.png" when family is "waterfall_giant_boss" && name is "oil" => Variant.Accent,
            vfx + "monsters/vantom/oil_vfx.png" when family is "vantom_boss" && name is "oil" => Variant.Accent,
            vfx + "tiny_glow_dot.png" when family is "vantom_boss" && name is "sparkles" && gpu.Amount >= 200 => Variant.Stream,
            vfx + "tiny_glow_dot.png" when name is "sparkles" or "bugs" => Variant.Sparks,
            vfx + "dot.png" when name is "stars" or "bugs" => Variant.Sparks,
            vfx + "vfx_molten_fist/ground_spark.png" when scene == ancient + "orobas.tscn" && name is "idle_specks" => Variant.Sparks,
            packed + "generic/square_speck.png" when name is "square_specks" => Variant.Sparks,
            packed + "generic/twinkle_star.png" when name is "twinkle_star_specks" => Variant.Sparks,
            packed + "event/trial_stand_light.png" or vfx + "monsters/queen/false_queen_light.png"
                when name is "light_overlay" => Variant.Accent,
            // Hive exports FireSparks to its extinguish script. Tezcatara's numbered copies follow Spine bones.
            vfx + "fire/cinder_particle.png" when label == "sparks big" && family is "ancient" or "rest" => Variant.Stream,
            vfx + "fire/cinder_particle.png" when label == "FireSparks" && scene is rest + "glory_rest_site.tscn" or
                rest + "underdocks_rest_site.tscn" => Variant.Sparks,
            vfx + "vfx_constant_fire/fire_texture_2.png" when scene is rest + "rest_site_smoke_normal.tscn" or
                rest + "rest_site_smoke_weak.tscn" => Variant.Mist,
            _ => Variant.None
        };
    }
}
