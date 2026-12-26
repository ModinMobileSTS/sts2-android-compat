using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.Dread;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace MegaCrit.Sts2.Core.Nodes.Vfx
{
    public partial class NDoomOverlayVfx : BackBufferCopy { }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.Dread
{
    public partial class NDreadScreen : Control
    {
        public ShaderMaterial Cached;
        public override void _Ready() => Cached = (ShaderMaterial)GetNode<ColorRect>("%GrayScaler").Material;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect
{
    public partial class NMultiplayerLoadGameScreen : Control
    {
        public ColorRect Scaler;
        public override void _Ready() => Scaler = GetNode<ColorRect>("%GrayScaler");
    }
}

public partial class Main
{
    private async Task CheckPowerScreens(NGame game)
    {
        var doom = PowerSource("shaders/doom_overlay.gdshader");
        var gray = PowerSource("shaders/grayscale.gdshader");
        if (doom == null && gray == null) return;
        var view = new SubViewport
        {
            Size = new Vector2I(64, 64), World2D = new World2D(), Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        game.AddChild(view);
        try
        {
            if (doom != null) await CheckDoom(view, doom);
            if (gray != null)
            {
                await CheckGrade(view, gray, new NDreadScreen());
                await CheckGrade(view, gray, new NMultiplayerLoadGameScreen());
            }
        }
        finally { view.Free(); }
    }

    private async Task CheckDoom(SubViewport view, Shader shader)
    {
        const string scene = PowerVfx + "doom_overlay_vfx.tscn";
        using var parent = new ShaderMaterial { Shader = shader };
        using var tint = new ShaderMaterial { Shader = shader };
        parent.TakeOverPath(scene + "::ShaderMaterial_rlaly");
        tint.TakeOverPath(scene + "::ShaderMaterial_4op8m");
        tint.SetShaderParameter("s", 0.7f);
        tint.SetShaderParameter("v", 0.75f);
        tint.SetShaderParameter("gradient_color", new Color(0.2f, 0, 0.15f));
        var room = new NCombatRoom { SceneFilePath = PowerRoom };
        var host = new Control { Name = "CombatVfxContainer" };
        room.AddChild(new ColorRect { Color = Colors.Green, Size = view.Size });
        room.AddChild(host);
        host.Owner = room;
        view.AddChild(room);
        try
        {
            using var other = new ShaderMaterial { Shader = new Shader { Code = "shader_type canvas_item;" } };
            var mixed = AddDoom(other, out var mixedRect);
            Require(mixed.CopyMode == BackBufferCopy.CopyModeEnum.Rect && mixed.Material == parent && mixedRect.Material == other,
                "An unknown Doom child must retain both original materials and the copy.");
            mixed.Free();
            var doom = AddDoom(tint, out var rect);
            Require((doom.CopyMode == BackBufferCopy.CopyModeEnum.Disabled) == ExpectPowerSaving &&
                (doom.Material != parent) == ExpectPowerSaving && (rect.Material != tint) == ExpectPowerSaving &&
                parent.Shader == shader && tint.Shader == shader, "Doom must swap both materials and copy together without editing shared materials.");
            if (!ExpectPowerSaving) return;
            doom.Modulate = Colors.Transparent;
            await RenderWarmupFrame();
            using (var image = view.GetTexture().GetImage())
                Require(image.GetPixel(32, 60).IsEqualApprox(Colors.Green), "Doom at zero parent alpha must not affect combat.");
            doom.Modulate = Colors.White;
            await RenderWarmupFrame();
            using var frame = view.GetTexture().GetImage();
            var top = frame.GetPixel(32, 4);
            var bottom = frame.GetPixel(32, 60);
            Require(top.G > 0.45f && top.G < 0.8f && bottom.R > top.R + 0.04f && bottom.B > top.B + 0.03f,
                "Doom must dim the scene without obscuring it and tint the lower edge.");
        }
        finally { room.Free(); }

        NDoomOverlayVfx AddDoom(ShaderMaterial material, out ColorRect rect)
        {
            var overlay = new NDoomOverlayVfx { SceneFilePath = scene, Material = parent, Rect = default };
            rect = new ColorRect { Name = "Rect", Size = view.Size, Material = material };
            overlay.AddChild(rect);
            rect.Owner = overlay;
            host.AddChild(overlay);
            return overlay;
        }
    }

    private async Task CheckGrade(SubViewport view, Shader shader, Control screen)
    {
        screen.SceneFilePath = screen is NDreadScreen ? "res://scenes/screens/dread/dread_screen.tscn" :
            "res://scenes/screens/multiplayer_load_game_screen.tscn";
        using var source = new ShaderMaterial { Shader = shader };
        source.TakeOverPath(screen.SceneFilePath + (screen is NDreadScreen ? "::ShaderMaterial_7o1i2" : "::ShaderMaterial_4y4d6"));
        source.SetShaderParameter("brightness", 0.7f);
        var host = new SubViewportContainer { Name = "SubViewportContainer", Size = view.Size, Stretch = true };
        var inner = new SubViewport { Name = "SubViewport", Size = view.Size, Disable3D = true };
        var animated = new Control { Name = "AnimatedBg" };
        var rotating = new Control { Name = "BigRotatingContainer" };
        var gray = new ColorRect { Name = "GrayScaler", Material = source, Size = view.Size, UniqueNameInOwner = true };
        Add(screen, host);
        Add(host, inner);
        Add(inner, new TextureRect { Name = "StaticBg" });
        Add(inner, animated);
        Add(inner, rotating);
        Add(inner, gray);
        Add(screen, new ColorRect { Size = new Vector2(10, 10), Color = Colors.Blue });
        view.AddChild(screen);
        try
        {
            var material = screen is NDreadScreen dread ? dread.Cached : (ShaderMaterial)((NMultiplayerLoadGameScreen)screen).Scaler.Material;
            Require((material != source) == ExpectPowerSaving && (gray.VisibilityLayer == 0) == ExpectPowerSaving &&
                host.Material == (ExpectPowerSaving ? material : null), "Grading must use the script's actual cached target before Ready.");
            if (!ExpectPowerSaving) return;
            animated.AddChild(new ColorRect { SceneFilePath = "res://scenes/screens/char_select/char_select_bg_defect.tscn", Size = view.Size, Color = Colors.Red });
            rotating.AddChild(new ColorRect { Size = new Vector2(32, 64), Color = Colors.Green });
            material.SetShaderParameter("contrast", 1.25f);
            material.SetShaderParameter("brightness", 0.8f);
            await RenderWarmupFrame();
            using (var image = view.GetTexture().GetImage())
            {
                var left = image.GetPixel(16, 32);
                var right = image.GetPixel(48, 32);
                Require(Mathf.Abs(left.R - 0.6152f) < 0.015f && Mathf.Abs(right.B - 0.1126f) < 0.015f &&
                    image.GetPixel(4, 4).IsEqualApprox(Colors.Blue), "Grade all viewport content before menu chrome, using contrast before brightness.");
            }
            gray.Visible = false;
            await RenderWarmupFrame();
            using (var image = view.GetTexture().GetImage())
                Require(host.Material == null && image.GetPixel(48, 32).IsEqualApprox(Colors.Red), "Normal multiplayer saves must stay in color.");
            gray.Visible = true;
            Require(host.Material == material && source.GetShaderParameter("brightness").AsSingle() == 0.7f && source.Shader == shader,
                "Showing Dread again must reuse its grade without writing to other screens.");
            inner.AddChild(new ColorRect { Size = view.Size, Color = Colors.Blue });
            Require(host.Material == null && gray.VisibilityLayer == 1 && material == gray.Material && material.Shader == shader &&
                material.GetShaderParameter("contrast").AsSingle() == 1.25f, "Later viewport content must restore the original grading boundary and live parameters.");
        }
        finally { screen.Free(); }

        void Add(Node parent, Node child)
        {
            parent.AddChild(child);
            child.Owner = screen;
        }
    }
}
