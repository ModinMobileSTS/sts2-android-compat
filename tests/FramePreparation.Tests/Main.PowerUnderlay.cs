using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Multiplayer.Game
{
    public enum NetGameType { Singleplayer, Host }
    public sealed partial class RunManager
    {
        public Network NetService { get; } = new();
        public sealed class Network { public NetGameType Type; }
    }
}
namespace MegaCrit.Sts2.Core.Combat
{
    public sealed class CombatManager
    {
        public static CombatManager Instance { get; } = new();
        public bool IsPaused, IsInProgress, IsEnemyTurnStarted;
    }
}
namespace MegaCrit.Sts2.Core.Rooms
{
    public enum CombatRoomMode { ActiveCombat, VisualOnly }
}
namespace MegaCrit.Sts2.Core.Nodes
{
    public partial class NSceneContainer : Control { }
    public partial class NRun : Control { public Control GlobalUi; }
}
namespace MegaCrit.Sts2.Core.Nodes.Rooms
{
    public partial class NCombatRoom
    {
        public CombatRoomMode Mode;
        public Control SceneContainer, Background;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Combat
{
    public partial class NCreature : Control { }
    public partial class NCombatSceneContainer : Control
    {
        public int Ticks;
        public override void _Process(double delta) => ++Ticks;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Map
{
    public partial class NMapScreen
    {
        public static NMapScreen Instance;
        public bool IsOpen;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Capstones
{
    public partial class NCapstoneContainer : Control
    {
        public static NCapstoneContainer Instance;
        public Control CurrentCapstoneScreen;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens
{
    public partial class NCardPileScreen : Control { }
    public partial class NDeckViewScreen : Control { }
    public partial class NCapstoneSubmenuStack : Control { public NRunSubmenuStack Stack; }
    public partial class NRunSubmenuStack : Control
    {
        public Control Current;
        public Control Peek() => Current;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu
{
    public partial class NPauseMenu : Control { }
}

public partial class Main
{
    private async Task CheckPowerUnderlay(Harmony harmony, NGame game)
    {
        const string mark = "_sts2_combat_snapshot";
        const string screens = "res://scenes/screens/";
        if (HasPowerPack && ExpectPowerSaving)
        {
            // Only bypass the game assembly MVID: exercise both the real Ready
            // postfix and the mounted pack's scene hashes when available.
            harmony.Patch(AccessTools.DeclaredMethod(typeof(NCombatRoom), "_Ready"),
                postfix: new HarmonyMethod(typeof(PowerUnderlay), "Ready"));
        }
        var view = new SubViewport { Size = new Vector2I(96, 64), World2D = new World2D(), GuiSnapControlsToPixels = false,
            Disable3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        var manager = CombatManager.Instance;
        var net = RunManager.Instance.NetService;
        try
        {
            var run = new NRun { SceneFilePath = "res://scenes/run.tscn" };
            var holder = Add(run, new NSceneContainer { Name = "RoomContainer", SceneFilePath = "res://scenes/scene_container.tscn" }, run);
            var room = NCombatRoom.Instance = new NCombatRoom { SceneFilePath = "res://scenes/rooms/combat_room.tscn" };
            holder.AddChild(room);
            var scene = Add(room, new NCombatSceneContainer { Name = "CombatSceneContainer", ZIndex = -10, Position = new Vector2(3, 2) }, room);
            room.SceneContainer = scene;
            var bg = Add(scene, new Control { Name = "BgContainer" }, room);
            Add(scene, new Control { Name = "BackCombatVfxContainer" }, room);
            var allies = Add(scene, new Control { Name = "AllyContainer" }, room);
            var enemies = Add(scene, new Control { Name = "EnemyContainer" }, room);
            var world = room.Background = new Control { SceneFilePath = "res://scenes/backgrounds/overgrowth/overgrowth_background.tscn" };
            bg.AddChild(world);
            var sky = new ColorRect { Color = Colors.Red, Position = new Vector2(-24, -24), Size = new Vector2(160, 112) };
            world.AddChild(sky);
            foreach (var container in new[] { allies, enemies })
            {
                var actor = new NCreature { SceneFilePath = "res://scenes/combat/creature.tscn" };
                container.AddChild(actor);
                actor.AddChild(new ColorRect { Color = Colors.Blue, Position = new Vector2(container == allies ? 12 : 64, 12), Size = new Vector2(16, 18) });
            }
            var hand = Add(room, new ColorRect { Name = "CombatUi", Color = Colors.White, Position = new Vector2(0, 52), Size = new Vector2(96, 12) }, room);
            var ui = run.GlobalUi = Add(run, new Control { Name = "GlobalUi", ZAsRelative = false }, run);
            var map = NMapScreen.Instance = Add(ui, new NMapScreen { Name = "MapScreen", SceneFilePath = screens + "map/map_screen.tscn", Visible = false }, run);
            var mapShade = Shade(map, map, "Backstop");
            mapShade.Modulate = new Color(1, 1, 1, 0.85f);
            var caps = NCapstoneContainer.Instance = Add(ui, new NCapstoneContainer { Name = "CapstoneScreenContainer" }, run);
            var shade = Shade(caps, run, "CapstoneBackstop");
            var pile = new NCardPileScreen { SceneFilePath = screens + "card_pile_screen.tscn", Size = view.Size };
            var deck = new NDeckViewScreen { SceneFilePath = screens + "deck_view_screen.tscn", Visible = false };
            var menus = Add(caps, new NCapstoneSubmenuStack { SceneFilePath = screens + "capstone_submenu_stack.tscn", Visible = false }, run);
            menus.Stack = Add(menus, new NRunSubmenuStack { Name = "Submenus" }, menus);
            menus.Stack.Current = new NPauseMenu { SceneFilePath = screens + "pause_menu/pause_menu.tscn" };
            menus.Stack.AddChild(menus.Stack.Current);
            caps.AddChild(pile);
            caps.AddChild(deck);
            var cursor = new ColorRect { Color = Colors.Yellow, Size = new Vector2(8, 8), Position = new Vector2(40, 18), MouseFilter = Control.MouseFilterEnum.Ignore };
            pile.AddChild(cursor);
            bool clicked = false;
            pile.GuiInput += e => clicked |= e is InputEventMouseButton { Pressed: true };
            manager.IsInProgress = true;
            view.AddChild(run);
            if (!HasPowerPack) PowerUnderlay.Observe(room);
            caps.CurrentCapstoneScreen = pile;
            manager.IsPaused = true;
            shade.Modulate = new Color(1, 1, 1, 0.2f);
            ActiveScreenContext.Instance.Update();
            await Settle(false, "opening fade");
            shade.Modulate = Colors.White;
            await Draw();
            int live = Objects();
            await Draw();
            Require(room.HasMeta(mark) == ExpectPowerSaving, "Card pile did not acquire its own underlay");
            using (var image = view.GetTexture().GetImage()) Pixel(image, 32, 20, Colors.Red, 0.149f, "first capture frame");
            Require(Objects() == live - (ExpectPowerSaving ? 2 : 0), "The two actor draws and sky must collapse to one underlay draw");
            int ticks = scene.Ticks;
            cursor.Position += new Vector2(10, 0);
            hand.Color = Colors.Lime;
            sky.Color = Colors.Lime;
            using (var press = new InputEventMouseButton { Position = new Vector2(40, 16), ButtonIndex = MouseButton.Left, Pressed = true })
            {
                view.PushInput(press, true);
                press.Pressed = false;
                view.PushInput(press, true);
            }
            await Draw();
            Require(clicked && scene.Ticks > ticks && scene.IsVisibleInTree() && scene.GetParent() == room, "Snapshot must not steal UI events or pause, hide or move the scene");
            using (var image = view.GetTexture().GetImage())
            {
                var expected = ExpectPowerSaving ? Colors.Red : Colors.Lime;
                Pixel(image, 42, 21, expected, 0.149f, "stale foreground in snapshot");
                Pixel(image, 52, 21, Colors.Yellow, 1, "live overlay");
                Pixel(image, 16, 15, Colors.Blue, 0.149f, "camera offset");
                Pixel(image, 14, 15, expected, 0.149f, "camera offset edge");
                Pixel(image, 40, 58, Colors.Lime, 0.149f, "live hand");
            }
            shade.Modulate = Colors.Transparent;
            manager.IsPaused = false;
            pile.Hide();
            caps.CurrentCapstoneScreen = null;
            ActiveScreenContext.Instance.Update();
            Require(!room.HasMeta(mark), "Close must synchronously restore the renderer parent");
            await Draw();
            using (var image = view.GetTexture().GetImage()) Pixel(image, 42, 21, Colors.Lime, 1, "first live frame");
            manager.IsPaused = map.IsOpen = map.Visible = true;
            ActiveScreenContext.Instance.Update();
            await Settle(ExpectPowerSaving, "map");
            sky.Color = Colors.Red;
            await Draw();
            using (var image = view.GetTexture().GetImage()) Pixel(image, 42, 21, ExpectPowerSaving ? Colors.Lime : Colors.Red, 0.277f, "map underlay");
            scene.Position += Vector2.Right;
            await Draw();
            Require(!room.HasMeta(mark), "Motion must immediately abandon the cached pose");
            await Settle(ExpectPowerSaving, "settled camera");
            room.Position = new Vector2(6, 0);
            await Settle(ExpectPowerSaving, "room projection");
            using (var image = view.GetTexture().GetImage())
            {
                Pixel(image, 22, 16, Colors.Blue, 0.277f, "room projection edge");
                Pixel(image, 21, 16, Colors.Red, 0.277f, "room projection outside edge");
            }
            view.Size = new Vector2I(100, 64);
            Require(!room.HasMeta(mark), "Resize must relinquish the original target synchronously");
            await Settle(false, "partial shade");
            shade.Size = mapShade.Size = view.Size;
            await Settle(ExpectPowerSaving, "resize");
            map.IsOpen = map.Visible = false;
            deck.Visible = true;
            caps.CurrentCapstoneScreen = deck;
            shade.Modulate = Colors.White;
            ActiveScreenContext.Instance.Update();
            await Settle(ExpectPowerSaving, "deck switch");
            deck.Hide();
            menus.Show();
            caps.CurrentCapstoneScreen = menus;
            ActiveScreenContext.Instance.Update();
            await Settle(ExpectPowerSaving, "pause");
            holder.RemoveChild(room);
            Require(!room.HasMeta(mark), "Detached room retained a target");
            holder.AddChild(room);
            await Settle(ExpectPowerSaving, "same room reentry");
            holder.RemoveChild(room);
            room.RequestReady();
            holder.AddChild(room);
            await Settle(ExpectPowerSaving, "requested Ready on reentry");
            using var material = new ShaderMaterial { Shader = new Shader { Code = "shader_type canvas_item;" } };
            caps.Modulate = Colors.Transparent;
            await Settle(false, "faded overlay parent");
            caps.Modulate = Colors.White;
            await Settle(ExpectPowerSaving, "visible overlay parent");
            shade.Material = material;
            await Settle(false, "unknown backstop");
            shade.Material = null;
            scene.Material = material;
            await Settle(false, "unknown material");
            scene.Material = null;
            await Settle(ExpectPowerSaving, "ordinary material restored");
            ModManager.Modded = true;
            await Settle(false, "MOD");
            ModManager.Modded = false;
            net.Type = NetGameType.Host;
            ActiveScreenContext.Instance.Update();
            await Settle(false, "network game");
            net.Type = NetGameType.Singleplayer;
            manager.IsEnemyTurnStarted = true;
            ActiveScreenContext.Instance.Update();
            await Settle(false, "enemy turn");
            manager.IsEnemyTurnStarted = false;
            ActiveScreenContext.Instance.Update();
            await Settle(ExpectPowerSaving, "new pause");
            scene.AddChild(new ColorRect { Size = view.Size, Color = Colors.Yellow });
            await Draw();
            using (var image = view.GetTexture().GetImage()) Pixel(image, 42, 21, Colors.Yellow, 0.149f, "inserted room content");
            Require(!room.HasMeta(mark), "An unfamiliar room child remained frozen");
            GD.Print($"PASS: combat underlay saving={ExpectPowerSaving}, pile/deck/map/pause, first-frame pixels, input, transitions and reentry");

            int Objects() => view.GetRenderInfo(Viewport.RenderInfoType.Canvas, Viewport.RenderInfo.ObjectsInFrame);
            ColorRect Shade(Control parent, Node owner, string name) => Add(parent,
                new ColorRect { Name = name, Size = view.Size, Color = new Color(0, 0, 0, 0.85098f), MouseFilter = Control.MouseFilterEnum.Ignore }, owner);
            async Task Settle(bool expected, string step)
            {
                await Draw();
                await Draw();
                Require(room.HasMeta(mark) == expected, $"Combat snapshot {step}: expected captured={expected}");
            }
        }
        finally
        {
            manager.IsPaused = manager.IsInProgress = manager.IsEnemyTurnStarted = ModManager.Modded = false;
            net.Type = NetGameType.Singleplayer;
            view.Free();
            NCombatRoom.Instance = null;
            NMapScreen.Instance = null;
            NCapstoneContainer.Instance = null;
        }
        async Task Draw() => await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        static T Add<T>(Node parent, T child, Node owner) where T : Node
        {
            parent.AddChild(child);
            child.Owner = owner;
            return child;
        }
        static void Pixel(Image frame, int x, int y, Color color, float scale, string step)
        {
            var pixel = frame.GetPixel(x, y);
            Require(Mathf.Abs(pixel.R - color.R * scale) < 0.015f && Mathf.Abs(pixel.G - color.G * scale) < 0.015f &&
                Mathf.Abs(pixel.B - color.B * scale) < 0.015f, $"Combat snapshot {step}: {pixel}, expected {color} x {scale}");
        }
    }
}
