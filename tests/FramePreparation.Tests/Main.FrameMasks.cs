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
        var fade = new ColorRect { Size = viewport.Size, Material = material, Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Stop };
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
            Require(!RunEntryCollection.Opaque(fade, true), "A partial fade cannot admit a scene GC.");
            material.SetShaderParameter("threshold", 1f);
            await RenderWarmupFrame();
            using var pixels = viewport.GetTexture().GetImage();
            Require(pixels.GetPixel(32, 32).IsEqualApprox(Colors.Black) &&
                FrameMask.Read(fade, false, out progress, out _) == 3 && progress == 1000,
                "The last black draw must remain covered even after InTransition clears.");
            Require(RunEntryCollection.Opaque(fade, true) && !RunEntryCollection.Opaque(fade, false),
                "GC must finish inside the transition, not in a leftover black frame.");
            fade.MouseFilter = Control.MouseFilterEnum.Ignore;
            Require(!RunEntryCollection.Opaque(fade, true), "An unlocked screen cannot host a scene GC.");
            fade.MouseFilter = Control.MouseFilterEnum.Stop;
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
            Require(RunEntryCollection.Opaque(fade, true), "Room GC missed the independent black backdrop.");
            simple.Modulate = Colors.Transparent;
            gradient.Visible = true;
            Require(FrameMask.Read(fade, false, out _, out _) == 2, "An intersecting sweep is a transition.");
            gradient.Visible = false;
            await CheckCharacterMask(viewport, fade, simple);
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

    private async Task CheckCharacterMask(SubViewport viewport, ColorRect fade, ColorRect simple)
    {
        const string path = "res://materials/transitions/fool_transition_mat.tres::Shader_spnx5";
        using var other = new Shader { Code = "shader_type canvas_item; uniform float threshold; void fragment() { COLOR.a = 1.0 - threshold; }" };
        other.TakeOverPath(path);
        using var replacement = new ShaderMaterial { Shader = other };
        replacement.SetShaderParameter("threshold", 0f);
        fade.Material = replacement;
        Require(FrameMask.Read(fade, false, out var progress, out _) == 0 && progress == -1,
            "A matching subresource path and threshold alone cannot prove transparency.");

        // Optional local reference: read just the inline shader, not game textures or scripts.
        var file = System.Environment.GetEnvironmentVariable("STS2_FRAME_TRANSITION_MATERIAL");
        if (string.IsNullOrEmpty(file)) return;
        string code = System.IO.File.ReadAllText(file).Split("code = \"")[1].Split('"')[0];
        using var shader = new Shader { Code = code };
        shader.TakeOverPath(path);
        using var material = new ShaderMaterial { Shader = shader };
        fade.Material = material;
        material.SetShaderParameter("threshold", 1f);
        await RenderWarmupFrame();
        using var black = viewport.GetTexture().GetImage();
        Require(black.GetPixel(32, 32).IsEqualApprox(Colors.Black) &&
            FrameMask.Read(fade, true, out progress, out var flags) == 3 && progress == 1000 &&
            (flags & FrameMaskPolicy.CharacterTransition) != 0, "Character fade-out must cover the viewport.");
        material.SetShaderParameter("threshold", 0.5f);
        Require(FrameMask.Read(fade, true, out progress, out _) == 2 && progress == 500,
            "A character wipe in progress cannot prove full coverage.");
        material.SetShaderParameter("threshold", 0f);
        simple.Modulate = Colors.Black;
        Require(FrameMask.Read(fade, true, out _, out _) == 3, "Room backdrop still covers the reset shader.");
        simple.Modulate = Colors.Transparent;
        await RenderWarmupFrame();
        using var clear = viewport.GetTexture().GetImage();
        Require(clear.GetPixel(32, 32).A == 0f && FrameMask.Read(fade, false, out progress, out _) == 1 && progress == 0,
            "RoomFadeIn must reveal gameplay without changing the character material.");
        GD.Print("PASS: character transition retained through room fade-in.");
    }
}
