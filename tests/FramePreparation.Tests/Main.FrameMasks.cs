using System.Threading.Tasks;
using Godot;
using STS2Mobile.Patches;

public partial class Main
{
    private async Task CheckFrameMasks(SubViewport viewport)
    {
        using var shader = new Shader
        {
            Code = "shader_type canvas_item; uniform float threshold; void fragment() { COLOR = vec4(0.0, 0.0, 0.0, threshold); }"
        };
        shader.TakeOverPath("res://shaders/fade_transition.gdshader");
        using var material = new ShaderMaterial { Shader = shader };
        var fade = new ColorRect { Size = viewport.Size, Material = material, Color = Colors.Black };
        var simple = new ColorRect { Name = "SimpleTransition", Size = fade.Size, Modulate = Colors.Transparent };
        var gradient = new Control { Name = "GradientTransition", Size = fade.Size, Visible = false };
        fade.AddChild(simple);
        fade.AddChild(gradient);
        viewport.AddChild(fade);
        try
        {
            material.SetShaderParameter("threshold", 0f);
            await RenderWarmupFrame();
            Require(FrameMask.Read(fade, true, out var progress, out _) == 1 && progress == 0,
                "An input-blocking transition with a transparent draw is not a black frame.");
            material.SetShaderParameter("threshold", 0.9999f);
            Require(FrameMask.Read(fade, false, out progress, out _) == 2 && progress == 999,
                "A partial fade must not round to an opaque loading interval.");
            material.SetShaderParameter("threshold", 1f);
            await RenderWarmupFrame();
            using var pixels = viewport.GetTexture().GetImage();
            Require(pixels.GetPixel(32, 32).IsEqualApprox(Colors.Black) &&
                FrameMask.Read(fade, false, out progress, out _) == 3 && progress == 1000,
                "The last black draw must remain covered even after InTransition clears.");
            fade.Position = new Vector2(12, 0);
            Require(FrameMask.Read(fade, true, out _, out _) == 2, "A clipped rectangle cannot prove coverage.");
            fade.Position = Vector2.Zero;
            fade.Visible = false;
            Require(FrameMask.Read(fade, true, out _, out _) == 1, "A hidden shader is not a visible fade.");
            fade.Visible = true;
            material.SetShaderParameter("threshold", 0f);
            simple.Modulate = Colors.Black;
            Require(FrameMask.Read(fade, true, out _, out var flags) == 3 && (flags & FrameMaskPolicy.SimpleBlack) != 0,
                "The room backdrop can cover the screen independently of the shader.");
            simple.Modulate = Colors.Transparent;
            gradient.Visible = true;
            Require(FrameMask.Read(fade, false, out _, out _) == 2, "An intersecting sweep is a transition.");
            gradient.Visible = false;
            fade.Material = null;
            Require(FrameMask.Read(fade, true, out _, out _) == 0, "Missing material must not imply visible gameplay.");
            var loading = new Control();
            viewport.AddChild(loading);
            FrameMask.Track(loading, FrameMaskPolicy.Startup);
            Require(FrameMask.Read(null, false, out _, out _) == 4, "Startup cover is independent of NTransition.");
            loading.Free();
            Require(FrameMask.Read(null, false, out _, out _) == 0, "Startup cover must not leak across scenes.");
            GD.Print("PASS: frame recorder masks, fade edges, startup and room overlays.");
        }
        finally { fade.Free(); }
    }
}
