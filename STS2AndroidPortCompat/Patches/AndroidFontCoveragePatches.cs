using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes;
#if STS2_TARGET_1130
using MegaCrit.Sts2.addons.mega_text;
#endif

namespace STS2Mobile.Patches;

/// <summary>
/// Applies Android font scaling and supplies explicit locale font fallbacks to
/// runtime-created UI without patching Godot's hot AddChild path.
///
/// Android system font discovery is vendor-dependent. In particular, Samsung
/// firmware can leave Godot's built-in Open Sans fallback without CJK glyphs.
/// STS2 already ships locale fonts, so preserve each control's base font and
/// append the matching STS2 font instead of relying on the device font config.
///
/// The previous font-size implementation Harmony-patched Node.AddChild and
/// recursively rescanned every added Control tree. Deck/compendium/combat
/// screens create many UI nodes, so rapid toggles could build up large deferred
/// font work and stall the game. Subscribe once to the engine's filtered text
/// signal or stock NodeAdded at NGame._Ready. Full recursive passes remain
/// limited to initial installation or explicit settings refreshes.
/// </summary>
public static class AndroidFontCoveragePatches
{
    private static readonly Dictionary<(ulong BaseFontId, ulong LocaleFontId), Font> LocaleFallbackCache = new();
    private static readonly Dictionary<ulong, Font> WrappedBaseFonts = new();
    private static readonly HashSet<ulong> FontsWithLocaleCoverage = new();

    private const string TextNodeAdded = "_sts2_text_node_added_v1";
    private static SceneTree _subscribedTree;
    private static Callable _textNodeCallback;
    private static bool _filtered;
    private static string _locale = string.Empty;
    private static long _localeProbe;
    private static Font _localeRegularFont;
    private static Font _localeBoldFont;
    private static Font _localeItalicFont;
    private static Font _themeFallbackBase;
    private static Font _installedThemeFallback;
#if STS2_TARGET_1130
    private static Harmony _sizePatch;
#endif

    // Do not create StringNames during early Harmony registration, before Godot is ready.
    private static class FontKeys
    {
        internal static readonly StringName Font = "font", Separator = "font_separator";
        internal static readonly StringName Normal = "normal_font", Bold = "bold_font", Italic = "italics_font";
        internal static readonly StringName BoldItalic = "bold_italics_font", Mono = "mono_font";
    }

    public static void Apply(Harmony harmony)
    {
#if STS2_TARGET_1130
        if (FirstRunJitProfile.IsCompatible(typeof(NGame).Assembly)) _sizePatch = harmony;
#endif
        PatchHelper.Patch(harmony, typeof(NGame), "_Ready", postfix: PatchHelper.Method(typeof(AndroidFontCoveragePatches), nameof(GameReadyPostfix)));
    }

#if STS2_TARGET_1130
    // MegaRichTextLabel's initializer creates Godot resources. Wait until the
    // game is ready and mods have installed their own sizing hooks.
    private static void InstallSizeBatch()
    {
        var harmony = _sizePatch;
        _sizePatch = null;
        if (harmony == null || OS.GetName() != "Android") return;
        var type = typeof(MegaRichTextLabel);
        foreach (var name in new[] { "SetFontSize", "AdjustFontSize", "_Notification" })
        {
            var method = AccessTools.DeclaredMethod(type, name);
            if (method == null || Harmony.GetPatchInfo(method)?.Owners.Count > 0) return;
        }
        PatchHelper.Patch(harmony, type, "SetFontSize", prefix: PatchHelper.Method(typeof(AndroidFontCoveragePatches), nameof(SetFontSizePrefix)));
    }

    private static bool SetFontSizePrefix(MegaRichTextLabel __instance, int __0, ref int ____lastSetSize, bool ____isAutoSizing) =>
        !____isAutoSizing || __instance.GetType() != typeof(MegaRichTextLabel) ||
        !RichTextFontSizeBatch.TryApply(__instance, __0, ref ____lastSetSize);
#endif

