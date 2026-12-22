using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;

namespace STS2Mobile.Patches;

// Use the game's current translations, including merged tables, rather than
// baking a second font or guessing a fixed set of common Chinese characters.
internal static class ChineseGlyphWarmup
{
    internal static async Task PrepareAsync(AndroidStartupLoadingScreen screen)
    {
        var loc = LocManager.Instance;
        if (loc?.Language is not ("zhs" or "zht")) return;
        try
        {
            var tree = (SceneTree)Engine.GetMainLoop();
            var server = TextServerManager.GetPrimaryInterface();
            var regular = FontManager.GetSubstituteFont(loc.Language, FontType.Regular);
            var bold = FontManager.GetSubstituteFont(loc.Language, FontType.Bold) ?? regular;
            if (regular == null || server == null) return;
            string language = loc.Language;
            screen?.SetStatus("Preparing fonts...", language, 0.97f);
            var titles = new HashSet<int>();
            var text = new HashSet<int>();
            ulong slice = Time.GetTicksUsec();
            foreach (string name in new[] { "cards", "powers", "events" })
            {
                var table = loc.GetTable(name);
                foreach (string key in table.Keys)
                {
                    var chars = key.EndsWith(".title", StringComparison.Ordinal) ? titles : text;
                    // Cap each source separately so large card mods cannot crowd
                    // event-only glyphs out of the working set.
                    int limit = name == "events" ? 1536 : 1024;
                    if (chars.Count >= limit) continue;
                    foreach (var rune in table.GetRawText(key).EnumerateRunes())
                    {
                        if (rune.Value is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af)
                            chars.Add(rune.Value);
                        if (chars.Count == limit) break;
                    }
                }
                if (Time.GetTicksUsec() - slice < 3000) continue;
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (loc.Language != language) return;
                slice = Time.GetTicksUsec();
            }

            float scale = DisplaySettingsPatches.GetUiFontScaleMultiplier();
            int rendered = 0, uploaded = 0;
            var pages = new Dictionary<long, long>();
            foreach (var (font, size, outline, chars) in new[] {
                (regular, 24, 0, text), (regular, 28, 0, text), (bold, 30, 0, titles),
                (bold, 24, 0, titles), (bold, 24, 1, titles), (regular, 24, 1, text) })
            {
                int pixels = Mathf.RoundToInt(size * scale);
                var dimensions = new Vector2I(pixels, outline);
                foreach (var rid in font.GetRids())
                {
                    if (!server.FontHasChar(rid, language == "zhs" ? '汉' : '漢')) continue;
                    if (server.FontIsMultichannelSignedDistanceField(rid)) break;
                    pages.Clear();
                    foreach (int code in chars)
                    {
                        long glyph = server.FontGetGlyphIndex(rid, pixels, code, 0);
                        if (glyph == 0) continue;
                        // TextureIdx ensures the normal subpixel glyph without
                        // eagerly rendering every fractional offset. Upload each
                        // dirty atlas page only once, after filling the variant.
                        long page = server.FontGetGlyphTextureIdx(rid, dimensions, glyph);
                        if (page >= 0) pages.TryAdd(page, glyph);
                        if ((++rendered & 15) != 0 || Time.GetTicksUsec() - slice < 3000) continue;
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        if (loc.Language != language) return;
                        slice = Time.GetTicksUsec();
                    }
                    foreach (long sample in pages.Values)
                    {
                        server.FontGetGlyphTextureRid(rid, dimensions, sample);
                        uploaded++;
                        if (Time.GetTicksUsec() - slice < 3000) continue;
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        if (loc.Language != language) return;
                        slice = Time.GetTicksUsec();
                    }
                    break;
                }
            }
            PatchHelper.Log($"Chinese font warmup: language={language} glyph_variants={rendered} atlas_pages={uploaded}");
        }
        catch (Exception error) when (error is LocException or InvalidOperationException or ArgumentException)
        {
            PatchHelper.Log($"Chinese font warmup skipped: {error.Message}");
        }
    }
}
