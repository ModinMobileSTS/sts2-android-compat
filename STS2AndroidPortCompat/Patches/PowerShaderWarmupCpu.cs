using System;
using Godot;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

// Only the two v115 hosts which generate extra canvas commands at draw time.
// The ordinary disk scan owns the borrowed materials; never load another scene.
internal static class PowerShaderWarmupCpu
{
    internal const string Card = "res://scenes/cards/card.tscn";
    internal const string Bar = "res://scenes/combat/health_bar.tscn";
    private const string Ripple = "res://shaders/card_ripple.gdshader";
    private const string Doom = "res://scenes/combat/doom_bar.gdshader";

    internal static bool Eligible(int series, string renderer) => renderer == "gl_compatibility" &&
        PowerOptimizationPolicy.StockForBuild(series == 115);

    internal static StringName Select(GodotObject engine)
    {
        if (OS.GetName() != "Android" || !Eligible(PerformanceGameBuild.Series(typeof(NGame).Assembly),
                RenderingServer.GetCurrentRenderingMethod())) return null;
        var method = new StringName("_sts2_gles_prepare_combat_v1");
        if (engine.HasMethod(method)) return method;
        method.Dispose();
        return null;
    }

    internal static bool KnownShader(string scene, Shader shader)
    {
        if (shader == null || shader.GetMode() != Shader.Mode.CanvasItem) return false;
        using var script = shader.GetScript();
        if (script.VariantType != Variant.Type.Nil) return false;
        string code = shader.Code;
        if (string.IsNullOrEmpty(code)) return false;
        string digest = ShaderCodeHash.Compute(code.Contains('\r') ? code.ReplaceLineEndings("\n") : code);
        return scene switch
        {
            Card => digest == "8B380489C447E1E1BA2FE640E6C837ECB3FBBAC03B4BBE0577862E84B97D5869",
            Bar => digest == "D12EAF52AA66103624966F22C6BC00EC1AC98091080A280657CD1E2A63544781",
            _ => false
        };
    }

    internal static bool Match(string scene, ShaderMaterial anchor, Func<string, int> owner)
    {
        if (!PowerOptimizationPolicy.StockOnly || anchor.NextPass != null || !KnownShader(scene, anchor.Shader)) return false;
        using var script = anchor.GetScript();
        if (script.VariantType != Variant.Type.Nil) return false;
        // A private scan can return anonymous resources. Never accept an
        // explicitly different origin even if its current body is identical.
        string path = scene == Card ? Ripple : Doom;
        string source = anchor.Shader.ResourcePath;
        if (source.Length != 0 && source != path || owner(scene) != 1 || owner(path) != 1) return false;
        return FileAccess.FileExists(scene) && FileAccess.GetSha256(scene) == (scene == Card
            ? "381dbf1764374be0fa2f9b65c445783100352155167d5062620d123efcdc5659"
            : "e40a04b24a15ff3d8ca3c80bc3df6fe2a1087828ee1dd516905599b0db3d2848");
    }
}
