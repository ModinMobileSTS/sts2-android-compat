using System;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;

namespace STS2Mobile.Patches;

internal static class PowerTextCpu
{
    private static bool _registered;

    // The game shares these instances across labels. Never grant the same treatment
    // to an effect just because it reports the same bbcode (or even the same class).
    internal static void Enable()
    {
        // Called once behind the post-mod, stock-only gate at the first menu.
        if (_registered) return;
        using var label = new StringName("RichTextLabel");
        using var register = new StringName("_sts2_register_color");
        if (!ClassDB.ClassHasMethod(label, register)) return;
        var field = typeof(MegaRichTextLabel).GetField("_textEffects", BindingFlags.Static | BindingFlags.NonPublic);
        if (field is not { IsInitOnly: true } || field.GetValue(null) is not RichTextEffect[] effects) return;
        _registered = true;
        int count = 0;
        foreach (var effect in effects)
        {
            if (!GodotObject.IsInstanceValid(effect)) continue;
            var type = effect.GetType();
            if (type.Assembly != typeof(MegaRichTextLabel).Assembly || !IsStaticColor(type)) continue;
            using Variant instance = effect;
            using Variant path = $"res://src/Core/RichTextTags/{type.Name}.cs";
            using var result = ClassDB.ClassCallStatic(label, register, instance, path);
            if (result.AsBool()) ++count;
        }
        PatchHelper.Log($"Power optimization: registered {count} static text effects.");
    }

    internal static bool IsStaticColor(Type type)
    {
        if (type.Namespace != "MegaCrit.Sts2.Core.RichTextTags" || type.IsNested ||
            type.BaseType?.FullName != "MegaCrit.Sts2.Core.RichTextTags.AbstractMegaRichTextEffect" ||
            type.Name is not ("RichTextAqua" or "RichTextBlue" or "RichTextGold" or "RichTextGreen" or
                "RichTextOrange" or "RichTextPink" or "RichTextPurple" or "RichTextRed" or "RichTextYellow")) return false;
        var method = type.GetMethod(nameof(RichTextEffect._ProcessCustomFX),
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance, null, [typeof(CharFXTransform)], null);
        if (method?.ReturnType != typeof(bool) || method.GetBaseDefinition().DeclaringType != typeof(RichTextEffect) ||
            Harmony.GetPatchInfo(method)?.Owners.Count > 0 || method.GetMethodBody() is not { } body ||
            body.ExceptionHandlingClauses.Count != 0 || body.GetILAsByteArray() is not { } il) return false;

        // Release IL: fx.Color = StsColors.<name>; return true. Match the actual
        // resolved members, not metadata token numbers that change with each build.
        var module = method.Module;
        bool Palette(int token, string name) => module.ResolveField(BitConverter.ToInt32(il, token)) is
            { IsStatic: true, IsInitOnly: true } field && field.Name == name && field.FieldType == typeof(Color) &&
            field.DeclaringType == type.Assembly.GetType("MegaCrit.Sts2.Core.Helpers.StsColors");
        bool Call(int token, Type owner, string name) => module.ResolveMethod(BitConverter.ToInt32(il, token)) is
            MethodInfo target && target.DeclaringType == owner && target.Name == name;

        int i = type.Name == "RichTextGold" ? 20 : 0;
        if (il.Length != i + 13 || il[i] != 0x03 || il[i + 1] != 0x7e || il[i + 6] != 0x6f ||
            il[i + 11] != 0x17 || il[i + 12] != 0x2a || !Palette(i + 2, type.Name[8..].ToLowerInvariant()) ||
            !Call(i + 7, typeof(CharFXTransform), "set_Color")) return false;

        // Gold alone preserves an incoming green. The short branch must go
        // exactly to the assignment; an arbitrary predicate is not a color tag.
        return i == 0 || (il[0] == 0x03 && il[1] == 0x6f && il[6] == 0x7e && il[11] == 0x28 &&
            il[16] == 0x2c && il[17] == 2 && il[18] == 0x17 && il[19] == 0x2a &&
            Call(2, typeof(CharFXTransform), "get_Color") && Palette(7, "green") && Call(12, typeof(Color), "op_Equality"));
    }
}
