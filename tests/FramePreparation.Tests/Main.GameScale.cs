using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using STS2Mobile.Patches;

public partial class Main
{
    private async Task CheckReducedGameScale(Harmony harmony)
    {
        BackdropLayoutPatches.Apply(harmony);
        CardViewLayoutPatches.Apply(harmony);
        var window = GetTree().Root;
        var old = (window.ContentScaleSize, window.ContentScaleMode, window.ContentScaleAspect, window.ContentScaleFactor);
        var stage = new Control { AnchorRight = 1, AnchorBottom = 1 };
        try
        {
            window.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
            window.ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
            window.ContentScaleSize = new Vector2I(1920, 1080);
            window.ContentScaleFactor = 0.8f;
            AddChild(stage);
            var menu = new NMainMenuBg { AnchorRight = 1, AnchorBottom = 1 };
            var bg = Centered("BgContainer", -960, -516, 2560, 1200);
            bg.PivotOffset = new Vector2(1280, 600);
            menu.AddChild(bg);
            var menuPaint = Paint(bg, -320, -180, 2560, 1200);
            stage.AddChild(menu);
            var portrait = new NCharacterSelectScreenBg
            {
                AnchorRight = 1, AnchorBottom = 1, OffsetLeft = -388, OffsetTop = -80, OffsetRight = 252, OffsetBottom = 40,
                PivotOffset = new Vector2(1280, 600), Scale = Vector2.One * 1.1f,
            };
            stage.AddChild(portrait);
            var still = new NCharacterSelectScreenBg
            {
                AnchorLeft = 0.5f, AnchorTop = 0.5f, AnchorRight = 0.5f, AnchorBottom = 0.5f,
                OffsetLeft = -1348, OffsetTop = -620, OffsetRight = 1212, OffsetBottom = 580,
                PivotOffset = new Vector2(1280, 600), Scale = Vector2.One * 1.1f,
            };
            stage.AddChild(still);
            var ancient = new NAncientBgContainer { AnchorRight = 1, AnchorBottom = 1 };
            stage.AddChild(ancient);
            var ancientPaint = Paint(ancient, -330, -49, 2582, 1221);
            var dialogue = Centered("Dialogue", -100, -50, 200, 100);
            stage.AddChild(dialogue);
            var deck = new NCardsViewScreen { AnchorRight = 1, AnchorBottom = 1 };
            var back = new NBackButton { AnchorTop = 1, AnchorBottom = 1 };
            var upgrades = new Control { AnchorTop = 1, AnchorBottom = 1, OffsetTop = -76, OffsetBottom = -12 };
            deck.AddChild(back);
            deck.AddChild(upgrades);
            stage.AddChild(deck);
            var inspect = new NInspectCardScreen { AnchorRight = 1, AnchorBottom = 1 };
            var card = Centered("Card", 0, 0);
            var left = Centered("LeftArrow", -488, -64, 128, 128);
            var right = Centered("RightArrow", 360, -64, 128, 128);
            var toggle = Centered("Upgrade", -122, 450, 244, 64);
            foreach (var child in new[] { card, left, right, toggle }) inspect.AddChild(child);
            stage.AddChild(inspect);

            var hero = Centered("Hero", -960, -523, 2560, 1200);
            var heroPaint = Paint(hero, -185, -20, 2355, 1104);
            portrait.AddChild(hero);
            void CheckBackgrounds()
            {
                var size = window.GetVisibleRect().Size;
                foreach (var art in new Control[] { menuPaint, still, heroPaint, ancientPaint })
                {
                    var rect = art.GetGlobalRect();
                    Require(rect.Position.X <= 0.01f && rect.Position.Y <= 0.01f && rect.End.X >= size.X - 0.01f && rect.End.Y >= size.Y - 0.01f,
                        $"Uncovered edge in {art.GetPath()}: {rect} on {size}.");
                    var scale = art.GetGlobalTransform().Scale;
                    Require(Mathf.IsEqualApprox(scale.X, scale.Y), "Backgrounds must not stretch non-uniformly.");
                }
                Require(dialogue.GetGlobalRect().GetCenter().IsEqualApprox(size * 0.5f) && dialogue.Scale == Vector2.One,
                    "Background correction moved or enlarged the event dialogue.");
            }
            CheckBackgrounds(); // Enter directly at 80%, before any resize signal.
            foreach (var art in new[] { menuPaint, heroPaint, ancientPaint })
            {
                menu.Visible = art == menuPaint;
                portrait.Visible = art == heroPaint;
                ancient.Visible = art == ancientPaint;
                await RenderWarmupFrame();
                using var image = window.GetTexture().GetImage();
                foreach (var x in new[] { 1, image.GetWidth() - 2 })
                    foreach (var y in new[] { 1, image.GetHeight() - 2 })
                        Require(image.GetPixel(x, y).G > 0.9f, $"Missing corner pixel in {art.GetPath()} at {x},{y}.");
            }
            hero.Free();
            hero = Centered("NextHero", -960, -521, 2560, 1200);
            heroPaint = Paint(hero, -437, -107, 2634, 1236);
            portrait.AddChild(hero);
            CheckBackgrounds();
            foreach (var size in new[] { new Vector2I(1920, 1080), new(2400, 1080), new(1680, 1260), new(2580, 1080), new(1527, 982) })
            {
                window.ContentScaleSize = size;
                float aspect = (float)size.X / size.Y;
                var eventOffset = aspect < 1.5f ? new Vector2(-140, 110) : aspect > 2.2f ? new Vector2(330, 40) : new Vector2(0, 40);
                foreach (float factor in new[] { 1f, 0.9f, 0.8f, 0.7f, 0.5f, 1.1f, 0.8f, 1f })
                {
                    back.Move(true);
                    inspect.Open();
                    inspect.Advance(0.1);
                    window.ContentScaleFactor = factor;
                    inspect.Advance(0.3);
                    back.FinishMove();
                    var center = window.GetVisibleRect().Size * 0.5f;
                    Require(Mathf.IsEqualApprox(upgrades.Position.Y - back.Position.Y, 278) && back.Position.X == -40,
                        $"Back and View Upgrades no longer share a bottom baseline at {factor}.");
                    back.Move(false);
                    back.FinishMove();
                    Require(back.Position.IsEqualApprox(new Vector2(-220, upgrades.Position.Y - 278)), "Hide tween used stale endpoint.");
                    Require(Mathf.IsEqualApprox(left.Position.X, center.X - 488) && Mathf.IsEqualApprox(right.Position.X, center.X + 360),
                        "Reused inspect arrows drifted during a resize.");
                    inspect.Slide();
                    inspect.Advance(0.3);
                    Require((toggle.GetRect().GetCenter() - card.Position).IsEqualApprox(new Vector2(0, 482)), "Card slid away from View Upgrades.");
                    if (factor < 1) CheckBackgrounds();
                    else Require(bg.Position.IsEqualApprox(center + new Vector2(-960, -516)) && portrait.Position.IsEqualApprox(new Vector2(-388, -80))
                        && still.Position.IsEqualApprox(center + new Vector2(-1348, -620)) && ancient.Position.IsEqualApprox(eventOffset)
                        && Mathf.IsEqualApprox(ancient.Scale.X, aspect < 1.5f || aspect > 2.2f ? 1f : 0.89f),
                        "Normal scale must restore authored offsets and aspect compensation.");
                }
            }
            window.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
            window.ContentScaleSize = new Vector2I(1680, 1080);
            inspect.Slide();
            inspect.Advance(0.05);
            window.ContentScaleFactor = 0.8f;
            inspect.Advance(0.3);
            CheckBackgrounds();
            Require(card.Position.IsEqualApprox(inspect.Size * 0.5f), "A slide already in progress restored stale coordinates.");
            inspect.Slide();
            inspect.Advance(0.05);
            inspect.Hide();
            window.ContentScaleFactor = 0.7f;
            inspect.Open();
            inspect.Advance(0.3);
            Require(card.Position.IsEqualApprox(inspect.Size * 0.5f), "Reopening after an interrupted slide left the card off-center.");
            GD.Print("PASS: low Game Scale cold entry, rendered menu/portrait/ancient corners, swaps, 50–110% resize and card controls.");
        }
        finally
        {
            stage.Free();
            (window.ContentScaleSize, window.ContentScaleMode, window.ContentScaleAspect, window.ContentScaleFactor) = old;
        }
    }

    private static Control Centered(string name, float x, float y, float width = 0, float height = 0) => new()
    {
        Name = name, AnchorLeft = 0.5f, AnchorTop = 0.5f, AnchorRight = 0.5f, AnchorBottom = 0.5f,
        OffsetLeft = x, OffsetTop = y, OffsetRight = x + width, OffsetBottom = y + height,
    };

    private static ColorRect Paint(Control parent, float x, float y, float width, float height)
    {
        var art = new ColorRect { Color = Colors.Lime, Position = new Vector2(x, y), Size = new Vector2(width, height) };
        parent.AddChild(art);
        return art;
    }
}
