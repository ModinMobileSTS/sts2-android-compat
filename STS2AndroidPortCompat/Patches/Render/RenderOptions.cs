#nullable enable

namespace STS2Mobile.Patches.Render;

public enum SpineRate
{
    Full,
    Half,
    Third,
    Frozen
}

// Read by the patches on every use, so changes apply from the next screen, background or card onwards
public static class RenderOptions
{
    // Savings with no visible change: always on, not settings
    public static bool HideRoomBehindScreens { get; set; } = true;
    public static bool HideIdleTransitionOverlay { get; set; } = true;
    public static bool HideIdleMenuBlur { get; set; } = true;
    public static bool SimplifyCardRendering { get; set; } = true;
    public static bool PreloadGameOverScreen { get; set; } = true;

    // Set from the render_* companion settings
    public static SpineRate PortraitAnimationRate { get; set; } = SpineRate.Full;
    public static bool HideBackgroundParticles { get; set; }
    public static bool FreezeCombatBackgrounds { get; set; }
    public static bool FlattenCombatBackgrounds { get; set; }
    public static bool SimpleMenuBackdrop { get; set; }
    public static bool HideShopBehindItems { get; set; }
    public static bool SaveFlattenSnapshot { get; set; }
}
