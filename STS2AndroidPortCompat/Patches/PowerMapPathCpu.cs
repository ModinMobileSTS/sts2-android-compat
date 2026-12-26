#if STS2_TARGET_1130 || NATIVE_GODOT
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using RS = Godot.RenderingServer;

namespace STS2Mobile.Patches;

// The 115 map builds paths from plain map_dot TextureRects. Never intercept CreatePath:
// it also serves the Blitz top bar and consumes the game's chaotic RNG per tick.
internal static class PowerMapPathCpu
{
    private const string Map = "res://scenes/screens/map/map_screen.tscn";
    private const string Dot = "res://scenes/ui/map_dot.tscn";
    private const string Art = "res://images/atlases/compressed_atlas";
    private const string Sprite = Art + ".sprites/map_dot.tres";
    private static bool? _stock;
    private static PathCache _current;
    internal static bool Cached => _current?.Showing == true;

    internal static void Apply(Harmony harmony)
    {
        var type = typeof(NMapScreen);
        if (!PowerOptimizationPolicy.Enabled || PerformanceGameBuild.Series(type.Assembly) != 115) return;
        var open = AccessTools.DeclaredMethod(type, "Open", [typeof(bool)]);
        if (open?.ReturnType != type || open.IsStatic || open.GetMethodBody() == null) return;
        foreach (var method in new[] { open, AccessTools.DeclaredMethod(type, "CreatePath"),
                     AccessTools.DeclaredMethod(type, "SetMap"), AccessTools.DeclaredMethod(type, "TravelToMapCoord") })
            if (method == null || Harmony.GetPatchInfo(method)?.Owners.Any(id => id != harmony.Id) == true) return;
        try
        {
            harmony.Patch(open, postfix: new HarmonyMethod(typeof(PowerMapPathCpu), nameof(Opened)));
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Map path cache unavailable: {error.Message}");
        }
    }

    private static void Opened(NMapScreen __instance, Node ____drawingInput)
    {
        if (____drawingInput == null) Observe(__instance, PowerOptimizationPolicy.StockOnly);
    }

    private static bool Original(string resource, string hash) => PowerSavingBackgrounds.IsStock(resource) &&
        FileAccess.FileExists(resource) && FileAccess.GetSha256(resource) == hash;

    private static bool Native(GodotObject item)
    {
        using var script = item.GetScript();
        return script.VariantType == Variant.Type.Nil;
    }

    private static bool Plain(Control item) => item.Visible && !item.TopLevel && !item.ShowBehindParent &&
        !item.YSortEnabled && item.ZAsRelative && item.ZIndex == 0 && item.VisibilityLayer == 1 &&
        item.Material == null && !item.UseParentMaterial && !item.ClipContents &&
        item.ClipChildren == CanvasItem.ClipChildrenMode.Disabled && item.SelfModulate == Colors.White &&
        item.TextureFilter == CanvasItem.TextureFilterEnum.ParentNode && item.TextureRepeat == CanvasItem.TextureRepeatEnum.ParentNode &&
        item.MouseFilter == Control.MouseFilterEnum.Ignore && !item.HasConnections(CanvasItem.SignalName.Draw) && Native(item);

    internal static void Observe(NMapScreen screen, bool compatible)
    {
        if (_current != null || !PowerOptimizationPolicy.StockForBuild(compatible) || screen != NMapScreen.Instance ||
            screen.GetType() != typeof(NMapScreen) || screen.SceneFilePath != Map || !screen.IsOpen || !screen.IsVisibleInTree() ||
            RunManager.Instance.NetService?.Type != NetGameType.Singleplayer || string.IsNullOrEmpty(LocManager.Instance?.Language) ||
            !(_stock ??= Original(Map, "ed5075042394283cd80fb6340fee04787eb8f86d13a294894d2145930f38fb71") &&
                Original(Dot, "081cccd5e59efb949e428ea756e6f9817890498ebe90671db32546a8e0bf51a7") &&
                PowerSavingBackgrounds.IsStock(Sprite) && PowerSavingBackgrounds.IsStock(Art + ".png.import")) ||
            screen.GetNodeOrNull<Control>("TheMap") is not { } map || map.GetType() != typeof(Control) || map.Owner != screen ||
            map.GetChildCount(true) != 5 || !Plain(map) || map.GetNodeOrNull<Control>("Paths") is not { } paths ||
            paths.GetType() != typeof(Control) || paths.Owner != screen || paths.GetIndex() != 1 || !Plain(paths) ||
            paths.GetTransform() != Transform2D.Identity || paths.Modulate != Colors.White || paths.IsPhysicsInterpolatedAndEnabled() ||
            paths.GetChildCount(true) is < 16 or > 1024 || paths.GetChild(0) is not TextureRect { Texture: AtlasTexture atlas } ||
            atlas.ResourcePath != Sprite || !Native(atlas) || atlas.GetSize() != new Vector2(32, 32) ||
            atlas.Region != new Rect2(584, 4, 14, 25) || atlas.Margin != new Rect2(9, 3, 18, 7) ||
            atlas.Atlas is not CompressedTexture2D sheet || !Native(sheet) || sheet.ResourcePath != Art + ".png" ||
            !PowerSavingBackgrounds.IsStock(sheet.LoadPath)) return;
        _current = new PathCache(screen, map, paths, atlas, sheet, compatible);
    }

