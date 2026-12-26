using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;

namespace STS2Mobile.Patches;

internal static class PowerHandCpu
{
    private const string HolderScene = "res://scenes/cards/holders/hand_card_holder.tscn";
    private const string CardScene = "res://scenes/cards/card.tscn";
    private const string Ripple = "res://shaders/card_ripple.gdshader";
    private static readonly Type Holder = typeof(NHandCardHolder);
    private static readonly Type Card = typeof(NCard);
    private static Type _highlight;
    private static Func<NHandCardHolder, NClickableControl> _hitbox;
    private static Func<NClickableControl, bool> _enabled;
    private static Func<NCard, Tween> _randomize, _playPile;
    [ThreadStatic] private static bool _installing;

    private static bool Clean(MethodInfo method) => method != null && Harmony.GetPatchInfo(method)?.Owners.Count is null or 0;

    internal static void Apply(Harmony harmony)
    {
        if (!PowerOptimizationPolicy.StockOnly || PerformanceGameBuild.Series(Card.Assembly) < 109) return;
        try
        {
            if (!PowerSavingBackgrounds.IsStock(HolderScene) || !FileAccess.FileExists(HolderScene) ||
                FileAccess.GetSha256(HolderScene) != "f7f0fa9a091c158eae1b9a8ebd7a372e1f288a6a3965028538836c70378953c4") return;
            _installing = true;
            void Patch(MethodInfo method, string rewrite)
            {
                // In particular, never rebuild CardHotPathPatches' existing cost rewrite.
                if (method?.ReturnType == typeof(void) && !method.IsStatic && Clean(method))
                    harmony.Patch(method, transpiler: new HarmonyMethod(typeof(PowerHandCpu), rewrite));
            }

            var hitbox = AccessTools.PropertyGetter(Holder, "Hitbox");
            var enabled = AccessTools.PropertyGetter(typeof(NClickableControl), "IsEnabled");
            if (Clean(hitbox) && Clean(enabled) && hitbox.ReturnType == typeof(NClickableControl) && enabled.ReturnType == typeof(bool))
            {
                _hitbox = hitbox.CreateDelegate<Func<NHandCardHolder, NClickableControl>>();
                _enabled = enabled.CreateDelegate<Func<NClickableControl, bool>>();
                Patch(AccessTools.DeclaredMethod(Holder, "SetTargetPosition", [typeof(Vector2)]), nameof(Layout));
            }
            Patch(AccessTools.DeclaredMethod(Holder, "SetTargetAngle", [typeof(float)]), nameof(Layout));
            Patch(AccessTools.DeclaredMethod(Holder, "SetTargetScale", [typeof(Vector2)]), nameof(Layout));

            if (!PowerCardFaces.KnownScenes()) return;
            _highlight = Card.Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight");
            if (_highlight?.BaseType == typeof(TextureRect) && PowerSavingBackgrounds.IsStock(Ripple) &&
                AccessTools.DeclaredField(_highlight, "_curTween")?.FieldType == typeof(Tween) &&
                AccessTools.DeclaredField(_highlight, "_shaderMaterial")?.FieldType == typeof(ShaderMaterial) &&
                Clean(AccessTools.DeclaredMethod(_highlight, "GetShaderParameter", Type.EmptyTypes)) &&
                Clean(AccessTools.DeclaredMethod(_highlight, "SetShaderParameter", [typeof(float)])))
            {
                Patch(AccessTools.DeclaredMethod(_highlight, "AnimShow", Type.EmptyTypes), nameof(Highlight));
                Patch(AccessTools.DeclaredMethod(_highlight, "AnimHide", Type.EmptyTypes), nameof(Highlight));
            }

            var randomize = AccessTools.DeclaredPropertyGetter(Card, "RandomizeCostTween");
            var pile = AccessTools.DeclaredPropertyGetter(Card, "PlayPileTween");
            if (!Clean(randomize) || !Clean(pile) || randomize.ReturnType != typeof(Tween) || pile.ReturnType != typeof(Tween) ||
                !Clean(AccessTools.DeclaredMethod(typeof(Control), nameof(Control.AddThemeColorOverride))) ||
                !Clean(AccessTools.DeclaredMethod(typeof(Control), nameof(Control.HasThemeColorOverride))) ||
                !Clean(AccessTools.DeclaredMethod(typeof(Control), nameof(Control.GetThemeColor)))) return;
            _randomize = randomize.CreateDelegate<Func<NCard, Tween>>();
            _playPile = pile.CreateDelegate<Func<NCard, Tween>>();
            Patch(AccessTools.DeclaredMethod(Card, "UpdateEnergyCostColor"), nameof(Cost));
            Patch(AccessTools.DeclaredMethod(Card, "UpdateStarCostColor"), nameof(Cost));
        }
        catch (Exception error) { PatchHelper.Log($"Hand visual optimization unavailable: {error.Message}"); }
        finally { _installing = false; }
    }

