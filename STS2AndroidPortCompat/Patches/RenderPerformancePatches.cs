using System;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using STS2Mobile.Patches.Render;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

/// <summary>
/// Render savings and visual effect options from Patches/Render. Savings with no visible change are always on;
/// the options here change how the game looks and are companion settings, shown in their own "Performance" tab
/// of the in-game settings. A graphics quality preset sets all of them at once; when the options no longer match
/// any preset, the preset shows as Custom. The defaults are the Balanced preset.
/// </summary>
public static class RenderPerformancePatches
{
    public enum Group
    {
        Backgrounds,
        CombatEffects,
        Menus
    }

    // Order of the preset paginator, lowest quality first; Custom is only shown, never picked
    public enum GraphicsPreset
    {
        Potato,
        Low,
        Balanced,
        Default,
        Custom
    }

    // How much an option saves, shown under its explanation
    public enum Impact
    {
        Low,
        Medium,
        High
    }

    public sealed class Option
    {
        public readonly Group Group;
        public readonly string Key;
        public readonly Impact Gpu;
        public readonly Impact Cpu;
        // Null for an on/off switch, the choices otherwise
        public readonly string[] Values;
        // The value in Potato, Low, Balanced and Default
        private readonly string[] _presetValues;
        private readonly Action<string> _apply;

        public Option(Group group, string key, Impact gpu, Impact cpu, string[] values, string[] presetValues, Action<string> apply)
        {
            Group = group;
            Key = key;
            Gpu = gpu;
            Cpu = cpu;
            Values = values;
            _presetValues = presetValues;
            _apply = apply;
        }

        public bool IsSwitch => Values == null;
        public string Fallback => PresetValue(GraphicsPreset.Balanced);
        public string PresetValue(GraphicsPreset preset) => _presetValues[(int)preset];

        // Texts live in RenderText, under the settings key
        public string Label => RenderText.Get(Key);
        public string Description => RenderText.Description(Key);

        public string Current => IsSwitch
            ? AndroidSettingsBridge.GetBool(Key, Fallback == "true") ? "true" : "false"
            : AndroidSettingsBridge.GetString(Key, Fallback);

        public void Load() => _apply(Current);

        public void Set(string value) => _apply(value);

        public void ApplyPreset(GraphicsPreset preset, JsonObject settings)
        {
            var value = PresetValue(preset);
            if (IsSwitch)
                settings[Key] = value == "true";
            else
                settings[Key] = value;
            _apply(value);
        }

        public bool Matches(GraphicsPreset preset) => string.Equals(Current, PresetValue(preset), StringComparison.OrdinalIgnoreCase);
    }

    public const string PresetKey = RenderSettingKeys.Preset;

    public static readonly (GraphicsPreset Preset, string Value)[] Presets =
    {
        (GraphicsPreset.Potato, "potato"),
        (GraphicsPreset.Low, "low"),
        (GraphicsPreset.Balanced, "balanced"),
        (GraphicsPreset.Default, "default"),
    };

    // Preset values in the order Potato, Low, Balanced, Default
    private static readonly string[] OnBelowBalanced = { "true", "true", "false", "false" };
    private static readonly string[] OnExceptDefault = { "true", "true", "true", "false" };

