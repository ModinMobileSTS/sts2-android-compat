using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using STS2Mobile.Android;
using STS2Mobile.Patches;

internal static class Program
{
    private static void Main()
    {
        string directory = Path.Combine(Path.GetTempPath(), "sts2-settings-roundtrip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            AndroidSettingsBridge.SettingsPath = Path.Combine(directory, "settings.save");
            File.WriteAllText(AndroidSettingsBridge.SettingsPath,
                "{\"volume_master\":0.75,\"android_compat_pack_enabled\":false,\"android_builtin_full_keyboard\":false,\"android_floating_keyboard_enabled\":true,"
                + "\"android_combat_render_scale_enabled\":false,\"fullscreen_render_size\":{\"X\":1920,\"Y\":1080},"
                + "\"preload_enabled\":false,\"preload_render_warmup_enabled\":true,\"preload_runtime_enabled\":false,"
                + "\"preload_vfx_tree_warmup_enabled\":false,\"preload_combat_animation_warmup_mode\":\"safe\"}");
            string beforeSave = File.ReadAllText(AndroidSettingsBridge.SettingsPath);

            // A typed game settings save discards fields it does not own.
            GameSettings gameSettings = JsonSerializer.Deserialize<GameSettings>(beforeSave)!;
            gameSettings.VolumeMaster = 0.25;
            File.WriteAllText(AndroidSettingsBridge.SettingsPath, JsonSerializer.Serialize(gameSettings));
            AndroidSettingsMerge.MergeBackAndroidOnlyFields(beforeSave);

            JsonObject saved = JsonNode.Parse(File.ReadAllText(AndroidSettingsBridge.SettingsPath))!.AsObject();
            if (saved["android_compat_pack_enabled"]?.GetValue<bool>() != false)
                throw new InvalidOperationException("Saving in-game settings lost the launcher's disabled compatibility choice.");
            if (saved["android_floating_keyboard_enabled"]?.GetValue<bool>() != true
                || saved["android_builtin_full_keyboard"]?.GetValue<bool>() != false)
                throw new InvalidOperationException("Saving in-game settings lost independent floating/full keyboard preferences.");
            if (saved["android_combat_render_scale_enabled"]?.GetValue<bool>() != false
                || saved["fullscreen_render_size"]?["X"]?.GetValue<int>() != 1920
                || saved["fullscreen_render_size"]?["Y"]?.GetValue<int>() != 1080)
                throw new InvalidOperationException("Saving in-game settings lost the combat scale opt-out or explicit resolution.");
            if (saved["preload_render_warmup_enabled"]?.GetValue<bool>() != true)
                throw new InvalidOperationException("Saving in-game settings lost the launcher's enabled render-replica warmup choice.");
            if (saved["preload_enabled"]?.GetValue<bool>() != false
                || saved["preload_runtime_enabled"]?.GetValue<bool>() != false
                || saved["preload_vfx_tree_warmup_enabled"]?.GetValue<bool>() != false
                || saved["preload_combat_animation_warmup_mode"]?.GetValue<string>() != "safe")
                throw new InvalidOperationException("Saving render-replica warmup preferences changed independent master, runtime, or legacy warmup choices.");
            if (saved["volume_master"]?.GetValue<double>() != 0.25)
                throw new InvalidOperationException("Merging Android preferences rolled back the game's new volume setting.");
            Console.WriteLine("PASS settings serialization round-trip: " + saved.ToJsonString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class GameSettings
    {
        [JsonPropertyName("volume_master")]
        public double VolumeMaster { get; set; }
    }
}

namespace STS2Mobile.Android
{
    internal static class AndroidSettingsBridge
    {
        public static string SettingsPath = "";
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
