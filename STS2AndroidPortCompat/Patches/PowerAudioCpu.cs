using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.TestSupport;

namespace STS2Mobile.Patches;

// Keep FmodManager's command, callback and bank pump at its original cadence.
// Touch neither the stream/mixer configuration nor any playing event.
internal static class PowerAudioCpu
{
    private const string Proxy = "res://src/gdscript/audio_manager_proxy.gd";
    private const string Bytecode = Proxy + "c";
    private const string Remap = Proxy + ".remap";
    private static readonly StringName Play = "try_play";
    private static Node2D _helper;
    private static Node _proxy;
    private static bool _reported;

    internal static void Apply(Harmony harmony)
    {
        if (!PowerOptimizationPolicy.StockOnly || !Engine.HasSingleton("FmodServer")) return;
        var manager = NAudioManager.Instance;
        if (manager == null || manager.GetType() != typeof(NAudioManager) || !manager.IsNodeReady()) return;
        var proxy = manager.GetNodeOrNull<Node>("Proxy");
        var listener = manager.GetNodeOrNull<Node2D>("FmodListener2D");
        if (proxy == null || listener == null || listener.GetClass() != "FmodListener2D" ||
            !listener.IsNodeReady() || listener.GetChildCount(true) != 0 || !KnownProxy()) return;
        using var script = proxy.GetScript();
        using var attached = listener.GetScript();
        if (script.AsGodotObject() is not GDScript { ResourcePath: Proxy or Bytecode } ||
            attached.VariantType != Variant.Type.Nil) return;

        var server = Engine.GetSingleton("FmodServer");
        if (server.GetClass() != "FmodServer" || !server.HasMethod("check_event_path") ||
            !server.HasMethod("create_event_instance") || !ClassDB.ClassHasMethod("FmodEvent", "set_volume") ||
            !ClassDB.ClassHasMethod("FmodEvent", "start") || !ClassDB.ClassHasMethod("FmodEvent", "release")) return;
        Install(harmony, server, proxy, listener);
    }

    // The proxy is a compiled resource on desktop exports. Don't bypass a
    // replacement script or assume a .gd path identifies its bytecode.
    internal static bool KnownProxy() => PowerSavingBackgrounds.IsStock(Bytecode) && PowerSavingBackgrounds.IsStock(Remap) &&
        FileAccess.FileExists(Bytecode) && FileAccess.FileExists(Remap) &&
        FileAccess.GetSha256(Bytecode) == "4fc30d10a67bd68d1ba57bc4bf214218fb8b6375e2df60341b86f960f094f1bb" &&
        FileAccess.GetSha256(Remap) == "1c923c319eaf9fd5b4c72a4a85364214b915f11738f991d99ec1c269e2825e13";

    internal static void Install(Harmony harmony, GodotObject server, Node proxy, Node2D listener)
    {
        var type = typeof(NAudioManager);
        var plain = AccessTools.DeclaredMethod(type, "PlayOneShot", [typeof(string), typeof(float)]);
        var keyed = AccessTools.DeclaredMethod(type, "PlayOneShot", [typeof(string), typeof(Dictionary<string, float>), typeof(float)]);
        if (_helper != null || plain?.ReturnType != typeof(void) || plain.IsStatic || keyed?.ReturnType != typeof(void) ||
            keyed.IsStatic || AccessTools.DeclaredField(type, "_audioNode")?.FieldType != typeof(Node) ||
            Harmony.GetPatchInfo(plain)?.Owners.Count > 0 || Harmony.GetPatchInfo(keyed)?.Owners.Count > 0) return;

        using var script = new GDScript { SourceCode = HelperSource };
        if (script.Reload() != Error.Ok) return;
        harmony.Patch(plain, prefix: new HarmonyMethod(typeof(PowerAudioCpu), nameof(Plain)));
        var helper = new Node2D();
        helper.SetScript(script);
        listener.AddChild(helper, false, Node.InternalMode.Back);
        if (!helper.IsInsideTree())
        {
            helper.Free();
            return;
        }
        _helper = helper;
        _proxy = proxy;
        helper.TreeExiting += Detach;
        using var locked = helper.Call("attach_audio", server, proxy);
        PatchHelper.Log($"Android foreground audio: plain SFX enabled, static listener={locked.AsBool()}.");
    }

    private static void Detach()
    {
        _helper = null;
        _proxy = null;
    }

    private static bool Plain(Node ____audioNode, string __0, float __1)
    {
        if (_helper == null || !ReferenceEquals(_proxy, ____audioNode) || TestMode.IsOn || string.IsNullOrEmpty(__0)) return true;
        if (ModManager.IsRunningModded())
        {
            _helper.Call("retire").Dispose();
            return true;
        }
        using Variant path = __0;
        ReadOnlySpan<Variant> args = [path, __1];
        using var result = _helper.Call(Play, args);
        // Only a pre-dispatch refusal can replay the original path. Never
        // start a second voice after a failed creation/start/release.
        if (result.VariantType == Variant.Type.Bool && !result.AsBool()) return true;
        if (!_reported && result.VariantType == Variant.Type.Bool)
        {
            _reported = true;
            PatchHelper.Log("Android foreground audio: plain SFX dispatched.");
        }
        return false;
    }

    // A private child observes changes without polling, replacing a game
    // script, or crossing the managed boundary for each FMOD event handle.
    private const string HelperSource = """
        extends Node2D
        var audio: Object
        var pinned := false

        func attach_audio(server: Object, proxy: Node) -> bool:
            audio = server
            proxy.tree_exiting.connect(retire)
            proxy.script_changed.connect(retire)
            get_parent().script_changed.connect(retire)
            for method in [&"get_listener_number", &"get_object_attached_to_listener", &"get_listener_lock", &"set_listener_lock", &"get_listener_transform2d"]:
                if not audio.has_method(method):
                    return false
            if audio.get_listener_number() != 1 or audio.get_object_attached_to_listener(0) != get_parent() or audio.get_listener_lock(0):
                return false
            # Only reuse a pose already submitted by the original bridge.
            if global_transform != Transform2D.IDENTITY or audio.get_listener_transform2d(0) != global_transform:
                return false
            set_notify_transform(true)
            audio.set_listener_lock(0, true)
            pinned = audio.get_listener_lock(0)
            return pinned

        func unpin():
            if not pinned:
                return
            pinned = false
            set_notify_transform(false)
            if is_instance_valid(audio) and audio.get_listener_number() > 0 and audio.get_object_attached_to_listener(0) == get_parent() and audio.get_listener_lock(0):
                audio.set_listener_lock(0, false)

        func _notification(what):
            if pinned and (what == NOTIFICATION_EXIT_TREE or (what == NOTIFICATION_TRANSFORM_CHANGED and global_transform != Transform2D.IDENTITY)):
                unpin()

        func retire():
            unpin()
            audio = null
            queue_free()

        func try_play(path: String, volume: float):
            if not is_instance_valid(audio) or not audio.check_event_path(path):
                return false
            var voice = audio.create_event_instance(path)
            if voice == null:
                return null
            voice.set_volume(volume)
            voice.start()
            voice.release()
            return true
        """;
}
