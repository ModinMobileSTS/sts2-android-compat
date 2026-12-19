using System;
using Godot;
using STS2Mobile.Patches;

public partial class Main : RichTextLabel
{
    private int _lastSize, _changes;
    private bool _tryReentry, _reentered;

    public override void _Notification(int what)
    {
        if (what != NotificationThemeChanged) return;
        _changes++;
        // Try during EndBulkThemeOverride, after the temporary signal observer
        // is gone, so only the sizing guard prevents a second sizing pass.
        if (!_tryReentry || HasConnections(Control.SignalName.ThemeChanged)) return;
        _tryReentry = false;
        _reentered = RichTextFontSizeBatch.TryApply(this, 37, ref _lastSize);
    }

    public override void _Ready()
    {
        try
        {
            BbcodeEnabled = false;
            Require(!ApplySize(17) && _lastSize == 0, "Plain text must use the original normal-only update.");
            BbcodeEnabled = true;
            Text = "[b]漢字[/b] [i]тест[/i] [code]123[/code]";
            string parsed = GetParsedText();
            _changes = 0;
            Require(ApplySize(25) && _changes == 2, "One normal and one combined style update expected.");
            Require(GetParsedText() == parsed && parsed == "漢字 тест 123", "BBCode content changed after sizing.");
            CheckStyles(25);
            Require(!ApplySize(25) && !ApplySize(0) && !ApplySize(-1) && _changes == 2 && _lastSize == 25,
                "Redundant and nonpositive sizes must not claim the theme or update the size cache.");

            BeginBulkThemeOverride();
            try
            {
                Require(ApplySize(1) && _changes == 2, "The inner update ended the caller's batch.");
                AddThemeConstantOverride("line_separation", 4);
                Require(_changes == 2, "The outer batch stopped deferring notifications.");
            }
            finally
            {
                EndBulkThemeOverride();
            }
            Require(_changes == 3, "The outer batch must deliver exactly one notification.");
            CheckStyles(1);

            _tryReentry = true;
            Require(ApplySize(20) && !_tryReentry && !_reentered && _lastSize == 20,
                "Nested sizing must keep the outer update's state.");
            CheckStyles(20);
            int observed = 0;
            ThemeChanged += () => observed++;
            Require(!ApplySize(24) && observed == 0 && _lastSize == 20, "Observed controls must stay on vanilla sizing.");
            AddThemeFontSizeOverride("normal_font_size", 24);
            Require(observed == 1, "A completed update left bulk theme mode enabled.");
            GD.Print("PASS: rich text sizing, BBCode, outer bulk ownership, reentrancy and observers.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private bool ApplySize(int size) => RichTextFontSizeBatch.TryApply(this, size, ref _lastSize);

    private void CheckStyles(int size)
    {
        foreach (string name in new[] { "normal_font_size", "bold_font_size", "bold_italics_font_size", "italics_font_size", "mono_font_size" })
            Require(HasThemeFontSizeOverride(name) && GetThemeFontSize(name) == size, $"Unexpected {name} after resize.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
