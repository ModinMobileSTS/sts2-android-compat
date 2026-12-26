using System;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using Update = Godot.SubViewport.UpdateMode;

namespace STS2Mobile.Patches;

internal static class PowerMapDrawings
{
    private const string Folder = "res://scenes/screens/map/";
    private const string Surface = Folder + "map_drawing.tscn";
    private const string Pen = Folder + "map_line_draw.tscn";
    private const string Eraser = Folder + "map_line_erase.tscn";
    private const string Shaders = "res://shaders/map_drawing/";
    private const string Trails = "res://images/packed/vfx/";
    private static FieldInfo _viewport;
    private static bool? _stock;

    internal static void Apply(Harmony harmony)
    {
        if (PerformanceGameBuild.IsCompatible(typeof(NMapDrawings).Assembly)) Install(harmony);
    }

    private static void Install(Harmony harmony)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled) return;
        var host = typeof(NMapDrawings);
        var state = host.GetNestedType("DrawingState", BindingFlags.NonPublic);
        var field = state?.GetField("drawViewport", BindingFlags.Public | BindingFlags.Instance);
        if (field?.FieldType != typeof(SubViewport)) return;
        var method = AccessTools.DeclaredMethod(host, "SetVisibleLater", [state]);
        if (method?.ReturnType != typeof(Task) || method.IsStatic || method.GetMethodBody() == null ||
            Harmony.GetPatchInfo(method)?.Owners.Count > 0) return;
        try
        {
            _viewport = field;
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(PowerMapDrawings), nameof(Created)));
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Power saving unavailable for map drawings: {error.Message}");
        }
    }

    // One task per player, not per stroke. Let the original finish its Always
    // initialization, visibility preference and final WhenVisible assignment.
    private static void Created(NMapDrawings __instance, object __0, Task __result)
    {
        if (__instance.GetType() != typeof(NMapDrawings) || ModManager.IsRunningModded() ||
            _viewport.GetValue(__0) is not SubViewport view) return;
        ulong owner = __instance.GetInstanceId();
        __result.GetAwaiter().OnCompleted(() =>
        {
            if (__result.IsCompletedSuccessfully) Callable.From(() => Observe(view, owner, false)).CallDeferred();
        });
    }

    private static bool Stock(string scene, string digest) => PowerSavingBackgrounds.IsStock(scene) &&
        FileAccess.FileExists(scene) && FileAccess.GetSha256(scene) == digest;

    private static bool Native(GodotObject value)
    {
        using var script = value.GetScript();
        return script.VariantType == Variant.Type.Nil;
    }

    private static void Observe(SubViewport view, ulong owner, bool entering)
    {
        if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree() || view.IsQueuedForDeletion() ||
            view.GetParent() is not Control { SceneFilePath: Surface } root || root.GetParent() is not NMapDrawings host ||
            host.GetInstanceId() != owner || host.Owner is not NMapScreen { SceneFilePath: Folder + "map_screen.tscn" } screen ||
            screen.GetType() != typeof(NMapScreen) || screen.GetNodeOrNull<Node>("TheMap/Drawings") != host ||
            !(_stock ??= PowerSavingBackgrounds.IsStock(screen.SceneFilePath) &&
                Stock(Surface, "9ff9034b3a24ea7e120cdd0ee790a516d7c2022e812e7739673d95ef8ea4e649") &&
                Stock(Pen, "75d861d25529c3766646eee0234feb37cf2e4660ac82b7bb64137fb980951f3a") &&
                Stock(Eraser, "8dc41413c54fe2a7f34195e7e7e0b4603e53a351bcdd8f2a85f83612dbbabf9c")) ||
            root.GetChildCount(true) != 2 || root.Material != null || root.UseParentMaterial || !Native(root) ||
            root.GetNodeOrNull<Node>("DrawViewport") != view || view.Owner != root || !Native(view) ||
            view.Size != new Vector2I(960, 1620) || !view.TransparentBg || !view.Disable3D ||
            view.RenderTargetUpdateMode != Update.WhenVisible || view.RenderTargetClearMode != SubViewport.ClearMode.Always ||
            root.GetNodeOrNull<TextureRect>("DrawViewportTextureRect") is not { } image || image.Owner != root ||
            image.GetChildCount(true) != 0 || !Native(image) || image.UseParentMaterial ||
            image.Material is not CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.PremultAlpha, NextPass: null } blend || !Native(blend) ||
            image.Texture is not ViewportTexture texture || texture.GetLocalScene() != root || !Native(texture)) return;
        using var path = texture.ViewportPath;
        if (path.ToString() != "DrawViewport") return;
        new Drawing(view, root, image, owner).Start(entering);
    }

    private sealed class Drawing(SubViewport view, Control root, TextureRect image, ulong owner)
    {
        private readonly record struct Brush(ShaderMaterial Material, Shader Shader, CompressedTexture2D Texture);
        private Brush _pen, _eraser;

        internal void Start(bool entering)
        {
            root.ChildOrderChanged += Stop;
            root.ScriptChanged += Stop;
            image.ScriptChanged += Stop;
            image.PropertyListChanged += Stop;
            image.ChildOrderChanged += Stop;
            view.ScriptChanged += Stop;
            view.SizeChanged += Stop;
            view.TreeExiting += Exit;
            view.ChildEnteredTree += Added;
            view.ChildExitingTree += Removed;
            view.ChildOrderChanged += Redraw;
            view.RenderTargetUpdateMode = Update.Once;
            // Saved lines may already exist. On tree reentry the children will
            // emit ChildEnteredTree after the viewport's own TreeEntered.
            if (!entering)
                for (int i = 0, count = view.GetChildCount(true); i < count; ++i)
                    if (!Attach(view.GetChild(i, true))) { Stop(); return; }
        }

        private void Added(Node node)
        {
            if (!Attach(node)) Stop();
        }

        private bool Attach(Node node)
        {
            if (node is not Line2D line || !Native(line) || line.GetChildCount(true) != 0 || line.UseParentMaterial ||
                line.HasConnections(CanvasItem.SignalName.Draw) || line.Texture is not CompressedTexture2D trail ||
                line.Material is not ShaderMaterial { Shader: { } shader, NextPass: null } material) return false;
            var scene = line.SceneFilePath;
            if (scene is not (Pen or Eraser)) return false;
            bool erase = scene == Eraser;
            ref var brush = ref (erase ? ref _eraser : ref _pen);
            if (brush.Material == null)
            {
                if (!Native(material) || !Native(shader) || !Native(trail) ||
                    !material.ResourcePath.StartsWith(scene + "::", StringComparison.Ordinal) ||
                    trail.ResourcePath != (erase ? Trails + "trail3.png" : Trails + "trail2.png") ||
                    !PowerSavingBackgrounds.IsStock(trail.ResourcePath + ".import") || !PowerSavingBackgrounds.IsStock(trail.LoadPath) ||
                    shader.ResourcePath != (erase ? Shaders + "line_erase.gdshader" : Shaders + "line_draw.gdshader") ||
                    !PowerSavingBackgrounds.IsStock(shader.ResourcePath) || ShaderCodeHash.Compute(shader.Code.ReplaceLineEndings("\n")) !=
                    (erase ? "3DBECDA0B4D43DB415F9B555E7795D2D8B0548962DD8D6767FBA50F8F624075F" :
                             "F6D6C627A6C42F5B788002B4060286E69173EE9A3A11DAA05281A82BF40F1852")) return false;
                brush = new Brush(material, shader, trail);
                material.Changed += Stop;
                shader.Changed += Stop;
                trail.Changed += Stop;
            }
            else if (brush.Material != material || brush.Shader != shader || brush.Texture != trail) return false;
            line.Draw += Redraw;
            line.VisibilityChanged += Redraw;
            line.PropertyListChanged += Stop; // CanvasItem material replacement.
            line.ScriptChanged += Stop;
            line.ChildOrderChanged += Stop;
            return true;
        }

        // Godot coalesces Line2D point/width/color edits before emitting Draw.
        // The renderer consumes Once, but SubViewport keeps reporting Once;
        // every redraw must re-arm it even if the node's value looks unchanged.
        private void Redraw()
        {
            if (view.RenderTargetUpdateMode == Update.Once) view.RenderTargetUpdateMode = Update.Once;
        }

        private void Removed(Node node)
        {
            if (node is not Line2D line || !line.IsConnected(CanvasItem.SignalName.Draw, Callable.From(Redraw))) return;
            line.Draw -= Redraw;
            line.VisibilityChanged -= Redraw;
            line.PropertyListChanged -= Stop;
            line.ScriptChanged -= Stop;
            line.ChildOrderChanged -= Stop;
        }

        private void Exit()
        {
            Stop();
            Reenter(view, owner);
        }

        private static void Reenter(SubViewport target, ulong id) => target.Connect(Node.SignalName.TreeEntered,
            Callable.From(() => Observe(target, id, true)), (uint)GodotObject.ConnectFlags.OneShot);

        private void Stop()
        {
            root.ChildOrderChanged -= Stop;
            root.ScriptChanged -= Stop;
            image.ScriptChanged -= Stop;
            image.PropertyListChanged -= Stop;
            image.ChildOrderChanged -= Stop;
            view.ScriptChanged -= Stop;
            view.SizeChanged -= Stop;
            view.TreeExiting -= Exit;
            view.ChildEnteredTree -= Added;
            view.ChildExitingTree -= Removed;
            view.ChildOrderChanged -= Redraw;
            for (int i = 0, count = view.GetChildCount(true); i < count; ++i) Removed(view.GetChild(i, true));
            Release(_pen);
            Release(_eraser);
            if (view.RenderTargetUpdateMode == Update.Once) view.RenderTargetUpdateMode = Update.WhenVisible;
        }

        private void Release(Brush brush)
        {
            if (brush.Material == null) return;
            brush.Material.Changed -= Stop;
            brush.Shader.Changed -= Stop;
            brush.Texture.Changed -= Stop;
        }
    }
}