    public static void GameReadyPostfix(NGame __instance)
    {
        try
        {
            var tree = __instance?.GetTree();
            if (tree == null)
                return;

            if (!ReferenceEquals(_subscribedTree, tree))
            {
                if (_subscribedTree != null && GodotObject.IsInstanceValid(_subscribedTree))
                {
                    try
                    {
                        if (_filtered)
                        {
                            if (_subscribedTree.IsConnected(TextNodeAdded, _textNodeCallback))
                                _subscribedTree.Disconnect(TextNodeAdded, _textNodeCallback);
                        }
                        else _subscribedTree.NodeAdded -= OnSceneTreeNodeAdded;
                    }
                    catch
                    {
                    }
                }
                _filtered = false;
                if (tree.HasSignal(TextNodeAdded))
                {
                    _textNodeCallback = Callable.From<Node>(OnSceneTreeNodeAdded);
                    _filtered = tree.Connect(TextNodeAdded, _textNodeCallback) == Error.Ok;
                }
                if (!_filtered) tree.NodeAdded += OnSceneTreeNodeAdded;
                _subscribedTree = tree;
            }

            bool localeFallbackActive = false;
            int localeOverrides = 0;
            try
            {
                localeFallbackActive = InstallLocaleFallback();
                localeOverrides = localeFallbackActive ? ApplyLocaleFallbackRecursive(tree.Root) : 0;
            }
            catch (Exception exception)
            {
                PatchHelper.Log($"Android explicit locale font fallback installation failed: {exception.Message}");
            }

            PatchHelper.Log(
                $"Android font coverage installed via SceneTree.{(_filtered ? TextNodeAdded : "NodeAdded")}; locale={(_locale.Length == 0 ? "none" : _locale)}; explicit_fallback={localeFallbackActive}; existing_overrides={localeOverrides}.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android font coverage subscription failed: {exception.Message}");
        }
#if STS2_TARGET_1130
        try
        {
            InstallSizeBatch();
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android rich text size batching unavailable: {exception.Message}");
        }
#endif
    }

    public static void RegisterTreePostfix(Node node)
    {
        try
        {
            if (node == null)
                return;
            ApplyLocaleFallbackRecursive(node);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android locale font fallback explicit scan failed on {node?.GetType().Name}: {exception.Message}");
        }
        try
        {
            if (node != null)
                DisplaySettingsPatches.ApplyFontSizeOverridesRecursive(node);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android font-size explicit scan failed on {node?.GetType().Name}: {exception.Message}");
        }
    }

    private static bool InstallLocaleFallback()
    {
        string language = LocManager.Instance?.Language ?? string.Empty;
        if (!FontManager.NeedsFontSubstitution(language))
        {
            RestoreThemeFallback();
            ResetLocaleState(language);
            return false;
        }

        long probe = GetLocaleProbe(language);
        Font regular = FontManager.GetSubstituteFont(language, FontType.Regular);
        Font bold = FontManager.GetSubstituteFont(language, FontType.Bold) ?? regular;
        Font italic = FontManager.GetSubstituteFont(language, FontType.Italic) ?? regular;
        if (probe == 0 || !IsUsableFont(regular) || !HasGlyph(regular, probe))
        {
            RestoreThemeFallback();
            ResetLocaleState(language);
            PatchHelper.Log($"Android locale font fallback unavailable for language={language}; probe=U+{probe:X4}.");
            return false;
        }

        Font currentThemeFallback = ThemeDB.FallbackFont;
        if (IsSameFont(currentThemeFallback, _installedThemeFallback) && IsUsableFont(_themeFallbackBase))
            currentThemeFallback = _themeFallbackBase;

        _locale = language;
        _localeProbe = probe;
        _localeRegularFont = regular;
        _localeBoldFont = IsUsableFont(bold) ? bold : regular;
        _localeItalicFont = IsUsableFont(italic) ? italic : regular;
        LocaleFallbackCache.Clear();
        FontsWithLocaleCoverage.Clear();

        _themeFallbackBase = currentThemeFallback;
        _installedThemeFallback = CreateLocaleFallback(currentThemeFallback, regular);
        if (IsUsableFont(_installedThemeFallback))
            ThemeDB.FallbackFont = _installedThemeFallback;

        PatchHelper.Log(
            $"Android explicit locale font fallback ready: language={language}; probe=U+{probe:X4}; theme_wrapped={!IsSameFont(currentThemeFallback, _installedThemeFallback)}.");
        return true;
    }