    private sealed class PathCache
    {
        private readonly NMapScreen _screen;
        private readonly Control _map, _paths;
        private readonly Viewport _view;
        private readonly AtlasTexture _atlas;
        private readonly CompressedTexture2D _sheet;
        private readonly string _language;
        private readonly bool _compatible;
        private readonly TextureRect[] _dots;
        private readonly List<Rid> _runs = new();
        private readonly Action _invalidate;
        private Transform2D _pose;
        private Vector2 _lastOrigin;
        private Color _color;
        private Vector2 _scale;
        private int _next, _length;
        private static bool _reported;
        private Rid _root;
        internal bool Showing { get; private set; }

        internal PathCache(NMapScreen screen, Control map, Control paths, AtlasTexture atlas, CompressedTexture2D sheet, bool compatible)
        {
            _screen = screen;
            _map = map;
            _paths = paths;
            _view = screen.GetViewport();
            _atlas = atlas;
            _sheet = sheet;
            _language = LocManager.Instance.Language;
            _compatible = compatible;
            _dots = new TextureRect[paths.GetChildCount(true)];
            _invalidate = Stop;
            // A new drawing tool enters MapScreen directly. Removal of the
            // opening banner does not affect the Paths subtree or its order.
            screen.ChildEnteredTree += ScreenChildAdded;
            screen.VisibilityChanged += Stop;
            map.ChildOrderChanged += Stop;
            map.ItemRectChanged += Suspend;
            map.ScriptChanged += Stop;
            map.PropertyListChanged += Stop;
            paths.ChildOrderChanged += Stop;
            paths.TreeExiting += Stop;
            paths.ItemRectChanged += Stop;
            paths.VisibilityChanged += Stop;
            paths.ScriptChanged += Stop;
            paths.PropertyListChanged += Stop;
            atlas.Changed += Stop;
            sheet.Changed += Stop;
            _view.SizeChanged += Stop;
            _view.GuiFocusChanged += Focus;
            RS.FramePreDraw += Draw;
        }

        private void ScreenChildAdded(Node child) => Stop();

        private void Focus(Control control)
        {
            if (control == _screen || _screen.IsAncestorOf(control)) Suspend();
        }

        private void Draw()
        {
            // SetMap replaces the children; TravelToMapCoord sets IsTraveling BEFORE
            // its first await and is the only post-generation writer of tick tint.
            if (!PowerOptimizationPolicy.StockForBuild(_compatible) || _screen != NMapScreen.Instance ||
                !_screen.IsOpen || _screen.IsTraveling || _screen.IsQueuedForDeletion() || _screen.Material != null ||
                _screen.UseParentMaterial || RunManager.Instance.NetService?.Type != NetGameType.Singleplayer ||
                LocManager.Instance?.Language != _language || _paths.Modulate != Colors.White || _paths.UseParentMaterial ||
                _map.Scale != Vector2.One || _map.Rotation != 0 || _map.UseParentMaterial ||
                _paths.GetTransform() != Transform2D.Identity || _view.GuiSnapControlsToPixels ||
                _view.Snap2DTransformsToPixel || _view.Snap2DVerticesToPixel || _view.UseHdr2D ||
                _view.CanvasItemDefaultTextureFilter != Viewport.DefaultCanvasItemTextureFilter.Linear ||
                _view.CanvasItemDefaultTextureRepeat != Viewport.DefaultCanvasItemTextureRepeat.Disabled)
            {
                Stop();
                return;
            }
            var pose = _paths.GetViewportTransform() * _paths.GetGlobalTransform();
            if (!pose.IsFinite() || Mathf.IsZeroApprox(pose.Determinant()) ||
                _pose != default && (_pose.X != pose.X || _pose.Y != pose.Y))
            {
                Stop();
                return;
            }
            if (_map.Modulate != Colors.White || pose != _pose ||
                NControllerManager.Instance?.IsUsingDirectionalNavigation != false || _view is Window window && !window.HasFocus())
            {
                _pose = pose;
                Suspend();
                return;
            }
            if (Showing) return;
            if (!_root.IsValid)
            {
                _root = RS.CanvasItemCreate();
                RS.CanvasItemSetVisible(_root, false);
                RS.CanvasItemSetParent(_root, _map.GetCanvasItem());
                RS.CanvasItemSetDrawIndex(_root, _paths.GetIndex());
            }
            // Do not move hundreds of native reads/connections onto an opening
            // frame. Until all slices agree the renderer still sees only Paths.
            int end = Math.Min(_dots.Length, _next + 24);
            while (_next < end)
            {
                if (_paths.GetChild(_next, true) is not TextureRect dot || !Append(dot)) { Stop(); return; }
                _dots[_next++] = dot;
            }
            if (_next < _dots.Length) return;
            if (_runs.Count * 2 >= _next) { Stop(); return; }
            RS.CanvasItemSetVisible(_paths.GetCanvasItem(), false);
            RS.CanvasItemSetVisible(_root, true);
            Showing = true;
            if (!_reported)
            {
                _reported = true;
                PatchHelper.Log($"Power optimization: {_dots.Length} map dots in {_runs.Count} runs.");
            }
        }

