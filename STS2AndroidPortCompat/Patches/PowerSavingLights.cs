using System;
using Godot;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string DockLayer = "res://scenes/backgrounds/underdocks/layers/underdocks_bg_";
    private const string DockArt = "res://images/rooms/underdocks/underdocks_";
    private const string PoleMask = "res://images/vfx/shared_use/underdocks_pole_light_mask.png";
    private const string DockLight = "res://images/vfx/light.png";
    private const string DockWater = "res://images/vfx/water_texture.png";
    private const string DockFire = "res://shaders/vfx/vfx_stepped_shader_fire_add.tres";
    private const string DockGlow = MobileShaders + "dock_glow_compat.gdshader";

    private static class DockNames
    {
        internal static readonly StringName Water = "Noise1Texture", Panning = "Noise1Panning", Scaling = "Noise1Scaling";
        internal static readonly StringName Water2 = "Noise2Texture", Panning2 = "Noise2Panning", Scaling2 = "Noise2Scaling";
        internal static readonly StringName Color = "OuterColor", LightUv = "light_uv", ArtAlpha = "use_art_alpha";
    }

    // Called at factory time by the stock background visitor, before the
    // optional deferred shader pass. Boss layers with similar names are not
    // interchangeable with these masks.
    internal static void ReduceDockLights(TextureRect mask)
    {
        if (mask.Owner is not TextureRect layer || mask.GetParent() != layer || mask.SceneFilePath.Length != 0) return;
        string scene = layer.SceneFilePath;
        string texture = scene switch
        {
            DockLayer + "01_a.tscn" => DockArt + "01_a.png",
            DockLayer + "02_a.tscn" => DockArt + "02_a.png",
            DockLayer + "02_b.tscn" => DockArt + "02_b.png",
            DockLayer + "03_b.tscn" => DockArt + "03_b.png",
            DockLayer + "03_a.tscn" or DockLayer + "03_c.tscn" => DockArt + "03_c.png",
            DockLayer + "04_a.tscn" or DockLayer + "04_b.tscn" => PoleMask,
            _ => null,
        };
        if (texture == null || mask.Texture?.ResourcePath != texture || mask.UseParentMaterial || mask.TopLevel ||
            mask.FlipH || mask.FlipV || Scripted(layer) || Scripted(mask) || Scripted(mask.Texture)) return;

        bool pole = texture == PoleMask;
        bool duplicate = scene == DockLayer + "01_a.tscn";
        using var key = mask.Name;
        string name = key.ToString();
        if (name != "TextureRect" && (!pole || name is not ("TextureRect2" or "TextureRect3" or "TextureRect4" or "TextureRect5"))) return;
        if (pole)
        {
            if (mask.Material is not CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.Mul, ParticlesAnimation: false } mat ||
                Scripted(mat) || !DockMaterial(mat, scene, "::CanvasItemMaterial_")) return;
        }
        else if (mask.Material != null || duplicate && (layer.Texture != mask.Texture || layer.Material != null || layer.UseParentMaterial ||
            mask.OffsetLeft != 0 || mask.OffsetTop != 0 || mask.Scale != Vector2.One || mask.Rotation != 0 ||
            !Mathf.IsEqualApprox(layer.OffsetRight - layer.OffsetLeft, mask.OffsetRight) ||
            !Mathf.IsEqualApprox(layer.OffsetBottom - layer.OffsetTop, mask.OffsetBottom))) return;

        int reflections = pole ? 1 : duplicate ? 4 : 5;
        int total = pole || duplicate ? reflections : reflections + 5;
        if (mask.AnchorLeft != mask.AnchorRight || mask.AnchorTop != mask.AnchorBottom ||
            mask.GetChildCount(true) != total || mask.GetChildCount() != total ||
            !PowerSavingBackgrounds.IsStock(texture + ".import") || !PowerSavingBackgrounds.IsStock(DockLight + ".import") ||
            !PowerSavingBackgrounds.IsStock(DockWater + ".import") || !PowerSavingBackgrounds.IsStock(DockFire)) return;

        // All-or-nothing: never unclip an unfamiliar child or partially
        // replace an authored group if a MOD changed one of its materials.
        for (int i = 0; i < total; i++)
        {
            var node = mask.GetChild(i);
            if (node.Owner != layer || node.SceneFilePath.Length != 0 || node.GetChildCount(true) != 0 || Scripted(node)) return;
            if (i < reflections)
            {
                if (node is not Sprite2D sprite || !DockReflection(sprite, scene, reflections)) return;
            }
            else if (node is not CpuParticles2D { Texture.ResourcePath: DockLight, UseParentMaterial: false,
                         Material: CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.Add } }) return;
        }
        if (!ResourceLoader.Exists(DockGlow) || ResourceLoader.Load<Shader>(DockGlow) is not { } glow || Scripted(glow)) return;

        if (total == reflections)
        {
            // 01 already draws its room artwork on the layer root. On 04
            // the dock is a separate sibling. Draw the moving highlights
            // once through the mask's own alpha, never as a bare multiply.
            var first = mask.GetChild<Sprite2D>(0);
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
            sprite.Scale.X <= 0 || sprite.Scale.Y <= 0 || sprite.Texture?.ResourcePath != DockLight || Scripted(sprite.Texture) ||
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
            water2.VariantType == Variant.Type.Object && water2.AsGodotObject() == noise && !Scripted(noise) &&
            color.VariantType is Variant.Type.Color or Variant.Type.Vector4 &&
            Vector(DockNames.Panning) && Vector(DockNames.Scaling) && Vector(DockNames.Panning2) && Vector(DockNames.Scaling2);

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
