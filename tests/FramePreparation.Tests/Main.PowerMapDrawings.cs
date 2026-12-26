using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using STS2Mobile.Patches;
using RS = Godot.RenderingServer;
using Update = Godot.SubViewport.UpdateMode;

namespace MegaCrit.Sts2.Core.Nodes.Screens.Map
{
    public partial class NMapScreen : Control { }

    public partial class NMapDrawings : Control
    {
        private sealed class DrawingState { public SubViewport drawViewport; }

        public Task Reveal(SubViewport view) => SetVisibleLater(new DrawingState { drawViewport = view });

        [MethodImpl(MethodImplOptions.NoInlining)]
        private async Task SetVisibleLater(DrawingState state)
        {
            var image = state.drawViewport.GetParent().GetNode<TextureRect>("DrawViewportTextureRect");
            image.Hide();
            state.drawViewport.RenderTargetUpdateMode = Update.Always;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            image.Show();
            state.drawViewport.RenderTargetUpdateMode = Update.WhenVisible;
        }
    }
}

public partial class Main
{
    private static PackedScene DrawingScene()
    {
        var root = new Control { Name = "MapDrawing" };
        var image = new TextureRect
        {
            Name = "DrawViewportTextureRect", Size = new Vector2(240, 405), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.PremultAlpha },
            Texture = new ViewportTexture { ViewportPath = "DrawViewport" }
        };
        var view = new SubViewport
        {
            Name = "DrawViewport", Size = new Vector2I(960, 1620), Disable3D = true, TransparentBg = true
        };
        root.AddChild(image);
        root.AddChild(view);
        image.Owner = view.Owner = root;
        var scene = new PackedScene();
        Require(scene.Pack(root) == Error.Ok, "Cannot pack a scene-local map drawing texture.");
        root.Free();
        return scene;
    }

    private async Task CheckPowerMapDrawings(Harmony harmony, NGame game)
    {
        const string directory = "res://scenes/screens/map/";
        // The fixture MVID must not be admitted as a game. Exercise the same
        // Harmony boundary as the supported builds, including its asynchronous tail.
        var target = AccessTools.DeclaredMethod(typeof(NMapDrawings), "SetVisibleLater");
        Require(Harmony.GetPatchInfo(target)?.Owners.Count is not > 0, "Map drawing hook accepted an unknown game build.");
        AccessTools.Method(typeof(PowerMapDrawings), "Install").Invoke(null, [harmony]);
        var screen = new NMapScreen { SceneFilePath = directory + "map_screen.tscn" };
        var map = new Control { Name = "TheMap" };
        var host = new NMapDrawings { Name = "Drawings" };
        screen.AddChild(map);
        map.AddChild(host);
        host.Owner = map.Owner = screen;
        game.AddChild(screen);
        using var scene = DrawingScene();
        using var pen = HasPowerPack ? Brush(false) : null;
        using var eraser = HasPowerPack ? Brush(true) : null;
        bool saving = ExpectPowerSaving && HasPowerPack;
        try
        {
            var local = Player();
            await Reveal(local, saving, "empty surface");
            ModManager.Modded = true;
            var mod = Player();
            await Reveal(mod, false, "ordinary MOD");
            mod.GetParent().Free();
            ModManager.Modded = false;
            var special = Player();
            special.GetParent().GetNode<TextureRect>("DrawViewportTextureRect").Material = new CanvasItemMaterial();
            await Reveal(special, false, "unknown blend");
            special.GetParent().Free();
            if (!HasPowerPack) return;

            var trail = ResourceLoader.Load<CompressedTexture2D>("res://images/packed/vfx/trail2.png");
            var rubber = ResourceLoader.Load<CompressedTexture2D>("res://images/packed/vfx/trail3.png");
            Require(trail != null && rubber != null, "Missing original map stroke textures.");
            var remote = Player();
            var saved = Stroke(remote, 80);
            await Reveal(remote, saving, "loaded player");
            Pixel(remote, 64, 80, true, "saved line");
            var ink = Stroke(local, 40);
            await RenderWarmupFrame();
            Pixel(local, 64, 40, true, "new line");
            Pixel(local, 160, 40, false, "before drag");
            ink.AddPoint(new Vector2(192, 40));
            await RenderWarmupFrame();
            Pixel(local, 160, 40, true, "continued line");
            var erase = Stroke(local, 40, true);
            await RenderWarmupFrame();
            Pixel(local, 64, 40, false, "subtractive eraser");
            Pixel(local, 160, 40, true, "beyond eraser");
            local.MoveChild(erase, 0);
            await RenderWarmupFrame();
            Pixel(local, 64, 40, true, "stroke order");
            erase.Free();
            ink.Hide();
            await RenderWarmupFrame();
            Pixel(local, 64, 40, false, "hidden stroke");
            ink.Show();
            await RenderWarmupFrame();
            Pixel(local, 64, 40, true, "shown stroke");
            ink.QueueFree();
            await RenderWarmupFrame();
            Pixel(local, 64, 40, false, "queued clear");
            Pixel(remote, 64, 80, true, "other player's drawing survived clear");

            var remoteRoot = remote.GetParent<Control>();
            remoteRoot.Hide();
            saved.AddPoint(new Vector2(192, 80));
            await RenderWarmupFrame();
            remoteRoot.Show();
            await RenderWarmupFrame();
            Pixel(remote, 160, 80, true, "hidden remote edit");
            host.RemoveChild(remoteRoot);
            Require(remote.RenderTargetUpdateMode == Update.WhenVisible, "Leaving the map retained an owned update mode.");
            saved.ClearPoints();
            host.AddChild(remoteRoot);
            await RenderWarmupFrame();
            Pixel(remote, 160, 80, false, "edits while detached");
            saved.Points = [new Vector2(32, 80), new Vector2(96, 80)];
            await RenderWarmupFrame();
            Pixel(remote, 64, 80, true, "stroke after reentry");
            Idle(remote, saving, "reentered player");
            Idle(local, saving, "cleared player");
            saved.Material = new CanvasItemMaterial();
            Idle(remote, false, "live material replacement");
            var custom = new Line2D { SceneFilePath = directory + "map_line_draw.tscn", Material = pen, Texture = trail };
            using var script = new GDScript { SourceCode = "extends Line2D\nfunc _process(delta):\n    rotation += delta\n" };
            Require(script.Reload() == Error.Ok, "Cannot compile custom drawing script.");
            custom.SetScript(script);
            local.AddChild(custom);
            Idle(local, false, "scripted stroke");

            var modified = Player();
            await Reveal(modified, saving, "new player");
            var code = pen.Shader.Code;
            try
            {
                pen.Shader.Code = code + "\n// modified body";
                Stroke(modified, 120);
                Idle(modified, false, "same shader path with modified code");
            }
            finally { pen.Shader.Code = code; }
            GD.Print($"PASS: map ink enabled={saving}; GLES draw, drag, erase, order, clear, saved/remote strokes, reentry and fallback.");

            Line2D Stroke(SubViewport player, int y, bool clearing = false)
            {
                var line = new Line2D
                {
                    SceneFilePath = directory + (clearing ? "map_line_erase.tscn" : "map_line_draw.tscn"),
                    Width = clearing ? 12 : 4, TextureMode = Line2D.LineTextureMode.Tile,
                    Material = clearing ? eraser : pen, Texture = clearing ? rubber : trail
                };
                player.AddChild(line);
                line.AddPoint(new Vector2(32, y));
                line.AddPoint(new Vector2(96, y));
                return line;
            }
        }
        finally
        {
            ModManager.Modded = false;
            screen.Free();
        }

        SubViewport Player()
        {
            var root = scene.Instantiate<Control>();
            root.SceneFilePath = directory + "map_drawing.tscn";
            host.AddChild(root);
            return root.GetNode<SubViewport>("DrawViewport");
        }

        async Task Reveal(SubViewport view, bool expected, string step)
        {
            var task = host.Reveal(view);
            Require(view.RenderTargetUpdateMode == Update.Always, "Interrupted original drawing initialization: " + step);
            await task;
            await RenderWarmupFrame();
            await RenderWarmupFrame();
            Idle(view, expected, step);
        }

        static void Idle(SubViewport view, bool expected, string step)
        {
            var mode = RS.ViewportGetUpdateMode(view.GetViewportRid());
            Require(mode == (expected ? RS.ViewportUpdateMode.Disabled : RS.ViewportUpdateMode.WhenVisible),
                $"Wrong map update mode after {step}: expected cached={expected}, actual={mode}.");
        }

        static void Pixel(SubViewport view, int x, int y, bool drawn, string step)
        {
            using var pixels = view.GetTexture().GetImage();
            float alpha = pixels.GetPixel(x, y).A;
            Require(drawn ? alpha > 0.8f : alpha < 0.05f, $"Wrong ink after {step}: ({x},{y}) alpha={alpha}.");
        }

        static ShaderMaterial Brush(bool clear)
        {
            string name = clear ? "line_erase" : "line_draw";
            var material = new ShaderMaterial { Shader = PowerSource($"shaders/map_drawing/{name}.gdshader") };
            material.TakeOverPath(directory + $"map_{name}.tscn::ShaderMaterial_test");
            return material;
        }
    }
}