        private bool Append(TextureRect dot)
        {
            if (dot.GetType() != typeof(TextureRect) || dot.Texture != _atlas || dot.SceneFilePath != Dot ||
                dot.GetChildCount(true) != 0 || dot.IsQueuedForDeletion() || !Plain(dot) || dot.FlipV ||
                dot.ExpandMode != TextureRect.ExpandModeEnum.IgnoreSize || dot.StretchMode != TextureRect.StretchModeEnum.KeepAspectCentered ||
                dot.Size != new Vector2(16, 16) || dot.PivotOffset != new Vector2(8, 8)) return false;
            var transform = dot.GetTransform();
            var scale = dot.Scale;
            var tint = dot.Modulate;
            if (!transform.IsFinite() || scale != Vector2.One && scale != Vector2.One * 1.2f) return false;
            // Bound the spatial culling loss. Runs share the original Paths transform,
            // material, color and scale. Keep jitter and rotation as local commands,
            // never flatten the quads or sort by color across a traveled edge.
            if (_length is 0 or 16 || tint != _color || scale != _scale ||
                _lastOrigin.DistanceSquaredTo(transform.Origin) > 96 * 96)
            {
                var batch = RS.CanvasItemCreate();
                RS.CanvasItemSetParent(batch, _root);
                RS.CanvasItemSetDrawIndex(batch, _next);
                RS.CanvasItemSetModulate(batch, tint);
                _runs.Add(batch);
                _length = 0;
                _color = tint;
                _scale = scale;
            }
            var run = _runs[^1];
            RS.CanvasItemAddSetTransform(run, transform);
            // The stock source including margins is square. Use AtlasTexture's own
            // region/flip handling, exactly as TextureRect's KeepAspectCentered.
            _atlas.DrawRect(run, new Rect2(0, 0, dot.FlipH ? -16 : 16, 16), false);
            ++_length;
            _lastOrigin = transform.Origin;
            dot.Draw += _invalidate;
            dot.ItemRectChanged += _invalidate;
            dot.VisibilityChanged += _invalidate;
            dot.ScriptChanged += _invalidate;
            dot.PropertyListChanged += _invalidate;
            dot.ChildOrderChanged += _invalidate;
            return true;
        }

        private void Suspend()
        {
            if (!Showing) return;
            Showing = false;
            RS.CanvasItemSetVisible(_root, false);
            RS.CanvasItemSetVisible(_paths.GetCanvasItem(), _paths.Visible);
        }

        private void Stop()
        {
            if (_current != this) return;
            _current = null;
            RS.FramePreDraw -= Draw;
            Suspend();
            _screen.ChildEnteredTree -= ScreenChildAdded;
            _screen.VisibilityChanged -= Stop;
            _map.ChildOrderChanged -= Stop;
            _map.ItemRectChanged -= Suspend;
            _map.ScriptChanged -= Stop;
            _map.PropertyListChanged -= Stop;
            _paths.ChildOrderChanged -= Stop;
            _paths.TreeExiting -= Stop;
            _paths.ItemRectChanged -= Stop;
            _paths.VisibilityChanged -= Stop;
            _paths.ScriptChanged -= Stop;
            _paths.PropertyListChanged -= Stop;
            _atlas.Changed -= Stop;
            _sheet.Changed -= Stop;
            _view.SizeChanged -= Stop;
            _view.GuiFocusChanged -= Focus;
            for (int i = 0; i < _next; ++i)
            {
                var dot = _dots[i];
                if (!GodotObject.IsInstanceValid(dot)) continue;
                dot.Draw -= _invalidate;
                dot.ItemRectChanged -= _invalidate;
                dot.VisibilityChanged -= _invalidate;
                dot.ScriptChanged -= _invalidate;
                dot.PropertyListChanged -= _invalidate;
                dot.ChildOrderChanged -= _invalidate;
            }
            foreach (var run in _runs) RS.FreeRid(run);
            if (_root.IsValid) RS.FreeRid(_root);
        }
    }
}
#endif
