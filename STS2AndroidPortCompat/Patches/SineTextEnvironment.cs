using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Godot;
using Godot.NativeInterop;
using HarmonyLib;
using MegaCrit.Sts2.Core.RichTextTags;

namespace STS2Mobile.Patches;

// Read the live dictionary for each glyph, but don't register a finalizable
// Dictionary and WeakReference with DisposablesTracker for a two-key lookup.
internal static class SineTextEnvironment
{
    private static IntPtr _getEnvironment;

    internal static bool TryInstall(Harmony harmony)
    {
        if (!PerformanceGameBuild.IsCompatible(typeof(RichTextSine).Assembly)) return false;
        var effect = AccessTools.DeclaredMethod(typeof(RichTextSine), "_ProcessCustomFX", [typeof(CharFXTransform)]);
        if (effect?.ReturnType != typeof(bool) || Harmony.GetPatchInfo(effect)?.Owners.Count > 0 ||
            Harmony.GetAllPatchedMethods().Any(m => (m.DeclaringType == typeof(CharFXTransform) ||
                m.DeclaringType == typeof(Godot.Collections.Dictionary)) && Harmony.GetPatchInfo(m)?.Owners.Count > 0))
            return false;
        using var type = NativeFuncs.godotsharp_string_name_new_from_string("CharFXTransform");
        using var method = NativeFuncs.godotsharp_string_name_new_from_string("get_environment");
        _getEnvironment = NativeFuncs.godotsharp_method_bind_get_method(type, method);
        if (_getEnvironment == IntPtr.Zero) return false;
        harmony.Patch(effect, transpiler: new HarmonyMethod(typeof(SineTextEnvironment), nameof(InlineLookup)));
        return true;
    }

    private static IEnumerable<CodeInstruction> InlineLookup(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        if (Harmony.GetPatchInfo(original)?.Owners.Count > 0) return instructions;
        var code = instructions.ToList();
        int read = code.FindIndex(i => i.Calls(AccessTools.DeclaredPropertyGetter(typeof(CharFXTransform), nameof(CharFXTransform.Env))));
        int offset = code.FindIndex(i => i.Calls(AccessTools.DeclaredPropertySetter(typeof(CharFXTransform), nameof(CharFXTransform.Offset))));
        int visible = code.FindIndex(i => i.Calls(AccessTools.DeclaredPropertySetter(typeof(CharFXTransform), nameof(CharFXTransform.Visible))));
        if (read < 1 || offset <= read + 1 || visible <= offset + 1 || visible + 2 >= code.Count ||
            code[read - 1].opcode != OpCodes.Ldarg_1 || code[read + 1].opcode != OpCodes.Stloc_0 ||
            code[offset + 1 + (code[offset + 1].opcode == OpCodes.Nop ? 1 : 0)].opcode != OpCodes.Ldloc_0 ||
            !code[visible + 1 + (code[visible + 1].opcode == OpCodes.Nop ? 1 : 0)].LoadsConstant(1) || code[^1].opcode != OpCodes.Ret)
            return code;

        // Retain ShouldTransformText, the stock floating-point motion and its
        // exact write to Offset. No script instance or dictionary is retained.
        code.RemoveRange(offset + 1, visible - offset);
        code.InsertRange(offset + 1, [new(OpCodes.Ldarg_1), CodeInstruction.Call(typeof(SineTextEnvironment), nameof(Apply))]);
        code[read].opcode = OpCodes.Pop;
        code[read].operand = null;
        code.RemoveAt(read + 1);
        return code;
    }

    private static unsafe void Apply(CharFXTransform glyph)
    {
        // Same zero-argument ptrcall and owned return as GodotSharp's getter.
        // Only release our copy, never clear the environment shared with the tag.
        godot_dictionary env = default;
        NativeFuncs.godotsharp_method_bind_ptrcall(_getEnvironment, glyph.NativeInstance, null, &env);
        try
        {
            using var color = RichTextUtil.colorKey.CopyNativeVariant();
            using var visible = RichTextUtil.visibleKey.CopyNativeVariant();
            if (NativeFuncs.godotsharp_dictionary_try_get_value(ref env, color, out var tint).ToBool())
            {
                using (tint) glyph.Color = VariantUtils.ConvertToColor(tint);
            }
            if (NativeFuncs.godotsharp_dictionary_try_get_value(ref env, visible, out var flag).ToBool())
            {
                using (flag) glyph.Visible = VariantUtils.ConvertToBool(flag);
            }
            else glyph.Visible = true;
        }
        finally { env.Dispose(); }
    }
}
