using System;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

public static class MobileHandLayoutPatches
{
    public static void Apply(Harmony harmony)
    {
        PatchHelper.Patch(harmony, typeof(NPlayerHand), "RefreshLayout", postfix: PatchHelper.Method(typeof(MobileHandLayoutPatches), nameof(RefreshLayoutPostfix)));
    }

    public static void RefreshLayoutPostfix(object __instance)
    {
        try
        {
            var yOffset = GetAdditionalHandCardYOffset();
            if (Mathf.IsZeroApprox(yOffset))
                return;

            // The stock getters exist on every supported target. A MOD subclass
            // can shadow either property, so retain runtime lookup for it.
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var type = __instance.GetType();
            var hand = type == typeof(NPlayerHand) ? (NPlayerHand)__instance : null;
            var activeHolders = hand != null ? hand.ActiveHolders :
                type.GetProperty("ActiveHolders", flags)?.GetValue(__instance) as System.Collections.IEnumerable;
            if (activeHolders == null)
                return;

            foreach (var item in activeHolders)
            {
                if (item is not NHandCardHolder holder || !GodotObject.IsInstanceValid(holder) || !holder.Visible)
                    continue;
                if (MobileTapPreviewPatches.IsPinned(holder))
                    continue;
                var focused = hand != null ? hand.FocusedHolder : type.GetProperty("FocusedHolder", flags)?.GetValue(__instance);
                if (ReferenceEquals(focused, holder))
                    continue;
                var target = holder.TargetPosition;
                holder.SetTargetPosition(new Vector2(target.X, target.Y + yOffset));
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Mobile hand layout offset failed: {exception.Message}");
        }
    }

    private static float GetAdditionalHandCardYOffset()
    {
        if (!OS.HasFeature("mobile"))
            return 0f;
        if (!AndroidSettingsBridge.GetBool("show_more_hand_card_text", true))
            return 0f;
        var percent = Mathf.Clamp(AndroidSettingsBridge.GetInt("show_more_hand_card_text_lift_height_percent", 50), 25, 100);
        return -80f * percent / 100f;
    }
}
