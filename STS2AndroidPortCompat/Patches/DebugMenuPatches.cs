#nullable enable annotations
using System;
using System.IO;
using Godot;
using HarmonyLib;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

public static class DebugMenuPatches
{
    private const string Tag = "[PerformanceOverlay]";
    private const string EnableFlagRelativePath = "launcher/enable_debug_menu.flag";
    private const string BootstrapScriptPath = "res://addons/sts2_mobile_debug_menu/debug_menu_bootstrap.gd";
    private const string NodeName = "STS2MobileDebugMenuBootstrap";
    private static bool _installed;
    private static Node? _fullOverlay;
    private static Vector2I _renderTargetSize;

    // Display setup can precede the deferred overlay install. Zero means the
    // renderer size is not known yet, never a request for native resolution.
    internal static void ReportRenderTarget(Vector2I size)
    {
        if (_renderTargetSize == size)
            return;
        _renderTargetSize = size;
        if (GodotObject.IsInstanceValid(_fullOverlay))
            _fullOverlay.Set("render_target_size", size);
    }

    public static void Apply(Harmony _)
    {
        var mode = ReadMode();
        if (mode == null)
            return;

        try
        {
            Callable.From(() => InstallWhenReady(mode)).CallDeferred();
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"{Tag} schedule failed: {exception}");
        }
    }

    private static string? ReadMode()
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDir, EnableFlagRelativePath);
            if (!File.Exists(path))
                return null;

            return File.ReadAllText(path).Trim() switch
            {
                "1" or "full" => "full", // Older launchers wrote a boolean marker.
                "minimal" => "minimal",
                "compact" => "compact",
                _ => null,
            };
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"{Tag} flag read failed: {exception.Message}");
            return null;
        }
    }

    private static void InstallWhenReady(string mode)
    {
        if (_installed)
            return;

        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null)
        {
            Callable.From(() => InstallWhenReady(mode)).CallDeferred();
            return;
        }

        try
        {
            ShaderCompatibilityPatches.EnsureOverlayPackLoadedForDiagnostics();

            if (tree.Root.GetNodeOrNull(NodeName) != null)
            {
                _installed = true;
                return;
            }

            var script = ResourceLoader.Load<Script>(BootstrapScriptPath, null, ResourceLoader.CacheMode.Ignore);
            if (script == null)
            {
                PatchHelper.Log($"{Tag} bootstrap script missing: {BootstrapScriptPath}");
                return;
            }

            var node = new Node { Name = NodeName, ProcessMode = Node.ProcessModeEnum.Always };
            node.SetScript(script);
            node.Set("overlay_mode", mode);
            if (mode == "full")
            {
                _fullOverlay = node;
                node.Set("render_target_size", _renderTargetSize);
            }
            tree.Root.AddChild(node);
            _installed = true;
            PatchHelper.Log($"{Tag} installed debug menu bootstrap in {mode} mode.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"{Tag} install failed: {exception}");
        }
    }
}
