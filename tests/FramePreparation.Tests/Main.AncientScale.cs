using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Screens;

public partial class Main
{
    private async Task CheckAncientScale(Window window)
    {
        const string neow = "res://scenes/events/background_scenes/neow.tscn";
        var originalSize = window.Size;
        var stage = new ColorRect { AnchorRight = 1, AnchorBottom = 1, Color = Colors.Red };
        var layout = new NAncientEventLayout
        {
            SceneFilePath = "res://scenes/events/ancient_event_layout.tscn", AnchorRight = 1, AnchorBottom = 1,
        };
        var layer = new NAncientBgContainer
        {
            Name = "AncientBgContainer", AnchorRight = 1, AnchorBottom = 1, BypassFirstCallback = true,
        };
        stage.AddChild(layout);
        layout.AddChild(layer);
        layer.Owner = layout;
        layer.UniqueNameInOwner = true;
        var content = new Control
        {
            Name = "ContentContainer", AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 1, AnchorBottom = 1,
            OffsetLeft = -580, OffsetRight = 580, OffsetTop = -760, OffsetBottom = -40,
        };
        var option = new ColorRect { Color = Colors.Blue, Position = new Vector2(20, 600), Size = new Vector2(40, 40) };
        var hitbox = new Control { Name = "DialogueHitbox", AnchorRight = 1, AnchorBottom = 1 };
        layout.AddChild(content);
        content.AddChild(option);
        layout.AddChild(hitbox);

        using var green = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
        green.Fill(Colors.Lime);
        using var texture = ImageTexture.CreateFromImage(green);
        texture.TakeOverPath("res://animations/backgrounds/neow_room/neow_bg.png");
        using var orobas = ImageTexture.CreateFromImage(green);
        orobas.TakeOverPath("res://images/ancients/orobas_placeholder.png");
        TextureRect Mount(string path = neow, Texture2D image = null)
        {
            var scene = new Control { SceneFilePath = path, AnchorRight = 1, AnchorBottom = 1 };
            var picture = new TextureRect
            {
                Name = "TextureRect", Position = new Vector2(-330, -49), Size = new Vector2(2582, 1221),
                Texture = image ?? texture, ExpandMode = TextureRect.ExpandModeEnum.FitWidth,
            };
            scene.AddChild(picture);
            picture.Owner = scene;
            layout.Mount(scene);
            return picture;
        }

        var view = new Vector2(2160, 1350);
        async Task CheckPixels()
        {
            await RenderWarmupFrame();
            Require(window.ContentScaleAspect == Window.ContentScaleAspectEnum.Expand && window.ContentScaleFactor == 0.8f &&
                window.ContentScaleSize == new Vector2I(1680, 1080) && window.GetVisibleRect().Size.IsEqualApprox(view),
                "The ancient backdrop changed the Auto viewport.");
            var center = new Vector2(view.X / 2 - 540, view.Y - 140);
            Require(hitbox.GetGlobalRect().IsEqualApprox(new Rect2(Vector2.Zero, view)) &&
                option.GetGlobalRect().IsEqualApprox(new Rect2(center - new Vector2(20, 20), option.Size)),
                "Ancient dialogue hit testing or option coordinates moved with the art.");
            using var pixels = window.GetTexture().GetImage();
            int w = pixels.GetWidth(), h = pixels.GetHeight();
            foreach (var (x, y) in new[] { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1), (w - 1, h / 2), (w / 2, h - 1) })
                Require(pixels.GetPixel(x, y).G > 0.9f, $"Unpainted ancient edge at {x},{y} on {w}x{h}.");
            Require(pixels.GetPixel((int)(center.X * w / view.X), (int)(center.Y * h / view.Y)).B > 0.9f,
                "The event option no longer paints at its hit target.");
        }

        try
        {
            // Half-resolution GLES target, same 16:10 Auto logical canvas as 2560x1600.
            window.Size = new Vector2I(1280, 800);
            window.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
            window.ContentScaleSize = new Vector2I(1680, 1080);
            window.ContentScaleFactor = 0.8f;
            await RenderWarmupFrame();
            AddChild(stage);
            var stock = layer.GetTransform();
            var end = stock * new Vector2(2252, 1172) * (1600f / 1350f);
            Require(layer.Size.IsEqualApprox(view) && end.DistanceTo(new Vector2(2510.99f, 1430.73f)) < 0.1f,
                $"Expected uncorrected Neow bounds at 2511,1431; got {end} on {layer.Size}.");
            var picture = Mount();
            var covered = layer.GetTransform();
            Require(layer.Scale.IsEqualApprox(Vector2.One * 1.167481f), "Cold mount did not recover stock 16:10 framing.");
            await CheckPixels();
            Mount();
            Mount("res://scenes/events/background_scenes/orobas.tscn", orobas);
            Require(!GodotObject.IsInstanceValid(picture) && covered.IsEqualApprox(layer.GetTransform()),
                "Remounting or swapping ancient scenes compounded the zoom.");
            layer.RestoreStock(); // A later initializer writes after the mounting postfix.
            await CheckPixels();
            Require(covered.IsEqualApprox(layer.GetTransform()), "Late stock framing survived the first draw.");
            layer.RestoreStock();
            await RenderWarmupFrame();
            Require(stock.IsEqualApprox(layer.GetTransform()), "A persistent correction overwrote a later framing change.");

            Mount();
            layer.RestoreStock();
            Mount("res://mods/custom/neow.tscn");
            await RenderWarmupFrame();
            Require(stock.IsEqualApprox(layer.GetTransform()), "A stale mount or custom scene took the stock correction.");
            Mount(neow, orobas);
            await RenderWarmupFrame();
            Require(stock.IsEqualApprox(layer.GetTransform()), "A replaced base texture was treated as Neow.");
            layer.Position += new Vector2(0, 12);
            var custom = layer.GetTransform();
            Mount();
            await RenderWarmupFrame();
            Require(custom.IsEqualApprox(layer.GetTransform()), "Custom framing was overwritten on a stock scene.");

            layer.RestoreStock();
            Mount();
            await CheckPixels();
            window.ContentScaleFactor = 1;
            var normal = layer.GetTransform();
            Mount();
            await RenderWarmupFrame();
            Require(normal.IsEqualApprox(layer.GetTransform()) && layer.Scale.IsEqualApprox(Vector2.One * 0.933985f),
                "100% did not retain native ancient framing.");
            window.ContentScaleFactor = 0.8f;
            Require(covered.IsEqualApprox(layer.GetTransform()), "80→100→80 resize drifted without a new mount.");
            await CheckPixels();

            window.ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
            window.ContentScaleSize = new Vector2I(1920, 800);
            layer.RestoreStock();
            var wide = layer.GetTransform();
            var full = Mount().GetGlobalRect();
            await RenderWarmupFrame();
            Require(full.HasPoint(Vector2.Zero) && full.HasPoint(layer.Size) && wide.IsEqualApprox(layer.GetTransform()),
                "A fully covered native wide layout was zoomed again.");
            window.ContentScaleSize = new Vector2I(1080, 1920);
            var portrait = layer.GetTransform();
            Mount();
            await RenderWarmupFrame();
            Require(portrait.IsEqualApprox(layer.GetTransform()), "Portrait mode took the landscape correction.");
            GD.Print("PASS: ancient Auto 2160x1350 cold mount, late reset, swaps, 80-100-80, native/custom isolation, GLES edges and option hit target.");
        }
        finally
        {
            stage.Free();
            window.Size = originalSize;
        }
        await RenderWarmupFrame();
    }
}
