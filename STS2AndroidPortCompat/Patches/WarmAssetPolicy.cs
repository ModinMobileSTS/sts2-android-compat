using System;
using System.Collections.Generic;

namespace STS2Mobile.Patches;

// Extra candidates, never a replacement for the game's own asset sets.
internal static class WarmAssetPolicy
{
    // BigIcon uses the standalone texture, not the atlas entry. These stock
    // paths exist on every supported build; don't walk ModelDb or resolve a
    // model's cached fallback just to prepare the small common set.
    internal static readonly HashSet<string> CombatPowerIcons = new(StringComparer.Ordinal)
    {
        "res://images/powers/vulnerable_power.png",
        "res://images/powers/weak_power.png",
        "res://images/powers/strength_power.png",
        "res://images/powers/dexterity_power.png",
        "res://images/powers/frail_power.png",
        "res://images/powers/poison_power.png",
        "res://images/powers/artifact_power.png",
        "res://images/powers/thorns_power.png",
        "res://images/powers/energy_next_turn_power.png",
        "res://images/powers/star_next_turn_power.png",
        "res://images/powers/retain_hand_power.png",
        "res://images/powers/draw_cards_next_turn_power.png",
        "res://images/powers/focus_power.png",
        "res://images/powers/shrink_power.png"
    };

    internal static readonly string[] StandardHits =
    [
        "res://scenes/vfx/hit_spark_vfx.tscn",
        "res://scenes/vfx/vfx_attack_slash.tscn",
        "res://scenes/vfx/vfx_attack_blunt.tscn",
        "res://scenes/vfx/vfx_damage_num.tscn",
        "res://scenes/vfx/block_spark_vfx.tscn",
    ];

    internal static readonly HashSet<string> CombatEffects = new(StandardHits, StringComparer.Ordinal)
    {
        "res://scenes/vfx/vfx_thought_bubble.tscn",
        "res://scenes/vfx/vfx_block.tscn",
        "res://scenes/vfx/vfx_block_broken.tscn",
        "res://scenes/vfx/power_applied_vfx.tscn",
        "res://scenes/vfx/power_removed_vfx.tscn",
        "res://scenes/vfx/power_flash_vfx.tscn",
        "res://scenes/vfx/vfx_card_fly.tscn",
        "res://scenes/vfx/vfx_card_shuffle_fly.tscn",
        "res://scenes/vfx/vfx_card_power_fly.tscn",
        "res://scenes/vfx/vfx_blocked_text.tscn",
        "res://scenes/vfx/vfx_monster_death.tscn",
        "res://scenes/vfx/relic_flash_vfx.tscn",
        "res://scenes/vfx/vfx_potion_flash.tscn",
        "res://scenes/vfx/vfx_bite.tscn",
        "res://scenes/vfx/vfx_heavy_blunt.tscn",
        "res://scenes/vfx/vfx_bloody_impact.tscn",
        "res://scenes/vfx/vfx_big_slash.tscn",
        "res://scenes/vfx/vfx_big_slash_impact.tscn",
        "res://scenes/vfx/vfx_fire_burst.tscn"
    };

    // Pre-115 cards don't declare their form scenes in ExtraRunAssetPaths.
    // Cover the selected character and off-colour powers in the same run set.
    internal static void AddPowerAssets(HashSet<string> paths, string id, bool cacheEffects)
    {
        paths.Add($"res://images/powers/{id}.png");
        if (cacheEffects)
        {
            switch (id)
            {
                case "echo_form_power": paths.Add("res://scenes/vfx/forms/echo/vfx_echo_form_idle_vfx.tscn"); break;
                case "demon_form_power": paths.Add("res://scenes/vfx/forms/demon/vfx_demon_form_idle_vfx.tscn"); break;
                case "serpent_form_power": paths.Add("res://scenes/vfx/forms/serpent/vfx_serpent_form_idle_vfx.tscn"); break;
                case "reaper_form_power": paths.Add("res://scenes/vfx/forms/reaper/vfx_reaper_form_idle_vfx.tscn"); break;
                case "void_form_power": paths.Add("res://scenes/vfx/forms/void/vfx_void_form_idle_vfx.tscn"); break;
                case "rolling_boulder_power": paths.Add("res://scenes/vfx/vfx_rolling_boulder.tscn"); break;
                case "doom_power": paths.Add("res://scenes/vfx/doom_overlay_vfx.tscn"); break;
            }
        }
        paths.Add($"res://images/atlases/power_atlas.sprites/{id}.tres");
        paths.Add($"res://images/powers/beta/{id}.png");
    }

    // Direct factories not declared by these owners or VfxCmd. Only consult
    // the already-selected stock model; never enumerate other cards or events.
    internal static void AddModelEffects(HashSet<string> paths, string entry)
    {
        switch (entry)
        {
            case "SKEWER" or "FINISHER": paths.Add("res://scenes/vfx/stab_vfx.tscn"); break;
            case "STOMP" or "CRUSH_UNDER" or "MECHA_KNIGHT" or "CEREMONIAL_BEAST":
                // The splash creates both spikes at runtime, not via subscenes.
                paths.Add("res://scenes/vfx/spike_splash_vfx.tscn");
                paths.Add("res://scenes/vfx/fg_ground_spike_vfx.tscn");
                paths.Add("res://scenes/vfx/bg_ground_spike_vfx.tscn");
                break;
            case "HELLRAISER":
                paths.Add("res://scenes/vfx/cards/vfx_hellraiser/hellraiser_sword_vfx.tscn");
                paths.Add("res://scenes/vfx/additive_overlay_vfx.tscn");
                break;
            case "BRAND" or "FIRE_POTION": paths.Add("res://scenes/vfx/fires/vfx_ground_fire.tscn"); break;
            case "HAZE" or "POTION_OF_BINDING" or "TWISTED_FUNNEL": paths.Add("res://scenes/vfx/vfx_smoke_puff.tscn"); break;
            case "GRAND_FINALE":
                paths.Add("res://scenes/vfx/vfx_grand_finale.tscn");
                paths.Add("res://scenes/vfx/vfx_grand_finale_impact.tscn");
                break;
            case "REFLECTIONS": paths.Add("res://scenes/vfx/whole_screen/mirror_vfx.tscn"); break;
            case "SLIPPERY_BRIDGE": paths.Add("res://scenes/vfx/whole_screen/vfx_rain.tscn"); break;
        }
    }

