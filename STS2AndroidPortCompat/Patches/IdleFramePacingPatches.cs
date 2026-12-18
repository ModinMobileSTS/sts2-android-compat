using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.AutoSlay;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Saves;

namespace STS2Mobile.Patches;

internal static class IdleFramePacingPatches
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
    private static readonly IdleFramePacingPolicy Policy = new();
    private static readonly HashSet<int> Contacts = new();
    private static Harmony _harmony;
    private static bool _installed;
    private static Timer _timer;
    private static Control _screen;
    private static Task _fade;
    private static bool _refreshQueued;
    private static bool _paused;
    private static bool _unfocused;

    internal static void Apply(Harmony harmony)
    {
        _harmony = harmony;
        PatchHelper.Patch(harmony, typeof(NGame), nameof(NGame._Ready), flags: Declared,
            postfix: PatchHelper.Method(typeof(IdleFramePacingPatches), nameof(GameReady)));
    }

    private static void GameReady()
    {
        if (OS.GetName() == "Android")
            Callable.From(Attach).CallDeferred();
    }

    private static void Attach()
    {
        if (_timer != null)
            return;
        // Reuse the root observer installed by MobileInputPolicyPatches. NGame._Input
        // alone misses events consumed by descendants, including the map and menus.
        var observer = NGame.Instance?.GetTree()?.Root.GetNodeOrNull<Node>("AndroidInputPolicy");
        if (observer == null || !observer.HasSignal("policy_input"))
        {
            PatchHelper.Log("Idle pacing disabled: mobile input observer unavailable.");
            return;
        }

        if (!_installed)
        {
            try
            {
                InstallWakeHooks();
                _installed = true;
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Idle pacing disabled: cannot guarantee wake hooks: {error.Message}");
                return;
            }
        }

        if (observer.Connect("policy_input", Callable.From<InputEvent>(OnInput)) != Error.Ok)
            return;
        _timer = new Timer { OneShot = true, IgnoreTimeScale = true };
        _timer.Timeout += OnTimeout;
        _timer.TreeExiting += Detach;
        observer.AddChild(_timer);
        ActiveScreenContext.Instance.Updated += ScreenChanged;
        CombatManager.Instance.CombatSetUp += OnCombatSetup;
        ScreenChanged();
    }

    private static void InstallWakeHooks()
    {
        // Install only concrete game methods, after Godot initialization. If a game
        // version lacks even one wake path, do not arm the timer on that version.
        var suspend = PatchHelper.Method(typeof(IdleFramePacingPatches), nameof(Suspend));
        var fade = PatchHelper.Method(typeof(IdleFramePacingPatches), nameof(TrackFade));
        PatchHelper.PatchCritical(_harmony, typeof(NTransition), nameof(NTransition.FadeOut), prefix: suspend, flags: Declared);
        PatchHelper.PatchCritical(_harmony, typeof(NTransition), nameof(NTransition.RoomFadeOut), prefix: suspend, flags: Declared);
        PatchHelper.PatchCritical(_harmony, typeof(NTransition), nameof(NTransition.FadeIn), prefix: suspend, postfix: fade, flags: Declared);
        PatchHelper.PatchCritical(_harmony, typeof(NTransition), nameof(NTransition.RoomFadeIn), prefix: suspend, postfix: fade, flags: Declared);
        PatchHelper.PatchCritical(_harmony, typeof(NMapScreen), nameof(NMapScreen.TravelToMapCoord), prefix: suspend, flags: Declared);
        PatchHelper.PatchCritical(_harmony, typeof(NMapScreen), nameof(NMapScreen.SetTravelEnabled), flags: Declared,
            postfix: PatchHelper.Method(typeof(IdleFramePacingPatches), nameof(ScreenChanged)));
        PatchHelper.PatchCritical(_harmony, typeof(AutoSlayer), nameof(AutoSlayer.Start), prefix: suspend, flags: Declared);
        PatchHelper.PatchCritical(_harmony, typeof(NGame), nameof(NGame._Notification), flags: Declared,
            prefix: PatchHelper.Method(typeof(IdleFramePacingPatches), nameof(Notification)));
    }

    private static void Detach()
    {
        ActiveScreenContext.Instance.Updated -= ScreenChanged;
        CombatManager.Instance.CombatSetUp -= OnCombatSetup;
        Suspend();
        _timer = null;
        _fade = null;
        Contacts.Clear();
        _paused = _unfocused = false;
    }

    private static void Notification(int what)
    {
        if (_timer == null)
            return;
        switch (what)
        {
            case (int)Node.NotificationApplicationPaused: _paused = true; break;
            case (int)Node.NotificationApplicationResumed: _paused = false; break;
            case (int)Node.NotificationApplicationFocusOut: _unfocused = true; break;
            case (int)Node.NotificationApplicationFocusIn: _unfocused = false; break;
            case (int)Node.NotificationWMGoBackRequest: Activity(); return;
            default: return;
        }
        if (_paused || _unfocused)
            Contacts.Clear();
        ScreenChanged();
    }

    private static void OnCombatSetup(object state) => Suspend();

    private static void TrackFade(Task __result)
    {
        if (_timer == null)
            return;
        // InTransition can clear before the last visible part of the fade.
        _fade = __result;
        if (__result.IsCompleted)
            FadeFinished();
        else
            __result.GetAwaiter().OnCompleted(static () => Callable.From(FadeFinished).CallDeferred());
    }

    private static void FadeFinished()
    {
        if (_fade is not { IsCompleted: true })
            return;
        _fade = null;
        ScreenChanged();
    }

    private static void Suspend()
    {
        if (_screen == null)
            return;
        RestoreCap();
        _timer.Stop();
        Policy.CancelCountdown();
        _screen.VisibilityChanged -= ScreenChanged;
        _screen.TreeExiting -= Suspend;
        _screen = null;
    }

    private static void ScreenChanged()
    {
        Suspend();
        if (_timer == null || _refreshQueued)
            return;
        // Context updates can arrive midway through adding/removing a scene.
        _refreshQueued = true;
        Callable.From(Refresh).CallDeferred();
    }

    private static Control EligibleScreen()
    {
        var game = NGame.Instance;
        if (_paused || _unfocused || _fade is { IsCompleted: false } || game?.Transition?.InTransition != false
            || AutoSlayer.IsActive || CombatManager.Instance.IsInProgress)
            return null;
        Control screen = game.RootSceneContainer?.CurrentScene switch
        {
            NMainMenu menu => menu,
            NRun { GlobalUi.MapScreen: { IsOpen: true, IsTravelEnabled: true, IsTraveling: false } map } => map,
            _ => null
        };
        return screen != null && screen.IsVisibleInTree() && !screen.IsQueuedForDeletion()
            && ActiveScreenContext.Instance.IsCurrent((IScreenContext)screen) ? screen : null;
    }

    private static void Refresh()
    {
        _refreshQueued = false;
        if (_timer == null)
            return;
        _screen = EligibleScreen();
        if (_screen == null)
            return;
        _screen.VisibilityChanged += ScreenChanged;
        _screen.TreeExiting += Suspend;
        Activity();
    }

    private static void OnInput(InputEvent input)
    {
        if (input is InputEventScreenTouch touch)
        {
            if (touch.Pressed && !touch.Canceled)
                Contacts.Add(touch.Index);
            else
                Contacts.Remove(touch.Index);
        }
        Activity();
    }

    private static void Activity()
    {
        if (_screen == null)
            return;
        RestoreCap();
        if (Policy.RecordActivity(System.Environment.TickCount64))
            _timer.Start(IdleFramePacingPolicy.DelayMs / 1000.0);
    }

    private static void OnTimeout()
    {
        long remaining = Policy.RemainingMs(System.Environment.TickCount64);
        if (remaining > 0)
        {
            _timer.Start(remaining / 1000.0);
            return;
        }
        if (_screen == null || Contacts.Count != 0 || Input.IsAnythingPressed() || EligibleScreen() != _screen)
            return;
        if (_screen is NMainMenu && _screen.GetNodeOrNull<Node>("AndroidDeferredPreloadScreen") is { } loading)
        {
            Suspend();
            loading.TreeExited += ScreenChanged;
            return;
        }
        if (Policy.TryCap(Engine.MaxFps, SaveManager.Instance.SettingsSave.FpsLimit))
        {
            Engine.MaxFps = IdleFramePacingPolicy.IdleCap;
            PatchHelper.Log($"Idle pacing: {_screen.GetType().Name} capped at {Engine.MaxFps} FPS.");
        }
    }

    private static void RestoreCap()
    {
        if (Policy.IsCapped && Policy.Release(Engine.MaxFps, SaveManager.Instance.SettingsSave.FpsLimit) is int cap)
        {
            Engine.MaxFps = cap;
            PatchHelper.Log($"Idle pacing: restored FPS limit {cap}.");
        }
    }
}