    private static void RestoreThemeFallback()
    {
        if (IsUsableFont(_themeFallbackBase) && IsSameFont(ThemeDB.FallbackFont, _installedThemeFallback))
            ThemeDB.FallbackFont = _themeFallbackBase;
        _installedThemeFallback = null;
        _themeFallbackBase = null;
    }

    private static void ResetLocaleState(string language)
    {
        _locale = language;
        _localeProbe = 0;
        _localeRegularFont = null;
        _localeBoldFont = null;
        _localeItalicFont = null;
        LocaleFallbackCache.Clear();
        FontsWithLocaleCoverage.Clear();
    }

    private static long GetLocaleProbe(string language)
    {
        return language switch
        {
            "zhs" => '汉',
            "zht" => '漢',
            "jpn" => '日',
            "kor" => '한',
            "tha" => 'ก',
            "rus" => 'Ж',
            "pol" => 'Ł',
            _ => 0,
        };
    }

    private static int ApplyLocaleFallbackRecursive(Node node)
    {
        if (node == null || _localeRegularFont == null)
            return 0;
        int changed = ApplyLocaleFallbackToNode(node);
        foreach (Node child in node.GetChildren())
            changed += ApplyLocaleFallbackRecursive(child);
        return changed;
    }

    private static int ApplyLocaleFallbackToNode(Node node)
    {
        if (_localeRegularFont == null || node is not (Label or RichTextLabel or Button or LineEdit or TextEdit or ItemList or Tree or TabBar or PopupMenu or Label3D)
            || !IsUsableFont(_localeRegularFont))
            return 0;

        if (node is OptionButton optionButton)
        {
            PopupMenu optionPopup = optionButton.GetPopup();
            if (optionPopup != null && GodotObject.IsInstanceValid(optionPopup))
                ApplyPopupMenuFontFallback(optionPopup);
        }

        if (node is PopupMenu popupMenu)
            return ApplyPopupMenuFontFallback(popupMenu);

        if (node is RichTextLabel richTextLabel)
        {
            int changed = 0;
            changed += ApplyControlFontFallback(richTextLabel, FontKeys.Normal, _localeRegularFont);
            changed += ApplyControlFontFallback(richTextLabel, FontKeys.Bold, _localeBoldFont);
            changed += ApplyControlFontFallback(richTextLabel, FontKeys.Italic, _localeItalicFont);
            changed += ApplyControlFontFallback(richTextLabel, FontKeys.BoldItalic, _localeBoldFont);
            changed += ApplyControlFontFallback(richTextLabel, FontKeys.Mono, _localeRegularFont);
            return changed;
        }

        if (node is Control control)
            return ApplyControlFontFallback(control, FontKeys.Font, _localeRegularFont);

        if (node is Label3D label3D)
        {
            Font currentFont = label3D.Font;
            Font fallbackFont = CreateLocaleFallback(currentFont ?? ThemeDB.FallbackFont, _localeRegularFont);
            if (!IsUsableFont(fallbackFont) || IsSameFont(currentFont, fallbackFont))
                return 0;
            label3D.Font = fallbackFont;
            return 1;
        }

        return 0;
    }

    private static int ApplyControlFontFallback(Control control, StringName themeName, Font localeFont)
    {
        if (control == null || !IsUsableFont(localeFont))
            return 0;
        Font fallbackFont = GetLocaleOverride(control.GetThemeFont(themeName), localeFont);
        if (fallbackFont == null)
            return 0;
        control.AddThemeFontOverride(themeName, fallbackFont);
        return 1;
    }

    private static int ApplyPopupMenuFontFallback(PopupMenu popupMenu)
    {
        if (popupMenu == null || !GodotObject.IsInstanceValid(popupMenu))
            return 0;
        int changed = ApplyWindowFontFallback(popupMenu, FontKeys.Font, _localeRegularFont);
        changed += ApplyWindowFontFallback(popupMenu, FontKeys.Separator, _localeRegularFont);
        return changed;
    }

    private static int ApplyWindowFontFallback(Window window, StringName themeName, Font localeFont)
    {
        if (window == null || !IsUsableFont(localeFont))
            return 0;
        Font fallbackFont = GetLocaleOverride(window.GetThemeFont(themeName), localeFont);
        if (fallbackFont == null)
            return 0;
        window.AddThemeFontOverride(themeName, fallbackFont);
        return 1;
    }

