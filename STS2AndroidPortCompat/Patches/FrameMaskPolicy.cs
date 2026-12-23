using System;

namespace STS2Mobile.Patches;

internal static class FrameMaskPolicy
{
    // Recorded evidence bits. InTransition and MouseFilter.Stop are not opacity tests.
    internal const int InTransition = 1;
    internal const int Visible = 2;       // NTransition visible in tree
    internal const int InputBlocked = 4;  // NTransition.MouseFilter == Stop
    internal const int Startup = 8;       // visible Android startup or deferred preload overlay
    internal const int Fade = 16;         // fade shader
    internal const int Fight = 32;        // texture shader with unit alpha and additionalFade
    internal const int Simple = 64;       // visible SimpleTransition with nonzero alpha
    internal const int Sweep = 128;       // active GradientTransition intersects viewport
    internal const int ShaderBlack = 256; // verified black, viewport-covering shader rect at endpoint
    internal const int SimpleBlack = 512; // verified opaque black, viewport-covering backdrop
    internal const int Replica = 1024;
    internal const int Animation = 2048;
    internal const int WarmupBlack = 4096;
    internal const int CharacterTransition = 8192;

    // Inputs: normalized shader threshold and effective backdrop alpha, -1 if unavailable.
    // Progress is the larger fade control, not a percentage of pixels or combined opacity.
    // Reserve 0 and 1000 for the actual endpoints. A sweep has no scalar coverage value.
    internal static int Classify(int flags, float threshold, float simpleAlpha, out int progress)
    {
        progress = -1;
        if ((flags & Startup) != 0)
            return 4;
        if ((flags & (Replica | Animation)) != 0 && (flags & Visible) == 0)
            return 2;
        if ((flags & Visible) == 0)
        {
            progress = 0;
            return 1;
        }

        if ((flags & (Fade | Fight | CharacterTransition)) == 0)
            threshold = -1f;
        float level = Math.Max(threshold, simpleAlpha);
        if (level > 0f)
            progress = level >= 1f ? 1000 : Math.Clamp((int)(level * 1000f + 0.5f), 1, 999);
        else if (threshold == 0f && simpleAlpha == 0f)
            progress = 0;

        if ((threshold >= 1f && (flags & ShaderBlack) != 0) ||
            (simpleAlpha >= 1f && (flags & SimpleBlack) != 0))
            return 3;
        if (level > 0f || (flags & (Sweep | Replica | Animation)) != 0)
            return 2;
        return progress == 0 ? 1 : 0;
    }
}
