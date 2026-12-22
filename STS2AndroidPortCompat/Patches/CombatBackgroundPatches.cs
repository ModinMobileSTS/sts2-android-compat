using System;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace STS2Mobile.Patches;

// Scales combat room backgrounds and creature positions for non-standard aspect ratios.
// On taller screens the background container is scaled up so no black bars appear
// behind the combat scene.
public static class CombatBackgroundPatches
{
    private static bool _observingCombat;
    private static CombatOwner _active;

    // A visual-only event and a pre-finished reward room also run _Ready. Only
    // CombatBegan owns a target, including when an event turns into a real fight.
    private sealed class CombatOwner
    {
        internal readonly CombatState State;
        private readonly NCombatRoom _room;

        internal CombatOwner(CombatState state, NCombatRoom room)
        {
            State = state;
            _room = room;
            room.TreeExiting += OnExit;
        }

        private void OnExit() => Finish("combat-room-exit");

        internal void Finish(string reason)
        {
            if (!ReferenceEquals(_active, this))
                return;
            _active = null;
            _room.TreeExiting -= OnExit;
            DisplaySettingsPatches.RequestDeferredRenderTargetApply(reason);
        }
    }

    internal static bool IsCombatActive => _active != null && CombatManager.Instance.IsInProgress;

    private static void OnCombatBegan(CombatState state)
    {
        if (ReferenceEquals(_active?.State, state)) return;
        _active?.Finish("combat-replaced");
        var room = NCombatRoom.Instance;
        if (!GodotObject.IsInstanceValid(room) || !room.IsInsideTree())
            return;
        _active = new CombatOwner(state, room);
        DisplaySettingsPatches.RequestDeferredRenderTargetApply("combat-began");
    }

    private static void OnCombatEnded(CombatRoom room)
    {
        // An old turn loop can finish after its successor has taken over.
        if (_active != null && ReferenceEquals(_active.State, room.CombatState))
            _active.Finish("combat-ended");
    }

    private static void CombatResetPrefix() => _active?.Finish("combat-reset");

    internal const int DefaultCombatRenderScalePercent = 80;
    internal const int MinCombatRenderScalePercent = 50;
    internal const int MaxCombatRenderScalePercent = 100;

    internal static int NormalizeCombatRenderScalePercent(int percent) =>
        Math.Clamp(percent, MinCombatRenderScalePercent, MaxCombatRenderScalePercent);

    internal static (Vector2I Size, string Status) GetCombatRenderTarget(
        Vector2I native, Vector2I request, Vector2I window, bool portraitMode, bool enabled,
        int scalePercent = DefaultCombatRenderScalePercent)
    {
        if (!enabled)
            return (native, "disabled");
        if (request.X != 0 || request.Y != 0)
            return (native, "explicit-request");
        if (portraitMode || window.X <= window.Y || native.X <= native.Y)
            return (native, "not-landscape");
        int percent = NormalizeCombatRenderScalePercent(scalePercent);
        if (percent >= MaxCombatRenderScalePercent)
            return (native, "full-scale");
        int width = Math.Max(1, (int)Math.Round((double)native.X * percent / 100.0));
        int height = Math.Max(1, (int)Math.Round((double)native.Y * percent / 100.0));
        if (width >= native.X && height >= native.Y)
            return (native, "full-scale");
        return (new Vector2I(width, height), $"scaled-{percent}pct");
    }

    public static void Apply(Harmony harmony)
    {
        var sts2Asm = typeof(MegaCrit.Sts2.Core.Nodes.NGame).Assembly;

        var combatRoomType = sts2Asm.GetType("MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom");
        if (combatRoomType != null)
        {
            // Reset also covers abandoning a run without a CombatEnded event.
            PatchHelper.Patch(harmony, typeof(CombatManager), "Reset",
                prefix: PatchHelper.Method(typeof(CombatBackgroundPatches), nameof(CombatResetPrefix)));
            PatchHelper.Patch(
                harmony,
                combatRoomType,
                "SetUpBackground",
                postfix: PatchHelper.Method(
                    typeof(CombatBackgroundPatches),
                    nameof(SetUpBackgroundPostfix)
                )
            );

            PatchHelper.Patch(
                harmony,
                combatRoomType,
                "_Ready",
                postfix: PatchHelper.Method(
                    typeof(CombatBackgroundPatches),
                    nameof(CombatRoomReadyPostfix)
                )
            );
        }
    }

    public static void SetUpBackgroundPostfix(object __instance)
    {
        try
        {
            var room = (Control)__instance;
            ApplyBgScale(room);
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[CombatBg] SetUpBackgroundPostfix failed: {ex.Message}");
        }
    }

    public static void CombatRoomReadyPostfix(object __instance)
    {
        try
        {
            var room = (Control)__instance;
            if (!_observingCombat && OS.GetName() == "Android")
            {
#if STS2_TARGET_1090 || STS2_TARGET_1100 || STS2_TARGET_1110 || STS2_TARGET_1130
                CombatManager.Instance.CombatBegan += OnCombatBegan;
#else
                // Before v0.109 CombatSetUp is too early: the room may not
                // exist yet. The first real turn has both room and state.
                CombatManager.Instance.TurnStarted += OnCombatBegan;
#endif
                CombatManager.Instance.CombatEnded += OnCombatEnded;
                _observingCombat = true;
            }
            var adjustMethod = AccessTools.Method(
                __instance.GetType(),
                "AdjustCreatureScaleForAspectRatio"
            );

            // Deferred so layout dimensions are finalized before adjusting.
            DeferAdjust(room, adjustMethod);

            // Re-apply when UI scale changes mid-combat.
            UiScalePatches.ObserveScale(room, () =>
            {
                ApplyBgScale(room);
                DeferAdjust(room, adjustMethod);
            });
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[CombatBg] CombatRoomReadyPostfix failed: {ex.Message}");
        }
    }

    private static void ApplyBgScale(Control room)
    {
        if (SaveManager.Instance.SettingsSave.AspectRatioSetting != AspectRatioSetting.Auto)
            return;

        var window = room.GetTree().Root;
        var vpSize = window.GetVisibleRect().Size;
        float vpRatio = vpSize.X / vpSize.Y;

        // Background images are ~2.14:1 (2764x1296). Scale up on taller screens.
        const float bgRatio = 2764.8f / 1296f;

        var bgContainer = room.GetNodeOrNull<Control>("%BgContainer");
        if (bgContainer == null)
            return;

        if (vpRatio >= bgRatio)
        {
            bgContainer.Scale = Vector2.One;
            return;
        }

        float scaleNeeded = bgRatio / vpRatio;
        bgContainer.Scale = new Vector2(scaleNeeded, scaleNeeded);
        PatchHelper.Log(
            $"[CombatBg] Scaled BgContainer by {scaleNeeded:F3} for viewport ratio {vpRatio:F2}"
        );
    }

    private static void DeferAdjust(Control room, MethodInfo adjustMethod)
    {
        if (adjustMethod == null)
            return;

        Callable
            .From(() =>
            {
                try
                {
                    if (GodotObject.IsInstanceValid(room) && room.IsInsideTree())
                        adjustMethod.Invoke(room, null);
                }
                catch (Exception ex)
                {
                    PatchHelper.Log($"[CombatBg] Deferred adjust failed: {ex.Message}");
                }
            })
            .CallDeferred();
    }
}