    public static readonly Option[] Options =
    {
        new(Group.Backgrounds, RenderSettingKeys.BackgroundParticles, Impact.Medium, Impact.Low, null, OnBelowBalanced,
            v => RenderOptions.HideBackgroundParticles = v == "true"),
        new(Group.Backgrounds, RenderSettingKeys.BackgroundAnimation, Impact.High, Impact.Medium, new[] { "animated", "frozen", "flattened" },
            new[] { "flattened", "frozen", "animated", "animated" }, SetBackgroundAnimation),
        new(Group.Backgrounds, RenderSettingKeys.SceneryEffects, Impact.Medium, Impact.Medium, null, OnBelowBalanced, v =>
        {
            var on = v == "true";
            EffectOptions.DisableInsatiableSandfalls = on;
            EffectOptions.DisableOtherInsatiableSandEffects = on;
            EffectOptions.DisableWaterfallGiantWaterfalls = on;
            EffectOptions.FreezeWaterfallGiantBackground = on;
            EffectOptions.DisableRainEffect = on;
        }),

        new(Group.CombatEffects, RenderSettingKeys.AttackEffects, Impact.Medium, Impact.Medium, new[] { "default", "reduced", "disabled" },
            new[] { "disabled", "reduced", "reduced", "default" }, SetAttackEffects),
        new(Group.CombatEffects, RenderSettingKeys.FullscreenEffects, Impact.High, Impact.Low, null, OnExceptDefault, v =>
        {
            var on = v == "true";
            EffectOptions.DisablePurpleDoomOverlay = on;
            EffectOptions.DisableRadialBlurEffect = on;
            EffectOptions.DisableScreamEffect = on;
            EffectOptions.DisableSpookyScreamEffect = on;
        }),
        new(Group.CombatEffects, RenderSettingKeys.CharacterEffects, Impact.Low, Impact.Low, null, OnBelowBalanced, v =>
        {
            var on = v == "true";
            EffectOptions.DisableRegentAttackEffect = on;
            EffectOptions.DisableSovereignBladeMovement = on;
            EffectOptions.DisableDefectPowerUpAnimation = on;
        }),

        new(Group.Menus, RenderSettingKeys.HideShopBehindItems, Impact.High, Impact.Medium, null, OnBelowBalanced,
            v => RenderOptions.HideShopBehindItems = v == "true"),
        new(Group.Menus, RenderSettingKeys.SimpleMenuBackdrop, Impact.High, Impact.Low, null, OnBelowBalanced,
            v => RenderOptions.SimpleMenuBackdrop = v == "true"),
        new(Group.Menus, RenderSettingKeys.PortraitAnimationRate, Impact.Low, Impact.Medium, new[] { "full", "half", "third", "frozen" },
            new[] { "frozen", "half", "full", "full" }, SetPortraitRate),
        new(Group.Menus, RenderSettingKeys.TimelineEffects, Impact.Medium, Impact.Low, null, OnExceptDefault, v =>
        {
            var on = v == "true";
            EffectOptions.FreezeBackgroundStars = on;
            EffectOptions.HideConfetti = on;
            EffectOptions.DisableUnlockShockwaves = on;
        }),
        new(Group.Menus, RenderSettingKeys.HideCardGlow, Impact.Medium, Impact.Low, null, OnExceptDefault,
            v => EffectOptions.DisableRareCardGlow = v == "true"),
        new(Group.Menus, RenderSettingKeys.InstantRunHistory, Impact.Low, Impact.Low, null, OnExceptDefault,
            v => EffectOptions.DisableRunHistoryScreenTransition = v == "true"),
    };

    public static void Apply(Harmony harmony)
    {
        // AndroidSettingsMerge only keeps the keys listed in RenderSettingKeys.All
        foreach (var option in Options.Where(option => !RenderSettingKeys.All.Contains(option.Key)))
            PatchHelper.Log($"Render option {option.Key} is missing from RenderSettingKeys.All; a PC settings save will drop it");
        ReloadSettings();
        RenderPatches.Apply(harmony);
    }

    public static void ReloadSettings()
    {
        // Settings from before the options were merged: start from the preset picked back then
        if (!AndroidSettingsBridge.TryGet(RenderSettingKeys.BackgroundAnimation, out _)
            && AndroidSettingsBridge.TryGet(PresetKey, out _)
            && ApplyPreset(AndroidSettingsBridge.GetString(PresetKey, "balanced")))
            return;
        foreach (var option in Options)
            option.Load();
    }

    // The preset the options match now, or Custom
    public static GraphicsPreset CurrentPreset()
    {
        foreach (var (preset, _) in Presets)
        {
            if (Options.All(option => option.Matches(preset)))
                return preset;
        }
        return GraphicsPreset.Custom;
    }

    // Returns false when value is not a preset (Custom)
    public static bool ApplyPreset(string value)
    {
        var preset = Presets.FirstOrDefault(entry => string.Equals(entry.Value, value, StringComparison.OrdinalIgnoreCase));
        if (preset.Value == null)
            return false;
        // One write for the whole preset; each single set rewrites settings.save
        AndroidSettingsBridge.Update(settings =>
        {
            settings[PresetKey] = preset.Value;
            foreach (var option in Options)
                option.ApplyPreset(preset.Preset, settings);
        });
        return true;
    }

    // After a change in the settings: background options only apply when a background is created, so push them to the open screen
    public static void ApplyLive() => CombatBackgroundRendering.RefreshCurrent();

    private static void SetBackgroundAnimation(string value)
    {
        RenderOptions.FreezeCombatBackgrounds = value == "frozen";
        RenderOptions.FlattenCombatBackgrounds = value == "flattened";
    }

    private static void SetAttackEffects(string value)
    {
        var intensity = value switch
        {
            "disabled" => EffectIntensity.Disabled,
            "reduced" => EffectIntensity.Reduced,
            _ => EffectIntensity.Default
        };
        EffectOptions.BigSlashEffect = intensity;
        EffectOptions.StarryImpactEffect = intensity;
        EffectOptions.HideHitParticles = intensity != EffectIntensity.Default;
    }

    private static void SetPortraitRate(string value)
    {
        RenderOptions.PortraitAnimationRate = value?.ToLowerInvariant() switch
        {
            "half" => SpineRate.Half,
            "third" => SpineRate.Third,
            "frozen" => SpineRate.Frozen,
            _ => SpineRate.Full
        };
    }
}
