using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

public static class AndroidInputCompatPatches
{
    private const float TriggerPressThreshold = 0.55f;
    private const float TriggerReleaseThreshold = 0.35f;
    private static readonly FieldInfo ControllerMap = typeof(NInputManager).GetField("_controllerInputMap", BindingFlags.NonPublic | BindingFlags.Instance);

    // OS identity and feature tags are fixed for the running game. Initialize
    // only from the game thread, never during early patch registration.
    private static class Platform
    {
        internal static readonly bool Android;
        internal static readonly bool Mobile;
        internal static readonly StringName MobileBackAction;

        static Platform()
        {
            Android = OS.GetName().Equals("Android", StringComparison.OrdinalIgnoreCase);
            Mobile = Android || OS.HasFeature("mobile");
            MobileBackAction = "back_button";
        }
    }
    private static readonly Dictionary<(int Device, StringName Action), bool> TriggerStates = new();
    private static readonly Dictionary<int, TouchPointState> ActiveTouchPoints = new();
    private static readonly HashSet<int> SuppressedSecondaryTouchIndices = new();
    private static AndroidBackDispatch _backDispatch;
    private static ulong _lastTwoFingerDispatchTicks;
    private static ulong _twoFingerGestureGeneration;

    public static void Apply(Harmony harmony)
    {
        PatchHelper.Patch(harmony, typeof(NGame), "_EnterTree", postfix: PatchHelper.Method(typeof(AndroidInputCompatPatches), nameof(GameEnterTreePostfix)));
        PatchHelper.Patch(harmony, typeof(NGame), "_Ready", postfix: PatchHelper.Method(typeof(AndroidInputCompatPatches), nameof(GameReadyPostfix)));
        PatchHelper.Patch(harmony, typeof(NGame), "_Notification", prefix: PatchHelper.Method(typeof(AndroidInputCompatPatches), nameof(GameNotificationPrefix)));
        PatchHelper.Patch(harmony, typeof(NGame), "_Input", prefix: PatchHelper.Method(typeof(AndroidInputCompatPatches), nameof(InputPrefix)));
        PatchHelper.Patch(harmony, typeof(NInputManager), "_UnhandledInput", prefix: PatchHelper.Method(typeof(AndroidInputCompatPatches), nameof(UnhandledInputPrefix)));
    }

    public static void GameEnterTreePostfix(NGame __instance)
    {
        _backDispatch = default;
        ConfigureMobileBackHandling(__instance);
    }

    public static void GameReadyPostfix(NGame __instance)
    {
        ConfigureMobileBackHandling(__instance);
    }