    internal static bool MenuShell(string path) => path is "res://scenes/screens/main_menu.tscn"
        or "res://scenes/screens/singleplayer_submenu.tscn" or "res://scenes/screens/compendium_submenu.tscn"
        or "res://scenes/screens/capstone_submenu_stack.tscn"
        or "res://scenes/screens/card_library/card_library.tscn"
        or "res://scenes/screens/relic_collection/relic_collection.tscn"
        or "res://scenes/screens/potion_lab/potion_lab.tscn"
        or "res://scenes/screens/bestiary/bestiary.tscn"
        or "res://scenes/cards/card.tscn" or "res://scenes/cards/holders/grid_card_holder.tscn"
        or "res://scenes/screens/bestiary/bestiary_entry.tscn"
        or "res://scenes/screens/bestiary/bestiary_label_divider.tscn"
        or "res://scenes/screens/bestiary/bestiary_move_button.tscn"
        or "res://scenes/screens/bestiary/bestiary_character_filter.tscn"
        or "res://scenes/screens/card_library/card_library_stats.tscn"
        or "res://images/packed/sprite_fonts/ironclad_energy_icon.png"
        or "res://images/packed/sprite_fonts/silent_energy_icon.png"
        or "res://images/packed/sprite_fonts/regent_energy_icon.png"
        or "res://images/packed/sprite_fonts/necrobinder_energy_icon.png"
        or "res://images/packed/sprite_fonts/defect_energy_icon.png"
        or "res://images/packed/sprite_fonts/fool_energy_icon.png"
        or "res://images/packed/sprite_fonts/colorless_energy_icon.png";

    // Validate the logical PCK path before passing it to either Godot cache.
    // Reject aliases too: res://./user/... must not sidestep the root check.
    internal static bool SafePath(string path)
    {
        if (path == null || !path.StartsWith("res://", StringComparison.Ordinal) ||
            path.StartsWith("res://user/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("res://scenes/debug/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("..", StringComparison.Ordinal) || path.Contains("/./", StringComparison.Ordinal)) return false;
        var relative = path.AsSpan("res://".Length);
        if (relative.IsEmpty || relative[0] == '/' || relative.Contains("//", StringComparison.Ordinal)) return false;
        foreach (char c in relative)
            if (c is '\\' or ':' || char.IsControl(c)) return false;
        return true;
    }

    internal static bool ProgramExtension(string path) =>
        path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scn", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".res", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase);

    internal static bool PlanExtension(string path) => ProgramExtension(path) ||
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);

    internal static bool StockRoot(string path) => path.StartsWith("res://scenes/", StringComparison.Ordinal) ||
        path.StartsWith("res://images/", StringComparison.Ordinal) || path.StartsWith("res://materials/", StringComparison.Ordinal) ||
        path.StartsWith("res://shaders/", StringComparison.Ordinal) || path.StartsWith("res://animations/", StringComparison.Ordinal) ||
        path.StartsWith("res://debug_audio/", StringComparison.Ordinal);

    // Admission for both new misses and old snapshots. An unknown root is
    // transient, not evidence that the resource is shared across encounters.
    internal static bool CanPin(string path, bool cacheEffects) => SafePath(path) && PlanExtension(path) &&
        (CombatPowerIcons.Contains(path) || cacheEffects && CombatEffects.Contains(path) ||
         path.StartsWith("res://scenes/cards/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/combat/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/relics/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/rewards/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/ui/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/screens/", StringComparison.Ordinal) && !IsHeavyMenuResource(path) ||
         path.StartsWith("res://images/atlases/", StringComparison.Ordinal) ||
         path.StartsWith("res://images/packed/combat_ui/", StringComparison.Ordinal) ||
         path.StartsWith("res://images/packed/sprite_fonts/", StringComparison.Ordinal) ||
         path.StartsWith("res://images/ui/", StringComparison.Ordinal) ||
         path.StartsWith("res://materials/cards/", StringComparison.Ordinal) ||
         path.StartsWith("res://materials/ui/", StringComparison.Ordinal) ||
         path.StartsWith("res://shaders/", StringComparison.Ordinal)) &&
        path is not ("res://scenes/ui/treasure_relic_holder.tscn" or "res://scenes/ui/hand_image.tscn"
            or "res://scenes/screens/card_selection/deck_transform_select_screen.tscn");

    private static bool IsHeavyMenuResource(string path) =>
        path.StartsWith("res://scenes/screens/character_select", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/char_select/", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/timeline", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/daily_run", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/custom_run", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/run_history", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/modding", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/profile", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/achievements", StringComparison.Ordinal) ||
        path.StartsWith("res://scenes/screens/multiplayer", StringComparison.Ordinal);
}
