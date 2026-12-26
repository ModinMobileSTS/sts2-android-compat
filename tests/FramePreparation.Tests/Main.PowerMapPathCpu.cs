using System;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Nodes.Screens.Map
{
    public partial class NMapScreen
    {
        public bool IsTraveling;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.CommonUi
{
    public sealed class NControllerManager
    {
        public static NControllerManager Instance { get; } = new();
        public bool IsUsingDirectionalNavigation;
    }
}

public partial class Main
{
    private async Task CheckPowerMapPathCpu(NGame game)
    {
        const string mapPath = "res://scenes/screens/map/map_screen.tscn";
        if (!HasPowerPack || FileAccess.GetSha256(mapPath) != "ed5075042394283cd80fb6340fee04787eb8f86d13a294894d2145930f38fb71")
            return;
        var prefab = ResourceLoader.Load<PackedScene>("res://scenes/ui/map_dot.tscn");
        var view = new SubViewport { Size = new Vector2I(168, 108), World2D = new World2D(), Disable3D = true,
            GuiSnapControlsToPixels = false, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        var screen = new NMapScreen { Size = view.Size, SceneFilePath = mapPath, IsOpen = true };
        var previous = NMapScreen.Instance;
        var net = RunManager.Instance.NetService;
        var network = net.Type;
        bool modded = ModManager.Modded;
        var controller = NControllerManager.Instance;
        bool directional = controller.IsUsingDirectionalNavigation;
        var language = LocManager.Instance.Language;
        NMapScreen.Instance = screen;
        view.AddChild(screen);
        try
        {
            net.Type = NetGameType.Singleplayer;
            ModManager.Modded = controller.IsUsingDirectionalNavigation = false;
            var map = Branch(screen, "TheMap");
            map.AddChild(new ColorRect { Name = "MapBg", Size = view.Size, Color = Colors.White,
                MouseFilter = Control.MouseFilterEnum.Ignore });
            var paths = Branch(map, "Paths");
            var points = Branch(map, "Points");
            Branch(map, "Drawings");
            Branch(map, "MapMarker");
            var point = new ColorRect { Position = new Vector2(12, 12), Size = new Vector2(12, 12), Color = Colors.Lime };
            points.AddChild(point);
            bool clicked = false;
            point.GuiInput += e => clicked |= e is InputEventMouseButton { Pressed: true };
            for (int i = 0; i < 32; ++i)
            {
                var dot = prefab.Instantiate<TextureRect>();
                paths.AddChild(dot);
                dot.Position = new Vector2(10.25f + i % 8 * 19, 10.5f + i / 8 * 22);
                dot.Rotation = (i - 14) * 0.171f;
                dot.FlipH = (i & 1) != 0;
                bool traveled = i is >= 8 and < 14;
                dot.Scale = Vector2.One * (traveled ? 1.2f : 1f);
                dot.Modulate = new Color(traveled ? "28231D" : "877256");
            }
            var edited = paths.GetChild<TextureRect>(3);
            await RenderWarmupFrame();
            using var stock = view.GetTexture().GetImage();
            await Open(false, "unknown build", false);
            ModManager.Modded = true;
            await Open(false, "ordinary MOD");
            ModManager.Modded = false;
            net.Type = NetGameType.Host;
            await Open(false, "shared map");
            net.Type = NetGameType.Singleplayer;
            using var blend = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
            edited.Material = blend;
            await Open(false, "unknown blend");
            edited.Material = null;
            var banner = new Control();
            screen.AddChild(banner);
            await Open(ExpectPowerSaving, "stock paths");
            banner.Free();
            await RenderWarmupFrame();
            Require(PowerMapPathCpu.Cached == ExpectPowerSaving, "Removing the opening banner discarded the path drawing.");
            Compare(stock);
            using (var press = new InputEventMouseButton { Pressed = true, Position = new Vector2(16, 16), ButtonIndex = MouseButton.Left })
            {
                view.PushInput(press, true);
                press.Pressed = false;
                view.PushInput(press, true);
            }
            Require(clicked && paths.Visible && paths.GetChildCount() == 32 && edited.GetParent() == paths,
                "Map point input, path visibility or original dot ownership changed.");
            if (!ExpectPowerSaving) return;

            map.Position = Vector2.Down * 7;
            Require(!PowerMapPathCpu.Cached, "Scrolling did not immediately return to the original dots.");
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Reused a path while scrolling.");
            map.Position = Vector2.Zero;
            await Open(true, "settled scroll");
            Compare(stock);
            controller.IsUsingDirectionalNavigation = true;
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Directional map focus was masked.");
            controller.IsUsingDirectionalNavigation = false;
            await Open(true, "pointer navigation");
            view.CanvasTransform = Transform2D.Identity.Scaled(Vector2.One * 0.9f);
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Zoom retained the previous path cache.");
            view.CanvasTransform = Transform2D.Identity;
            await Open(true, "restored zoom");
            LocManager.Instance.Language = language == "eng" ? "zhs" : "eng";
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Locale switch retained stale paths.");
            LocManager.Instance.Language = language;
            await Open(true, "reopened locale");
            screen.IsTraveling = true;
            edited.Modulate = Colors.Red;
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Travel tint was covered before its scale tween began.");
            using (var traveled = view.GetTexture().GetImage())
                Require(!traveled.GetData().AsSpan().SequenceEqual(stock.GetData()), "Original travel tint did not reach the canvas.");
            screen.IsTraveling = false;
            edited.Modulate = new Color("877256");
            await Open(true, "post-travel");
            edited.Position += Vector2.Right * 3;
            Require(!PowerMapPathCpu.Cached, "Moving one original dot retained the cached drawing.");
            edited.Position -= Vector2.Right * 3;
            await Open(true, "after edit");
            edited.Material = blend;
            Require(!PowerMapPathCpu.Cached, "Live material replacement left a stale batch.");
            edited.Material = null;
            await Open(true, "restored material");
            var drawing = new Control();
            screen.AddChild(drawing);
            Require(!PowerMapPathCpu.Cached, "Entering drawing mode kept a static map cache active.");
            drawing.Free();
            await Open(true, "closed drawing tool");
            paths.MoveChild(edited, 0);
            Require(!PowerMapPathCpu.Cached, "Reordering dots retained the previous command order.");
            paths.MoveChild(edited, 3);
            await Open(true, "restored order");
            ModManager.Modded = true;
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Late MOD load left a stale batch.");
            ModManager.Modded = false;
            await Open(true, "stock session");
            screen.RemoveChild(map);
            Require(!PowerMapPathCpu.Cached, "Share viewport borrowed a cached map.");
            screen.AddChild(map);
            await RenderWarmupFrame();
            Require(!PowerMapPathCpu.Cached, "Tree re-entry resurrected a detached path.");
            Compare(stock);
            GD.Print("PASS: stock map paths, real atlas rotation/flip, input, edit, travel, zoom, locale, MOD and re-entry.");
        }
        finally
        {
            view.Free();
            NMapScreen.Instance = previous;
            net.Type = network;
            ModManager.Modded = modded;
            controller.IsUsingDirectionalNavigation = directional;
            LocManager.Instance.Language = language;
        }

        Control Branch(Control parent, string name)
        {
            var branch = new Control { Name = name, Size = view.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
            parent.AddChild(branch);
            branch.Owner = screen;
            return branch;
        }

        async Task Open(bool expected, string reason, bool compatible = true)
        {
            PowerMapPathCpu.Observe(screen, compatible);
            for (int i = 0; i < 5; ++i) await RenderWarmupFrame();
            Require(PowerMapPathCpu.Cached == expected, $"Map paths after {reason}: expected cached={expected}.");
        }

        void Compare(Image reference)
        {
            using var actual = view.GetTexture().GetImage();
            for (int y = 0; y < view.Size.Y; ++y)
                for (int x = 0; x < view.Size.X; ++x)
                {
                    Color delta = actual.GetPixel(x, y) - reference.GetPixel(x, y);
                    Require(Math.Max(Math.Abs(delta.R), Math.Max(Math.Abs(delta.G), Math.Abs(delta.B))) < 0.012f,
                        "Cached map paths changed atlas sampling, color or draw order.");
                }
        }
    }
}