    private static Font GetLocaleOverride(Font current, Font localeFont)
    {
        // The installed theme already wraps its base with the regular face.
        // Bold/italic substitution may still require a different wrapper.
        if (current != null && ReferenceEquals(current, _installedThemeFallback) && ReferenceEquals(localeFont, _localeRegularFont))
            return null;
        Font fallback = CreateLocaleFallback(current, localeFont);
        return ReferenceEquals(current, fallback) || !IsUsableFont(fallback) || IsSameFont(current, fallback) ? null : fallback;
    }

    private static Font CreateLocaleFallback(Font baseFont, Font localeFont)
    {
        if (!IsUsableFont(localeFont))
            return baseFont;
        if (!IsUsableFont(baseFont))
            return localeFont;

        // A font with its own locale glyph needs neither an unwrap nor a locale ID lookup.
        if (ReferenceEquals(baseFont, localeFont)) return baseFont;
        ulong baseId = baseFont.GetInstanceId();
        if (FontsWithLocaleCoverage.Contains(baseId)) return baseFont;
        if (WrappedBaseFonts.TryGetValue(baseId, out Font original) && IsUsableFont(original))
        {
            baseFont = original;
            baseId = baseFont.GetInstanceId();
            if (FontsWithLocaleCoverage.Contains(baseId)) return baseFont;
        }
        ulong localeId = localeFont.GetInstanceId();
        if (baseId == localeId)
            return baseFont;
        var key = (baseId, localeId);
        if (LocaleFallbackCache.TryGetValue(key, out Font cached) && IsUsableFont(cached))
            return cached;
        if (_localeProbe != 0 && HasGlyph(baseFont, _localeProbe))
        {
            FontsWithLocaleCoverage.Add(baseId);
            return baseFont;
        }

        var fallbacks = new Godot.Collections.Array<Font>();
        AppendExistingFallbacks(baseFont, fallbacks);
        if (!ContainsFont(fallbacks, localeFont))
            fallbacks.Add(localeFont);

        var combined = new FontVariation
        {
            BaseFont = baseFont,
            Fallbacks = fallbacks,
        };
        LocaleFallbackCache[key] = combined;
        WrappedBaseFonts[combined.GetInstanceId()] = baseFont;
        return combined;
    }

    private static void AppendExistingFallbacks(Font font, Godot.Collections.Array<Font> destination)
    {
        if (!IsUsableFont(font))
            return;
        if (font.Fallbacks.Count > 0)
        {
            foreach (Font existing in font.Fallbacks)
            {
                if (IsUsableFont(existing) && !ContainsFont(destination, existing))
                    destination.Add(existing);
            }
            return;
        }
        if (font is FontVariation variation && IsUsableFont(variation.BaseFont))
            AppendExistingFallbacks(variation.BaseFont, destination);
    }

    private static bool ContainsFont(Godot.Collections.Array<Font> fonts, Font expected)
    {
        foreach (Font font in fonts)
        {
            if (IsSameFont(font, expected))
                return true;
        }
        return false;
    }

    private static bool HasGlyph(Font font, long codePoint)
    {
        try
        {
            return IsUsableFont(font) && font.HasChar(codePoint);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameFont(Font left, Font right)
    {
        return IsUsableFont(left) && (ReferenceEquals(left, right) || IsUsableFont(right) && left.GetInstanceId() == right.GetInstanceId());
    }

    private static bool IsUsableFont(Font font)
    {
        return font != null && GodotObject.IsInstanceValid(font);
    }

    private static void OnSceneTreeNodeAdded(Node node)
    {
        if (node is not Control and not PopupMenu and not Label3D)
            return;
        try
        {
            ApplyLocaleFallbackToNode(node);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android locale font fallback apply failed on {node?.GetType().Name}: {exception.Message}");
        }
        try
        {
            if (node is Control)
                DisplaySettingsPatches.ApplyFontSizeOverridesToAddedNode(node);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android font-size apply failed on {node?.GetType().Name}: {exception.Message}");
        }
    }
}
