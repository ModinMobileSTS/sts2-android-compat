using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Godot;
using static STS2Mobile.Patches.FrameMaskPolicy;

namespace STS2Mobile.Patches;

// Sample only on the game thread at FramePreDraw. No cached scene/room attribution:
// the transition can still be fading after InTransition has already been cleared.
internal static class FrameMask
{
    // Character select leaves its embedded shader on NTransition. RoomFadeIn
    // resets only threshold. The stock shader maps [0,1] to [-0.1,1.1] before
    // stepping against the texture, so both endpoints are independent of UV.
    private const string CharacterShaderHash = "C350D7592D84ABB0BB0E6F448096799F29C4DD654101C44A5360A72244B94CFE";
    private static readonly List<(Control Node, int Kind)> Covers = new();
    private static ulong _shaderId;
    private static int _shaderKind;

    private static class Names
    {
        internal static readonly NodePath Simple = new("SimpleTransition");
        internal static readonly NodePath Gradient = new("GradientTransition");
        internal static readonly StringName Threshold = new("threshold");
        internal static readonly StringName Alpha = new("alpha");
        internal static readonly StringName AdditionalFade = new("additionalFade");
    }

    // Temporary covers can overlap. Follow their actual tree lifetime, not the
    // completion of the warmup Task (QueueFree can still leave a draw pending).
    internal static void Track(Control node, int kind)
    {
        Covers.Add((node, kind));
        node.TreeExited += () => Covers.Remove((node, kind));
    }

    internal static int Read(ColorRect transition, bool inTransition, out int progress, out int flags)
    {
        progress = -1;
        flags = 0;
        foreach (var (node, kind) in Covers)
        {
            if (!GodotObject.IsInstanceValid(node) || !node.IsVisibleInTree()) continue;
            flags |= kind;
            if (node is ColorRect cover && CoversBlack(cover, cover.Color * cover.SelfModulate))
                flags |= WarmupBlack;
        }
        if ((flags & Startup) != 0) return 4;
        if ((flags & WarmupBlack) != 0)
        {
            progress = 1000;
            return 3;
        }
        if (!GodotObject.IsInstanceValid(transition) || !transition.IsInsideTree()) return 0;
        if (inTransition)
            flags |= InTransition;
        if (transition.MouseFilter == Control.MouseFilterEnum.Stop)
            flags |= InputBlocked;
        if (!transition.IsVisibleInTree())
            return Classify(flags, -1f, -1f, out progress);
        flags |= Visible;

        float threshold = ReadThreshold(transition, ref flags);
        if (threshold >= 1f && CoversBlack(transition, transition.Color * transition.SelfModulate))
            flags |= ShaderBlack;

        // Room fades use child controls even when the shader threshold stays at zero.
        float simpleAlpha = ReadBackdrop(transition, ref flags);
        var gradient = transition.GetNodeOrNull<Control>(Names.Gradient);
        if (GodotObject.IsInstanceValid(gradient) && gradient.Modulate.A > 0f && gradient.IsVisibleInTree() &&
            gradient.GetGlobalRect().Intersects(gradient.GetViewportRect()))
            flags |= Sweep;
        return Classify(flags, threshold, simpleAlpha, out progress);
    }

    private static float ReadThreshold(ColorRect transition, ref int flags)
    {
        if (transition.UseParentMaterial || transition.Material is not ShaderMaterial material ||
            !GodotObject.IsInstanceValid(material))
            return -1f;
        var shader = material.Shader;
        if (!GodotObject.IsInstanceValid(shader))
            return -1f;

        // Resolve identity only on a shader change; don't pin either resource.
        ulong id = shader.GetInstanceId();
        if (_shaderId != id)
        {
            _shaderKind = shader.ResourcePath switch
            {
                "res://shaders/fade_transition.gdshader" => Fade,
                "res://shaders/texture_transition.gdshader" => Fight,
                _ => IsCharacterShader(shader) ? CharacterTransition : 0
            };
            _shaderId = id;
        }
        if (_shaderKind == 0)
            return -1f;
        // The texture shader also serves a non-opaque game-over material. Fight adds
        // threshold to the texture mask, guaranteeing full coverage at threshold 1.
        if (_shaderKind == Fight && (Parameter(material, Names.Alpha) != 1f ||
                                     Parameter(material, Names.AdditionalFade) != 1f))
            return -1f;
        flags |= _shaderKind;
        float value = Parameter(material, Names.Threshold);
        return float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : -1f;
    }

    private static bool IsCharacterShader(Shader shader)
    {
        // Subresource IDs vary between characters and copies may have no path.
        string code = shader.Code.ReplaceLineEndings("\n");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code))) == CharacterShaderHash;
    }

    private static float Parameter(ShaderMaterial material, StringName name)
    {
        // Earlier targets write integer endpoints and floating-point tween samples.
        using var value = material.GetShaderParameter(name);
        return value.VariantType is Variant.Type.Float or Variant.Type.Int ? value.AsSingle() : float.NaN;
    }

    private static float ReadBackdrop(ColorRect transition, ref int flags)
    {
        var simple = transition.GetNodeOrNull<ColorRect>(Names.Simple);
        if (!GodotObject.IsInstanceValid(simple))
            return -1f;
        var color = simple.Modulate;
        if (color.A == 0f || !simple.IsVisibleInTree())
            return 0f;
        if (simple.UseParentMaterial || simple.Material != null)
            return -1f;
        color = simple.Color * simple.SelfModulate;
        float alpha = color.A * simple.Modulate.A * transition.Modulate.A;
        if (alpha > 0f) flags |= Simple;
        if (alpha >= 1f && CoversBlack(simple, color)) flags |= SimpleBlack;
        return Math.Clamp(alpha, 0f, 1f);
    }

    private static bool CoversBlack(Control rect, Color color)
    {
        for (Node node = rect; node != null; node = node.GetParent())
            if (node is CanvasItem item)
                color *= item.Modulate;
        if (color.A < 1f || color.R != 0f || color.G != 0f || color.B != 0f)
            return false;
        var viewport = rect.GetViewportRect();
        var transform = rect.GetGlobalTransformWithCanvas();
        return viewport.HasArea() && transform.X.Y == 0f && transform.Y.X == 0f &&
               (transform * new Rect2(Vector2.Zero, rect.Size)).Encloses(viewport);
    }
}
