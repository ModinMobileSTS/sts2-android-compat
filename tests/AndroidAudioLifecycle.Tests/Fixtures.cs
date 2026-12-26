using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Saves;

// Minimal API shapes, not copied game code. No frames are advanced: this models
// Android suspending rendering immediately after delivering lifecycle notifications.
namespace Godot
{
    public class Node
    {
        public const int NotificationExitTree = 11;
        public const int NotificationWMWindowFocusIn = 1004;
        public const int NotificationWMWindowFocusOut = 1005;
        public const int NotificationApplicationResumed = 2014;
        public const int NotificationApplicationPaused = 2015;
        public const int NotificationApplicationFocusIn = 2016;
        public const int NotificationApplicationFocusOut = 2017;
    }
    public class Tween { public void Kill() { } }
    public static class OS
    {
        public static string Platform = "Android";
        public static string GetName() => Platform;
    }
    public static class Engine
    {
        public static FmodServer Audio = new();
        public static GodotObject GetSingleton(string name) => name switch
        {
            "FmodServer" => Audio,
            "JavaClassWrapper" => Audio.Route,
            _ => null
        };
    }
    public readonly struct Variant(object value)
    {
        public enum Type { Nil, Bool, Int, PackedInt32Array }
        public Type VariantType => value switch { bool => Type.Bool, int => Type.Int, int[] => Type.PackedInt32Array, _ => Type.Nil };
        public bool AsBool() => (bool)value;
        public int AsInt32() => (int)value;
        public int[] AsInt32Array() => (int[])value;
        public string AsString() => (string)value;
        public GodotObject AsGodotObject() => (GodotObject)value;
    }
    public abstract class GodotObject
    {
        public static bool IsInstanceValid(GodotObject obj) => obj != null;
        public string GetClass() => GetType().Name;
        public abstract bool HasMethod(string name);
        public abstract Variant Call(string method, params object[] args);
    }
    public class AudioRoute : GodotObject
    {
        public int[] Types = { 1, 2 };
        public override bool HasMethod(string name) => name is "wrap" or "getDevices" or "getDeviceType";
        public override Variant Call(string method, params object[] args) => method switch
        {
            "wrap" when (string)args[0] == "org.fmod.FMOD" => new(this),
            "getDevices" when (int)args[0] == 2 => new(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Range(0, Types.Length))),
            "getDeviceType" => new(Types[(int)args[0]]),
            _ => throw new MissingMethodException(method)
        };
    }
    public class FmodBus : GodotObject
    {
        public bool Paused, PendingPause;
        public string Path = "bus:/master/music";
        public override bool HasMethod(string name) => name is "is_valid" or "get_path" or "get_paused" or "set_paused";
        public override Variant Call(string method, params object[] args) => method switch
        {
            "is_valid" => new(true),
            "get_path" => new(Path),
            "get_paused" => new(PendingPause),
            "set_paused" => new(PendingPause = (bool)args[0]),
            _ => throw new MissingMethodException(method)
        };
    }
    public class FmodServer : GodotObject
    {
        public AudioRoute Route = new();
        public FmodBus Music = new();
        public override bool HasMethod(string name) => name is "update" or "get_bus";
        public override Variant Call(string method, params object[] args)
        {
            if (method == "get_bus" && (string)args[0] == "bus:/master/music") return new(Music);
            if (method != "update") throw new MissingMethodException(method);
            var output = MegaCrit.Sts2.Core.Nodes.NGame.Instance.AudioManager;
            output.Gain = output.PendingGain;
            Music.Paused = Music.PendingPause;
            return default;
        }
    }
}
namespace STS2Mobile.Patches
{
    internal static class PowerOptimizationPolicy { internal static bool StockOnly; }
}
namespace MegaCrit.Sts2.Core.Combat
{
    public class CombatManager
    {
        public static CombatManager Instance = new();
        public bool IsInProgress;
    }
}
namespace MegaCrit.Sts2.Core.Saves
{
    public class Prefs { public bool MuteInBackground = true; }
    public class Settings { public float VolumeMaster = 0.6f; }
    public class SaveManager
    {
        public static SaveManager Instance = new();
        public Prefs PrefsSave = new();
        public Settings SettingsSave = new();
    }
}
namespace MegaCrit.Sts2.Core.Nodes
{
    public class AudioOutput
    {
        public float Gain = 0.6f;
        public float PendingGain = 0.6f;
        public void SetMasterVol(float gain) => PendingGain = gain;
        public void SetMasterAudioVolume(float gain) => Gain = gain;
    }
    public class NGame : Node
    {
        public static NGame Instance = new();
        public AudioOutput AudioManager = new();
        public AudioOutput DebugAudio = new();
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void _Ready() { }
    }
    public class NMuteInBackgroundHandler : Node
    {
        private Tween _tween;
        public int OtherNotifications;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void _Notification(int what)
        {
            if (what == NotificationWMWindowFocusOut && SaveManager.Instance.PrefsSave.MuteInBackground)
                _tween = new Tween(); // A pending fade has not changed the output yet.
            else if (what == NotificationWMWindowFocusIn && _tween != null)
            {
                _tween.Kill();
                _tween = null;
                NGame.Instance.AudioManager.SetMasterVol(SaveManager.Instance.SettingsSave.VolumeMaster);
                NGame.Instance.DebugAudio.SetMasterAudioVolume(SaveManager.Instance.SettingsSave.VolumeMaster);
            }
            else
                OtherNotifications++;
        }
    }
}
namespace STS2Mobile
{
    public static class PatchHelper
    {
        public static void Log(string message) => Console.WriteLine(message);
        public static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name);
        public static void Patch(Harmony harmony, Type type, string name, MethodInfo postfix) =>
            harmony.Patch(AccessTools.Method(type, name), postfix: new HarmonyMethod(postfix));
    }
}
