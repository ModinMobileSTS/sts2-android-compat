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
        extends Node
        var listener: Node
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
        using var script = new GDScript { SourceCode = AudioSink };
        Require(script.Reload() == Error.Ok, "Audio sink failed to compile");
        var manager = NAudioManager.Instance = new NAudioManager();
        var proxy = new Node { Name = "Proxy" };
        var listener = new Node2D();
        var sink = new Node();
        sink.SetScript(script);
        sink.Set("listener", listener);
        manager.AddChild(proxy);
        manager.AddChild(listener);
        manager.AddChild(sink);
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
            Require(Locked(), "Could not exercise listener ownership change");
            sink.Set("listener", proxy);
            Remove();
            Require(Locked(), "Removing the old listener unpinned its replacement");
            sink.Set("listener", listener);
            sink.Set("locked", false);
            Attach();
            ModManager.Modded = true;
            manager.PlayOneShot(click, 1f);
            Require(!Locked() && manager.Fallbacks == 3 && Count("starts") == 3, "Late MOD did not restore original dispatch and tracking");
            ModManager.Modded = false;
            Remove();
            Attach();
            proxy.Free();
            Require(!Locked(), "Proxy teardown left the listener locked");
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
