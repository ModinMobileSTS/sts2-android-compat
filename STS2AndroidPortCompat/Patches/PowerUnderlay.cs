using System;
using System.Runtime.CompilerServices;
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
using MegaCrit.Sts2.Core.Runs;
using RS = Godot.RenderingServer;

namespace STS2Mobile.Patches;

// A paused encounter, not a screenshot of the window. Keep the live hand, combat
// UI, effects in front of the actors and every GlobalUi screen on their own canvas.
internal static class PowerUnderlay
{
    private const string Run = "res://scenes/run.tscn", Host = "res://scenes/scene_container.tscn";
    private const string Room = "res://scenes/rooms/combat_room.tscn", Actor = "res://scenes/combat/creature.tscn";
    private const string Screens = "res://scenes/screens/", Map = Screens + "map/map_screen.tscn";
    private const string Pile = Screens + "card_pile_screen.tscn", Deck = Screens + "deck_view_screen.tscn";
    private const string Stack = Screens + "capstone_submenu_stack.tscn", Pause = Screens + "pause_menu/pause_menu.tscn";
    private const string Art = "res://scenes/backgrounds/";
    private static bool? _stock;
    private static readonly ConditionalWeakTable<NCombatSceneContainer, Watch> Watches = new();
    private static class Names
    {
        internal static readonly StringName Captured = "_sts2_combat_snapshot";
    }

    internal static bool Covers(Control background) => NCombatRoom.Instance is { } room &&
        room.Background == background && room.HasMeta(Names.Captured);

