#nullable enable

namespace STS2Mobile.Patches.Render;

// The render_* companion settings keys. Kept free of game and Godot types so AndroidSettingsMerge and its tests
// can list them; a new option needs its key added to All, or a PC settings save drops it.
public static class RenderSettingKeys
{
    public const string Preset = "render_graphics_preset";
    public const string BackgroundParticles = "render_bg_particles";
    public const string BackgroundAnimation = "render_bg_animation";
    public const string SceneryEffects = "render_scenery_effects";
    public const string AttackEffects = "render_attack_effects";
    public const string FullscreenEffects = "render_fullscreen_effects";
    public const string CharacterEffects = "render_character_effects";
    public const string HideShopBehindItems = "render_hide_shop_behind_items";
    public const string SimpleMenuBackdrop = "render_simple_menu_backdrop";
    public const string PortraitAnimationRate = "render_portrait_animation_rate";
    public const string TimelineEffects = "render_timeline_effects";
    public const string HideCardGlow = "render_hide_card_glow";
    public const string InstantRunHistory = "render_instant_run_history";

    public static readonly string[] All =
    {
        Preset,
        BackgroundParticles,
        BackgroundAnimation,
        SceneryEffects,
        AttackEffects,
        FullscreenEffects,
        CharacterEffects,
        HideShopBehindItems,
        SimpleMenuBackdrop,
        PortraitAnimationRate,
        TimelineEffects,
        HideCardGlow,
        InstantRunHistory,
    };
}
