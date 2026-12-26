using System.IO;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using STS2Mobile.Android;
using STS2Mobile.Patches;
using RS = Godot.RenderingServer;

public partial class Main
{
    private async Task CheckPowerWorldLayers(Harmony harmony, NGame game)
    {
        const string directory = "res://scenes/backgrounds/underdocks/";
        const string layers = directory + "layers/underdocks_bg_";
        const string art = "res://images/rooms/underdocks/underdocks_";
        bool saving = ExpectPowerSaving;
        bool compatibility = AndroidSettingsBridge.Enabled;
        var view = new SubViewport { Size = new Vector2I(160, 96), Disable3D = true, GuiSnapControlsToPixels = false,
            World2D = new World2D(), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        view.AddChild(new ColorRect { Size = new Vector2(240, 144), Color = Colors.Black });
        int Objects() => view.GetRenderInfo(Viewport.RenderInfoType.Canvas, Viewport.RenderInfo.ObjectsInFrame);
        int captures = 0;
        void Observe()
        {
            var pass = PowerWorldLayers.Target;
            if (pass.IsValid && RS.ViewportGetUpdateMode(pass) == RS.ViewportUpdateMode.Once) ++captures;
        }
        try
        {
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            // Verify both original scenes before instantiating. 01_b has two
            // lights with a stock GDScript that randomizes their preprocess.
            if (HasPowerPack)
            {
                const string path = layers + "00_a.tscn", second = layers + "01_b.tscn";
                const string light = PowerSavingBackgrounds.LightScript;
                Require(Godot.FileAccess.GetSha256(path) == "e5318fbfbae263a6b1d8d9695edba5833975ce4bb1467ae7c633c7ed61e10a3a" &&
                    Godot.FileAccess.GetSha256(second) == "84c032f7fba2b2a4794395fdaae3815a615e566dc5cfd27c041b17f0669e2dd1" &&
                    Godot.FileAccess.GetSha256(light + ".remap") == "17818320194b90d20c5ed9366f6840e58bb6babf0747f65e163393fdf52ceb05" &&
                    Godot.FileAccess.GetSha256(light + "c") == "fa42e7172a9e0cd34982244c20b609d2e86bb7e2cb1a6115fe98ce48e40e7e52",
                    "Unrecognized original Underdocks light script or scene.");
                var water = ResourceLoader.Load<PackedScene>(path).Instantiate<TextureRect>();
                var distant = ResourceLoader.Load<PackedScene>(second).Instantiate<TextureRect>();
                var stock = Room(water, distant, out _);
                stock.Position = new Vector2(80, 48);
                stock.Scale = new Vector2(0.075f, 0.075f);
                stock.GetChild<Control>(0).Position = new Vector2(-279, -533);
                var original = water.Material;
                PowerSavingBackgrounds.Reduce(stock);
                PowerWorldLayers.Observe(stock);
                view.AddChild(stock);
                await RenderWarmupFrame();
                Require(PowerWorldLayers.Target.IsValid == saving && (water.Material != original) == saving &&
                    (!saving || RS.ViewportGetRenderInfo(PowerWorldLayers.Target, RS.ViewportRenderInfoType.Canvas,
                        RS.ViewportRenderInfo.ObjectsInFrame) >= 2),
                    "Original Underdocks water did not enter the distant pass.");
                using var pixels = view.GetTexture().GetImage();
                Require(pixels.GetPixel(22, 36) != Colors.Black && water.GetChild<GpuParticles2D>(2).Emitting,
                    "Original water or particles disappeared.");
                stock.Free();
            }

            using var reader = new StreamReader(typeof(Main).Assembly.GetManifestResourceStream("power_water_reflection.gdshader"));
            using var program = new Shader { Code = reader.ReadToEnd() };
            program.TakeOverPath(PowerFolder + "power_water_reflection.gdshader");
            using var sky = Tile(art + "00.png", Colors.Blue);
            using var skyline = Tile(art + "01_b.png", new Color(0, 1, 0, 0.5f));
            using var smoke = Tile("res://images/vfx/shared_use/smoke_vfx.png", Colors.Red);
            using var fog = Tile("res://images/vfx/fog_sheet_1.png", Colors.Transparent);
            using var stars = Tile("res://images/vfx/dot.png", Colors.Transparent);
            using var surface = new ShaderMaterial { Shader = program };
            surface.SetShaderParameter("mask", sky);
            using var field = new NoiseTexture2D { Width = 50, Height = 50, Seamless = true, Noise = new FastNoiseLite() };
            surface.SetShaderParameter("noise", field);
            var room = Scene(out var waterPlane, out var wall, out var character);
            // The fixture MVID cannot opt itself in via the factory.
            PowerSavingBackgrounds.Reduce(room);
            view.AddChild(room);
            await RenderWarmupFrame();
            await RenderWarmupFrame();
            int live = Objects();
            Require(!PowerWorldLayers.Target.IsValid, "Unknown game version enabled the world pass.");
            using var originalPixels = view.GetTexture().GetImage();
            Color mixed = originalPixels.GetPixel(88, 48);
            Require(mixed.B > 0.45f && mixed.G > 0.45f, "Missing original transparent skyline.");
            Pixel(12, 48, Colors.Blue, "untouched water");
            ModManager.Modded = true;
            PowerWorldLayers.Observe(room);
            ModManager.Modded = false;
            Require(!PowerWorldLayers.Target.IsValid, "Modded session acquired a world pass.");
            PowerWorldLayers.Observe(room);
            RS.FramePreDraw += Observe;
            await RenderWarmupFrame();
            var target = PowerWorldLayers.Target;
            Require(target.IsValid == saving && captures == (saving ? 1 : 0) && (!saving || Objects() < live),
                $"Water, fog and skyline were not grouped: live={live}, now={Objects()}, captures={captures}.");
            if (saving)
            {
                using var reduced = RS.Texture2DGet(RS.ViewportGetTexture(target));
                Require(reduced.GetSize() == new Vector2I(120, 72), "Expected 75% of the actual render target.");
            }
            Pixel(12, 48, Colors.Blue, "water before skyline");
            Pixel(16, 20, Colors.Red, "live particles in the water pass");
            Pixel(88, 48, mixed, "skyline after water");
            Pixel(67, 23, Colors.Yellow, "one-pixel foreground");
            Pixel(68, 23, mixed, "no foreground filtering");
            int before = captures;
            // A second submission of the same simulation step must still see
            // the live front canvas, without another background submission.
            character.Position += new Vector2(8, 0);
            RS.ForceDraw(false);
            Pixel(75, 23, Colors.Yellow, "foreground moved on a cache hit");
            Pixel(67, 23, mixed, "old foreground position");
            Require(captures == before && character.IsVisibleInTree() && waterPlane.GetParent() == room.GetChild(0) &&
                waterPlane.IsVisibleInTree() && waterPlane.Material == surface && wall.Texture == skyline,
                "Replayed the water pass twice, reparented or modified the original artwork.");
            using (var paused = new NCombatRoom { Background = room })
            {
                var previous = NCombatRoom.Instance;
                try
                {
                    NCombatRoom.Instance = paused;
                    paused.SetMeta("_sts2_combat_snapshot", true);
                    waterPlane.GetChild<CpuParticles2D>(0).Position = new Vector2(32, 20);
                    await ToSignal(GetTree().CreateTimer(0.06), SceneTreeTimer.SignalName.Timeout);
                    await RenderWarmupFrame();
                    Require(captures == before, "A paused combat snapshot still submitted the water pass.");
                    if (saving) Pixel(16, 20, Colors.Red, "cached mist under overlay");
                    paused.RemoveMeta("_sts2_combat_snapshot");
                }
                finally { NCombatRoom.Instance = previous; }
            }
            await RenderWarmupFrame();
            Require(!saving || captures > before, "Animated water did not resume with the live room.");
            Pixel(16, 20, Colors.Blue, "old mist position after background refresh");
            Pixel(32, 20, Colors.Red, "moving mist after background refresh");
            wall.Position += new Vector2(16, 0);
            await RenderWarmupFrame();
            Pixel(46, 48, Colors.Blue, "skyline transform");
            view.CanvasTransform = Transform2D.Identity.Translated(new Vector2(12, 0));
            view.Size = new Vector2I(208, 120);
            await RenderWarmupFrame();
            Pixel(64, 48, Colors.Blue, "camera motion");
            Pixel(200, 110, mixed, "resize");
            room.Visible = false;
            await RenderWarmupFrame();
            Pixel(100, 48, Colors.Black, "hidden background");
            room.Visible = true;
            await RenderWarmupFrame();
            Pixel(100, 48, mixed, "unhidden background");
            room.Modulate = new Color(1, 1, 1, 0.25f);
            await RenderWarmupFrame();
            Require(Objects() == live, "Per-plane fade must use original canvas commands.");
            room.Modulate = Colors.White;
            await RenderWarmupFrame();
            Pixel(100, 48, mixed, "end of fade");
            view.RemoveChild(room);
            Require(!PowerWorldLayers.Target.IsValid, "World pass survived tree exit.");
            view.AddChild(room);
            await RenderWarmupFrame();
            Require(PowerWorldLayers.Target.IsValid == saving, "World pass failed to reacquire on re-entry.");
            Pixel(100, 48, mixed, "re-entry");
            var extra = new ColorRect { Position = new Vector2(8, 14), Size = new Vector2(8, 8), Color = Colors.Red };
            waterPlane.AddChild(extra);
            await RenderWarmupFrame();
            Require(!PowerWorldLayers.Target.IsValid && Objects() >= live, "Extra child swallowed into the world pass.");
            Pixel(22, 16, Colors.Red, "late addition");
            Pixel(100, 48, mixed, "restored skyline draw");
            room.Free();
            view.CanvasTransform = Transform2D.Identity;
            foreach (string kind in new[] { "foreign", "order", "boss", "blend", "depth", "light", "shader" })
            {
                var special = Scene(out var back, out var front, out _);
                if (kind == "boss") special.SceneFilePath = "res://scenes/backgrounds/soul_fysh_boss/soul_fysh_boss_background.tscn";
                if (kind == "order") special.MoveChild(special.GetChild(2), 1);
                if (kind == "foreign") front.SceneFilePath = "res://mods/underdocks_bg_01_b.tscn";
                PowerWorldLayers.Observe(special);
                view.AddChild(special);
                await RenderWarmupFrame();
                if (kind == "blend") front.Material = new CanvasItemMaterial();
                if (kind == "depth") back.ZIndex = 1;
                if (kind == "light") front.GetChild<CanvasItem>(2).ShowBehindParent = true;
                if (kind == "shader") program.Code = "shader_type canvas_item; void fragment(){ COLOR=vec4(1.0,0.0,0.0,1.0); }";
                await RenderWarmupFrame();
                Require(!PowerWorldLayers.Target.IsValid, "Unsafe world pass: " + kind);
                Pixel(12, 48, kind == "shader" ? Colors.Red : Colors.Blue, kind);
                if (kind == "depth") Pixel(88, 48, Colors.Blue, "original Z order");
                special.Free();
            }
            GD.Print($"PASS: Underdocks distant layers enabled={saving}, real GLES pixels, cache cadence, foreground and safe fallback.");

            Control Scene(out TextureRect water, out TextureRect wall, out ColorRect character)
            {
                water = new TextureRect { SceneFilePath = layers + "00_a.tscn", Texture = sky, Size = new Vector2(240, 144), Material = surface };
                for (int i = 0; i < 2; i++)
                    AddArt(water, water, new CpuParticles2D { Name = i == 0 ? "floorfog3" : "floorfog2", Texture = i == 0 ? smoke : fog,
                        Position = new Vector2(16, 20), Scale = new Vector2(2, 2), Amount = 1, Lifetime = 120,
                        LocalCoords = true, Gravity = Vector2.Zero, Material = new CanvasItemMaterial { ParticlesAnimation = true,
                            BlendMode = i == 0 ? CanvasItemMaterial.BlendModeEnum.Mix : CanvasItemMaterial.BlendModeEnum.Add,
                            ParticlesAnimHFrames = i == 0 ? 2 : 1, ParticlesAnimVFrames = i == 0 ? 2 : 3, ParticlesAnimLoop = false } });
                for (int i = 0; i < 2; i++)
                    AddArt(water, water, new GpuParticles2D { Name = i == 0 ? "stars" : "stars2", Texture = stars,
                        LocalCoords = true, ProcessMaterial = new ParticleProcessMaterial { ParticleFlagDisableZ = true } });
                wall = new TextureRect { SceneFilePath = layers + "01_b.tscn", Texture = skyline, Position = new Vector2(40, 0),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Size = new Vector2(200, 144) };
                for (int i = 0; i < 2; i++) AddArt(wall, wall, new CpuParticles2D { Name = "light" + (i + 6), Visible = false });
                for (int i = 0; i < 3; i++) AddArt(wall, wall, new Sprite2D { Name = "water_reflection" + (i + 6) });
                return Room(water, wall, out character);
            }
        }
        finally
        {
            ModManager.Modded = false;
            RS.FramePreDraw -= Observe;
            view.Free();
            AndroidSettingsBridge.Enabled = compatibility;
            ShaderCompatibilityPatches.RefreshSettings();
        }

        static Control Room(TextureRect water, TextureRect wall, out ColorRect character)
        {
            var root = new Control { SceneFilePath = directory + "underdocks_background.tscn" };
            var back = AddArt(root, root, new Control { Name = "Layer_00" });
            var front = AddArt(root, root, new Control { Name = "Layer_01" });
            var foreground = AddArt(root, root, new Control { Name = "Layer_02" });
            back.AddChild(water);
            front.AddChild(wall);
            character = AddArt(root, foreground, new ColorRect { Position = new Vector2(67, 20), Size = new Vector2(1, 8), Color = Colors.Yellow });
            return root;
        }

        void Pixel(int x, int y, Color expected, string reason)
        {
            using var image = view.GetTexture().GetImage();
            var actual = image.GetPixel(x, y);
            Require(Mathf.Abs(actual.R - expected.R) < 0.01 && Mathf.Abs(actual.G - expected.G) < 0.01 &&
                Mathf.Abs(actual.B - expected.B) < 0.01, $"{reason} at {x},{y}: expected {expected}, got {actual}.");
        }

        static ImageTexture Tile(string path, Color color)
        {
            using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
            image.Fill(color);
            var tile = ImageTexture.CreateFromImage(image);
            tile.TakeOverPath(path);
            return tile;
        }
    }
}
