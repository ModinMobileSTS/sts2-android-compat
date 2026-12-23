using System;
using HarmonyLib;
using STS2Mobile.Patches.Render;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

/// <summary>
/// Render savings from Patches/Render. Options are companion settings, shown in their own
/// "Performance" tab of the in-game settings. Savings that do not change what the player sees
/// are on by default; the ones that do are off.
/// </summary>
public static class RenderPerformancePatches
{
    public sealed class Switch
    {
        public readonly string Key;
        public readonly string LabelZh;
        public readonly string LabelEn;
        public readonly bool Default;
        public readonly Action<bool> Set;

        public Switch(string key, string labelZh, string labelEn, bool fallback, Action<bool> set)
        {
            Key = key;
            LabelZh = labelZh;
            LabelEn = labelEn;
            Default = fallback;
            Set = set;
        }
    }

    public const string PortraitRateKey = "render_portrait_animation_rate";

    public static readonly Switch[] Switches =
    {
        new("render_hide_room_behind_screens", "地图和全屏菜单后不渲染房间", "Hide room behind map and menus", true, v => RenderOptions.HideRoomBehindScreens = v),
        new("render_hide_idle_transition_overlay", "隐藏空闲的过渡层", "Hide idle transition overlay", true, v => RenderOptions.HideIdleTransitionOverlay = v),
        new("render_hide_idle_menu_blur", "隐藏空闲的主菜单模糊", "Hide idle main menu blur", true, v => RenderOptions.HideIdleMenuBlur = v),
        new("render_simplify_card_rendering", "简化卡牌渲染", "Simplify card rendering", true, v => RenderOptions.SimplifyCardRendering = v),
        new("render_preload_game_over_screen", "后台预载结算画面", "Preload game-over screen", true, v => RenderOptions.PreloadGameOverScreen = v),
        new("render_hide_background_particles", "隐藏战斗背景粒子", "Hide combat background particles", false, v => RenderOptions.HideBackgroundParticles = v),
        new("render_freeze_combat_backgrounds", "冻结战斗背景动画", "Freeze combat backgrounds", false, v => RenderOptions.FreezeCombatBackgrounds = v),
        new("render_flatten_combat_backgrounds", "战斗背景合并为单张图", "Flatten combat backgrounds", false, v => RenderOptions.FlattenCombatBackgrounds = v),
        new("render_simple_menu_backdrop", "子菜单使用纯色背景", "Plain submenu backdrop", false, v => RenderOptions.SimpleMenuBackdrop = v),
    };

    public static readonly (string Value, string LabelZh, string LabelEn, SpineRate Rate)[] PortraitRates =
    {
        ("full", "完整", "Full", SpineRate.Full),
        ("half", "一半", "Half", SpineRate.Half),
        ("third", "三分之一", "Third", SpineRate.Third),
        ("frozen", "静止", "Frozen", SpineRate.Frozen),
    };

    public static void Apply(Harmony harmony)
    {
        ReloadSettings();
        RenderPatches.Apply(harmony);
    }

    public static void ReloadSettings()
    {
        foreach (var option in Switches)
            option.Set(AndroidSettingsBridge.GetBool(option.Key, option.Default));
        SetPortraitRate(AndroidSettingsBridge.GetString(PortraitRateKey, "full"));
    }

    public static void SetPortraitRate(string value)
    {
        RenderOptions.PortraitAnimationRate = SpineRate.Full;
        foreach (var rate in PortraitRates)
        {
            if (string.Equals(rate.Value, value, StringComparison.OrdinalIgnoreCase))
                RenderOptions.PortraitAnimationRate = rate.Rate;
        }
    }
}
