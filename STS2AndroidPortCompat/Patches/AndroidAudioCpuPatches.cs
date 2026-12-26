using System;
using Godot;
using MegaCrit.Sts2.Core.Combat;

namespace STS2Mobile.Patches;

// OpenSL is already paused by Godot on focus loss. FMOD runs independently;
// its Studio bus pause retains the music timeline without touching one-shots,
// ambience, device enumeration or the global Studio command/callback pump.
internal static class AndroidAudioCpuPatches
{
    private const string Music = "bus:/master/music";
    private static GodotObject _ownedBus;

    internal static void Suspend()
    {
        try
        {
            if (_ownedBus != null || !PowerOptimizationPolicy.StockOnly ||
                CombatManager.Instance is not { IsInProgress: false } || !BuiltInOutputOnly())
                return;

            var server = Engine.GetSingleton("FmodServer");
            if (server == null || !server.HasMethod("get_bus") || !server.HasMethod("update"))
                return;
            var bus = server.Call("get_bus", Music).AsGodotObject();
            if (!Valid(bus) || !bus.HasMethod("get_path") || bus.Call("get_path").AsString() != Music ||
                !bus.HasMethod("get_paused") || !bus.HasMethod("set_paused"))
                return;
            var paused = bus.Call("get_paused");
            if (paused.VariantType != Variant.Type.Bool || paused.AsBool())
                return;

            _ownedBus = bus;
            bus.Call("set_paused", true);
            server.Call("update");
            PatchHelper.Log("Android background audio: music pause submitted.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android background music pause failed: {exception.Message}");
            Resume();
        }
    }

    // Always release our own pause, even if settings, combat or route changed.
    internal static void Resume()
    {
        if (_ownedBus == null)
            return;
        try
        {
            if (Valid(_ownedBus))
            {
                _ownedBus.Call("set_paused", false);
                Engine.GetSingleton("FmodServer").Call("update");
                PatchHelper.Log("Android background audio: music resume submitted.");
            }
            _ownedBus = null;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android background music resume failed: {exception.Message}");
        }
    }

    private static bool Valid(GodotObject bus) => GodotObject.IsInstanceValid(bus) &&
        bus.GetClass() == "FmodBus" && bus.HasMethod("is_valid") && bus.Call("is_valid").AsBool();

    private static bool BuiltInOutputOnly()
    {
        // The shim's isBluetoothOn() also returns false on enumeration failure.
        // Require a positive list of exclusively built-in Android outputs instead.
        var wrapper = Engine.GetSingleton("JavaClassWrapper");
        var shim = wrapper?.Call("wrap", "org.fmod.FMOD").AsGodotObject();
        if (shim == null)
            return false;
        var devices = shim.Call("getDevices", 2); // AudioManager.GET_DEVICES_OUTPUTS
        if (devices.VariantType != Variant.Type.PackedInt32Array)
            return false;
        bool builtIn = false;
        foreach (int id in devices.AsInt32Array())
        {
            var type = shim.Call("getDeviceType", id);
            if (type.VariantType != Variant.Type.Int) return false;
            // Android also lists the modem's TYPE_TELEPHONY transmit port on
            // phones with no accessories. It is not a media playback device.
            int kind = type.AsInt32();
            if (kind == 18) continue;
            // TYPE_BUILTIN_EARPIECE, TYPE_BUILTIN_SPEAKER, TYPE_BUILTIN_SPEAKER_SAFE
            if (kind is not (1 or 2 or 24)) return false;
            builtIn = true;
        }
        return builtIn;
    }
}
