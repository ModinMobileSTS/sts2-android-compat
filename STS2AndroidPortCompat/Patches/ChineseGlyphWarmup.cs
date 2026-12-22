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
            string languageLabel = language.Equals("zhs", StringComparison.OrdinalIgnoreCase) ? "简体中文" : "繁體中文";
            screen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在准备字体...", "Preparing fonts..."), languageLabel, 0.97f);
            var titles = new HashSet<int>();
            var text = new HashSet<int>();
            var cardTitles = new HashSet<int>();
            var cardBody = new HashSet<int>();
            var headers = new HashSet<int>();
            var names = new HashSet<int>();
            var items = new HashSet<int>();
            var descriptions = new HashSet<int>();
            ulong slice = Time.GetTicksUsec();
            // Reserve separate, small samples for the lists. Do not rasterize
            // the full localization corpus at every size or scan unbounded mods.
            foreach (var (name, target, suffix, budget) in new (string, HashSet<int>, string, int)[] {
                ("cards", null, null, 512), ("powers", null, null, 512), ("events", null, null, 768),
                ("card_library", headers, null, 24), ("relic_collection", headers, null, 16),
                ("potion_lab", headers, null, 12), ("bestiary", headers, null, 32),
                ("monsters", names, ".name", 96), ("encounters", names, ".title", 32),
                ("relics", items, ".title", 64), ("potions", items, ".title", 40),
                ("relics", descriptions, ".description", 48), ("potions", descriptions, ".description", 32) })
            {
                LocTable table;
                try { table = loc.GetTable(name); }
                catch (LocException) { continue; } // Older targets lack some collection screens.
                int limit = budget + (target?.Count ?? 0);
                int scanned = 0;
                foreach (string key in table.Keys)
                {
                    if (target == null ? titles.Count >= limit && text.Count >= limit : target.Count >= limit) break;
                    if (++scanned > (target == null ? 16384 : 2048)) break;
                    if ((scanned & 31) == 0 && Time.GetTicksUsec() - slice >= 3000)
                    {
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        if (!ReferenceEquals(LocManager.Instance, loc) || loc.Language != language || !GodotObject.IsInstanceValid(tree)) return;
                        slice = Time.GetTicksUsec();
                    }
                    if (suffix != null && !key.EndsWith(suffix, StringComparison.Ordinal)) continue;
                    var chars = target ?? (key.EndsWith(".title", StringComparison.Ordinal) ? titles : text);
                    if (chars.Count >= limit) continue;
                    foreach (var rune in table.GetRawText(key).EnumerateRunes())
                    {
                        if (rune.Value is not (>= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af)) continue;
                        chars.Add(rune.Value);
                        if (name == "cards")
                        {
                            if (chars == titles && cardTitles.Count < 192) cardTitles.Add(rune.Value);
                            if (chars == text && cardBody.Count < 256) cardBody.Add(rune.Value);
                        }
                        if (chars.Count == limit) break;
                    }
                }
            }
            descriptions.UnionWith(names);
            descriptions.UnionWith(items);
            descriptions.UnionWith(headers);

            float scale = DisplaySettingsPatches.GetUiFontScaleMultiplier();
            int rendered = 0, uploaded = 0;
            var pages = new Dictionary<long, long>();
            var regularRids = regular.GetRids();
            var boldRids = bold == regular ? regularRids : bold.GetRids();
            // Keep the combat baseline and the sizes used by collection rows,
            // headings and monster names. The old twelve-pass matrix duplicated
            // 24px glyph pages across outline and bold variants.
            foreach (var (font, size, outline, chars) in new[] {
                (regular, 28, 0, text), (bold, 30, 0, titles),
                (regular, 21, 0, cardBody), (regular, 26, 0, cardTitles),
                (regular, 22, 0, headers), (regular, 32, 0, headers),
                (regular, 48, 0, names), (regular, 24, 0, descriptions) })
            {
                // Merge only for the last use of each set: upload each 24px
                // atlas once without expanding the combat outline/28px passes.
                if (size == 24 && outline == 0) chars.UnionWith(chars == text ? descriptions : items);
                if (chars.Count == 0) continue;
                int pixels = Mathf.RoundToInt(size * scale);
                var dimensions = new Vector2I(pixels, outline);
                foreach (var rid in font == regular ? regularRids : boldRids)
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
                        if (!ReferenceEquals(LocManager.Instance, loc) || loc.Language != language || !GodotObject.IsInstanceValid(tree)
                            || !GodotObject.IsInstanceValid(font) || !GodotObject.IsInstanceValid(server)) return;
                        slice = Time.GetTicksUsec();
                    }
                    foreach (long sample in pages.Values)
                    {
                        server.FontGetGlyphTextureRid(rid, dimensions, sample);
                        uploaded++;
                        if (Time.GetTicksUsec() - slice < 3000) continue;
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        if (!ReferenceEquals(LocManager.Instance, loc) || loc.Language != language || !GodotObject.IsInstanceValid(tree)
                            || !GodotObject.IsInstanceValid(font) || !GodotObject.IsInstanceValid(server)) return;
                        slice = Time.GetTicksUsec();
                    }
                    break;
                }
            }
            PatchHelper.Log($"Chinese font warmup: language={language} variants=8 glyphs={rendered} atlas_pages={uploaded}");
        }
        catch (Exception error) when (error is LocException or InvalidOperationException or ArgumentException)
        {
            PatchHelper.Log($"Chinese font warmup skipped: {error.Message}");
        }
    }
}
