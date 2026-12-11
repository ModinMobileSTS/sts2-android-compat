using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

/// <summary>
/// Adds the reference Android port's second-tap purchase confirmation to the
/// merchant screen.  The imported PC scene has no ConfirmButton node, so the
/// compat layer creates one at runtime and intercepts NMerchantSlot.OnSelected
/// before it immediately buys the selected item.
/// </summary>
public static class MerchantSelectionConfirmationPatches
{
    private const string ConfirmButtonName = "AndroidMerchantConfirmButton";
    private static readonly ConditionalWeakTable<NMerchantInventory, MerchantConfirmState> States = new();
    private static readonly BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly MethodInfo SlotSelectedMethod = typeof(NMerchantSlot).GetMethod("OnSelected", InstanceFlags, null, Type.EmptyTypes, null)
        ?? throw new MissingMethodException(typeof(NMerchantSlot).FullName, "OnSelected");

    public static void Apply(Harmony harmony)
    {
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "_Ready", postfix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(InventoryReadyPostfix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "_ExitTree", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(ClearInventorySelectionPrefix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "Open", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(ClearInventorySelectionPrefix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "Close", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(ClearInventorySelectionPrefix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "OnPurchaseCompleted", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(ClearInventorySelectionPrefix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "BlockInput", postfix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(RefreshInventoryPostfix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "UnblockInput", postfix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(RefreshInventoryPostfix)));
        PatchHelper.Patch(harmony, typeof(NMerchantInventory), "OnActiveScreenUpdated", postfix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(RefreshInventoryPostfix)));
        PatchHelper.Patch(harmony, typeof(NMerchantSlot), "_GuiInput", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(MerchantSlotGuiInputPrefix)));
        PatchHelper.Patch(harmony, typeof(NMerchantSlot), "OnMouseReleased", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(MerchantSlotMouseReleasedPrefix)));
        PatchHelper.Patch(harmony, typeof(NMerchantSlot), "OnSelected", prefix: PatchHelper.Method(typeof(MerchantSelectionConfirmationPatches), nameof(MerchantSlotSelectedPrefix)));
    }

    public static void ResetForInputModeChange()
    {
        foreach (var entry in States)
        {
            var state = entry.Value;
            var pendingSlot = state.PendingPurchaseSlot;
            state.PendingPurchaseSlot = null;
            if (IsInTree(pendingSlot))
                pendingSlot.ReleaseFocus();
            if (IsInTree(state.ConfirmButton))
                state.ConfirmButton.Disable();
        }
    }

    public static void InventoryReadyPostfix(NMerchantInventory __instance)
    {
        EnsureConfirmButton(__instance);
    }

    public static void ClearInventorySelectionPrefix(NMerchantInventory __instance)
    {
        ClearPendingSelection(__instance);
    }

    public static void RefreshInventoryPostfix(NMerchantInventory __instance)
    {
        RefreshConfirmButtonState(__instance);
    }

    public static bool MerchantSlotGuiInputPrefix(NMerchantSlot __instance, InputEvent inputEvent)
    {
        try
        {
            if (inputEvent is InputEventMouseButton or InputEventMouseMotion or InputEventScreenTouch or InputEventScreenDrag
                && !MobileInputPolicyPatches.IsTouchPointerEvent(inputEvent))
                return true;
            if (!inputEvent.IsActionPressed(MegaInput.select) || !TryHandleSlotSelection(__instance))
                return true;
            __instance.GetViewport()?.SetInputAsHandled();
            return false;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Merchant mobile _GuiInput confirmation failed; falling back to vanilla input: {exception.Message}");
            return true;
        }
    }

    public static bool MerchantSlotMouseReleasedPrefix(NMerchantSlot __instance, InputEvent inputEvent)
    {
        try
        {
            if (inputEvent is not InputEventMouseButton { ButtonIndex: MouseButton.Left }
                || !MobileInputPolicyPatches.IsTouchPointerEvent(inputEvent)
                || GetField(__instance, "_isHovered") is not true
                || GetField(__instance, "_ignoreMouseRelease") is true
                || !TryHandleSlotSelection(__instance))
                return true;
            __instance.GetViewport()?.SetInputAsHandled();
            return false;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Merchant mobile mouse confirmation failed; falling back to vanilla input: {exception.Message}");
            return true;
        }
    }

    public static bool MerchantSlotSelectedPrefix(NMerchantSlot __instance, ref Task __result)
    {
        try
        {
            var inventory = GetMerchantInventory(__instance);
            var state = GetState(inventory);
            if (ReferenceEquals(state?.PurchaseAllowance, __instance))
            {
                state.PurchaseAllowance = null;
                return true;
            }
            if (!TryHandleSlotSelection(inventory, __instance, state))
                return true;

            __result = Task.CompletedTask;
            return false;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Merchant mobile selection confirmation failed; falling back to vanilla purchase: {exception.Message}");
            return true;
        }
    }

    private static void EnsureConfirmButton(NMerchantInventory inventory)
    {
        try
        {
            if (!IsEnabled())
                return;
            var state = States.GetOrCreateValue(inventory);
            if (state.ConfirmButton != null && GodotObject.IsInstanceValid(state.ConfirmButton))
                return;

            var button = inventory.GetNodeOrNull<NConfirmButton>("%ConfirmButton")
                ?? inventory.GetNodeOrNull<NConfirmButton>("ConfirmButton")
                ?? inventory.GetNodeOrNull<NConfirmButton>(ConfirmButtonName)
                ?? CreateConfirmButton();
            if (button == null)
                return;

            if (button.GetParent() == null)
                inventory.AddChild(button);
            button.Name = ConfirmButtonName;
            button.Connect(NClickableControl.SignalName.Released,
                Callable.From<NButton>(released => _ = TaskHelper.RunSafely(OnConfirmButtonReleased(inventory, released))));
            state.ConfirmButton = button;
            button.Disable();
            PatchHelper.Log("Merchant mobile selection confirmation button ready.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Inject merchant confirmation button failed: {exception.Message}");
        }
    }

    private static NConfirmButton CreateConfirmButton()
    {
        var packed = ResourceLoader.Load<PackedScene>("res://scenes/ui/confirm_button.tscn");
        return packed?.Instantiate<NConfirmButton>();
    }

    private static bool TryHandleSlotSelection(NMerchantSlot slot)
    {
        var inventory = GetMerchantInventory(slot);
        return TryHandleSlotSelection(inventory, slot, GetState(inventory));
    }

    private static bool TryHandleSlotSelection(NMerchantInventory inventory, NMerchantSlot slot, MerchantConfirmState state)
    {
        if (state?.PurchaseInProgress == true)
            return true;
        if (!IsEnabled() || inventory == null)
            return false;
        if (CanConfirm(inventory, slot))
        {
            EnsureConfirmButton(inventory);
            state ??= GetState(inventory);
            state.PendingPurchaseSlot = slot;
            // Keep the chosen slot focused without refreshing the entire screen context.
            slot.TryGrabFocus();
            RefreshConfirmButtonState(inventory);
        }
        return true;
    }

    private static async Task OnConfirmButtonReleased(NMerchantInventory inventory, NButton button)
    {
        var state = GetState(inventory);
        var slot = state?.PendingPurchaseSlot;
        if (slot == null || state.PurchaseInProgress || !ReferenceEquals(state.ConfirmButton, button) || !IsInTree(button))
            return;

        // Disabling the button can emit focus signals, so publish the guard first.
        state.PurchaseInProgress = true;
        try
        {
            ClearPendingSelection(inventory);
            if (IsEnabled() && CanConfirm(inventory, slot))
                await InvokeOriginalSelection(slot, state);
        }
        finally
        {
            state.PurchaseInProgress = false;
        }
    }

    private static Task InvokeOriginalSelection(NMerchantSlot slot, MerchantConfirmState state)
    {
        // OnSelected owns the legacy purchase, synchronized vote hold and map travel restore.
        // Allow only the synchronous entry into it, not another selection during its await.
        state.PurchaseAllowance = slot;
        try
        {
            return (Task)SlotSelectedMethod.Invoke(slot, null);
        }
        finally
        {
            state.PurchaseAllowance = null;
        }
    }

    private static void ClearPendingSelection(NMerchantInventory inventory)
    {
        var state = GetState(inventory);
        if (state != null)
            state.PendingPurchaseSlot = null;
        RefreshConfirmButtonState(inventory);
    }

    private static void RefreshConfirmButtonState(NMerchantInventory inventory)
    {
        var state = GetState(inventory);
        var button = state?.ConfirmButton;
        if (!IsInTree(button))
            return;
        if (state.PendingPurchaseSlot != null && !state.PurchaseInProgress
            && IsEnabled() && CanConfirm(inventory, state.PendingPurchaseSlot))
            button.Enable();
        else
            button.Disable();
    }

    private static bool CanConfirm(NMerchantInventory inventory, NMerchantSlot slot)
    {
        return IsInTree(inventory)
            && inventory.IsOpen
            && !IsInputBlocked(inventory)
            && ActiveScreenContext.Instance.IsCurrent(inventory)
            && IsInTree(slot)
            && slot.Entry?.IsStocked == true;
    }

    private static bool IsInTree(Node node) => GodotObject.IsInstanceValid(node) && node.IsInsideTree();

    private static bool IsEnabled()
    {
        return MobileInputPolicyPatches.UseTouchControls
            && AndroidSettingsBridge.GetBool("mobile_selection_confirmation", true);
    }

    private static bool IsInputBlocked(NMerchantInventory inventory)
    {
        return GetField(inventory, "_isInputBlocked") is true;
    }

    private static NMerchantInventory GetMerchantInventory(NMerchantSlot slot)
    {
        return GetField(slot, "_merchantRug") as NMerchantInventory;
    }

    private static object GetField(object target, string name)
    {
        for (var type = target?.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetField(name, InstanceFlags);
            if (field != null)
                return field.GetValue(target);
        }
        return null;
    }

    private static MerchantConfirmState GetState(NMerchantInventory inventory)
    {
        return inventory != null && States.TryGetValue(inventory, out var state) ? state : null;
    }

    private sealed class MerchantConfirmState
    {
        public NMerchantSlot PendingPurchaseSlot;
        public NConfirmButton ConfirmButton;
        public NMerchantSlot PurchaseAllowance;
        public bool PurchaseInProgress;
    }
}
