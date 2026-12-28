using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.TestSupport;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.TestSupport
{
    public static class TestMode { public static bool IsOn; }
}

namespace MegaCrit.Sts2.Core.Nodes.Audio
{
    public partial class NAudioManager : Node
    {
        public static NAudioManager Instance { get; set; }
        private Node _audioNode;
        public int Fallbacks;
        public float Parameter;
        public override void _Ready() => _audioNode = GetNode<Node>("Proxy");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void PlayOneShot(string path, float gain)
        {
            if (!TestMode.IsOn) PlayOneShot(path, new(), gain);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void PlayOneShot(string path, Dictionary<string, float> args, float gain)
        {
            Fallbacks++;
            Parameter = args.GetValueOrDefault("impact");
        }
    }
}

public partial class Main
{
    // Exercise the actual script and Harmony field injection against a local
    // event sink. The renderer fixture must not open an Android audio device.
    private const string AudioSink = """
        extends RefCounted
        var listener: Node
        signal android_silent_speaker(value)
        var watching := false
        var direct := false
        func _sts2_audible_v1(value):
            direct = value
            return direct
        var muted := false
        var mute_writes := 0
        var paused := false
        var live := true
        var path := "bus:/master"
        func watchSpeaker(enable): watching = enable
        func get_bus(_path): return self
        func is_valid(): return live
        func get_path(): return path
        func get_mute(): return muted
        func get_paused(): return paused
        func set_mute(value):
            mute_writes += 1
            muted = value
        var locked := false
        var writes := 0
        var present := true
        var failed := false
        var starts := 0
        var releases := 0
        var gain := -1.0
        var heard := -1.0
        func get_listener_number(): return 1
        func get_listener_lock(index): return locked
        func get_listener_transform2d(index): return Transform2D.IDENTITY
        func get_object_attached_to_listener(index): return listener
        func set_listener_lock(index, value):
            writes += 1
            locked = value
        func check_event_path(path): return present and path == "event:/sfx/click"
        func create_event_instance(path):
            gain = -1.0
            return null if failed else self
        func set_volume(volume): gain = volume
        func start():
            starts += 1
            heard = gain
        func release(): releases += 1
        """;