    internal static void Apply(Harmony harmony)
    {
        if (ShaderCompatibilityPatches.PowerSavingEnabled && PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly))
            PatchHelper.Patch(harmony, typeof(NCombatRoom), nameof(Node._Ready),
                postfix: PatchHelper.Method(typeof(PowerUnderlay), nameof(Ready)));
    }

    private static string Digest(string scene) => PowerSavingBackgrounds.IsStock(scene) && FileAccess.FileExists(scene)
        ? FileAccess.GetSha256(scene) : null;

    // Content of the stock scene boundaries, not just the requested paths. The
    // actual shaders and skeletons are rendered unchanged by the same renderer.
    private static bool StockScenes() =>
        Digest(Room) == "bf8895c89d8940217621434e168b6d9c9b4511e0eec16b6f13495bdc255e71af" &&
        Digest(Host) == "52cbf85817d9832ef4a83a5e6dd016a9f1084e6b65bd150c5a1346cc24977ab4" &&
        Digest(Actor) == "0c6e0f4893a713864f69befb8dc5c8da2bd84cd024c16604d617ff71aaf249cf" &&
        Digest(Run) is "8152af78f744b62ee454c0f3ce51e7bf580ffdab297668f2f71eae55652f240f" or
            "a34129a6a8a4abfadddb0cbe9dd40ff46e979d0d504983d0240668458f95cee6" or
            "d52f9964c6a79febccb10c81045fb045156706f06768777232d722145c156a81" &&
        Digest(Pile) == "e3ed3ac178271fd4e7048d472483555cdf6b8e76e8312163759eda495521a80d" &&
        Digest(Deck) is "b58b9c2ddf3c73e5fd6faac6dea4ef2be52886d2a5bddeee16fc4db3aa9bfb48" or
            "b2d0f0f41012cb69e5d147634023555a31ca3cbb1ed042a25903bd7b95bfa640" &&
        Digest(Stack) == "cfd2c84d48d2c2e038f32fe47e74e6b73308e815ca4c4f73d9e5b679d834829a" &&
        Digest(Pause) == "bc7fedffc274e1f741d0f4e6efa2fc19921da977e555f0da57d6b62115f9b3bb" &&
        Digest(Map) is "d7faaa9424b93dc59efd7e9a32c4dbe6d3af1738cbbc8368fa28d8329ef6aa05" or
            "ec8b827e10f69fc270480fe248c4d531b7f31cebecb3df8da20aa52fb2a30667" or
            "ed5075042394283cd80fb6340fee04787eb8f86d13a294894d2145930f38fb71";

    private static void Ready(NCombatRoom __instance)
    {
        if (__instance.GetType() == typeof(NCombatRoom) && __instance.SceneFilePath == Room &&
            !ModManager.IsRunningModded() && (_stock ??= StockScenes())) Observe(__instance);
    }

    internal static void Observe(NCombatRoom room)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || room.Mode != CombatRoomMode.ActiveCombat ||
            room.GetParent() is not NSceneContainer { SceneFilePath: Host } host ||
            host.GetParent() is not NRun { SceneFilePath: Run } run || host.Owner != run ||
            run.GetNodeOrNull<Node>("RoomContainer") != host || room.SceneContainer is not NCombatSceneContainer scene ||
            scene.GetType() != typeof(NCombatSceneContainer) || scene.Owner != room || scene.GetParent() != room ||
            room.GetNodeOrNull<Node>("CombatSceneContainer") != scene || room.HasMeta(Names.Captured) ||
            RS.GetCurrentRenderingMethod() is not ("gl_compatibility" or "mobile" or "forward_plus") || Watches.TryGetValue(scene, out _)) return;
        var watch = new Watch(room, scene, run.GetInstanceId());
        Watches.Add(scene, watch); // RequestReady can accompany an ordinary tree reentry.
        scene.TreeEntered += watch.Enter;
        scene.TreeExiting += watch.Exit;
        watch.Enter();
    }

    private static bool Plain(Control item) => item.Material == null && !item.UseParentMaterial && !item.TopLevel &&
        !item.ShowBehindParent && !item.YSortEnabled && !item.ClipContents && item.ClipChildren == CanvasItem.ClipChildrenMode.Disabled &&
        item.VisibilityLayer == 1 && item.Modulate == Colors.White && item.SelfModulate == Colors.White;

    private static bool Paused(NCombatRoom room) => CombatManager.Instance is { IsPaused: true, IsInProgress: true, IsEnemyTurnStarted: false } &&
        RunManager.Instance.NetService?.Type == NetGameType.Singleplayer &&
        NGame.Instance?.Transition?.InTransition == false && NCombatRoom.Instance == room && room.Mode == CombatRoomMode.ActiveCombat &&
        !room.IsQueuedForDeletion() && !ModManager.IsRunningModded();

    private sealed class Watch(NCombatRoom room, NCombatSceneContainer scene, ulong runId)
    {
        private Viewport _view;
        private Control _screen, _bg, _background, _allies, _enemies, _back;
        private ColorRect _shade;
        private Vector2I _size;
        private uint _mask;
        private Transform2D _projection, _pose;
        private Rid _target, _canvas, _quad;

        internal void Enter()
        {
            if (scene.GetParent() != room || room.GetParent()?.GetParent()?.GetInstanceId() != runId) return;
            ActiveScreenContext.Instance.Updated += Refresh;
            Refresh();
        }

        internal void Exit()
        {
            ActiveScreenContext.Instance.Updated -= Refresh;
            Stop();
        }

        private void Refresh()
        {
            Stop();
            if (!Paused(room) || room.GetParent()?.GetParent() is not NRun run || run.GetInstanceId() != runId ||
                run.GlobalUi is not { } ui || ui.Owner != run || ui.GetParent() != run ||
                NCapstoneContainer.Instance is not { } caps || caps.GetParent() != ui || caps.Owner != run) return;
            Control screen;
            ColorRect shade;
            if (caps.CurrentCapstoneScreen == null)
            {
                if (NMapScreen.Instance is not { IsOpen: true, SceneFilePath: Map } map || map.GetType() != typeof(NMapScreen) ||
                    map.Owner != run || map.GetParent() != ui) return;
                screen = map;
                shade = map.GetNodeOrNull<ColorRect>("Backstop");
                if (shade?.Owner != map) return;
            }
            else
            {
                if (caps.CurrentCapstoneScreen is not Control current || current.GetParent() != caps) return;
                switch (current)
                {
                    case NCardPileScreen { SceneFilePath: Pile } when current.GetType() == typeof(NCardPileScreen):
                    case NDeckViewScreen { SceneFilePath: Deck } when current.GetType() == typeof(NDeckViewScreen):
                        break;
                    case NCapstoneSubmenuStack { SceneFilePath: Stack } menus when current.GetType() == typeof(NCapstoneSubmenuStack) &&
                        menus.Stack?.Peek() is NPauseMenu { SceneFilePath: Pause } pause && pause.GetType() == typeof(NPauseMenu) &&
                        pause.IsVisibleInTree() && pause.GetParent() == menus.Stack && menus.Stack.GetParent() == menus:
                        break;
                    default: return;
                }
                screen = current;
                shade = caps.GetNodeOrNull<ColorRect>("CapstoneBackstop");
                if (shade?.Owner != run) return;
            }
            using var script = shade.GetScript();
            if (script.VariantType != Variant.Type.Nil || shade.GetChildCount(true) != 0 || !screen.IsInsideTree() ||
                scene.GetChildCount(true) != 4 || scene.GetNodeOrNull<Control>("BgContainer") is not { } bg ||
                scene.GetNodeOrNull<Control>("AllyContainer") is not { } allies || scene.GetNodeOrNull<Control>("EnemyContainer") is not { } enemies ||
                scene.GetNodeOrNull<Control>("BackCombatVfxContainer") is not { } back || bg.GetIndex() != 0 || back.GetIndex() != 1 ||
                allies.GetIndex() != 2 || enemies.GetIndex() != 3 || bg.Owner != room || allies.Owner != room || enemies.Owner != room || back.Owner != room ||
                bg.GetChildCount(true) != 1 || room.Background is not { } background || background.GetParent() != bg ||
                background.SceneFilePath is not (Art + "overgrowth/overgrowth_background.tscn" or Art + "underdocks/underdocks_background.tscn" or
                    Art + "hive/hive_background.tscn" or Art + "glory/glory_background.tscn") || !PowerSavingBackgrounds.IsStock(background.SceneFilePath)) return;
            _view = room.GetViewport();
            _screen = screen;
            _shade = shade;
            _bg = bg;
            _background = background;
            _allies = allies;
            _enemies = enemies;
            _back = back;
            _view.SizeChanged += Restore;
            if (_view is Window window)
            {
                window.FocusExited += Restore;
                window.FocusEntered += Restore;
            }
            _bg.ChildOrderChanged += Stop;
            _screen.TreeExiting += Stop;
            _shade.TreeExiting += Stop;
            _background.TreeExiting += Stop;
            scene.ChildOrderChanged += Stop;
            _allies.ChildOrderChanged += Restore;
            _enemies.ChildOrderChanged += Restore;
            _back.ChildOrderChanged += Restore;
            RS.FramePreDraw += Draw;
        }

        // The only other stock entity in EnemyContainer is a non-drawing
        // positioning scene. Don't scan skeletons, effects or any UI subtree.
        private static bool Actors(Control container)
        {
            int count = container.GetChildCount(true);
            if (count is < 1 or > 24) return false;
            bool found = false;
            for (int i = 0; i < count; ++i)
            {
                if (container.GetChild(i, true) is not Control child || !Plain(child) || child.ZIndex != 0) return false;
                if (child.GetType() == typeof(NCreature) && child.SceneFilePath == Actor) { found = true; continue; }
                if (child.GetType() != typeof(Control) || !child.SceneFilePath.StartsWith("res://scenes/encounters/", StringComparison.Ordinal) ||
                    !PowerSavingBackgrounds.IsStock(child.SceneFilePath) || child.HasConnections(CanvasItem.SignalName.Draw)) return false;
                using var script = child.GetScript();
                if (script.VariantType != Variant.Type.Nil) return false;
                for (int j = 0; j < child.GetChildCount(true); ++j)
                    if (child.GetChild(j, true) is not Marker2D marker || marker.GetChildCount(true) != 0) return false;
            }
            return found;
        }

        private bool Settled()
        {
            if (_view is Window window && !window.HasFocus() || !_screen.IsVisibleInTree() || _screen.IsQueuedForDeletion() ||
                !_shade.IsVisibleInTree() || !_background.IsVisibleInTree() || room.ZIndex != 0 ||
                !scene.IsVisibleInTree() || scene.ZIndex != -10 || !scene.ZAsRelative || !Plain(scene) || !Plain(room) ||
                !Plain(_screen) || !Plain(_background) || !Plain(_allies) || !Plain(_enemies) || !Plain(_bg) ||
                _bg.ZIndex != 0 || _allies.ZIndex != 0 || _enemies.ZIndex != 0 || !_allies.IsVisibleInTree() || !_enemies.IsVisibleInTree() ||
                _back.GetChildCount(true) != 0 || _shade.Material != null || _shade.UseParentMaterial || _shade.VisibilityLayer != 1 ||
                _shade.Color is not { R: 0, G: 0, B: 0, A: > 0.84f and < 0.86f } || _shade.SelfModulate != Colors.White ||
                _shade.Modulate.A < (_screen is NMapScreen ? 0.849f : 0.999f) || _shade.GetGlobalTransformWithCanvas() != Transform2D.Identity ||
                _shade.Size.X + 1 < _view.GetVisibleRect().Size.X || _shade.Size.Y + 1 < _view.GetVisibleRect().Size.Y ||
                _view.UseHdr2D || _view.TransparentBg || _view.Msaa2D != Viewport.Msaa.Disabled || (_view.CanvasCullMask & 1) == 0 ||
                _view.Snap2DTransformsToPixel || _view.Snap2DVerticesToPixel || _view.GuiSnapControlsToPixels ||
                _view.CanvasItemDefaultTextureFilter != Viewport.DefaultCanvasItemTextureFilter.Linear ||
                _view.CanvasItemDefaultTextureRepeat != Viewport.DefaultCanvasItemTextureRepeat.Disabled || scene.IsPhysicsInterpolatedAndEnabled()) return false;
            // The dimmer must itself reach the viewport, unmasked and at full
            // strength. A visible ColorRect can still have a fading ancestor.
            for (var parent = _screen.GetParent() as Control; parent != null && parent is not NRun; parent = parent.GetParent() as Control)
                if (parent.Modulate != Colors.White || parent.ClipContents || parent.Material != null || parent.VisibilityLayer != 1) return false;
            for (var parent = room.GetParent() as CanvasItem; parent != null; parent = parent.GetParent() as CanvasItem)
                if (parent is not Control control || !Plain(control) || control.ZIndex != 0) return false;
            return true;
        }

        private void Draw()
        {
            if (_view == null) return;
            if (!Paused(room) || (_screen is NMapScreen map ? !map.IsOpen || NCapstoneContainer.Instance?.CurrentCapstoneScreen != null
                : NCapstoneContainer.Instance?.CurrentCapstoneScreen != _screen) ||
                _screen is NCapstoneSubmenuStack stack && stack.Stack?.Peek() is not NPauseMenu { Visible: true }) { Stop(); return; }
            if (!Settled()) { Restore(); return; }
            var native = (Vector2I)(_view.GetVisibleRect().Size * _view.GetStretchTransform().Scale.Abs()).Round();
            var size = PowerSavingScenery.EffectiveSize(_view.GetViewportRid(), native);
            if (size.X is < 2 or > 4096 || size.Y is < 2 or > 4096 || (long)size.X * size.Y > 5 * 1024 * 1024) { Restore(); return; }
            var projection = room.GetViewportTransform() * room.GetGlobalTransform();
            if (size != native) projection = projection.Scaled((Vector2)size / native);
            var pose = scene.GetTransform();
            if (_size != size || _projection != projection || _pose != pose || _mask != _view.CanvasCullMask)
            {
                Restore(); // Camera shake, resize and renderer-only combat scaling all stay live until stable.
                _size = size;
                _projection = projection;
                _pose = pose;
                _mask = _view.CanvasCullMask;
                return;
            }
            if (_target.IsValid) return;
            if (!projection.IsFinite() || Mathf.IsZeroApprox(projection.Determinant()) || !pose.IsFinite() ||
                Mathf.IsZeroApprox(pose.Determinant()) || !Actors(_allies) || !Actors(_enemies) ||
                room.HasMeta(Names.Captured)) { Stop(); return; }
            Capture();
        }

        private void Capture()
        {
            // Allocate and verify the attachment *before* redirecting anything.
            // A native texture name is not a readback of the framebuffer.
            _target = RS.ViewportCreate();
            if (!_target.IsValid) { Stop(); return; }
            RS.ViewportSetDisable3D(_target, true);
            RS.ViewportSetSize(_target, _size.X, _size.Y);
            var texture = RS.ViewportGetTexture(_target);
            if (!texture.IsValid || RS.TextureGetNativeHandle(texture) == 0) { Stop(); return; }
            RS.ViewportSetParentViewport(_target, _view.GetViewportRid());
            RS.ViewportSetCanvasCullMask(_target, _mask);
            RS.ViewportSetGlobalCanvasTransform(_target, _projection);
            _canvas = RS.CanvasCreate();
            RS.ViewportAttachCanvas(_target, _canvas);
            _quad = RS.CanvasItemCreate();
            RS.CanvasItemSetParent(_quad, room.GetCanvasItem());
            RS.CanvasItemSetZIndex(_quad, scene.ZIndex);
            RS.CanvasItemSetTransform(_quad, _projection.AffineInverse());
            RS.CanvasItemSetDefaultTextureFilter(_quad, RS.CanvasItemTextureFilter.Nearest);
            RS.CanvasItemAddTextureRect(_quad, new Rect2(Vector2.Zero, _size), texture);
            // Only the renderer parent changes. The Control remains in its
            // original scene with live input, processing, signals and tweens.
            room.SetMeta(Names.Captured, true);
            RS.CanvasItemSetParent(scene.GetCanvasItem(), _canvas);
            RS.ViewportSetUpdateMode(_target, RS.ViewportUpdateMode.Once);
            RS.ViewportSetActive(_target, true); // The child renders before the consuming viewport.
        }

        private void Restore()
        {
            _size = default;
            if (!_target.IsValid) return;
            if (_quad.IsValid)
            {
                // TopLevel reparents its RID to the world canvas on its own.
                if (!scene.TopLevel) RS.CanvasItemSetParent(scene.GetCanvasItem(), room.GetCanvasItem());
                room.RemoveMeta(Names.Captured);
                RS.FreeRid(_quad);
                RS.FreeRid(_canvas);
                _quad = _canvas = default;
            }
            RS.FreeRid(_target);
            _target = default;
        }

        private void Stop()
        {
            if (_view == null) return;
            RS.FramePreDraw -= Draw;
            _view.SizeChanged -= Restore;
            if (_view is Window window)
            {
                window.FocusExited -= Restore;
                window.FocusEntered -= Restore;
            }
            _bg.ChildOrderChanged -= Stop;
            _screen.TreeExiting -= Stop;
            _shade.TreeExiting -= Stop;
            _background.TreeExiting -= Stop;
            scene.ChildOrderChanged -= Stop;
            _allies.ChildOrderChanged -= Restore;
            _enemies.ChildOrderChanged -= Restore;
            _back.ChildOrderChanged -= Restore;
            Restore();
            _view = null;
            _screen = _bg = _background = _allies = _enemies = _back = null;
            _shade = null;
        }
    }
}
