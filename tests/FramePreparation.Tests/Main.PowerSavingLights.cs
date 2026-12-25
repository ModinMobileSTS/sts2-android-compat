using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using STS2Mobile.Patches;

public partial class Main
{
    private async Task CheckPowerSavingLights(NGame game)
    {
        const string dock = "res://scenes/backgrounds/underdocks/layers/underdocks_bg_";
        const string quay = dock + "01_a.tscn", pier = dock + "04_a.tscn", mixed = dock + "03_a.tscn";
        const string boss = "res://scenes/backgrounds/lagavulin_matriarch_boss/layers/lagavulin_matriarch_boss_bg_01_a.tscn";
        bool saving = ExpectPowerSaving;
        using var glow = SpineShader("dock_glow_compat");
        using var original = SpineShader("stepped_fire_add_compat");
        original.TakeOverPath("res://shaders/vfx/vfx_stepped_shader_fire_add.tres");
        using var light = RenderWarmupWhiteTexture();
        light.TakeOverPath("res://images/vfx/light.png");
        using var noise = RenderWarmupWhiteTexture();
        noise.TakeOverPath("res://images/vfx/water_texture.png");
        using var image = Image.CreateEmpty(24, 24, false, Image.Format.Rgba8);
        image.Fill(new Color(0, 0, 0, 0));
        ImageTexture Art(string path, Color color)
        {
            image.FillRect(new Rect2I(0, 0, 12, 24), color);
            var art = ImageTexture.CreateFromImage(image);
            art.TakeOverPath(path);
            return art;
        }
        using var wall = Art("res://images/rooms/underdocks/underdocks_01_a.png", Colors.Blue);
        using var rocks = Art("res://images/rooms/underdocks/underdocks_03_c.png", Colors.Blue);
        using var pole = Art("res://images/vfx/shared_use/underdocks_pole_light_mask.png", Colors.White);
        using var multiply = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Mul };
        multiply.TakeOverPath(pier + "::CanvasItemMaterial_v6opx");
        using var additive = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
        ShaderMaterial Water(string path)
        {
            var source = new ShaderMaterial { Shader = original };
            source.TakeOverPath(path);
            source.SetShaderParameter("Noise1Texture", noise);
            source.SetShaderParameter("Noise2Texture", noise);
            source.SetShaderParameter("NoiseMask", light);
            source.SetShaderParameter("Noise1Panning", new Vector2(0.1f, 0.1f));
            source.SetShaderParameter("Noise1Scaling", Vector2.One);
            source.SetShaderParameter("Noise2Panning", new Vector2(-0.1f, -0.05f));
            source.SetShaderParameter("Noise2Scaling", Vector2.One);
            source.SetShaderParameter("OuterColor", Colors.Green);
            source.SetShaderParameter("InnerColor", Colors.Black);
            return source;
        }
        using var green = Water(pier + "::ShaderMaterial_dmh6e");
        using var reflections = Water(quay + "::ShaderMaterial_1ww7s");
        using var rockLights = Water(mixed + "::ShaderMaterial_o5abu");
        using var bossLights = Water(boss + "::ShaderMaterial_1ww7s");
        using var foreign = Water("res://mods/Example/water.tres");
        var viewport = new SubViewport { Size = new Vector2I(152, 64), World2D = new World2D(), Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(viewport);
        var room = new Control { SceneFilePath = "res://scenes/backgrounds/underdocks/underdocks_background.tscn" };
        TextureRect Layer(string path, int x, int y, Texture2D art = null) => AddArt(room, room,
            new TextureRect { SceneFilePath = path, Texture = art, Position = new Vector2(x, y), Size = art?.GetSize() ?? Vector2.Zero });
        TextureRect Mask(TextureRect layer, Texture2D art, ShaderMaterial source, int count, int x = 0)
        {
            var host = AddArt(layer, layer, new TextureRect { Name = x == 0 ? "TextureRect" : "TextureRect" + (x / 30 + 1), Position = new Vector2(x, 0),
                Size = art.GetSize(), Texture = art, Material = art == pole ? multiply : null,
                ClipChildren = CanvasItem.ClipChildrenMode.AndDraw });
            for (int i = 0; i < count; i++)
                AddArt(layer, host, new Sprite2D { Name = "water_reflection" + (i == 4 ? 3 : 4 + i), Texture = light,
                    Position = art.GetSize() / 2, Scale = Vector2.One * 2, Material = source });
            return host;
        }
        try
        {
            var poles = Layer(pier, 0, 0);
            for (int i = 0; i < 5; ++i) Mask(poles, pole, green, 1, 30 * i);
            var arch = Mask(Layer(quay, 0, 32, wall), wall, reflections, 4);
            var extra = Mask(Layer(pier, 30, 32), pole, green, 1);
            extra.AddChild(new Node()); // Runtime addition: the whole mask must opt out.
            var altered = Mask(Layer(quay, 60, 32, wall), wall, reflections, 4);
            altered.GetChild<Sprite2D>(3).Material = foreign;
            var special = Mask(Layer(boss, 90, 32, wall), wall, bossLights, 4);
            var cave = Layer(mixed, 120, 32);
            var lights = Mask(cave, rocks, rockLights, 5);
            for (int i = 0; i < 5; ++i)
                AddArt(cave, lights, new CpuParticles2D { Name = "light" + (7 + i), Texture = light, Amount = 2,
                    Material = additive, Color = Colors.Black, LocalCoords = true, Gravity = Vector2.Zero });
            PowerSavingBackgrounds.Reduce(room);
            PowerSavingBackgrounds.Reduce(room);
            viewport.AddChild(new ColorRect { Size = viewport.Size, Color = Colors.Red });
            viewport.AddChild(room);
            await RenderWarmupFrame();

            using var pixels = viewport.GetTexture().GetImage();
            void CheckGroup(TextureRect host, int x, int y, bool reduced, bool isPole)
            {
                var center = pixels.GetPixel(x + 6, y + 12);
                var edge = pixels.GetPixel(x + 6, y + 1);
                var outside = pixels.GetPixel(x + 18, y + 12);
                var lit = isPole ? Colors.Yellow : Colors.Cyan;
                var unlit = isPole ? Colors.Red : Colors.Blue;
                Require(host.ClipChildren == (reduced ? CanvasItem.ClipChildrenMode.Disabled : CanvasItem.ClipChildrenMode.AndDraw) &&
                    (host.Material is ShaderMaterial m && m.Shader == glow) == reduced &&
                    center.IsEqualApprox(lit) && edge.IsEqualApprox(reduced ? unlit : lit) && outside.IsEqualApprox(Colors.Red),
                    $"Incorrect dock mask at ({x},{y}): center={center}, edge={edge}, outside={outside}, clip={host.ClipChildren}.");
                for (int i = 0; i < host.GetChildCount(); i++)
                    if (host.GetChild(i) is Sprite2D sprite)
                        Require(sprite.Visible && (sprite.VisibilityLayer == 0) == reduced, "A reflection leaked or a mixed-use mask was partially culled.");
            }
            for (int i = 0; i < 5; ++i) CheckGroup(poles.GetChild<TextureRect>(i), 30 * i, 0, saving, true);
            CheckGroup(arch, 0, 32, saving, false);
            CheckGroup(extra, 30, 32, false, true);
            CheckGroup(altered, 60, 32, false, false);
            CheckGroup(special, 90, 32, false, false);
            Require(lights.ClipChildren == CanvasItem.ClipChildrenMode.AndDraw && lights.GetChild<CpuParticles2D>(5).Emitting &&
                lights.GetChild<CpuParticles2D>(5).Material == additive && pixels.GetPixel(126, 44).IsEqualApprox(Colors.Cyan) &&
                pixels.GetPixel(126, 33).IsEqualApprox(saving ? Colors.Blue : Colors.Cyan) && pixels.GetPixel(138, 44).IsEqualApprox(Colors.Red) &&
                extra.Material == multiply && multiply.BlendMode == CanvasItemMaterial.BlendModeEnum.Mul &&
                green.Shader == original && reflections.Shader == original && rockLights.Shader == original,
                "Dock optimization changed live light clipping, particle playback, stock art or a shared material.");

            using var black = Image.CreateEmpty(noise.GetWidth(), noise.GetHeight(), false, Image.Format.Rgba8);
            black.Fill(Colors.Black);
            noise.Update(black);
            await RenderWarmupFrame();
            using var dark = viewport.GetTexture().GetImage();
            Require(dark.GetPixel(6, 12).IsEqualApprox(Colors.Red) && dark.GetPixel(6, 44).IsEqualApprox(Colors.Blue) &&
                dark.GetPixel(126, 44).IsEqualApprox(Colors.Blue), "Dock highlights were frozen or displaced the original backdrop.");
            GD.Print($"PASS: power saving dock lights={saving}; five pole masks, arch, live particle masks, boss and MOD pixels.");
        }
        finally
        {
            if (!room.IsInsideTree()) room.Free();
            viewport.Free();
        }
    }
}
