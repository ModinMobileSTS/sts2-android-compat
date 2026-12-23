using System;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace STS2Mobile.Patches;

// Game-thread snapshot, not attribution from the last method that happened to run.
internal static class FrameLocation
{
    // Trace wire bits. A room, a live fight and the foreground UI are independent:
    // e.g. rewards can cover the combat scene after the fight has ended.
    private const int Run = 1 << 0;
    private const int CombatRoomPresent = 1 << 1;
    private const int InProgress = 1 << 2;
    private const int PlayerSide = 1 << 3;
    private const int EnemySide = 1 << 4;
    private const int CombatPaused = 1 << 5;
    private const int PlayerActionsDisabled = 1 << 6;
    private const int EnemyTurnStarted = 1 << 7;
    private const int EndingPlayerTurn = 1 << 8;
    private const int ExecutorRunning = 1 << 9;
    private const int ExecutorPaused = 1 << 10;
    private const int CardAction = 1 << 11;
    private const int MapOpen = 1 << 12;
    private const int MapTraveling = 1 << 13;
    private const int OverlayPresent = 1 << 14;
    private const int CapstoneOpen = 1 << 15;
    private const int CombatForeground = 1 << 16;
    private const int CombatManagerBound = 1 << 17;

    // Cache only type labels, never scenes, actions or model instances. In particular
    // don't format enum names, localized text or GameAction.ToString() (player data).
    private struct TypeLabel
    {
        private Type _type;
        private string _name;

        internal string Get(object value)
        {
            if (value == null) return null;
            var type = value.GetType();
            if (_type != type)
            {
                _type = type;
                _name = type.Name;
            }
            return _name;
        }
    }

    private static TypeLabel _room, _screen, _action;

    internal static void Read(out string room, out string screen, out string action,
        out int floor, out int round, out int flags, out int act)
    {
        room = screen = action = null;
        floor = round = act = -1;
        flags = 0;
        var game = NGame.Instance;
        if (!GodotObject.IsInstanceValid(game) || !game.IsNodeReady()) return;
        var scene = game.RootSceneContainer?.CurrentScene;
        if (!GodotObject.IsInstanceValid(scene) || !scene.IsNodeReady() || !scene.IsInsideTree()) return;

        // Early startup can draw before the UI services and gameplay managers exist.
        if (scene is not (NMainMenu or NRun))
        {
            screen = _screen.Get(scene);
            return;
        }
        screen = CurrentScreen(ref flags);
        if (scene is not NRun run) return;

        var ui = run.GlobalUi;
        if (ui.MapScreen.IsOpen) flags |= MapOpen;
        if (ui.MapScreen.IsTraveling) flags |= MapTraveling;
        if (ui.Overlays.ScreenCount > 0) flags |= OverlayPresent;
        if (ui.CapstoneContainer.CurrentCapstoneScreen != null) flags |= CapstoneOpen;

        var manager = RunManager.Instance;
        var state = manager.DebugOnlyGetState();
        if (state == null) return;
        flags |= Run;
        act = state.CurrentActIndex; // Zero-based. ActFloor resets to zero on act change.
        floor = state.ActFloor; // TotalFloor would enumerate the map history every draw.
        action = CurrentAction(manager.ActionExecutor, ref flags);
        var current = state.CurrentRoom;
        if (current is CombatRoom fight)
        {
            flags |= CombatRoomPresent;
            var combat = fight.CombatState;
            room = combat.Encounter?.Id.Entry ?? _room.Get(fight);
            round = CombatRound(combat, ref flags);
        }
        else
        {
            room = current is EventRoom ev ? ev.CanonicalEvent.Id.Entry : _room.Get(current);
        }
    }

    private static string CurrentScreen(ref int flags)
    {
        try
        {
            // Use the game's UI priority (inspect/modal, menu, capstone, map, overlay,
            // room), including embedded event combats. No scene-tree search.
            object active = ActiveScreenContext.Instance.GetCurrentScreen();
            if (active is NCapstoneSubmenuStack stack && stack.Stack?.Peek() is { } submenu)
                active = submenu;
            if (active is Node node && (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion()))
                return null;
            if (active is NCombatRoom combat && combat.IsVisibleInTree()) flags |= CombatForeground;
            return _screen.Get(active);
        }
        catch (ObjectDisposedException)
        {
            // GetCurrentScreen also reads native visibility on transient inspect screens.
            return null;
        }
    }

    private static string CurrentAction(ActionExecutor executor, ref int flags)
    {
        if (executor == null) return null;
        if (executor.IsPaused) flags |= ExecutorPaused;
        if (!executor.IsRunning) return null;
        flags |= ExecutorRunning;
        if (executor.CurrentlyRunningAction is not { State: GameActionState.Executing } running) return null;
        if (running is not PlayCardAction card) return _action.Get(running);
        flags |= CardAction;
        return card.CardModelId.Entry;
    }

    private static int CombatRound(CombatState state, ref int flags)
    {
        // Room attachment, combat setup and reset are distinct boundaries. Never mix
        // one encounter's round with a different encounter's manager flags.
        var manager = CombatManager.Instance;
        if (!ReferenceEquals(manager.DebugOnlyGetState(), state)) return -1;
        flags |= CombatManagerBound;
        if (manager.IsPaused) flags |= CombatPaused;
        if (manager.IsInProgress)
        {
            flags |= InProgress;
            if (state.CurrentSide == CombatSide.Player) flags |= PlayerSide;
            if (state.CurrentSide == CombatSide.Enemy) flags |= EnemySide;
            if (manager.PlayerActionsDisabled) flags |= PlayerActionsDisabled;
            if (manager.IsEnemyTurnStarted) flags |= EnemyTurnStarted;
            if (manager.EndingPlayerTurnPhaseOne || manager.EndingPlayerTurnPhaseTwo) flags |= EndingPlayerTurn;
        }
        return state.RoundNumber;
    }
}
