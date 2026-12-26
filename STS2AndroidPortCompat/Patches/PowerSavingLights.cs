using System;
using Godot;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string DockLayer = "res://scenes/backgrounds/underdocks/layers/underdocks_bg_";
    private const string Fysh = "res://scenes/backgrounds/soul_fysh_boss/";
    private const string Matriarch = "res://scenes/backgrounds/lagavulin_matriarch_boss/";
    private const string FyshLayer = Fysh + "layers/soul_fysh_boss_bg_";
    private const string MatriarchLayer = Matriarch + "layers/lagavulin_matriarch_boss_bg_";
    private const string FyshRoom = Fysh + "soul_fysh_boss_background.tscn";
    private const string MatriarchRoom = Matriarch + "lagavulin_matriarch_boss_background.tscn";
    private const string DockArt = "res://images/rooms/underdocks/underdocks_";
    private const string PoleMask = "res://images/vfx/shared_use/underdocks_pole_light_mask.png";
    private const string DockLight = "res://images/vfx/light.png";
    private const string DockWater = "res://images/vfx/water_texture.png";
    private const string DockAdd = "res://themes/canvas_item_material_additive_shared.tres";
    private const string DockFire = "res://shaders/vfx/vfx_stepped_shader_fire_add.tres";
    private const string DockGlow = MobileShaders + "dock_glow_compat.gdshader";

    private static class DockNames
    {
        internal static readonly StringName Water = "Noise1Texture", Panning = "Noise1Panning", Scaling = "Noise1Scaling";
        internal static readonly StringName Water2 = "Noise2Texture", Panning2 = "Noise2Panning", Scaling2 = "Noise2Scaling";
        internal static readonly StringName Color = "OuterColor", LightUv = "light_uv", ArtAlpha = "use_art_alpha";
        internal static readonly StringName NoiseMask = "NoiseMask", Distortion2 = "Distortion2Texture";
        internal static readonly StringName Distortion1 = "Distortion1Texture", DistortionMask = "DistortionMask";
    }

    private static (string Texture, string Boss) DockGroup(string scene) => scene switch
    {
        DockLayer + "01_a.tscn" => (DockArt + "01_a.png", null),
        DockLayer + "02_a.tscn" => (DockArt + "02_a.png", null),
        DockLayer + "02_b.tscn" => (DockArt + "02_b.png", null),
        DockLayer + "03_b.tscn" => (DockArt + "03_b.png", null),
        DockLayer + "03_a.tscn" or DockLayer + "03_c.tscn" => (DockArt + "03_c.png", null),
        DockLayer + "04_a.tscn" or DockLayer + "04_b.tscn" => (PoleMask, null),
        FyshLayer + "01_a.tscn" => (DockArt + "01_a.png", FyshRoom),
        MatriarchLayer + "01_a.tscn" => (DockArt + "01_a.png", MatriarchRoom),
        FyshLayer + "04_a.tscn" or FyshLayer + "04_b.tscn" => (PoleMask, FyshRoom),
        MatriarchLayer + "04_a.tscn" or MatriarchLayer + "04_b.tscn" => (PoleMask, MatriarchRoom),
        _ => default,
    };

    // If a group fails validation, the later general fire pass must not
    // rewrite its individual lights. Other boss layers still use that pass.
    private static bool DockLightLayer(string scene) =>
        scene.StartsWith(DockLayer, StringComparison.Ordinal) || DockGroup(scene).Boss != null;

    private static bool DockTexture(Texture2D texture, string path) =>
        texture?.ResourcePath == path && !Scripted(texture) && (texture is CompressedTexture2D imported
            ? PowerSavingBackgrounds.IsStock(path + ".import") && PowerSavingBackgrounds.IsStock(imported.LoadPath)
            : texture is ImageTexture && PowerSavingBackgrounds.IsStock(path));

    private static bool BossDockSlot(TextureRect layer, string room, bool pole)
    {
        // NCombatBackground.Create adds a separately instantiated layer to
        // an authored slot, not as an owned child of the main scene.
        if (layer.Owner != null || layer.GetParent() is not Control slot || slot.SceneFilePath.Length != 0 ||
            slot.GetChildCount(true) != 1 || slot.GetParent() is not Control root || slot.Owner != root || root.SceneFilePath != room ||
            !Container(root, "MegaCrit.Sts2.Core.Nodes.Rooms.NCombatBackground") ||
            !Container(slot, "MegaCrit.Sts2.Core.Debug.NBgLayerDebug")) return false;
        using var name = slot.Name;
        if (name.ToString() != (pole ? "Layer_04" : "Layer_01")) return false;
        if (!pole) return true;
        if (layer.GetChild(0, true) is not TextureRect { Material: null, UseParentMaterial: false, Visible: true } pier ||
            pier.Owner != layer || pier.SceneFilePath.Length != 0 || Scripted(pier)) return false;
        using var artName = pier.Name;
        return artName == "TextureRect6" && DockTexture(pier.Texture,
            layer.SceneFilePath.EndsWith("04_a.tscn", StringComparison.Ordinal) ? DockArt + "04_a.png" : DockArt + "04_b.png");

        static bool Container(Control node, string type) => node.GetType() == typeof(Control) ? !Scripted(node) :
            node.GetType().Assembly == typeof(MegaCrit.Sts2.Core.Nodes.NGame).Assembly && node.GetType().FullName == type;
    }

    // The factory visitor checks the pack owner of the room and each layer
    // before descending, before the optional deferred shader pass.
    internal static void ReduceDockLights(TextureRect mask)
    {
        if (mask.Owner is not TextureRect layer || mask.GetParent() != layer || mask.SceneFilePath.Length != 0) return;
        string scene = layer.SceneFilePath;
        var (texture, boss) = DockGroup(scene);
        if (texture == null || !DockTexture(mask.Texture, texture) || mask.UseParentMaterial || mask.TopLevel ||
            mask.StretchMode != TextureRect.StretchModeEnum.Scale || mask.FlipH || mask.FlipV || Scripted(layer) || Scripted(mask) ||
            mask.HasConnections(CanvasItem.SignalName.Draw) || layer.Material != null || layer.UseParentMaterial) return;

        bool pole = texture == PoleMask;
        bool duplicate = texture == DockArt + "01_a.png";
        if (boss != null && !BossDockSlot(layer, boss, pole)) return;
        using var key = mask.Name;
        string name = key.ToString();
        if (name != "TextureRect" && (!pole || name is not ("TextureRect2" or "TextureRect3" or "TextureRect4" or "TextureRect5"))) return;
        if (pole)
        {
            if (mask.Material is not CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.Mul, ParticlesAnimation: false, NextPass: null } mat ||
                Scripted(mat) || !DockMaterial(mat, scene, "::CanvasItemMaterial_")) return;
        }
        else if (mask.Material != null || duplicate && (layer.Texture != mask.Texture || layer.FlipH || layer.FlipV ||
            layer.StretchMode != TextureRect.StretchModeEnum.Scale ||
            mask.OffsetLeft != 0 || mask.OffsetTop != 0 || mask.Scale != Vector2.One || mask.Rotation != 0 ||
            !Mathf.IsEqualApprox(layer.OffsetRight - layer.OffsetLeft, mask.OffsetRight) ||
            !Mathf.IsEqualApprox(layer.OffsetBottom - layer.OffsetTop, mask.OffsetBottom))) return;

        int reflections = pole ? 1 : duplicate ? 4 : 5;
        int total = pole || duplicate ? reflections : reflections + 5;
        if (mask.AnchorLeft != mask.AnchorRight || mask.AnchorTop != mask.AnchorBottom ||
            mask.GetChildCount(true) != total || mask.GetChildCount() != total ||
            mask.GetChild(0) is not Sprite2D first || !DockTexture(first.Texture, DockLight) ||
            total != reflections && !PowerSavingBackgrounds.IsStock(DockAdd)) return;

        // All-or-nothing: never unclip an unfamiliar child or partially
        // replace an authored group if a MOD changed one of its materials.
        for (int i = 0; i < total; i++)
        {
            var node = mask.GetChild(i);
            if (node.Owner != layer || node.SceneFilePath.Length != 0 || node.GetChildCount(true) != 0 || Scripted(node)) return;
            if (i < reflections)
            {
                if (node is not Sprite2D sprite || sprite.Texture != first.Texture || !DockReflection(sprite, scene, reflections)) return;
            }
            else if (node is not CpuParticles2D { UseParentMaterial: false, Material: CanvasItemMaterial { ResourcePath: DockAdd,
                         BlendMode: CanvasItemMaterial.BlendModeEnum.Add, ParticlesAnimation: false, NextPass: null } additive } particle ||
                     particle.Texture != first.Texture || Scripted(additive)) return;
        }
        if (!ResourceLoader.Exists(DockGlow) || ResourceLoader.Load<Shader>(DockGlow) is not { } glow || Scripted(glow)) return;

        if (total == reflections)
        {
            // 01 already draws its room artwork on the layer root. On 04
            // the dock is a separate sibling. Draw the moving highlights
            // once through the mask's own alpha, never as a bare multiply.
            Vector2 extent = first.Texture.GetSize() * first.Scale;
            // Before entering the tree, Size can still include the texture's
            // old minimum. These masks use fixed offsets, not stretch anchors.
            var size = new Vector2(mask.OffsetRight - mask.OffsetLeft, mask.OffsetBottom - mask.OffsetTop);
            Vector2 scale = size / extent;
            Vector2 offset = Vector2.One * 0.5f - first.Position / extent;
            var material = DockGlint((ShaderMaterial)first.Material, glow);
            material.SetShaderParameter(DockNames.LightUv, new Vector4(scale.X, scale.Y, offset.X, offset.Y));
            material.SetShaderParameter(DockNames.ArtAlpha, true);
            mask.Material = material;
            for (int i = 0; i < reflections; i++) Cull(mask.GetChild<Sprite2D>(i));
            mask.ClipChildren = CanvasItem.ClipChildrenMode.Disabled;
            return;
        }

        // On 02/03 the mask itself is scenery, also clipping live particle
        // lights. Keep those draws and the clip; simplify only the scrolling
        // sprite programs. Reuse each private material within this group.
        for (int i = 0; i < reflections; i++)
        {
            var source = (ShaderMaterial)mask.GetChild<Sprite2D>(i).Material;
            if (source.Shader == glow) continue;
            var material = DockGlint(source, glow);
            for (int j = i; j < reflections; j++)
            {
                var sprite = mask.GetChild<Sprite2D>(j);
                if (sprite.Material == source) sprite.Material = material;
            }
        }
    }

    private static bool DockMaterial(Material material, string scene, string prefix)
    {
        string path = material.ResourcePath;
        return path.StartsWith(scene, StringComparison.Ordinal) && path.AsSpan(scene.Length).StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool DockReflection(Sprite2D sprite, string scene, int count)
    {
        if (!sprite.Visible || sprite.VisibilityLayer != 1 || sprite.TopLevel || sprite.UseParentMaterial ||
            !sprite.Centered || sprite.RegionEnabled || sprite.Hframes != 1 || sprite.Vframes != 1 ||
            sprite.FlipH || sprite.FlipV || sprite.Offset != Vector2.Zero || sprite.Rotation != 0 || sprite.Skew != 0 ||
            sprite.Scale.X <= 0 || sprite.Scale.Y <= 0 || sprite.HasConnections(CanvasItem.SignalName.Draw) ||
            sprite.ClipChildren != CanvasItem.ClipChildrenMode.Disabled ||
            sprite.Material is not ShaderMaterial { Shader: { ResourcePath: DockFire } shader, NextPass: null } material ||
            !DockMaterial(material, scene, "::ShaderMaterial_") || Scripted(material) || Scripted(shader) ||
            PowerVariant(material) != "stepped_fire_add") return false;
        using var key = sprite.Name;
        string name = key.ToString();
        bool known = name switch
        {
            "water_reflection4" => true,
            "water_reflection5" or "water_reflection6" or "water_reflection7" => count >= 4,
            "water_reflection3" => count == 5,
            _ => false,
        };
        if (!known) return false;
        using var water = material.GetShaderParameter(DockNames.Water);
        using var water2 = material.GetShaderParameter(DockNames.Water2);
        using var color = material.GetShaderParameter(DockNames.Color);
        return water.VariantType == Variant.Type.Object && water.AsGodotObject() is Texture2D { ResourcePath: DockWater } noise &&
            water2.VariantType == Variant.Type.Object && water2.AsGodotObject() == noise && DockTexture(noise, DockWater) &&
            Texture(DockNames.NoiseMask) == sprite.Texture && Texture(DockNames.Distortion2) == sprite.Texture &&
            DockTexture(Texture(DockNames.Distortion1), "res://images/vfx/fire/triangle_noise_tile.png") &&
            DockTexture(Texture(DockNames.DistortionMask), "res://images/vfx/tileable_noise_2.png") &&
            color.VariantType is Variant.Type.Color or Variant.Type.Vector4 &&
            Vector(DockNames.Panning) && Vector(DockNames.Scaling) && Vector(DockNames.Panning2) && Vector(DockNames.Scaling2);

        Texture2D Texture(StringName parameter)
        {
            using var value = material.GetShaderParameter(parameter);
            return value.VariantType == Variant.Type.Object ? value.AsGodotObject() as Texture2D : null;
        }

        bool Vector(StringName parameter)
        {
            using var value = material.GetShaderParameter(parameter);
            return value.VariantType == Variant.Type.Vector2;
        }
    }

    private static ShaderMaterial DockGlint(ShaderMaterial source, Shader glow)
    {
        var material = new ShaderMaterial { Shader = glow };
        Copy(DockNames.Water);
        Copy(DockNames.Panning);
        Copy(DockNames.Scaling);
        Copy(DockNames.Panning2);
        Copy(DockNames.Scaling2);
        Copy(DockNames.Color);
        return material;

        void Copy(StringName key)
        {
            using var value = source.GetShaderParameter(key);
            material.SetShaderParameter(key, value);
        }
    }
}
