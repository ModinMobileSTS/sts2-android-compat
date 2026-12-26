using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using STS2Mobile.Patches;
using Update = Godot.SubViewport.UpdateMode;

namespace MegaCrit.Sts2.Core.Modding
{
    public static class ModManager
    {
        public static bool Modded;
        public static bool IsRunningModded() => Modded;
    }
}

public partial class Main
{
    private static PackedScene IntentScene()
    {
        var root = new Control { Name = "MultiplayerPlayerIntent" };
        var intent = new TextureRect
        {
            Name = "CardIntent", Visible = false, Size = new Vector2(180, 225),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            Texture = new ViewportTexture { ViewportPath = "CardIntent/CardSubViewport" },
        };
        var view = new SubViewport
        {
            Name = "CardSubViewport", Size = new Vector2I(180, 225), GuiDisableInput = true,
            TransparentBg = true, RenderTargetUpdateMode = Update.Always,
        };
        var card = new ColorRect { Name = "Card", Size = view.Size, Color = Colors.Red };
        root.AddChild(intent);
        intent.AddChild(view);
        view.AddChild(card);
        intent.Owner = view.Owner = card.Owner = root;
        var scene = new PackedScene();
        Require(scene.Pack(root) == Error.Ok, "Could not pack scene-local card intent texture");
        root.Free();
        return scene;
    }

    private async Task CheckPowerCardIntent(NGame game)
    {
        using var scene = IntentScene();
        var output = new SubViewport
        {
            Size = new Vector2I(180, 225), TransparentBg = true, RenderTargetUpdateMode = Update.Always,
        };
        game.AddChild(output);
        try
        {
            var host = scene.Instantiate<Control>();
            var intent = host.GetNode<TextureRect>("CardIntent");
            var view = intent.GetNode<SubViewport>("CardSubViewport");
            var card = view.GetNode<ColorRect>("Card");
            output.AddChild(host);
            var hidden = ExpectPowerSaving ? Update.Disabled : Update.Always;
            void CheckMode(Update expected, string step) => Require(view.RenderTargetUpdateMode == expected,
                $"Card intent {step}: expected {expected}, got {view.RenderTargetUpdateMode}");
            async Task Pixel(Color expected, string step)
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var frame = output.GetTexture().GetImage();
                var actual = frame.GetPixel(90, 112);
                Require(actual.IsEqualApprox(expected), $"Card intent {step}: first frame {actual}, expected {expected}");
            }

            ModManager.Modded = true;
            PowerCardIntent.Observe(host, intent, view);
            CheckMode(Update.Always, "modded");
            ModManager.Modded = false;
            intent.Material = new CanvasItemMaterial();
            PowerCardIntent.Observe(host, intent, view);
            CheckMode(Update.Always, "special material");
            intent.Material = null;
            view.RenderTargetUpdateMode = Update.WhenVisible;
            PowerCardIntent.Observe(host, intent, view);
            CheckMode(Update.WhenVisible, "non-stock update policy");
            view.RenderTargetUpdateMode = Update.Always;
            var reader = new TextureRect { Texture = intent.Texture };
            PowerCardIntent.Observe(host, intent, view);
            CheckMode(Update.Always, "shared scene texture");
            reader.Texture = view.GetTexture();
            PowerCardIntent.Observe(host, intent, view);
            CheckMode(Update.Always, "shared viewport texture");
            reader.Free();

            PowerCardIntent.Observe(host, intent, view);
            CheckMode(hidden, "initially hidden");
            await RenderWarmupFrame();
            intent.Show();
            CheckMode(Update.Always, "hover");
            await Pixel(Colors.Red, "hover");
            intent.Hide();
            card.Color = Colors.Blue;
            intent.Show();
            intent.Hide();
            intent.Show();
            card.Color = Colors.Lime;
            await Pixel(Colors.Lime, "rapid replacement");
            host.Hide();
            CheckMode(hidden, "hidden ancestor");
            card.Color = Colors.Blue;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using (var image = view.GetTexture().GetImage())
                Require(image.GetPixel(90, 112).IsEqualApprox(ExpectPowerSaving ? Colors.Lime : Colors.Blue),
                    "Hidden viewport rendered despite suspension or failed to render with saving off");
            host.Show();
            await Pixel(Colors.Blue, "ancestor restored");
            intent.Hide();
            output.RemoveChild(host);
            CheckMode(Update.Always, "tree exit");
            card.Color = Colors.Red;
            output.AddChild(host);
            CheckMode(hidden, "tree reentry");
            intent.Show();
            await Pixel(Colors.Red, "reentry");
            intent.Hide();
            host.AddChild(new TextureRect { Texture = view.GetTexture() });
            CheckMode(Update.Always, "added consumer");
            intent.Show();
            intent.Hide();
            CheckMode(Update.Always, "released ownership");
            GD.Print($"PASS: card intent saving={ExpectPowerSaving}, real hidden and first-visible frames, ownership and reentry.");
        }
        finally
        {
            ModManager.Modded = false;
            output.Free();
        }
    }
}
