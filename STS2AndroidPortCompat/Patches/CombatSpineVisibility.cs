#if STS2_TARGET_1130 || STS2_TARGET_1110
using System;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Animation;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Animation;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace STS2Mobile.Patches;

// Spine advances its tracks on internal notifications. Never disable a whole
// subtree: child scripts, tweens and combat callbacks have independent owners.
internal static class CombatSpineVisibility
{
    private const int Manual = 2;
    private static readonly StringName GetMode = "get_update_mode", SetMode = "set_update_mode";
    private static readonly ConditionalWeakTable<Node2D, Watch> Watching = new();
    private static AccessTools.FieldRef<NCreature, CreatureAnimator> _animator;
    private static AccessTools.FieldRef<CreatureAnimator, AnimState> _state;

    internal static void Install(Harmony harmony)
    {
        if (PerformanceGameBuild.Series(typeof(NGame).Assembly) < 111 || ModManager.IsRunningModded()) return;
        _animator = AccessTools.FieldRefAccess<NCreature, CreatureAnimator>("_spineAnimator");
        _state = AccessTools.FieldRefAccess<CreatureAnimator, AnimState>("_currentState");
        var trigger = AccessTools.DeclaredMethod(typeof(NCreature), nameof(NCreature.SetAnimationTrigger), [typeof(string)]);
        if (trigger == null) return;
        harmony.Patch(trigger, prefix: new HarmonyMethod(typeof(CombatSpineVisibility), nameof(Wake)));
        foreach (var type in new[] { typeof(NCreature), typeof(NOrbVfx), typeof(NSpineAutoPlayer) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "_Ready", Type.EmptyTypes),
                postfix: new HarmonyMethod(typeof(CombatSpineVisibility), nameof(Ready)));
    }

    private static void Wake(NCreature __instance)
    {
        if (__instance.Visuals?.Body is { } body && Watching.TryGetValue(body, out var watch)) watch.Restore();
    }

    private static void Ready(Node __instance)
    {
        if (RunManager.Instance.NetService?.Type != NetGameType.Singleplayer) return;
        var room = __instance.GetParent();
        while (room != null && room is not NCombatRoom) room = room.GetParent();
        if (room is not NCombatRoom { Mode: CombatRoomMode.ActiveCombat }) return;
        Node2D sprite = __instance switch
        {
            NCreature creature when creature.HasSpineAnimation => creature.Visuals.Body,
            NSpineAutoPlayer player => player.GetParent() as Node2D,
            NOrbVfx orb => orb.GetNodeOrNull<Node2D>("SpineSkeleton"),
            _ => null
        };
        if (sprite == null || sprite.GetClass() != "SpineSprite" || !sprite.HasMethod(GetMode) || !sprite.HasMethod(SetMode) ||
            Watching.TryGetValue(sprite, out _)) return;
        using var script = sprite.GetScript();
        if (script.VariantType != Variant.Type.Nil) return;
        var watch = new Watch(sprite, __instance as NCreature);
        Watching.Add(sprite, watch);
        watch.Attach();
    }

    private sealed class Watch(Node2D sprite, NCreature creature)
    {
        private int _previous = -1;
        private bool _outside;
        private VisibleOnScreenNotifier2D _bounds;

        internal void Attach()
        {
            sprite.TreeExiting += Close;
            sprite.VisibilityChanged += Refresh;
            ActiveScreenContext.Instance.Updated += Refresh;
            // Let culling track motion, not a managed per-frame tree walk. The
            // internal notifier isn't part of the game's list of visual nodes.
            if (creature != null && creature.Visuals.Bounds is { } bounds && bounds.Size.X > 0 && bounds.Size.Y > 0)
            {
                _bounds = new VisibleOnScreenNotifier2D();
                bounds.ItemRectChanged += Resize;
                Resize();
                _bounds.ScreenEntered += Enter;
                _bounds.ScreenExited += Leave;
                creature.Visuals.AddChild(_bounds, false, Node.InternalMode.Back);
            }
            Refresh();
        }

        private void Resize()
        {
            var bounds = creature.Visuals.Bounds;
            var local = creature.Visuals.GetGlobalTransform().AffineInverse() * bounds.GetGlobalTransform();
            _bounds.Rect = (local * new Rect2(Vector2.Zero, bounds.Size)).Grow(96);
        }

        private void Enter() { _outside = false; Refresh(); }
        private void Leave() { _outside = true; Refresh(); }

        private void Refresh()
        {
            bool covered = CombatManager.Instance.IsPaused && (NMapScreen.Instance?.IsOpen == true ||
                NCapstoneContainer.Instance?.CurrentCapstoneScreen is NCapstoneSubmenuStack);
            if (!_outside && !covered && sprite.IsVisibleInTree()) { Restore(); return; }
            if (_previous >= 0 || !sprite.IsInsideTree() || sprite.IsQueuedForDeletion()) return;
            // A non-looping attack/death track must still send its completion.
            // A subsequent trigger wakes even a hidden character synchronously.
            if (creature != null && (_animator(creature) is not { } animator ||
                _state(animator) is not { IsLooping: true, NextState: null, Id: "idle_loop" or "low_health_loop" })) return;
            using var mode = sprite.Call(GetMode);
            if (mode.VariantType != Variant.Type.Int || mode.AsInt32() is not (0 or 1)) return;
            _previous = mode.AsInt32();
            sprite.Call(SetMode, Manual).Dispose();
        }

        internal void Restore()
        {
            if (_previous < 0) return;
            using var mode = sprite.Call(GetMode);
            if (mode.AsInt32() == Manual) sprite.Call(SetMode, _previous).Dispose();
            _previous = -1;
        }

        private void Close()
        {
            ActiveScreenContext.Instance.Updated -= Refresh;
            sprite.TreeExiting -= Close;
            sprite.VisibilityChanged -= Refresh;
            Watching.Remove(sprite);
            if (GodotObject.IsInstanceValid(_bounds))
            {
                _bounds.ScreenEntered -= Enter;
                _bounds.ScreenExited -= Leave;
                if (GodotObject.IsInstanceValid(creature.Visuals.Bounds)) creature.Visuals.Bounds.ItemRectChanged -= Resize;
                _bounds.QueueFree();
            }
            Restore();
        }
    }
}
#endif
