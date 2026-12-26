using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string DreadScene = "res://scenes/screens/dread/dread_screen.tscn";
    private const string LoadGameScene = "res://scenes/screens/multiplayer_load_game_screen.tscn";

    private static void PowerDoom(Node node)
    {
        const string scene = Vfx + "doom_overlay_vfx.tscn";
        if (node is not NDoomOverlayVfx doom || doom.GetType() != typeof(NDoomOverlayVfx) ||
            doom.SceneFilePath != scene || doom.CopyMode != BackBufferCopy.CopyModeEnum.Rect || doom.Rect != default ||
            doom.UseParentMaterial || doom.Material is not ShaderMaterial root || doom.GetChildCount(true) != 1 ||
            doom.GetNodeOrNull<ColorRect>(Names.Rect) is not { } rect || rect.Owner != doom || rect.GetChildCount(true) != 0 ||
            rect.UseParentMaterial || Scripted(rect) || rect.Material is not ShaderMaterial tint ||
            !PowerSavingBackgrounds.IsStock(scene) || PowerVariant(root) != "doom_overlay" ||
            !TryPowerMaterial(tint, "doom_overlay", out var leafCopy) || !TryPowerMaterial(root, "doom_overlay", out var rootCopy)) return;

        // Both items request a screen texture. Keep the game's Modulate tween on
        // the parent, including its retrigger and completion/free behavior.
        doom.Material = rootCopy;
        rect.Material = leafCopy;
        doom.CopyMode = BackBufferCopy.CopyModeEnum.Disabled;
    }

    // The mirror really does need the scene image. Keep the two outer angles
    // and omit only the redundant middle clip group, not the event animation.
    private static void PowerMirror(Node __instance)
    {
        const string scene = Vfx + "whole_screen/mirror_vfx.tscn";
        const string mask = "res://images/events/mirror_mask3.png";
        if (__instance.SceneFilePath != scene || __instance.GetChildCount(true) != 3 || !PowerSavingBackgrounds.IsStock(scene) ||
            !PowerSavingBackgrounds.IsStock(mask + ".import")) return;
        ShaderMaterial shared = null;
        for (int i = 0; i < 3; i++)
        {
            if (__instance.GetChild(i, true) is not Sprite2D { Texture.ResourcePath: mask, Material: null, UseParentMaterial: false,
                    ClipChildren: CanvasItem.ClipChildrenMode.Only } layer || layer.Owner != __instance || Scripted(layer) ||
                layer.Name != "Mask" + (i + 1) || layer.GetChildCount(true) != 1 ||
                layer.GetChild(0, true) is not ColorRect { Material: ShaderMaterial material, UseParentMaterial: false } image ||
                image.Name != "Reflection" || image.Owner != __instance || image.GetChildCount(true) != 0 || Scripted(image) ||
                (shared ??= material) != material) return;
        }
        if (shared is not { Shader: { } shader, NextPass: null } || Scripted(shader) || Scripted(shared) ||
            !StockResource(shader.ResourcePath) || !StockResource(shared.ResourcePath) ||
            Digest(shader.Code) != "B95FBA95DD36F9569B9B8C30C10A5325312215D36867A66D5BACD76CDC1B34BF") return;
        var middle = __instance.GetChild<Sprite2D>(1);
        Cull(middle.GetChild<ColorRect>(0));
        Cull(middle);
    }

    private static void InstallPowerScreens(Harmony harmony)
    {
        Install("MegaCrit.Sts2.Core.Nodes.Screens.Dread.NDreadScreen");
        Install("MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NMultiplayerLoadGameScreen");

        void Install(string name)
        {
            var type = typeof(NGame).Assembly.GetType(name);
            if (type != null)
                PatchHelper.Patch(harmony, type, nameof(Node._Ready),
                    prefix: PatchHelper.Method(typeof(ShaderCompatibilityPatches), nameof(PrepareGrayscale)));
        }
    }

    private static void PrepareGrayscale(Node __instance, MethodBase __originalMethod)
    {
        string scene = __instance.SceneFilePath;
        if (__instance.GetType() != __originalMethod.DeclaringType || scene is not (DreadScene or LoadGameScene) ||
            !PowerSavingBackgrounds.IsStock(scene) ||
            __instance.GetNodeOrNull<SubViewportContainer>("SubViewportContainer") is not { } host ||
            host.Owner != __instance || host.Material != null || host.UseParentMaterial || Scripted(host) ||
            host.GetChildCount(true) != 1 || host.GetChild(0, true) is not SubViewport viewport ||
            viewport.Owner != __instance || viewport.TransparentBg || viewport.UseHdr2D || Scripted(viewport) ||
            viewport.GetChildCount(true) != 4 || viewport.GetChild(0, true) is not Control backdrop ||
            viewport.GetChild(1, true) is not Control animated || viewport.GetChild(2, true) is not Control rotating ||
            viewport.GetChild(3, true) is not ColorRect gray || backdrop.Owner != __instance || animated.Owner != __instance ||
            rotating.Owner != __instance || gray.Owner != __instance || backdrop.Name != "StaticBg" || animated.Name != "AnimatedBg" ||
            rotating.Name != "BigRotatingContainer" || gray.Name != "GrayScaler" || backdrop.ZIndex != 0 || animated.ZIndex != 0 ||
            rotating.ZIndex != 0 || gray.ZIndex != 0 || gray.ShowBehindParent || gray.GetChildCount(true) != 0 || Scripted(gray) ||
            gray.VisibilityLayer != 1 || gray.UseParentMaterial || gray.Position != Vector2.Zero || gray.Size != (Vector2)viewport.Size ||
            animated.GetChildCount() != 0 && (animated.GetChildCount() != 1 || !StockCharacterBackground(animated.GetChild(0))) ||
            gray.Material is not ShaderMaterial original || !TryPowerMaterial(original, "grayscale", out var grade)) return;

        // Dread caches this material in _Ready. Multiplayer also toggles the
        // rect for ordinary saves. Keep a single private uniform target and
        // draw it only when needed, on the viewport's existing presentation.
        gray.Material = grade;
        Cull(gray);
        gray.VisibilityChanged += Sync;
        host.ChildOrderChanged += CheckOrder;
        viewport.ChildOrderChanged += CheckOrder;
        animated.ChildEnteredTree += CheckBackground;
        Sync();

        void Sync()
        {
            if (host.Material == null || host.Material == grade) host.Material = gray.Visible ? grade : null;
        }

        void CheckOrder()
        {
            if (GodotObject.IsInstanceValid(host) && host.IsInsideTree() && (host.GetChildCount(true) != 1 || viewport.GetChildCount(true) != 4 ||
                viewport.GetChild(3, true) != gray)) Restore();
        }

        void CheckBackground(Node child)
        {
            if (animated.GetChildCount() != 1 || !StockCharacterBackground(child)) Restore();
        }

        static bool StockCharacterBackground(Node child)
        {
            string path = child.SceneFilePath;
            const string prefix = "res://scenes/screens/char_select/char_select_bg_";
            return child is Control { ZIndex: 0 } && path is (prefix + "defect.tscn" or prefix + "fool.tscn" or prefix + "ironclad.tscn" or
                prefix + "necrobinder.tscn" or prefix + "regent.tscn" or prefix + "silent.tscn") && PowerSavingBackgrounds.IsStock(path);
        }

        // New content may draw above GrayScaler. Fall back in place so that
        // the screen's cached reference and current grade parameters survive.
        void Restore()
        {
            gray.VisibilityChanged -= Sync;
            host.ChildOrderChanged -= CheckOrder;
            viewport.ChildOrderChanged -= CheckOrder;
            animated.ChildEnteredTree -= CheckBackground;
            if (host.Material == grade) host.Material = null;
            grade.Shader = original.Shader;
            gray.VisibilityLayer = 1;
            gray.RemoveMeta(EffectNames.Culled);
        }
    }
}
