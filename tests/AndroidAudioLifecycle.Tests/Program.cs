using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Saves;
using STS2Mobile.Patches;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (Array.IndexOf(args, "--unpatched") < 0)
            AndroidAudioLifecyclePatches.Apply(new Harmony("tests.android.background-audio"));
        NGame.Instance._Ready();
        NGame.Instance._Ready();

        var handler = Reset();
        handler._Notification(Node.NotificationWMWindowFocusOut);
        handler._Notification(Node.NotificationApplicationPaused);
        Gain(0f, "background must be silent without advancing a tween frame");
        handler._Notification(Node.NotificationWMWindowFocusIn);
        Gain(0f, "focus arriving before resume must not leak background audio");
        SaveManager.Instance.SettingsSave.VolumeMaster = 0.35f;
        handler._Notification(Node.NotificationApplicationResumed);
        Gain(0.35f, "resume restores current preference, not cached launch volume");
        handler._Notification(Node.NotificationApplicationResumed);
        Gain(0.35f, "duplicate resume preserves volume");

        handler = Reset();
        handler._Notification(Node.NotificationApplicationFocusOut);
        handler._Notification(Node.NotificationApplicationPaused);
        handler._Notification(Node.NotificationApplicationResumed);
        Gain(0f, "resume before application focus must stay muted");
        handler._Notification(Node.NotificationApplicationFocusIn);
        Gain(0.6f, "application focus completes restoration");

        handler = Reset();
        handler._Notification(Node.NotificationApplicationPaused);
        Gain(0f, "pause without a window-focus notification must mute");
        SaveManager.Instance.PrefsSave.MuteInBackground = false;
        handler._Notification(Node.NotificationApplicationResumed);
        Gain(0.6f, "disabling preference while muted must not leave permanent silence");
        handler._Notification(Node.NotificationApplicationPaused);
        Gain(0.6f, "disabled background preference must allow continued playback");

        handler = Reset();
        SaveManager.Instance.SettingsSave.VolumeMaster = 0f;
        NGame.Instance.AudioManager.Gain = NGame.Instance.DebugAudio.Gain = 0f;
        handler._Notification(Node.NotificationApplicationPaused);
        handler._Notification(Node.NotificationApplicationResumed);
        Gain(0f, "user-muted volume stays muted on resume");
        handler._Notification(42);
        if (handler.OtherNotifications != 1)
            throw new Exception("unrelated notifications must retain original behavior");

        handler = Reset();
        SaveManager.Instance.PrefsSave = null;
        SaveManager.Instance.SettingsSave = null;
        handler._Notification(Node.NotificationApplicationPaused);
        Gain(0.6f, "early notification without saves must not corrupt output");
        SaveManager.Instance = new SaveManager();
        handler._Notification(Node.NotificationApplicationPaused);
        Gain(0f, "notification after saves become ready must mute");
        handler._Notification(Node.NotificationApplicationResumed);
        Gain(0.6f, "initialized output restores normally");

        CheckBackgroundMusic();
        handler = Reset();
        OS.Platform = "Windows";
        handler._Notification(Node.NotificationWMWindowFocusOut);
        Gain(0.6f, "non-Android must retain the original deferred fade");
        Console.WriteLine("PASS: immediate silence, notification ordering, preference changes, zero volume, startup and platform isolation.");
    }

    private static void CheckBackgroundMusic()
    {
        var handler = Reset();
        var music = Engine.Audio.Music;
        handler._Notification(Node.NotificationApplicationPaused);
        if (music.Paused) throw new Exception("disabled optimization paused music");
        handler._Notification(Node.NotificationApplicationResumed);
        PowerOptimizationPolicy.StockOnly = true;
        Engine.Audio.Route.Types = new[] { 1, 2, 18 };
        handler._Notification(Node.NotificationApplicationFocusOut);
        if (music.Paused) throw new Exception("focus loss alone paused music");
        handler._Notification(Node.NotificationApplicationPaused);
        handler._Notification(Node.NotificationApplicationPaused);
        if (!music.Paused) throw new Exception("background pause not submitted before frame suspension");
        PowerOptimizationPolicy.StockOnly = false;
        handler._Notification(Node.NotificationApplicationResumed);
        if (music.Paused) throw new Exception("policy change orphaned our pause");
        Gain(0f, "resume before focus must not unmute");
        handler._Notification(Node.NotificationApplicationFocusIn);
        Gain(0.6f, "foreground volume after music suspension");

        PowerOptimizationPolicy.StockOnly = true;
        void Preserve(string reason, bool expected = false)
        {
            handler._Notification(Node.NotificationApplicationPaused);
            if (music.Paused != expected) throw new Exception("changed playback on pause: " + reason);
            handler._Notification(Node.NotificationApplicationResumed);
            if (music.Paused != expected) throw new Exception("changed playback on resume: " + reason);
        }
        SaveManager.Instance.PrefsSave.MuteInBackground = false;
        Preserve("user allows background audio");
        SaveManager.Instance.PrefsSave.MuteInBackground = true;
        MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress = true;
        Preserve("active combat");
        MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress = false;
        Engine.Audio.Route.Types = new[] { 18 };
        Preserve("telephony alone does not prove a built-in media route");
        Engine.Audio.Route.Types = new[] { 2, 18, 8 };
        Preserve("Bluetooth output");
        Engine.Audio.Route.Types = new[] { 18, 2, 4 };
        Preserve("wired headphones");
        Engine.Audio.Route.Types = new[] { 2, 0 };
        Preserve("device disappeared during enumeration");
        Engine.Audio.Route.Types = Array.Empty<int>();
        Preserve("device list unavailable");
        Engine.Audio.Route.Types = new[] { 2 };
        music.Path = "bus:/master/sfx";
        Preserve("unexpected bus");
        music.Path = "bus:/master/music";
        music.PendingPause = music.Paused = true;
        Preserve("pre-existing pause", true);
    }

    private static NMuteInBackgroundHandler Reset()
    {
        OS.Platform = "Android";
        Engine.Audio = new FmodServer();
        PowerOptimizationPolicy.StockOnly = false;
        SaveManager.Instance = new SaveManager();
        NGame.Instance = new NGame();
        return new NMuteInBackgroundHandler();
    }

    private static void Gain(float expected, string contract)
    {
        if (NGame.Instance.AudioManager.Gain != expected || NGame.Instance.DebugAudio.Gain != expected)
            throw new Exception(contract + $": FMOD={NGame.Instance.AudioManager.Gain}, Godot={NGame.Instance.DebugAudio.Gain}, expected={expected}");
    }
}
