#nullable enable

namespace STS2Mobile.Patches.Render;

public enum SpineRate
{
    Full,
    Half,
    Third,
    Frozen
}

// Set from the render_* companion settings; read by the patches on every use,
// so changes apply from the next screen, background or card onwards
public static class RenderOptions
{
    public static SpineRate PortraitAnimationRate { get; set; } = SpineRate.Full;
    public static bool HideBackgroundParticles { get; set; }
    public static bool FreezeCombatBackgrounds { get; set; }
    public static bool FlattenCombatBackgrounds { get; set; }
    public static bool SimplifyCardRendering { get; set; }
    public static bool HideIdleMenuBlur { get; set; }
    public static bool PreloadGameOverScreen { get; set; }
    public static bool SimpleMenuBackdrop { get; set; }
    public static bool HideIdleTransitionOverlay { get; set; }
    public static bool HideRoomBehindScreens { get; set; }
    public static bool SaveFlattenSnapshot { get; set; }
}
