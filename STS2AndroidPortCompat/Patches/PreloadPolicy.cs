using STS2Mobile.Android;

namespace STS2Mobile.Patches;

// A launch owns one mode. Returning from the launcher must not revive an old
// warmup or unpin resources half way through a run. Legacy switches stay live.
internal static class PreloadPolicy
{
    internal static readonly bool Optimized = AndroidSettingsBridge.GetBool("android_low_level_optimization_enabled", true);
    internal static readonly bool GlesEnabled = Optimized && AndroidSettingsBridge.GetBool("android_optimization_gles_enabled", true);
    internal static readonly bool VfxEnabled = Optimized && AndroidSettingsBridge.GetBool("android_optimization_vfx_enabled", true);
    private static readonly bool CombatCode = Optimized && AndroidSettingsBridge.GetBool("android_optimization_combat_code_enabled", true);
    private static readonly bool Learning = Optimized && AndroidSettingsBridge.GetBool("android_optimization_learning_enabled", true);

    internal static bool Enabled => Optimized || AndroidSettingsBridge.GetBool("preload_enabled", true);
    internal static bool LegacyEnabled => !Optimized && Enabled;
    internal static bool CommonEnabled => Optimized || LegacyEnabled && AndroidSettingsBridge.GetBool("preload_startup_common_enabled", true);
    internal static bool MainMenuEnabled => Optimized || LegacyEnabled && AndroidSettingsBridge.GetBool("preload_startup_main_menu_enabled", true);
    internal static bool RuntimeEnabled => Optimized || LegacyEnabled && AndroidSettingsBridge.GetBool("preload_runtime_enabled", true);
    internal static bool ProtectCache => Optimized || LegacyEnabled && AndroidSettingsBridge.GetBool("preload_protect_warm_cache_enabled", true);
    internal static bool CombatCodeEnabled => CombatCode || LegacyEnabled && AndroidSettingsBridge.GetBool("preload_combat_code_enabled", true);
    internal static bool LearningEnabled => Learning || LegacyEnabled && AndroidSettingsBridge.GetBool("preload_learned_assets_enabled", true);

    internal static string Snapshot() =>
        $"optimized={Optimized} enabled={Enabled} gles={GlesEnabled} combat_code={CombatCodeEnabled} vfx_cache={VfxEnabled} learning={LearningEnabled} legacy={LegacyEnabled}";
}
