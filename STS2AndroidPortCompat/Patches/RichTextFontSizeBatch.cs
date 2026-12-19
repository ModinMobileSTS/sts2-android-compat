#if STS2_TARGET_1130
using System;
using Godot;

namespace STS2Mobile.Patches;

// v0.115 MegaRichTextLabel.SetFontSize, inside its own AdjustFontSize guard.
internal static class RichTextFontSizeBatch
{
    private static readonly StringName Normal = "normal_font_size", Bold = "bold_font_size",
        BoldItalics = "bold_italics_font_size", Italics = "italics_font_size", Mono = "mono_font_size";

    private enum Phase { Idle, Probing, Notified }
    [ThreadStatic] private static Phase _phase;

    private static void OnThemeChanged() => _phase = Phase.Notified;

    internal static bool TryApply(RichTextLabel label, int size, ref int lastSize)
    {
        if (size == lastSize || size <= 0 || _phase != Phase.Idle || !label.BbcodeEnabled ||
            !label.IsInsideTree() || label.HasConnections(Control.SignalName.ThemeChanged)) return false;

        int previous = lastSize;
        bool completed = false;
        _phase = Phase.Probing;
        try
        {
            // Godot 4.5's bulk flag is neither readable nor nestable. The first
            // real write only signals synchronously outside a bulk override.
            // Without that evidence leave the caller's state entirely alone.
            label.ThemeChanged += OnThemeChanged;
            try
            {
                lastSize = size;
                label.AddThemeFontSizeOverride(Normal, size);
            }
            finally
            {
                label.ThemeChanged -= OnThemeChanged;
            }

            if (label.BbcodeEnabled)
            {
                bool batch = _phase == Phase.Notified;
                if (batch) label.BeginBulkThemeOverride();
                try
                {
                    label.AddThemeFontSizeOverride(Bold, size);
                    label.AddThemeFontSizeOverride(BoldItalics, size);
                    label.AddThemeFontSizeOverride(Italics, size);
                    label.AddThemeFontSizeOverride(Mono, size);
                }
                finally
                {
                    if (batch) label.EndBulkThemeOverride();
                }
                label.ParseBbcode(label.Text);
            }
            completed = true;
            return true;
        }
        finally
        {
            if (!completed && lastSize == size) lastSize = previous;
            _phase = Phase.Idle;
        }
    }
}
#endif
