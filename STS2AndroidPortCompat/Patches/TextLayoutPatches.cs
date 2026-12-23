using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using Effects = Godot.Collections.Array;
using Label = Godot.Label;
using RichTheme = MegaCrit.Sts2.addons.mega_text.ThemeConstants.RichTextLabel;

namespace STS2Mobile.Patches;

internal static class TextLayoutPatches
{
    private static readonly Type Rich = typeof(MegaRichTextLabel);
    [ThreadStatic] private static bool _installing;

    internal static void Install(Harmony harmony)
    {
        // A modded measurement helper can affect both plain and rich labels,
        // even when the label methods themselves have no Harmony patches.
        _installing = true;
        try
        {
            if (typeof(MegaLabelHelper).GetMethods().Any(m => (m.Name is "ParseBbcode" or "IsTooBig" or "EstimateTextSize") && !Clean(m))) return;
            if (Clean(Method(typeof(MegaLabel), "SetFontSize", typeof(int))))
                Patch(typeof(MegaLabel), "AdjustFontSize", nameof(Layout));
            if (!Clean(Method(Rich, "_Notification", typeof(int))) || !Clean(Method(Rich, "SetTextAutoSize", typeof(string))) ||
                !Clean(Method(Rich, "get_Text")) || !Clean(Method(Rich, "AdjustFontSize")) ||
                !Clean(Method(Rich, "SetFontSize", typeof(int))) || !Clean(Method(Rich, "_Ready")) ||
                !Clean(Method(Rich, "RefreshFont")) || !Clean(Method(Rich, "InstallEffectsIfNeeded"))) return;
            Patch(Rich, "InstallEffectsIfNeeded", nameof(EffectsTemplate));
            Patch(Rich, "RefreshFont", nameof(Fonts));
            if (!Patch(Rich, "SetFontSize", nameof(Sizes), typeof(int))) return;
            // Ready must request a new measurement even if an earlier resize
            // consumed the dirty flag before locale fonts were installed.
            if (Patch(Rich, "_Ready", nameof(Ready))) Patch(Rich, "AdjustFontSize", nameof(Layout));
        }
        finally { _installing = false; }

        bool Patch(Type type, string name, string transpiler, params Type[] args)
        {
            var method = Method(type, name, args);
            if (!Clean(method) || method.ReturnType != typeof(void)) return false;
            try
            {
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(TextLayoutPatches), transpiler));
                return true;
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Skipping {type.Name}.{name}: {error.Message}");
                return false;
            }
        }
    }

    private static bool Clean(MethodInfo method) => method != null && Harmony.GetPatchInfo(method)?.Owners.Count is null or 0;
    private static MethodInfo Method(Type type, string name, params Type[] args) => type.GetMethod(name,
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.ExactBinding,
        null, args, null);
    private static CodeInstruction Invoke(string method) => new(OpCodes.Call, PatchHelper.Method(typeof(TextLayoutPatches), method));

    // Each font wrapper gets a unique revision, including replacement wrappers
    // for the same resource. A Changed signal also covers in-place font edits.
    // Neither the signal target nor the LRU owns the native font or a label.
    private sealed class FontVersion
    {
        private static long _serial;
        internal long Value;
        internal FontVersion(Font font) { Invalidate(); font.Changed += Invalidate; }
        private void Invalidate() => Value = Interlocked.Increment(ref _serial);
    }

    internal readonly record struct LayoutKey(string Text, string Locale, string Language, long FontVersion,
        Vector2 Bounds, float Spacing, int Minimum, int Maximum, int Previous, float Scale, float Oversampling,
        TextServer.AutowrapMode Wrap, Control.TextDirection Direction, bool Rich, bool Horizontal, bool Vertical, bool Bbcode);

    // Compare the complete input (including markup), never a digest or rounded
    // dimensions. Recycle the least recently used node once the cache fills.
    internal sealed class SizeCache(int capacity)
    {
        private readonly Dictionary<LayoutKey, LinkedListNode<(LayoutKey Key, int Size)>> _map = new(capacity);
        private readonly LinkedList<(LayoutKey Key, int Size)> _order = new();

        internal bool TryGet(in LayoutKey key, out int size)
        {
            if (!_map.TryGetValue(key, out var node)) { size = 0; return false; }
            if (node != _order.First) { _order.Remove(node); _order.AddFirst(node); }
            size = node.Value.Size;
            return true;
        }

        internal void Store(in LayoutKey key, int size)
        {
            // A nested theme notification can complete the same layout first.
            if (_map.TryGetValue(key, out var node)) _order.Remove(node);
            else if (_map.Count == capacity)
            {
                node = _order.Last;
                _map.Remove(node.Value.Key);
                _order.RemoveLast();
            }
            else node = new(default);
            node.Value = (key, size);
            _order.AddFirst(node);
            _map[key] = node;
        }
    }

    private static readonly ConditionalWeakTable<Font, FontVersion> Versions = new();
    private static readonly SizeCache SizesByLayout = new(384);

    private static bool Lookup(Control control, Font font, float spacing, Vector2 bounds, string text, int previous,
        out LayoutKey pending, out int result)
    {
        pending = default;
        result = 0;
        bool rich = control is MegaRichTextLabel;
        // Image dimensions come from the live asset cache, not from BBCode.
        if (font == null || text.Length > 512 || rich && text.Contains("[img", StringComparison.OrdinalIgnoreCase)) return false;
        var simple = control as MegaLabel;
        var formatted = control as MegaRichTextLabel;
        int min = rich ? formatted.MinFontSize : simple.MinFontSize;
        int max = rich ? formatted.MaxFontSize : simple.MaxFontSize;
        // Respect both the Android scaler's actual limits and the game's
        // previous-size shortcut (font hinting is not strictly monotonic).
        if (previous < min || previous >= max) previous = 0;
        var viewport = control.IsInsideTree() ? control.GetViewport() : null;
        var window = viewport as Window ?? (viewport == null ? null : control.GetWindow());
        var key = new LayoutKey(text, LocManager.Instance?.Language, rich ? formatted.Language : simple.Language,
            Versions.GetValue(font, static f => new FontVersion(f)).Value, bounds, spacing, min, max, previous,
            window?.ContentScaleFactor ?? 0, viewport?.GetOversampling() ?? 0,
            rich ? formatted.AutowrapMode : simple.AutowrapMode, rich ? formatted.TextDirection : simple.TextDirection,
            rich, !rich || formatted.IsHorizontallyBound, !rich || formatted.IsVerticallyBound, rich && formatted.BbcodeEnabled);
        if (SizesByLayout.TryGet(key, out result)) return true;
        pending = key;
        return false;
    }

    private static void Store(in LayoutKey pending, int size)
    {
        if (pending.Text != null) SizesByLayout.Store(pending, size);
    }

    // Keep the game's font search and overflow decisions. Its max/last/last+1
    // probes are often measured again by the binary search over the same parsed
    // BBCode. Only remember exact probes in this invocation, never font resources.
    internal struct FontProbes
    {
        private int _count;
        private (int Size, bool Result) _max, _last, _next;

        internal bool TryGet(int size, out bool result)
        {
            if (_count > 0 && _max.Size == size) result = _max.Result;
            else if (_count > 1 && _last.Size == size) result = _last.Result;
            else if (_count > 2 && _next.Size == size) result = _next.Result;
            else { result = false; return false; }
            return true;
        }

        internal void Remember(int size, bool result)
        {
            if (_count == 0) _max = (size, result);
            else if (_count == 1) _last = (size, result);
            else if (_count == 2) _next = (size, result);
            else return;
            ++_count;
        }
    }

    private static bool Measure(TextParagraph paragraph, List<BbcodeObject> text, Font font, int size,
        float spacing, Vector2 bounds, bool horizontal, bool vertical, ref FontProbes cache)
    {
        if (cache.TryGet(size, out bool result)) return result;
        result = MegaLabelHelper.IsTooBig(paragraph, text, font, size, spacing, bounds, horizontal, vertical);
        cache.Remember(size, result);
        return result;
    }

    private static IEnumerable<CodeInstruction> Layout(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase __originalMethod)
    {
        if (!_installing) return instructions;
        var type = __originalMethod.DeclaringType;
        bool rich = type == Rich;
        var code = instructions.ToList();
        var getter = Method(rich ? Rich : typeof(Label), "get_Text");
        var setter = Method(type, "SetFontSize", typeof(int));
        var last = AccessTools.DeclaredField(type, "_lastSetSize");
        var locals = __originalMethod.GetMethodBody().LocalVariables;
        var measure = typeof(MegaLabelHelper).GetMethod(nameof(MegaLabelHelper.IsTooBig), [typeof(TextParagraph),
            typeof(List<BbcodeObject>), typeof(Font), typeof(int), typeof(float), typeof(Vector2), typeof(bool), typeof(bool)]);
        if (!Clean(getter) || last?.FieldType != typeof(int) || locals.Count < 4 || locals[0].LocalType != typeof(TextParagraph) ||
            locals[1].LocalType != typeof(Font) || locals[2].LocalType != typeof(float) || locals[3].LocalType != typeof(Vector2) ||
            code.Count(i => i.Calls(getter)) != (rich ? 1 : 4) || code.Count(i => i.Calls(setter)) != 3 ||
            code.Count(i => i.operand is MethodInfo { Name: "IsTooBig" }) != 4 ||
            rich && (!Clean(measure) || code.Count(i => i.Calls(measure)) != 4 ||
                code.Count(i => i.operand is MethodInfo { Name: "ParseBbcode" }) != 1)) return code;

        int start = code.FindIndex(i => i.Calls(getter)) - (rich ? 1 : 2);
        if (start <= 0 || !code[start - 1].IsStloc() || (!rich && code[start].opcode != OpCodes.Ldloc_0) ||
            code[start].labels.Count != 0 || code[start].blocks.Count != 0) return code;
        for (int i = start; i < code.Count; ++i)
            if (code[i].Calls(getter) && (!code[i - 1].IsLdarg(0) || code[i].labels.Count != 0)) return code;

        var pending = generator.DeclareLocal(typeof(LayoutKey));
        var size = generator.DeclareLocal(typeof(int));
        var text = generator.DeclareLocal(typeof(string));
        var miss = generator.DefineLabel();
        var hit = generator.DefineLabel();
        LocalBuilder probes = null, completed = null;
        if (rich)
        {
            var dirty = AccessTools.DeclaredField(Rich, "_needsResize");
            int reset = code.FindIndex(i => i.opcode == OpCodes.Stfld && Equals(i.operand, dirty));
            int cleanup = code.FindIndex(i => i.blocks.Any(b => b.blockType == ExceptionBlockType.BeginFinallyBlock));
            if (dirty?.FieldType != typeof(bool) || reset <= 0 || reset >= start || code[reset - 1].opcode != OpCodes.Ldc_I4_1 ||
                cleanup <= start || !code[cleanup].IsLdarg(0)) return code;
            // Consume the request before measurement. A nested resize or text
            // update must survive; exceptions must leave a retry possible.
            code[reset - 1].opcode = OpCodes.Ldc_I4_0;
            probes = generator.DeclareLocal(typeof(FontProbes));
            completed = generator.DeclareLocal(typeof(bool));
            var success = generator.DefineLabel();
            code[cleanup].labels.Add(success);
            code.InsertRange(cleanup, [new CodeInstruction(OpCodes.Ldloc, completed).MoveBlocksFrom(code[cleanup]),
                new(OpCodes.Brtrue, success), new(OpCodes.Ldarg_0), new(OpCodes.Ldc_I4_1), new(OpCodes.Stfld, dirty)]);
        }

        // Reuse the original setter and exit path (including its finally) on
        // hits. On misses leave all probing, overflow and fallback rules intact.
        int firstSet = code.FindIndex(i => i.Calls(setter));
        for (int i = code.Count - 1; i >= start; --i)
        {
            if (code[i].Calls(getter))
            {
                code[i - 1].opcode = OpCodes.Ldloc;
                code[i - 1].operand = text;
                code.RemoveAt(i);
            }
            else if (rich && code[i].Calls(measure))
            {
                code[i] = Invoke(nameof(Measure));
                code.Insert(i, new(OpCodes.Ldloca, probes));
            }
            else if (code[i].Calls(setter))
            {
                var dup = new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(code[i]);
                if (i == firstSet) dup.labels.Add(hit);
                if (rich) code.InsertRange(i + 1, [new(OpCodes.Ldc_I4_1), new(OpCodes.Stloc, completed)]);
                code.InsertRange(i + 1, [new(OpCodes.Ldloca, pending), new(OpCodes.Ldloc, size), Invoke(nameof(Store))]);
                code.InsertRange(i, [dup, new(OpCodes.Stloc, size)]);
            }
        }
        code[start].labels.Add(miss);
        code.InsertRange(start, [new(OpCodes.Ldarg_0), new(OpCodes.Call, getter), new(OpCodes.Stloc, text),
            new(OpCodes.Ldarg_0), new(OpCodes.Ldloc_1), new(OpCodes.Ldloc_2), new(OpCodes.Ldloc_3), new(OpCodes.Ldloc, text),
            new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, last), new(OpCodes.Ldloca, pending), new(OpCodes.Ldloca, size),
            Invoke(nameof(Lookup)), new(OpCodes.Brfalse, miss), new(OpCodes.Ldarg_0), new(OpCodes.Ldloc, size), new(OpCodes.Br, hit)]);
        return code;
    }

    private static IEnumerable<CodeInstruction> Ready(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var dirty = AccessTools.DeclaredField(Rich, "_needsResize");
        var last = AccessTools.DeclaredField(Rich, "_lastSetSize");
        var adjustSize = Method(Rich, "AdjustFontSize");
        int adjust = code.FindIndex(i => i.Calls(adjustSize));
        if (dirty?.FieldType != typeof(bool) || last?.FieldType != typeof(int) || adjust < 1 || adjust + 6 != code.Count ||
            !code[adjust - 1].IsLdarg(0) || !code[adjust + 1].IsLdarg(0) || !code[adjust + 2].IsLdarg(0) ||
            !code[adjust + 3].Calls(Method(Rich, "get_Text")) ||
            !code[adjust + 4].Calls(Method(typeof(RichTextLabel), "ParseBbcode", typeof(string))))
            throw new InvalidOperationException("Unrecognized ready-time text layout");
        var before = generator.DeclareLocal(typeof(int));
        code.RemoveRange(adjust + 2, 3);
        code.InsertRange(adjust + 2, [new(OpCodes.Ldloc, before), new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, last), Invoke(nameof(ParseInitial))]);
        code.InsertRange(adjust - 1, [new(OpCodes.Ldarg_0), new(OpCodes.Ldc_I4_1), new(OpCodes.Stfld, dirty),
            new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, last), new(OpCodes.Stloc, before)]);
        return code;
    }

    private static void ParseInitial(MegaRichTextLabel label, int before, int after)
    {
        if (before == after || !label.BbcodeEnabled) label.ParseBbcode(label.Text);
    }

    private static IEnumerable<CodeInstruction> Sizes(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        int start = code.FindIndex(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo { Name: "_lastSetSize" }) + 1;
        if (start <= 0 || code.Count(i => i.operand is MethodInfo { Name: "AddThemeFontSizeOverride" }) != 5 ||
            code.Count(i => i.operand is MethodInfo { Name: "ParseBbcode" }) != 1)
            throw new InvalidOperationException("Unrecognized rich font overrides");
        code.RemoveRange(start, code.Count - start);
        code.AddRange([new(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1), Invoke(nameof(ApplySize)), new(OpCodes.Ret)]);
        return code;
    }

    private static void ApplySize(MegaRichTextLabel label, int size)
    {
        if (!label.BbcodeEnabled)
        {
            label.AddThemeFontSizeOverride(RichTheme.NormalFontSize, size);
            return;
        }
        label.BeginBulkThemeOverride();
        try
        {
            foreach (var name in RichTheme.AllFontSizes) label.AddThemeFontSizeOverride(name, size);
        }
        finally { label.EndBulkThemeOverride(); }
        label.ParseBbcode(label.Text);
    }

    private static IEnumerable<CodeInstruction> Fonts(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        if (code.Count != 13 || code.Count(i => i.operand is MethodInfo { Name: "ApplyLocaleFontSubstitution" } m && Clean(m)) != 3)
            return code;
        return [new(OpCodes.Ldarg_0), Invoke(nameof(ApplyFonts)), new(OpCodes.Ret)];
    }

    private static void ApplyFonts(MegaRichTextLabel label)
    {
        if (LocManager.Instance is not { } loc || !FontManager.NeedsFontSubstitution(loc.Language)) return;
        label.BeginBulkThemeOverride();
        try
        {
            label.ApplyLocaleFontSubstitution(FontType.Regular, RichTheme.NormalFont);
            label.ApplyLocaleFontSubstitution(FontType.Bold, RichTheme.BoldFont);
            label.ApplyLocaleFontSubstitution(FontType.Italic, RichTheme.ItalicsFont);
        }
        finally { label.EndBulkThemeOverride(); }
    }

    private static IEnumerable<CodeInstruction> EffectsTemplate(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        int start = code.FindIndex(i => i.opcode == OpCodes.Newobj && i.operand is ConstructorInfo c && c.DeclaringType == typeof(Effects));
        var setEffects = Method(typeof(RichTextLabel), "set_CustomEffects", typeof(Effects));
        int end = code.FindIndex(i => i.Calls(setEffects));
        if (start < 0 || end <= start + 2 || code[start + 2].opcode != OpCodes.Ldsfld ||
            code[start + 2].operand is not FieldInfo { Name: "_textEffects" } source ||
            !typeof(RichTextEffect[]).IsAssignableFrom(source.FieldType)) return code;
        var load = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[start]);
        code.RemoveRange(start, end - start + 1);
        code.InsertRange(start, [load, new(OpCodes.Ldsfld, source), Invoke(nameof(InstallEffects))]);
        return code;
    }

    private static Effects _template;

    private static void InstallEffects(MegaRichTextLabel label, RichTextEffect[] source)
    {
        // The game already shares these effect objects. Only share the template:
        // reload clears CustomEffects and banner labels add private effects.
        if (_template == null)
        {
            var template = new Effects();
            foreach (var effect in source)
            {
                using Variant value = effect;
                template.Add(value);
            }
            _template = template;
        }
        using var copy = _template.Duplicate();
        label.CustomEffects = copy;
    }
}
