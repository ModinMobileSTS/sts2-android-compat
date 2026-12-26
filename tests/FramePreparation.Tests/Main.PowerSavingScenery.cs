using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using STS2Mobile.Patches;
using RS = Godot.RenderingServer;

public partial class Main
{
    private async Task CheckPowerSavingScenery(NGame game)
    {
        const string directory = "res://scenes/backgrounds/overgrowth/";
        const string art = "res://images/rooms/overgrowth/overgrowth_";
        bool saving = ExpectPowerSaving;
        using var sky = Tile("00", new Color(0, 0, 1, 0.5f));
        using var hills = Tile("01_a", new Color(0, 1, 0, 0.5f));
        using var tree = Tile("02_b", Colors.Red);
        Texture2D foreground = tree;
        var view = new SubViewport
        {
            Size = new Vector2I(96, 64), Disable3D = true, GuiSnapControlsToPixels = false,
            World2D = new World2D(), RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        game.AddChild(view);
        view.AddChild(new ColorRect { Size = new Vector2(128, 80), Color = Colors.Black });
        int captures = 0;
        void Observe()
        {
            var rid = PowerSavingScenery.Target;
            if (rid.IsValid && RS.ViewportGetUpdateMode(rid) == RS.ViewportUpdateMode.Once) ++captures;
        }
        int Objects() => view.GetRenderInfo(Viewport.RenderInfoType.Canvas, Viewport.RenderInfo.ObjectsInFrame);
        try
        {
            // An untouched render is the pixel and draw-count oracle, including
            // translucent texels over a separately drawn, opaque backdrop.
            var original = Scene(out _, out _);
            view.AddChild(original);
            await RenderWarmupFrame();
            int live = Objects();
            using var reference = view.GetTexture().GetImage();
            Color blue = reference.GetPixel(12, 40), mix = reference.GetPixel(32, 40);
            Require(blue.B > 0.45f && mix.G > 0.45f && mix.B > 0.2f && live >= 5, "Missing original background draws.");
            original.Free();

            var root = Scene(out var front, out var overlay);
            PowerSavingBackgrounds.Reduce(root); // NCombatBackground.Create is called before tree entry.
            view.AddChild(root);
            RS.FramePreDraw += Observe;
            await RenderWarmupFrame();
            await RenderWarmupFrame();
            int steady = live - (saving ? 2 : 0);
            var target = PowerSavingScenery.Target;
            Require(target.IsValid == saving && Objects() == steady && captures == (saving ? 1 : 0),
                $"Expected three stock draws to become one: original={live}, steady={Objects()}, compositions={captures}, enabled={saving}.");
            if (saving)
                Require(RS.ViewportGetRenderInfo(target, RS.ViewportRenderInfoType.Canvas, RS.ViewportRenderInfo.ObjectsInFrame) == 3 &&
                    RS.ViewportGetUpdateMode(target) == RS.ViewportUpdateMode.Disabled, "The three-plane pass must render exactly once, not continuously.");
            using (var actual = view.GetTexture().GetImage())
            {
                for (int y = 0; y < view.Size.Y; y += 3)
                    for (int x = 0; x < view.Size.X; x += 3)
                        Pixel(actual, x, y, reference.GetPixel(x, y), "initial composition");
            }
            overlay.Position = new Vector2(60, 34);
            await RenderWarmupFrame();
            await RenderWarmupFrame();
            using (var hit = view.GetTexture().GetImage())
            {
                Pixel(hit, 64, 38, Colors.Yellow, "live overlay");
                Pixel(hit, 40, 16, mix, "old overlay location");
            }
            Require(captures == (saving ? 1 : 0) && Objects() == steady && front.IsVisibleInTree() && front.VisibilityLayer == 1 &&
                front.GetParent() == root.GetChild(2) && front.Texture == tree, "A cache hit redrew scenery or changed the authored Controls.");

            front.Position = new Vector2(38, 12);
            await Change(42, 16, Colors.Red, "plane movement");
            front.Visible = false;
            await RenderWarmupFrame();
            using (var hidden = view.GetTexture().GetImage()) Pixel(hidden, 42, 16, mix, "hidden plane");
            front.Visible = true;
            await Change(42, 16, Colors.Red, "visible again");
            using var replacement = Tile("02_b", Colors.White);
            foreground = front.Texture = replacement;
            await Change(42, 16, Colors.White, "texture replacement");
            using (var pixels = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8))
            {
                pixels.Fill(Colors.Magenta);
                replacement.Update(pixels);
            }
            await Change(42, 16, Colors.Magenta, "in-place upload");
            view.CanvasTransform = Transform2D.Identity.Translated(new Vector2(10, 0));
            await Change(56, 16, Colors.Magenta, "camera translation");
            view.Size = new Vector2I(120, 72);
            await Change(110, 65, mix, "new viewport edge");

            front.AddChild(new ColorRect { Size = new Vector2(8, 8), Color = Colors.White });
            await RenderWarmupFrame();
            using (var child = view.GetTexture().GetImage()) Pixel(child, 51, 15, Colors.White, "runtime child");
            Require(!PowerSavingScenery.Target.IsValid && Objects() > live, "New children must get live draws, never be swallowed by a cached leaf.");
            root.Free();

            view.CanvasTransform = Transform2D.Identity;
            var second = Scene(out var leaf, out _);
            view.AddChild(second);
            PowerSavingBackgrounds.Reduce(second);
            await RenderWarmupFrame();
            await RenderWarmupFrame();
            Require(PowerSavingScenery.Target.IsValid == saving && Objects() == steady, "The next battle could not acquire the released target.");
            view.RemoveChild(second);
            Require(!PowerSavingScenery.Target.IsValid && leaf.Visible, "Leaving the room must release the render target immediately.");
            view.AddChild(second);
            await RenderWarmupFrame();
            using (var restored = view.GetTexture().GetImage()) Pixel(restored, 12, 16, Colors.Magenta, "re-entered originals");
            second.Free();

            using var script = new GDScript { SourceCode = "extends TextureRect\nfunc _ready():\n    position.x += 20\n" };
            Require(script.Reload() == Error.Ok, "Cannot load scripted scenery fixture.");
            foreach (string kind in new[] { "script", "interleaved", "boss", "foreign" })
            {
                var other = Scene(out var last, out _);
                switch (kind)
                {
                    case "script": last.SetScript(script); break;
                    case "interleaved": other.MoveChild(other.GetChild(3), 1); break;
                    case "boss": other.SceneFilePath = "res://scenes/backgrounds/the_insatiable_boss/the_insatiable_boss_background.tscn"; break;
                    case "foreign": last.SceneFilePath = "res://mods/overgrowth_bg_02_b.tscn"; break;
                }
                PowerSavingBackgrounds.Reduce(other);
                view.AddChild(other);
                await RenderWarmupFrame();
                Require(!PowerSavingScenery.Target.IsValid && Objects() == live, "Cached non-static scenery: " + kind);
                using var image = view.GetTexture().GetImage();
                Pixel(image, kind == "script" ? 32 : 12, 16, Colors.Magenta, kind);
                other.Free();
            }
            using var canopyA = Tile("03_a", new Color(1, 0, 0, 0.5f));
            using var canopyB = Tile("03_b", new Color(1, 0, 0, 0.5f));
            using var sheet = Image.CreateEmpty(12, 36, false, Image.Format.Rgba8);
            sheet.Fill(Colors.White);
            using var mist = ImageTexture.CreateFromImage(sheet);
            mist.TakeOverPath("res://images/vfx/fog_sheet_1.png");
            using var add = new CanvasItemMaterial
            {
                BlendMode = CanvasItemMaterial.BlendModeEnum.Add, ParticlesAnimation = true,
                ParticlesAnimHFrames = 1, ParticlesAnimVFrames = 3, ParticlesAnimLoop = false
            };
            using var special = new CanvasItemMaterial();
            foreach (string kind in new[] { "child", "material", "texture", "exit", "script", "foreign", "unknown" })
            {
                bool variantA = kind is "child" or "texture" or "script";
                bool eligible = kind is not ("script" or "foreign" or "unknown");
                string id = kind == "unknown" ? "03_c" : variantA ? "03_a" : "03_b";
                view.CanvasTransform = Transform2D.Identity;
                view.Size = new Vector2I(96, 64);
                var scene = Scene(out _, out var oldOverlay);
                var slot = oldOverlay.GetParent();
                oldOverlay.Free();
                var canopy = new TextureRect
                {
                    SceneFilePath = kind == "foreign" ? "res://mods/overgrowth_bg_03_b.tscn" : directory + "layers/overgrowth_bg_" + id + ".tscn",
                    Texture = variantA ? canopyA : canopyB, Position = new Vector2(28, 8), Size = new Vector2(64, 42),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize
                };
                if (kind == "script") canopy.SetScript(script);
                slot.AddChild(canopy);
                var fog = new CpuParticles2D
                {
                    Name = variantA ? "fog2" : "fog", Texture = mist, Material = add, Amount = 1, Lifetime = 120,
                    Position = new Vector2(12, 16), LocalCoords = true, Gravity = Vector2.Zero, Color = Colors.Green, Emitting = true
                };
                canopy.AddChild(fog);
                fog.Owner = canopy;
                view.AddChild(scene);
                await RenderWarmupFrame();
                await RenderWarmupFrame();
                int originalCount = Objects();
                int left = (int)canopy.Position.X;
                using var plain = view.GetTexture().GetImage();
                Color forest = plain.GetPixel(left + 28, 24), bright = plain.GetPixel(left + 12, 24);
                Require(forest.R > 0.45f && bright.G > forest.G + 0.5f, "Missing original fog over canopy: " + kind);
                RS.FramePreDraw -= Observe;
                PowerSavingBackgrounds.Reduce(scene);
                RS.FramePreDraw += Observe;
                await RenderWarmupFrame();
                await RenderWarmupFrame();
                int planes = eligible ? 4 : 3;
                var pass = PowerSavingScenery.Target;
                Require(pass.IsValid == saving && Objects() == originalCount - (saving ? planes - 1 : 0) &&
                    (!saving || RS.ViewportGetRenderInfo(pass, RS.ViewportRenderInfoType.Canvas, RS.ViewportRenderInfo.ObjectsInFrame) == planes),
                    $"Expected a {planes}-plane pass with live fog for {kind}: original={originalCount}, steady={Objects()}.");
                int count = captures;
                fog.Position = new Vector2(28, 16);
                await RenderWarmupFrame();
                using (var moved = view.GetTexture().GetImage())
                {
                    Pixel(moved, left + 12, 24, forest, "fog must not be baked");
                    Pixel(moved, left + 28, 24, bright, "moving additive fog");
                }
                Require(captures == count && fog.IsVisibleInTree() && fog.Emitting && fog.GetParent() == canopy && canopy.IsVisibleInTree(),
                    "Moving fog must not invalidate or leave its original canvas: " + kind);
                if (eligible)
                {
                    canopy.Position += new Vector2(4, 0);
                    await RenderWarmupFrame();
                    await RenderWarmupFrame();
                    using (var moved = view.GetTexture().GetImage()) Pixel(moved, 30, 24, mix, "moved canopy edge");
                    view.CanvasTransform = Transform2D.Identity.Scaled(new Vector2(1.25f, 1.25f));
                    view.Size = new Vector2I(120, 80);
                    for (int i = 0; i < 2; ++i)
                    {
                        await RenderWarmupFrame();
                        using var resized = view.GetTexture().GetImage();
                        Pixel(resized, 55, 30, forest, "live and re-cached scaled canopy");
                        Pixel(resized, 75, 30, bright, "scaled fog follows its parent");
                    }
                    Require(captures == count + (saving ? 2 : 0), "Expected a single rebuild per stable canopy pose: " + kind);
                    if (kind == "child") canopy.AddChild(new ColorRect { Position = new Vector2(8, 12), Size = new Vector2(8, 8), Color = Colors.Yellow });
                    if (kind == "material") canopy.Material = special;
                    if (kind == "texture") canopy.Texture = replacement;
                    if (kind != "exit")
                    {
                        for (int i = 0; i < 2; ++i)
                        {
                            await RenderWarmupFrame();
                            using var changed = view.GetTexture().GetImage();
                            Pixel(changed, 55, 30, kind == "child" ? Colors.Yellow : kind == "texture" ? Colors.Magenta : forest, kind);
                        }
                        Require(PowerSavingScenery.Target == pass && Objects() == originalCount + (kind == "child" ? 1 : 0) - (saving ? 2 : 0),
                            "A fourth-layer change must preserve the original three-plane cache: " + kind);
                    }
                }
                view.RemoveChild(scene);
                Require(!PowerSavingScenery.Target.IsValid && fog.Emitting, "Leaked scenery target or stopped live fog: " + kind);
                scene.Free();
            }
            GD.Print($"PASS: scenery cache enabled={saving}; GLES composition, live overlays, invalidation, script isolation and release.");

            async Task Change(int x, int y, Color expected, string reason)
            {
                int before = captures;
                for (int frame = 0; frame < 2; ++frame)
                {
                    await RenderWarmupFrame();
                    using var image = view.GetTexture().GetImage();
                    Pixel(image, x, y, expected, reason);
                }
                Require(Objects() == steady && captures == before + (saving ? 1 : 0), $"Wrong rebuild count after {reason}: {before} -> {captures}.");
            }
        }
        finally
        {
            RS.FramePreDraw -= Observe;
            view.Free();
        }

        static void Pixel(Image image, int x, int y, Color expected, string reason)
        {
            Color actual = image.GetPixel(x, y);
            const float tolerance = 2f / 255f;
            if (Mathf.Abs(actual.R - expected.R) > tolerance || Mathf.Abs(actual.G - expected.G) > tolerance ||
                Mathf.Abs(actual.B - expected.B) > tolerance || Mathf.Abs(actual.A - expected.A) > tolerance)
                Require(false, $"Stale or incorrectly blended {reason} at {x},{y}: expected {expected}, got {actual}.");
        }

        static ImageTexture Tile(string id, Color color)
        {
            using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            image.Fill(color);
            var texture = ImageTexture.CreateFromImage(image);
            texture.TakeOverPath(art + id + ".png");
            return texture;
        }

        Control Scene(out TextureRect front, out ColorRect overlay)
        {
            var root = new Control { SceneFilePath = directory + "overgrowth_background.tscn" };
            Add(0, "a", sky, new Vector2(0, 5), new Vector2(128, 80));
            Add(1, "a", hills, new Vector2(24, 0), new Vector2(104, 80));
            front = Add(2, "b", foreground, new Vector2(8, 12), new Vector2(14, 14));
            var fog = new Control { Name = "Layer_03" };
            root.AddChild(fog);
            fog.Owner = root;
            overlay = new ColorRect { Position = new Vector2(36, 12), Size = new Vector2(8, 8), Color = Colors.Yellow };
            fog.AddChild(overlay);
            return root;

            TextureRect Add(int index, string choice, Texture2D texture, Vector2 position, Vector2 size)
            {
                var host = new Control { Name = $"Layer_{index:D2}", Position = index == 0 ? new Vector2(0, -5) : Vector2.Zero };
                root.AddChild(host);
                host.Owner = root;
                var picture = new TextureRect
                {
                    SceneFilePath = directory + $"layers/overgrowth_bg_{index:D2}_{choice}.tscn", Texture = texture,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Position = position, Size = size
                };
                host.AddChild(picture); // The factory adds instantiated layers, not children owned by the room.
                return picture;
            }
        }
    }
}