    public static bool GameNotificationPrefix(NGame __instance, int what)
    {
        try
        {
            if (what == (int)Node.NotificationWMGoBackRequest && Platform.Mobile)
            {
                if (Platform.Android && !_backDispatch.ShouldDispatchWindowRequest(Engine.GetProcessFrames()))
                    return false;
                ConfigureMobileBackHandling(__instance);
                DispatchMobileBackAsEscape();
                return false;
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android go-back notification compat failed: {exception.Message}");
        }
        return true;
    }

    public static bool InputPrefix(Node __instance, InputEvent inputEvent)
    {
        try
        {
            if (!Platform.Mobile)
                return true;
            if (TryHandleMobileBackInput(__instance, inputEvent))
                return false;
            if (MobileInputPolicyPatches.PeripheralMode)
                return true;
            if (!AndroidSettingsBridge.GetBool("mobile_two_finger_inspect", true))
            {
                ResetForInputModeChange();
                return true;
            }
            ProcessMobileRightClickGesture(__instance, inputEvent);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android input _Input compat failed: {exception.Message}");
        }
        return true;
    }

    public static bool UnhandledInputPrefix(NInputManager __instance, InputEvent inputEvent)
    {
        try
        {
            if (inputEvent is InputEventJoypadMotion motion && Platform.Android)
                HandleControllerMotion(__instance, motion);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android controller compat dispatch failed: {exception.Message}");
        }
        return true;
    }

    private static bool TryHandleMobileBackInput(Node inputManager, InputEvent inputEvent)
    {
        // The PC payload also binds Escape to back_button. Keep physical Escape
        // on the game's rebindable keyboard path, including its real key-up.
        if (inputEvent is InputEventKey key ? !IsMobileBackPress(key) : !inputEvent.IsActionPressed(Platform.MobileBackAction))
            return false;
        DispatchMobileBackAsEscape();
        inputManager.GetViewport()?.SetInputAsHandled();
        return true;
    }

    private static void ConfigureMobileBackHandling(Node node)
    {
        try
        {
            if (!Platform.Mobile)
                return;
            var tree = node?.GetTree();
            if (tree != null)
                tree.QuitOnGoBack = false;
            var action = Platform.MobileBackAction;
            if (!InputMap.HasAction(action))
                InputMap.AddAction(action, 0.5f);
            var backKey = new InputEventKey { PhysicalKeycode = Key.Back };
            if (!InputMap.ActionHasEvent(action, backKey))
                InputMap.ActionAddEvent(action, backKey);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Configure mobile back handling failed: {exception.Message}");
        }
    }

    private static bool IsMobileBackPress(InputEventKey key)
    {
        if (!key.Pressed)
            return false;
        if (key.PhysicalKeycode == Key.Back && Platform.Android)
            return _backDispatch.ShouldDispatchKeyDown(Engine.GetProcessFrames(), key.Echo);
        return !key.Echo && (key.PhysicalKeycode == Key.Back || key.Keycode == Key.Back);
    }

    private static void DispatchMobileBackAsEscape()
    {
        if (NGame.Instance?.Transition?.InTransition == true)
            return;
        DispatchMegaInput(MegaInput.cancel, true);
        DispatchMegaInput(MegaInput.pauseAndBack, true);
        DispatchMegaInput(MegaInput.cancel, false);
        DispatchMegaInput(MegaInput.pauseAndBack, false);
        GD.Print("[AndroidInput] dispatched Android Back as Escape/cancel");
    }

    private static void HandleControllerMotion(NInputManager inputManager, InputEventJoypadMotion motion)
    {
        var axis = motion.Axis;
        if (axis is not (JoyAxis.TriggerLeft or JoyAxis.TriggerRight or JoyAxis.RightX or JoyAxis.RightY)) return;
        int device = motion.Device;
        float value = motion.AxisValue;
        if (axis == JoyAxis.TriggerLeft || axis == JoyAxis.TriggerRight)
        {
            var action = axis == JoyAxis.TriggerLeft ? Controller.leftTrigger : Controller.rightTrigger;
            bool pressed = value >= (GetTriggerState(device, action) ? TriggerReleaseThreshold : TriggerPressThreshold);
            DispatchTrigger(inputManager, device, action, pressed);
            return;
        }
        // Both decisions precede dispatch; ParseInputEvent may reenter this hook.
        bool left = value <= -(GetTriggerState(device, Controller.leftTrigger) ? TriggerReleaseThreshold : TriggerPressThreshold);
        bool right = value >= (GetTriggerState(device, Controller.rightTrigger) ? TriggerReleaseThreshold : TriggerPressThreshold);
        DispatchTrigger(inputManager, device, Controller.leftTrigger, left);
        DispatchTrigger(inputManager, device, Controller.rightTrigger, right);
    }

    private static void DispatchTrigger(NInputManager inputManager, int device, StringName action, bool pressed)
    {
        if (!UpdateTriggerState(device, action, pressed) ||
            ControllerMap?.GetValue(inputManager) is not Dictionary<StringName, StringName> map) return;
        foreach (var item in map)
            if (item.Value == action) DispatchMegaInput(item.Key, pressed);
    }

    private static bool GetTriggerState(int device, StringName action)
    {
        return TriggerStates.TryGetValue((device, action), out var value) && value;
    }

    private static bool UpdateTriggerState(int device, StringName action, bool nextPressed)
    {
        var current = GetTriggerState(device, action);
        if (current == nextPressed)
            return false;
        TriggerStates[(device, action)] = nextPressed;
        GD.Print($"[AndroidController] Compatible trigger device={device} action={action} pressed={nextPressed}");
        return true;
    }

    private static void DispatchMegaInput(StringName action, bool pressed)
    {
        Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = pressed });
    }

    public static void ResetForInputModeChange()
    {
        ++_twoFingerGestureGeneration;
        ActiveTouchPoints.Clear();
        SuppressedSecondaryTouchIndices.Clear();
    }

    private static void ProcessMobileRightClickGesture(Node inputManager, InputEvent inputEvent)
    {
        if (inputEvent is InputEventScreenTouch touch)
        {
            if (SuppressedSecondaryTouchIndices.Contains(touch.Index))
            {
                if (!touch.Pressed)
                {
                    SuppressedSecondaryTouchIndices.Remove(touch.Index);
                    ActiveTouchPoints.Remove(touch.Index);
                }
                inputManager.GetViewport()?.SetInputAsHandled();
                return;
            }
            if (touch.Pressed)
            {
                if (TryGetSingleUnsuppressedTouch(out var firstTouch))
                {
                    ActiveTouchPoints[touch.Index] = new TouchPointState { StartPosition = touch.Position };
                    SuppressedSecondaryTouchIndices.Add(touch.Index);
                    var position = firstTouch.StartPosition;
                    if (Time.GetTicksMsec() - _lastTwoFingerDispatchTicks > 250UL)
                    {
                        _lastTwoFingerDispatchTicks = Time.GetTicksMsec();
                        GD.Print($"[MobileRightClick] two-finger gesture detected at first finger pos={position}, second finger pos={touch.Position}");
                        inputManager.GetViewport()?.SetInputAsHandled();
                        var generation = _twoFingerGestureGeneration;
                        Callable.From(() =>
                        {
                            if (generation != _twoFingerGestureGeneration)
                                return;
                            if (!TryDispatchDirectMobileRightClick(position))
                                DispatchSyntheticRightClick(position);
                        }).CallDeferred();
                    }
                    return;
                }
                ActiveTouchPoints[touch.Index] = new TouchPointState { StartPosition = touch.Position };
            }
            else
            {
                ActiveTouchPoints.Remove(touch.Index);
                SuppressedSecondaryTouchIndices.Remove(touch.Index);
            }
        }
        else if (inputEvent is InputEventScreenDrag drag && SuppressedSecondaryTouchIndices.Contains(drag.Index))
        {
            inputManager.GetViewport()?.SetInputAsHandled();
        }
        if (ActiveTouchPoints.Count == 0)
            SuppressedSecondaryTouchIndices.Clear();
    }

    private static bool TryGetSingleUnsuppressedTouch(out TouchPointState touchPointState)
    {
        TouchPointState? found = null;
        foreach (var item in ActiveTouchPoints)
        {
            if (SuppressedSecondaryTouchIndices.Contains(item.Key))
                continue;
            if (found.HasValue)
            {
                touchPointState = default;
                return false;
            }
            found = item.Value;
        }
        if (!found.HasValue)
        {
            touchPointState = default;
            return false;
        }
        touchPointState = found.Value;
        return true;
    }

    private static bool TryDispatchDirectMobileRightClick(Vector2 position)
    {
        try
        {
            if (NTargetManager.Instance?.IsInSelection == true)
            {
                GD.Print("[MobileRightClick] direct target cancel");
                NTargetManager.Instance.CancelTargeting();
                return true;
            }
            if (NPlayerHand.Instance?.InCardPlay == true)
            {
                GD.Print("[MobileRightClick] direct card play cancel");
                NPlayerHand.Instance.CancelAllCardPlay();
                return true;
            }
            var merchantSlot = FindTopmostMerchantSlotAtPosition(NGame.Instance, position);
            if (merchantSlot != null)
            {
                GD.Print($"[MobileRightClick] direct merchant preview slot={merchantSlot.GetType().Name} pos={position}");
                PreviewMerchantSlot(merchantSlot);
                return true;
            }
            var cardHolder = FindTopmostCardHolderAtPosition(NGame.Instance, position);
            if (cardHolder == null)
            {
                GD.Print($"[MobileRightClick] no direct hit at pos={position}");
                return false;
            }
            if (cardHolder is NHandCardHolder handCardHolder && TryPreviewHandCard(handCardHolder))
            {
                GD.Print($"[MobileRightClick] direct hand inspect holder={handCardHolder.GetType().Name} pos={position}");
                return true;
            }
            GD.Print($"[MobileRightClick] direct card alt press holder={cardHolder.GetType().Name} pos={position}");
            CardInterop.EmitObject(cardHolder, NCardHolder.SignalName.AltPressed, cardHolder);
            return true;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Direct mobile right-click dispatch failed: {exception.Message}");
            return false;
        }
    }

    private static bool TryPreviewHandCard(NHandCardHolder holder)
    {
        if (holder.CardModel == null || NPlayerHand.Instance == null)
            return false;
        var holders = NPlayerHand.Instance.ActiveHolders;
        var cards = new List<CardModel>(holders.Count);
        foreach (var active in holders)
            if (active.CardModel is { } card) cards.Add(card);
        var index = cards.IndexOf(holder.CardModel);
        if (index < 0)
        {
            cards.Clear();
            cards.Add(holder.CardModel);
            index = 0;
        }
        NGame.Instance.GetInspectCardScreen().Open(cards, index);
        return true;
    }

    private static NCardHolder FindTopmostCardHolderAtPosition(Node node, Vector2 position)
    {
        if (node == null || !GodotObject.IsInstanceValid(node))
            return null;
        for (var i = node.GetChildCount() - 1; i >= 0; i--)
        {
            var found = FindTopmostCardHolderAtPosition(node.GetChild(i), position);
            if (found != null)
                return found;
        }
        return node is NCardHolder holder && IsCardHolderHit(holder, position) ? holder : null;
    }

    private static NMerchantSlot FindTopmostMerchantSlotAtPosition(Node node, Vector2 position)
    {
        if (node == null || !GodotObject.IsInstanceValid(node))
            return null;
        for (var i = node.GetChildCount() - 1; i >= 0; i--)
        {
            var found = FindTopmostMerchantSlotAtPosition(node.GetChild(i), position);
            if (found != null)
                return found;
        }
        return node is NMerchantSlot slot && IsMerchantSlotHit(slot, position) ? slot : null;
    }

    private static bool IsCardHolderHit(NCardHolder holder, Vector2 position)
    {
        var hitbox = holder.Hitbox;
        return hitbox != null
            && GodotObject.IsInstanceValid(hitbox)
            && holder.IsVisibleInTree()
            && hitbox.IsVisibleInTree()
            && hitbox.IsInsideTree()
            && hitbox.GetGlobalRect().HasPoint(position);
    }

    private static bool IsMerchantSlotHit(NMerchantSlot slot, Vector2 position)
    {
        var hitbox = slot.Hitbox;
        return hitbox != null
            && GodotObject.IsInstanceValid(hitbox)
            && slot.IsVisibleInTree()
            && hitbox.IsVisibleInTree()
            && hitbox.IsInsideTree()
            && hitbox.GetGlobalRect().HasPoint(position);
    }

    private static void PreviewMerchantSlot(NMerchantSlot slot)
    {
        if (slot.Entry == null || !slot.Entry.IsStocked)
            return;
        slot.GetType().GetMethod("OnPreview", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(slot, null);
    }

    private static void DispatchSyntheticRightClick(Vector2 position)
    {
        Input.WarpMouse(position);
        Input.ParseInputEvent(new InputEventMouseMotion { Device = -1, Position = position, GlobalPosition = position, Relative = Vector2.Zero, Velocity = Vector2.Zero });
        Input.ParseInputEvent(new InputEventMouseButton { Device = -1, ButtonIndex = MouseButton.Right, Pressed = true, Position = position, GlobalPosition = position });
        Input.ParseInputEvent(new InputEventMouseButton { Device = -1, ButtonIndex = MouseButton.Right, Pressed = false, Position = position, GlobalPosition = position });
        GD.Print($"[MobileRightClick] synthetic right click pos={position}");
    }

    private struct TouchPointState
    {
        public Vector2 StartPosition;
    }
}