    // A completed animation leaves a non-cancelled CTS in its field. Observe the
    // exact returned Task without attaching continuations or changing RunSafely.
    internal enum Axis { Angle, Scale, Position }
    private readonly record struct Motion(CancellationTokenSource Source, Task Task);
    private static readonly ConditionalWeakTable<NHandCardHolder, Motion[]> Motions = new();

    private static IEnumerable<CodeInstruction> Layout(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        string name = original.Name[9..]; // SetTarget...
        var axis = Enum.Parse<Axis>(name);
        var target = AccessTools.DeclaredField(Holder, "_target" + name);
        var source = AccessTools.DeclaredField(Holder, "_" + char.ToLowerInvariant(name[0]) + name[1..] + "CancelToken");
        var anim = AccessTools.DeclaredMethod(Holder, "Anim" + name, [typeof(CancellationTokenSource)]);
        if (source?.FieldType != typeof(CancellationTokenSource) || target?.FieldType != original.GetParameters()[0].ParameterType ||
            !Clean(anim) || anim.ReturnType != typeof(Task) || code.Count < 10 || !code[0].IsLdarg(0) || !code[1].IsLdarg(1) ||
            !code[2].StoresField(target) || !code[^4].Calls(anim) || !code[^5].LoadsField(source) ||
            code[^3].operand is not MethodInfo { Name: "RunSafely" } run || run.DeclaringType?.FullName != "MegaCrit.Sts2.Core.Helpers.TaskHelper" ||
            !Clean(run) || code[^2].opcode != OpCodes.Pop || code[^1].opcode != OpCodes.Ret || code.Any(i => i.blocks.Count != 0)) return code;
        // Save the actual argument: a position change can re-enter layout before Anim returns.
        var token = generator.DeclareLocal(typeof(CancellationTokenSource));
        int call = code.Count - 4;
        code.InsertRange(call + 1, [new(OpCodes.Ldarg_0), new(OpCodes.Ldloc, token), new(OpCodes.Ldc_I4, (int)axis),
            new(OpCodes.Call, PatchHelper.Method(typeof(PowerHandCpu), nameof(Observe)))]);
        code.InsertRange(call, [new(OpCodes.Dup), new(OpCodes.Stloc, token)]);
        var done = generator.DefineLabel();
        code[^1].labels.Add(done);
        // Keep the public target update even when the holder is already there.
        code.InsertRange(3, [new(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1), new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, source),
            new(OpCodes.Ldc_I4, (int)axis), new(OpCodes.Call, PatchHelper.Method(typeof(PowerHandCpu),
                axis == Axis.Angle ? nameof(AtAngle) : nameof(AtVector))), new(OpCodes.Brtrue, done)]);
        return code;
    }

    internal static Task Observe(Task task, NHandCardHolder holder, CancellationTokenSource token, Axis axis)
    {
        Motions.GetValue(holder, static _ => new Motion[3])[(int)axis] = new(token, task);
        return task;
    }

    internal static bool Idle(NHandCardHolder holder, CancellationTokenSource token, Axis axis) =>
        holder.GetType() == Holder && (token == null || Motions.TryGetValue(holder, out var motions) &&
            motions[(int)axis].Source == token && motions[(int)axis].Task.IsCompletedSuccessfully);

    private static bool AtAngle(NHandCardHolder holder, float angle, CancellationTokenSource token, Axis axis) =>
        Idle(holder, token, axis) && PowerOptimizationPolicy.StockOnly && float.IsFinite(angle) &&
        holder.RotationDegrees == angle && holder.SceneFilePath == HolderScene;

    private static bool AtVector(NHandCardHolder holder, Vector2 target, CancellationTokenSource token, Axis axis) =>
        Idle(holder, token, axis) && PowerOptimizationPolicy.StockOnly && target.IsFinite() && (axis == Axis.Scale ? holder.Scale == target :
            holder.Position == target && _hitbox(holder) is { } box && _enabled(box)) && holder.SceneFilePath == HolderScene;

    private static IEnumerable<CodeInstruction> Highlight(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        if (code.Count(i => i.operand is MethodInfo { Name: "TweenMethod" }) != 1 ||
            code.Any(i => i.operand is MethodInfo m && m.DeclaringType == typeof(Tween) && m.Name is not ("Kill" or "TweenMethod")) ||
            code.Any(i => i.blocks.Count != 0) || code[^1].opcode != OpCodes.Ret) return code;
        var done = generator.DefineLabel();
        code[^1].labels.Add(done);
        code.InsertRange(0, [new(OpCodes.Ldarg_0), new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, AccessTools.DeclaredField(_highlight, "_curTween")),
            new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, AccessTools.DeclaredField(_highlight, "_shaderMaterial")),
            new(OpCodes.Ldc_R4, original.Name == "AnimShow" ? 0.075f : 0f),
            new(OpCodes.Call, PatchHelper.Method(typeof(PowerHandCpu), nameof(AtHighlight))), new(OpCodes.Brtrue, done)]);
        return code;
    }

    private static Shader _ripple;
    private static void ForgetRipple()
    {
        _ripple.Changed -= ForgetRipple;
        _ripple = null;
    }

    private static bool AtHighlight(TextureRect highlight, Tween tween, ShaderMaterial material, float target)
    {
        if (highlight.GetType() != _highlight || !PowerOptimizationPolicy.StockOnly || !SettledWidth(tween, material, target) ||
            highlight.UseParentMaterial || highlight.Material != material || !material.ResourceLocalToScene ||
            highlight.Owner is not NCard card || card.GetType() != Card || card.GetParent()?.GetType() != Holder ||
            material.GetLocalScene() != card || card.SceneFilePath != CardScene || material.Shader is not { } shader) return false;
        if (_ripple == shader) return true;
        if (shader.ResourcePath != Ripple || ShaderCodeHash.Compute(shader.Code) !=
            "8B380489C447E1E1BA2FE640E6C837ECB3FBBAC03B4BBE0577862E84B97D5869") return false;
        if (_ripple != null) ForgetRipple();
        _ripple = shader;
        shader.Changed += ForgetRipple;
        return true;
    }

    private static class Names { internal static readonly StringName Width = "width"; }
    private static bool Inactive(Tween tween) => tween == null || GodotObject.IsInstanceValid(tween) && !tween.IsValid();

    internal static bool SettledWidth(Tween tween, ShaderMaterial material, float target)
    {
        if (!Inactive(tween) || !GodotObject.IsInstanceValid(material)) return false;
        using var width = material.GetShaderParameter(Names.Width);
        return width.VariantType == Variant.Type.Float && width.AsDouble() == target;
    }

    private static IEnumerable<CodeInstruction> Cost(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var setter = AccessTools.DeclaredMethod(typeof(Control), nameof(Control.AddThemeColorOverride));
        if (code.Count(i => i.Calls(setter)) != 2 ||
            code.Any(i => i.Calls(setter) && (i.labels.Count != 0 || i.blocks.Count != 0))) return code;
        for (int i = code.Count - 1; i >= 0; i--)
        {
            if (!code[i].Calls(setter)) continue;
            code[i] = new(OpCodes.Call, PatchHelper.Method(typeof(PowerHandCpu), nameof(Paint)));
            code.Insert(i, new(OpCodes.Ldarg_0));
        }
        return code;
    }

    private static void Paint(Control label, StringName key, Color value, NCard card)
    {
        if (!PowerOptimizationPolicy.StockOnly || card.GetType() != Card || label.GetType() != typeof(MegaLabel) || label.Owner != card ||
            card.GetParent()?.GetType() != Holder || !Inactive(_randomize(card)) || !Inactive(_playPile(card)) ||
            !SameOverride(label, key, value)) label.AddThemeColorOverride(key, value);
    }

    internal static bool SameOverride(Control label, StringName key, Color value) =>
        label.HasThemeColorOverride(key) && label.GetThemeColor(key) == value;
}