    private async Task CheckPowerAudio(Harmony harmony, NGame game)
    {
        if (HasPowerPack) Require(PowerAudioCpu.KnownProxy(), "Unexpected stock audio proxy bytecode or remap");
        if (HasPowerPack) Require(PowerAudioCpu.KnownMaster(), "Unexpected original master bank");
        using var script = new GDScript { SourceCode = AudioSink };
        Require(script.Reload() == Error.Ok, "Audio sink failed to compile");
        var manager = NAudioManager.Instance = new NAudioManager();
        var proxy = new Node { Name = "Proxy" };
        var listener = new Node2D();
        using var sink = new RefCounted();
        sink.SetScript(script);
        sink.Set("listener", listener);
        manager.AddChild(proxy);
        manager.AddChild(listener);
        game.AddChild(manager);
        var plain = AccessTools.DeclaredMethod(typeof(NAudioManager), "PlayOneShot", [typeof(string), typeof(float)]);
        var keyed = AccessTools.DeclaredMethod(typeof(NAudioManager), "PlayOneShot", [typeof(string), typeof(Dictionary<string, float>), typeof(float)]);
        const string click = "event:/sfx/click";
        bool Locked() => sink.Get("locked").AsBool();
        int Count(string key) => sink.Get(key).AsInt32();
        void Attach() => PowerAudioCpu.Install(harmony, sink, proxy, listener);
        void Remove()
        {
            if (listener.GetChildCount(true) > 0) listener.GetChild(0, true).Free();
            harmony.Unpatch(plain, HarmonyPatchType.Prefix, harmony.Id);
        }
        try
        {
            PowerAudioCpu.Apply(harmony);
            Require(Harmony.GetPatchInfo(plain)?.Owners.Count is not > 0, "Admitted unknown audio host");
            if (!ExpectPowerSaving) return;
            harmony.Patch(keyed, postfix: new HarmonyMethod(typeof(Main), nameof(AdjustSound)));
            Attach();
            manager.PlayOneShot(click, .25f);
            Require(!Locked() && manager.Parameter == -1, "Bypassed the parameterized overload's other owner");
            harmony.Unpatch(keyed, HarmonyPatchType.Postfix, harmony.Id);
            manager.Fallbacks = 0;
            sink.Set("locked", true);
            Attach();
            Remove();
            Require(Locked() && Count("writes") == 0, "Released another listener owner's lock");
            sink.Set("locked", false);
            Attach();
            await Frame();
            await Frame();
            Require(Locked() && Count("writes") == 1, "Static listener not retained across frames");
            PowerAudioCpu.WatchSpeaker(sink);
            void Speaker(int silent) => sink.EmitSignal("android_silent_speaker", silent);
            bool Muted() => sink.Get("muted").AsBool();
            Require(sink.Get("watching").AsBool(), "No speaker subscription");
            sink.Set("muted", true);
            Speaker(1);
            Speaker(0);
            Require(Muted() && Count("mute_writes") == 0, "Cleared someone else's mute");
            sink.Set("muted", false);
            sink.Set("path", "bus:/master/music");
            Speaker(1);
            sink.Set("path", "bus:/master");
            sink.Set("paused", true);
            Speaker(1);
            sink.Set("paused", false);
            sink.Set("live", false);
            Speaker(1);
            Require(!Muted() && Count("mute_writes") == 0, "Wrong, paused or unloaded bus was changed");
            sink.Set("live", true);
            Speaker(1);
            Speaker(1);
            Require(Muted() && Count("mute_writes") == 1, "Did not acquire exactly one master bus mute");
            Speaker(-1);
            Require(!Muted() && Count("mute_writes") == 2, "Unknown output kept the game silent");
            Speaker(1);
            listener.GetChild(0, true).Notification((int)Node.NotificationApplicationPaused);
            Require(!Muted() && Count("mute_writes") == 4, "Foreground mute leaked into a background pause");
            Speaker(1);
            manager.PlayOneShot(click, 0f);
            Require(sink.Get("heard").AsSingle() == 0 && Count("releases") == 1, "Silent sample warmup became audible or was dropped");
            manager.PlayOneShot(click, .375f);
            manager.PlayOneShot(click, .375f);
            Require(Count("starts") == 3 && Count("releases") == 3 && sink.Get("heard").AsSingle() == .375f && manager.Fallbacks == 0,
                "Overlapping shots must play once each with their original gain");
            manager.PlayOneShot(click, new() { ["impact"] = 2 }, .5f);
            Require(manager.Fallbacks == 1 && manager.Parameter == 2, "Lost a named event parameter");
            TestMode.IsOn = true;
            manager.PlayOneShot(click, 1f);
            TestMode.IsOn = false;
            sink.Set("present", false);
            manager.PlayOneShot(click, 1f);
            Require(Count("starts") == 3 && manager.Fallbacks == 2, "Missing bank or test mode bypassed original handling");
            sink.Set("present", true);
            sink.Set("failed", true);
            manager.PlayOneShot(click, 1f);
            Require(Count("starts") == 3 && manager.Fallbacks == 2, "Failed creation retried the same event");
            sink.Set("failed", false);
            listener.Position = new Vector2(3, 2);
            await Frame();
            await Frame();
            Require(!Locked() && Count("writes") == 2, "A moving listener remained locked");
            listener.Position = Vector2.Zero;
            Remove();
            Attach();
            Require(!Muted() && !sink.Get("watching").AsBool(), "Mixer subscription survived observer removal");
            Require(Locked(), "Could not exercise listener ownership change");
            sink.Set("listener", proxy);
            Remove();
            Require(Locked(), "Removing the old listener unpinned its replacement");
            sink.Set("listener", listener);
            sink.Set("locked", false);
            Attach();
            PowerAudioCpu.WatchSpeaker(sink);
            listener.GetChild(0, true).Call("enable_playback").Dispose();
            Speaker(1);
            Require(sink.Get("direct").AsBool(), "Silent-speaker mode detached normal playback");
            ModManager.Modded = true;
            manager.PlayOneShot(click, 1f);
            Require(!Muted() && !sink.Get("direct").AsBool(), "Late MOD inherited the foreground mute or DSP state");
            Require(!Locked() && manager.Fallbacks == 3 && Count("starts") == 3, "Late MOD did not restore original dispatch and tracking");
            ModManager.Modded = false;
            Remove();
            Attach();
            PowerAudioCpu.WatchSpeaker(sink);
            listener.GetChild(0, true).Call("enable_playback").Dispose();
            Speaker(1);
            proxy.Free();
            Require(!Muted() && !Locked() && !sink.Get("direct").AsBool(), "Proxy teardown left a mixer mute, DSP change or listener lock");
            GD.Print("PASS: mixer silence ownership, wake, lifecycle and late MOD release.");
            GD.Print("PASS: foreground FMOD gain, release, bank, listener ownership and MOD fallback.");
        }
        finally
        {
            TestMode.IsOn = false;
            ModManager.Modded = false;
            harmony.Unpatch(keyed, HarmonyPatchType.Postfix, harmony.Id);
            Remove();
            manager.Free();
            NAudioManager.Instance = null;
        }
    }

    private static void AdjustSound(NAudioManager __instance) => __instance.Parameter = -1;
}
