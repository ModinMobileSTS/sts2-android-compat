using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using STS2Mobile.Android;
using STS2Mobile.Patches;
using STS2Mobile.Patches.Render;

internal static class Program
{
    private static void Main(string[] args)
    {
        string directory = Path.Combine(Path.GetTempPath(), "sts2-settings-roundtrip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            AndroidSettingsBridge.SettingsPath = Path.Combine(directory, "settings.save");
            File.WriteAllText(AndroidSettingsBridge.SettingsPath,
                "{\"volume_master\":0.75,\"android_compat_pack_enabled\":false,\"android_builtin_full_keyboard\":false,\"android_floating_keyboard_enabled\":true,\"android_block_automatic_keyboard\":true,"
                + "\"android_input_mode\":\"peripheral\",\"touch_lift_preview\":true,\"mobile_tooltip_mode\":\"hidden\","
                + "\"fps_limit\":120,\"android_display_refresh_rate_mode\":\"high\",\"android_power_saving_mode\":true,\"shader_compatibility_mode\":false,"
                + "\"android_combat_render_scale_enabled\":true,\"android_combat_render_scale_percent\":75,\"fullscreen_render_size\":{\"X\":1920,\"Y\":1080},"
                + "\"preload_enabled\":false,\"preload_render_warmup_enabled\":true,\"preload_runtime_enabled\":false,"
                + "\"preload_vfx_tree_warmup_enabled\":false,\"preload_combat_animation_warmup_mode\":\"safe\"}");
            JsonObject saved = SaveInGame();
            if (saved["android_input_mode"]?.GetValue<string>() != "peripheral"
                || saved["touch_lift_preview"]?.GetValue<bool>() != true || saved["mobile_tooltip_mode"]?.GetValue<string>() != "hidden")
                throw new InvalidOperationException("Saving in-game settings lost the input mode or suspended touch preferences.");
            if (saved["android_compat_pack_enabled"]?.GetValue<bool>() != false)
                throw new InvalidOperationException("Saving in-game settings lost the launcher's disabled compatibility choice.");
            if (saved["android_floating_keyboard_enabled"]?.GetValue<bool>() != true
                || saved["android_builtin_full_keyboard"]?.GetValue<bool>() != false
                || saved["android_block_automatic_keyboard"]?.GetValue<bool>() != true)
                throw new InvalidOperationException("Saving in-game settings lost independent keyboard preferences.");
            if (saved["android_power_saving_mode"]?.GetValue<bool>() != true
                || saved["shader_compatibility_mode"]?.GetValue<bool>() != false
                || saved["android_display_refresh_rate_mode"]?.GetValue<string>() != "high")
                throw new InvalidOperationException("Saving in-game settings changed power saving, shader compatibility or refresh rate.");
            if (saved["android_combat_render_scale_enabled"]?.GetValue<bool>() != true
                || saved["android_combat_render_scale_percent"]?.GetValue<int>() != 75
                || saved["fullscreen_render_size"]?["X"]?.GetValue<int>() != 1920
                || saved["fullscreen_render_size"]?["Y"]?.GetValue<int>() != 1080)
                throw new InvalidOperationException("Saving in-game settings lost the combat scale settings or explicit resolution.");
            if (saved["preload_render_warmup_enabled"]?.GetValue<bool>() != true)
                throw new InvalidOperationException("Saving in-game settings lost the launcher's enabled render-replica warmup choice.");
            if (saved["preload_enabled"]?.GetValue<bool>() != false
                || saved["preload_runtime_enabled"]?.GetValue<bool>() != false
                || saved["preload_vfx_tree_warmup_enabled"]?.GetValue<bool>() != false
                || saved["preload_combat_animation_warmup_mode"]?.GetValue<string>() != "safe")
                throw new InvalidOperationException("Saving render-replica warmup preferences changed independent master, runtime, or legacy warmup choices.");
            if (saved["volume_master"]?.GetValue<double>() != 0.25 || saved["fps_limit"]?.GetValue<int>() != 60)
                throw new InvalidOperationException("Merging Android preferences rolled back the game's new volume or FPS cap.");
            CheckPolicy(saved, args.Length == 1 ? args[0] : "upgrade");
            CheckOptimizationRoundTrips();
            CheckRenderSettingsRoundTrip();
            CheckPreloadLocalization();
            Console.WriteLine("PASS settings serialization round-trip: " + saved.ToJsonString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static JsonObject SaveInGame()
    {
        string beforeSave = File.ReadAllText(AndroidSettingsBridge.SettingsPath);
        // A typed game settings save discards fields it does not own.
        GameSettings gameSettings = JsonSerializer.Deserialize<GameSettings>(beforeSave)!;
        gameSettings.VolumeMaster = 0.25;
        gameSettings.FpsLimit = 60;
        File.WriteAllText(AndroidSettingsBridge.SettingsPath, JsonSerializer.Serialize(gameSettings));
        AndroidSettingsMerge.MergeBackAndroidOnlyFields(beforeSave);
        return JsonNode.Parse(File.ReadAllText(AndroidSettingsBridge.SettingsPath))!.AsObject();
    }

    private static void CheckPolicy(JsonObject settings, string mode)
    {
        settings["preload_startup_common_enabled"] = false;
        settings["preload_startup_main_menu_enabled"] = false;
        settings["preload_protect_warm_cache_enabled"] = false;
        settings["preload_combat_code_enabled"] = false;
        settings["preload_learned_assets_enabled"] = false;
        if (mode == "legacy") settings["android_low_level_optimization_enabled"] = false;
        else if (mode == "partial")
        {
            settings["android_optimization_gles_enabled"] = false;
            settings["android_optimization_vfx_enabled"] = false;
        }
        File.WriteAllText(AndroidSettingsBridge.SettingsPath, settings.ToJsonString());
        if (mode == "legacy")
        {
            if (PreloadPolicy.Optimized || PreloadPolicy.Enabled || PreloadPolicy.GlesEnabled || PreloadPolicy.VfxEnabled)
                throw new InvalidOperationException("Disabled legacy settings started optimized work");
            settings["preload_enabled"] = true;
            settings["android_low_level_optimization_enabled"] = true;
            File.WriteAllText(AndroidSettingsBridge.SettingsPath, settings.ToJsonString());
            if (!PreloadPolicy.LegacyEnabled || PreloadPolicy.CommonEnabled || PreloadPolicy.RuntimeEnabled ||
                PreloadPolicy.ProtectCache || PreloadPolicy.CombatCodeEnabled || PreloadPolicy.LearningEnabled)
                throw new InvalidOperationException("Legacy live settings were overridden by a pending mode change");
            return;
        }
        if (!PreloadPolicy.Optimized || PreloadPolicy.LegacyEnabled || !PreloadPolicy.CommonEnabled ||
            !PreloadPolicy.MainMenuEnabled || !PreloadPolicy.RuntimeEnabled || !PreloadPolicy.ProtectCache ||
            !PreloadPolicy.CombatCodeEnabled || !PreloadPolicy.LearningEnabled ||
            PreloadPolicy.GlesEnabled != (mode != "partial") || PreloadPolicy.VfxEnabled != (mode != "partial"))
            throw new InvalidOperationException("Old opt-outs leaked into optimized mode");
        CheckRoomAssets(PreloadPolicy.VfxEnabled);
        foreach (string icon in new[] { "ironclad", "silent", "regent", "necrobinder", "defect", "fool", "colorless" })
            if (!WarmAssetPolicy.MenuShell($"res://images/packed/sprite_fonts/{icon}_energy_icon.png"))
                throw new InvalidOperationException("Catalogue can miss energy icon for " + icon);
        foreach (string scene in new[] { "screens/singleplayer_submenu", "screens/compendium_submenu", "cards/card", "cards/holders/grid_card_holder" })
            if (!WarmAssetPolicy.MenuShell($"res://scenes/{scene}.tscn"))
                throw new InvalidOperationException("Catalogue can evict " + scene);
        if (!WarmAssetPolicy.MenuShell("res://scenes/screens/bestiary/bestiary_entry.tscn") ||
            WarmAssetPolicy.MenuShell("res://scenes/screens/character_select_screen.tscn") ||
            WarmAssetPolicy.MenuShell("res://scenes/screens/timeline/timeline_screen.tscn"))
            throw new InvalidOperationException("Menu eviction failed to separate the catalogue and heavy selectors");
        foreach (var path in new[] { "res://scenes/vfx/monsters/kin_priest_grenade_vfx.tscn",
            "res://scenes/creature_visuals/sludge_spinner.tscn", "res://scenes/backgrounds/main_menu_bg.tscn" })
            if (WarmAssetPolicy.CanPin(path, PreloadPolicy.VfxEnabled))
                throw new InvalidOperationException("A learned miss pinned a room-local resource: " + path);
        if (WarmAssetPolicy.CanPin("res://scenes/vfx/hit_spark_vfx.tscn", PreloadPolicy.VfxEnabled) != (mode != "partial"))
            throw new InvalidOperationException("Common effect cache ignored a user opt-out");
        settings["android_low_level_optimization_enabled"] = false;
        settings["preload_enabled"] = true;
        File.WriteAllText(AndroidSettingsBridge.SettingsPath, settings.ToJsonString());
        if (PreloadPolicy.LegacyEnabled || !PreloadPolicy.Optimized || !PreloadPolicy.ProtectCache)
            throw new InvalidOperationException("Mode change affected this game's cache");
    }

    private static void CheckRoomAssets(bool vfx)
    {
        foreach (string path in new[] { "res://images/powers/focus_power.png", "res://images/powers/shrink_power.png" })
            if (!WarmAssetPolicy.CombatPowerIcons.Contains(path) || !WarmAssetPolicy.CanPin(path, vfx))
                throw new InvalidOperationException("A short transition can strand a common combat icon: " + path);
        if (WarmAssetPolicy.CanPin("res://scenes/vfx/vfx_thought_bubble.tscn", vfx) != vfx)
            throw new InvalidOperationException("The energy warning should share the optional packed-scene cache");

        foreach (string form in new[] { "echo", "demon", "reaper", "serpent", "void" })
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            WarmAssetPolicy.AddPowerAssets(paths, form + "_form_power", vfx);
            string effect = $"res://scenes/vfx/forms/{form}/vfx_{form}_form_idle_vfx.tscn";
            if (!paths.Contains($"res://images/powers/{form}_form_power.png") ||
                paths.Contains(effect) != vfx || WarmAssetPolicy.CanPin(effect, vfx))
                throw new InvalidOperationException("Form icon and run-only effect have different lifetimes: " + form);
            if (form != "echo" && paths.Contains("res://scenes/vfx/forms/echo/vfx_echo_form_idle_vfx.tscn"))
                throw new InvalidOperationException("Selecting a form pulled in a different character's effect");
        }
        var effects = new HashSet<string>(StringComparer.Ordinal);
        WarmAssetPolicy.AddModelEffects(effects, "MECHA_KNIGHT");
        if (!effects.SetEquals(new[] { "res://scenes/vfx/spike_splash_vfx.tscn",
            "res://scenes/vfx/fg_ground_spike_vfx.tscn", "res://scenes/vfx/bg_ground_spike_vfx.tscn" }))
            throw new InvalidOperationException("A splash attack can synchronously load its foreground or background spikes");
        foreach (string path in effects)
            if (WarmAssetPolicy.CanPin(path, vfx))
                throw new InvalidOperationException("An encounter-specific attack escaped the room: " + path);

        foreach (string path in new[]
        {
            "res://scenes/ftue/cannot_play_card_ftue.tscn", "res://scenes/ftue/obtain_relic_ftue.tscn",
            "res://scenes/screens/card_selection/deck_transform_select_screen.tscn",
            "res://scenes/merchant/merchant_inventory.tscn", "res://scenes/rest_site/hive_rest_site.tscn",
            "res://scenes/rooms/treasure_room/chest.tscn", "res://scenes/ui/treasure_relic_holder.tscn",
            "res://scenes/events/background_scenes/neow.tscn", "res://images/powers/echo_form_power.png",
            "res://images/packed/card_portraits/defect/echo_form.png"
        })
            if (WarmAssetPolicy.CanPin(path, vfx))
                throw new InvalidOperationException("An old learned snapshot retained a temporary asset: " + path);
    }

    private static void CheckOptimizationRoundTrips()
    {
        string[] keys =
        {
            "android_low_level_optimization_enabled",
            "android_optimization_gles_enabled",
            "android_optimization_combat_code_enabled",
            "android_optimization_vfx_enabled",
            "android_optimization_learning_enabled",
        };
        foreach (string disabledKey in keys)
        {
            var preferences = new JsonObject
            {
                ["android_power_saving_mode"] = false,
                ["shader_compatibility_mode"] = true,
                ["preload_enabled"] = false,
                ["preload_combat_hit_effect_warmup_enabled"] = true,
            };
            foreach (string key in keys)
                preferences[key] = key != disabledKey;
            File.WriteAllText(AndroidSettingsBridge.SettingsPath, preferences.ToJsonString());
            JsonObject saved = SaveInGame();
            foreach (var (key, value) in preferences)
                if (!JsonNode.DeepEquals(saved[key], value))
                    throw new InvalidOperationException($"Saving in-game settings changed {key} with {disabledKey} disabled.");
        }
    }

    private static void CheckRenderSettingsRoundTrip()
    {
        var preferences = new JsonObject
        {
            [RenderSettingKeys.Preset] = "low",
            [RenderSettingKeys.BackgroundParticles] = true,
            [RenderSettingKeys.BackgroundAnimation] = "frozen",
            [RenderSettingKeys.SceneryEffects] = true,
            [RenderSettingKeys.AttackEffects] = "reduced",
            [RenderSettingKeys.FullscreenEffects] = true,
            [RenderSettingKeys.CharacterEffects] = false,
            [RenderSettingKeys.HideShopBehindItems] = true,
            [RenderSettingKeys.SimpleMenuBackdrop] = false,
            [RenderSettingKeys.PortraitAnimationRate] = "half",
            [RenderSettingKeys.TimelineEffects] = true,
            [RenderSettingKeys.HideCardGlow] = false,
            [RenderSettingKeys.InstantRunHistory] = true,
        };
        foreach (string key in RenderSettingKeys.All)
            if (!preferences.ContainsKey(key))
                throw new InvalidOperationException($"The render settings round-trip does not cover {key}.");
        File.WriteAllText(AndroidSettingsBridge.SettingsPath, preferences.ToJsonString());
        JsonObject saved = SaveInGame();
        foreach (var (key, value) in preferences)
            if (!JsonNode.DeepEquals(saved[key], value))
                throw new InvalidOperationException($"Saving in-game settings lost the Performance tab setting {key}.");
    }

    private static void CheckPreloadLocalization()
    {
        if (!PreloadLocalization.IsChinese("zh-CN") || !PreloadLocalization.IsChinese("zhs")
            || !PreloadLocalization.IsChinese("zh-Hant"))
            throw new InvalidOperationException("Chinese system locales must select the Chinese preload labels.");
        if (PreloadLocalization.IsChinese("en-US") || PreloadLocalization.IsChinese(string.Empty))
            throw new InvalidOperationException("Non-Chinese or missing locales must keep the English preload labels.");
        if (PreloadLocalization.Select("zh-CN", "中文", "English") != "中文"
            || PreloadLocalization.Select("en-US", "中文", "English") != "English")
            throw new InvalidOperationException("Preload label selection did not follow the active locale.");
    }

    private sealed class GameSettings
    {
        [JsonPropertyName("volume_master")]
        public double VolumeMaster { get; set; }

        [JsonPropertyName("fps_limit")]
        public int FpsLimit { get; set; }
    }
}

namespace STS2Mobile.Android
{
    internal static class AndroidSettingsBridge
    {
        public static string SettingsPath = "";
        public static bool GetBool(string key, bool fallback) =>
            JsonNode.Parse(File.ReadAllText(SettingsPath))?[key]?.GetValue<bool>() ?? fallback;
        public static bool TryReadRaw(out string json)
        {
            json = File.ReadAllText(SettingsPath);
            return true;
        }
        public static bool TryWriteRaw(string json)
        {
            File.WriteAllText(SettingsPath, json);
            return true;
        }
    }
}

namespace STS2Mobile
{
    internal static class PatchHelper
    {
        public static void Log(string message) => Console.WriteLine(message);
    }
}
