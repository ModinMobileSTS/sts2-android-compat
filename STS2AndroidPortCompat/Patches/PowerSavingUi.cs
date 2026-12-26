using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const BindingFlags UiInstance = BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.NonPublic;
    private static FieldInfo _powerMenuBlur;
    private static Type _powerHurtType;
    private static readonly ConditionalWeakTable<Node, UiDraw> UiDraws = new();

    private static class UiUniforms
    {
        internal static readonly StringName Lod = "lod", Mix = "mix_percentage";
    }

    // VisibilityLayer gates the canvas submission (including the implicit screen
    // copy) without hiding the Control. Settings can clear the blur while the
    // backstop is still supposed to intercept clicks.
    private sealed class UiDraw(ColorRect rect, ShaderMaterial material)
    {
        private readonly uint _layer = rect.VisibilityLayer;
        private bool _drawing = true;
        internal ShaderMaterial Target { get; } = material;

        internal void SetDrawing(bool draw)
        {
            if (_drawing == draw || !GodotObject.IsInstanceValid(rect)) return;
            if (!draw && (rect.Material != Target || rect.GetChildCount(true) != 0)) return;
            rect.VisibilityLayer = draw ? _layer : 0;
            _drawing = draw;
        }
    }

    private static void InstallPowerUi(Harmony harmony)
    {
        var menu = typeof(NMainMenu);
        var blur = menu.GetField("_blur", UiInstance);
        if (blur?.FieldType == typeof(ShaderMaterial) && !blur.IsInitOnly &&
            Hook(menu, "UpdateShaderMix", nameof(MenuMixChanged), typeof(float)) &&
            Hook(menu, "EnableBackstopInstantly", nameof(MenuInstantChanged)) &&
            Hook(menu, "DisableBackstopInstantly", nameof(MenuInstantChanged)))
            _powerMenuBlur = blur;

        var hurt = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Vfx.Ui.NLowHpBorderVfx");
        if (hurt?.BaseType == typeof(ColorRect) && hurt.GetField("_materialCopy", UiInstance)?.FieldType == typeof(ShaderMaterial) &&
            hurt.GetField("_originalMaterial", UiInstance)?.FieldType == typeof(Material) &&
            Hook(hurt, "SetProperties", nameof(HurtInterpolation), typeof(float)) &&
            Hook(hurt, nameof(Node._Ready), nameof(HurtReady)))
            _powerHurtType = hurt;

        // Never start suppressing a draw unless all of its wake-up hooks landed.
        bool Hook(Type owner, string name, string callback, params Type[] args)
        {
            var method = owner.GetMethod(name, 0, UiInstance | BindingFlags.Public | BindingFlags.ExactBinding, null, args, null);
            if (method?.ReturnType != typeof(void) || method.GetMethodBody() == null ||
                Harmony.GetPatchInfo(method)?.Owners.Count > 0) return false;
            try
            {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(ShaderCompatibilityPatches), callback));
                return true;
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Power saving unavailable for {owner.Name}.{name}: {error.Message}");
                return false;
            }
        }
    }

    private static bool PreparePowerMenu(NMainMenu menu)
    {
        const string scene = "res://scenes/screens/main_menu.tscn";
        if (_powerMenuBlur == null || menu?.GetType() != typeof(NMainMenu)) return false;
        if (UiDraws.TryGetValue(menu, out _)) return true; // Compatibility refresh, possibly mid-tween.
        if (menu.SceneFilePath != scene || !PowerSavingBackgrounds.IsStock(scene) ||
            menu.GetNodeOrNull<ColorRect>(Names.BlurBackstop) is not { } rect || rect.Owner != menu || Scripted(rect) ||
            rect.UseParentMaterial || rect.GetChildCount(true) != 0 || rect.VisibilityLayer == 0 ||
            rect.Material is not ShaderMaterial { ResourceLocalToScene: true } source || !ReferenceEquals(_powerMenuBlur.GetValue(menu), source) ||
            !TryPowerMaterial(source, "menu", out var copy)) return false;

        _powerMenuBlur.SetValue(menu, copy);
        rect.Material = copy;
        UiDraws.Add(menu, new UiDraw(rect, copy));
        MenuInstantChanged(menu);
        return true;
    }

    private static void MenuInstantChanged(NMainMenu __instance)
    {
        if (!UiDraws.TryGetValue(__instance, out var pass)) return;
        using var mix = pass.Target.GetShaderParameter(UiUniforms.Mix);
        pass.SetDrawing(mix.VariantType == Variant.Type.Nil || mix.AsSingle() != 0 || MenuHasBlur(pass.Target));
    }

    // The two parallel tween methods write lod first, then mix. Check the
    // secondary parameter only at the clear endpoint, not for every sample.
    private static void MenuMixChanged(NMainMenu __instance, float __0)
    {
        if (UiDraws.TryGetValue(__instance, out var pass))
            pass.SetDrawing(__0 != 0 || MenuHasBlur(pass.Target));
    }

    private static bool MenuHasBlur(ShaderMaterial target)
    {
        using var lod = target.GetShaderParameter(UiUniforms.Lod);
        return lod.VariantType == Variant.Type.Nil || lod.AsSingle() != 0;
    }

    private static void HurtReady(ColorRect __instance, Material ____originalMaterial, ShaderMaterial ____materialCopy)
    {
        const string scene = "res://scenes/vfx/ui/vfx_low_hp_border.tscn";
        const string material = "res://materials/vfx/ui/vfx_ui_low_hp_border.tres";
        if (__instance.GetType() != _powerHurtType || __instance.SceneFilePath != scene ||
            __instance.UseParentMaterial || __instance.GetChildCount(true) != 0 ||
            ____originalMaterial is not ShaderMaterial { Shader: { } original } source || ____materialCopy == source ||
            ____materialCopy?.Shader is not { } current || ____materialCopy != __instance.Material ||
            ____materialCopy.ResourcePath.Length != 0 || Scripted(____materialCopy)) return;

        // Ready already made a private copy and sampled the end of the curve.
        // Keep its identity, parameters and the original saved material intact.
        if (UiDraws.TryGetValue(__instance, out var previous))
        {
            previous.SetDrawing(true);
            UiDraws.Remove(__instance);
        }
        bool reentering = previous?.Target == source;
        if (!reentering && (source.ResourcePath != material || !PowerSavingBackgrounds.IsStock(scene) ||
            !PowerSavingBackgrounds.IsStock(material) || PowerVariant(source) != "hurt")) return;
        if (__instance.VisibilityLayer == 0 || (original != current && original.Code != current.Code) ||
            LoadPowerShader("hurt") is not { } shader || reentering && original != shader) return;
        if (current != shader) ____materialCopy.Shader = shader;
        var pass = new UiDraw(__instance, ____materialCopy);
        UiDraws.Add(__instance, pass);
        pass.SetDrawing(false);
    }

    // SetProperties(0) begins playback (including retriggers); SetProperties(1)
    // is its explicit terminal sample. The authored curve never reaches zero.
    private static void HurtInterpolation(ColorRect __instance, float __0)
    {
        if (__0 is 0f or 1f && UiDraws.TryGetValue(__instance, out var pass))
            pass.SetDrawing(__0 == 0f);
    }
}
