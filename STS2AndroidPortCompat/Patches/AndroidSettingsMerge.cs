using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

public static class AndroidSettingsMerge
{
    public static string PendingBeforeSaveJson;

    private static readonly string[] AndroidOnlyKeys =
    {
        "shader_compatibility_mode",
        "android_low_level_optimization_enabled",
        "android_optimization_gles_enabled",
        "android_optimization_combat_code_enabled",
        "android_optimization_vfx_enabled",
        "android_optimization_learning_enabled",
        "preload_enabled",
        "preload_render_warmup_enabled",
        "preload_startup_common_enabled",
        "preload_startup_main_menu_enabled",
        "preload_menu_hotspots_enabled",
        "preload_vfx_mode",
        "preload_combat_code_enabled",
        "preload_shader_mode",
        "preload_runtime_enabled",
        "preload_debug_enabled",
        "preload_vfx_tree_warmup_enabled",
        "preload_vfx_tree_warmup_scope",
        "preload_vfx_tree_warmup_frames",
        "preload_vfx_retain_cache_enabled",
        "preload_combat_animation_warmup_mode",
        "preload_combat_animation_warmup_frames",
        "preload_combat_hit_effect_warmup_enabled",
        "preload_protect_warm_cache_enabled",
        "preload_gameplay_assets_enabled",
        "preload_learned_assets_enabled",
        "global_scale",
        "ui_font_size",
        "ui_font_scale_percent",
        "show_more_hand_card_text",
        "show_more_hand_card_text_lift_height_percent",
        "android_input_mode",
        "touch_lift_preview",
        "touch_lift_retap_action",
        "mobile_selection_confirmation",
        "mobile_two_finger_inspect",
        "mobile_tooltip_mode",
        "mobile_tooltip_long_press_ms",
        "show_mobile_emoji_button",
        "lan_multiplayer_enabled",
        "max_multiplayer_players",
        "max_multiplayer_enabled",
        "quick_sl_enabled",
        "android_compat_pack_enabled",
        "android_volume_up_soft_keyboard",
        "android_block_automatic_keyboard",
        "android_builtin_full_keyboard",
        "android_floating_keyboard_enabled",
        "android_flip_screen_180",
        "android_screen_rotation_mode",
        "fullscreen_render_size",
        "android_combat_render_scale_enabled",
        "android_combat_render_scale_percent",
        "audio_compatibility_mode",
        "android_performance_overlay_enabled", // Keep settings from older launchers.
        "android_performance_overlay_mode",
        "android_display_refresh_rate_mode",
        "lan_player_id",
        "lan_multiplayer_save_player_id",
        "lan_use_custom_player_id",
        "lan_use_custom_platform_player_id",
        "lan_custom_player_id",
        "lan_compatibility_mod_names",
        "lan_join_host",
        "lan_join_port",
        "android_graphics_preset",
        "android_display_preset",
        "android_in_game_overlay_enabled",
        "android_floating_mouse_enabled",
        "android_dev_tools_enabled",
        "android_dev_inspector_writable",
        "render_hide_room_behind_screens",
        "render_hide_idle_transition_overlay",
        "render_hide_idle_menu_blur",
        "render_simplify_card_rendering",
        "render_preload_game_over_screen",
        "render_hide_background_particles",
        "render_freeze_combat_backgrounds",
        "render_flatten_combat_backgrounds",
        "render_simple_menu_backdrop",
        "render_portrait_animation_rate",
    };

    public static void MergeBackAndroidOnlyFields(string beforeJson)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(beforeJson) || !AndroidSettingsBridge.TryReadRaw(out var afterJson))
                return;
            var before = JsonNode.Parse(beforeJson)?.AsObject();
            var after = JsonNode.Parse(afterJson)?.AsObject();
            if (before == null || after == null)
                return;

            var changed = false;
            foreach (var key in AndroidOnlyKeys)
            {
                if (!before.TryGetPropertyValue(key, out var value))
                    continue;
                after[key] = value?.DeepClone();
                changed = true;
            }

            if (changed)
            {
                AndroidSettingsBridge.TryWriteRaw(after.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                PatchHelper.Log("Merged Android-only settings back after PC SettingsSave serialization.");
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android-only settings merge failed: {exception}");
        }
    }
}
