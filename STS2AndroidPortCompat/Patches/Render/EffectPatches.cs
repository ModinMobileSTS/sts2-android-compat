#nullable enable
// Visual effect options ported from Simplified Visuals by exscape (Thomas Backman), MIT licensed,
// see LICENSE-SimplifiedVisuals.txt next to this file. Rewritten to look up game classes by name.
using System;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

public enum EffectIntensity
{
    Default,
    Reduced,
    Disabled
}

// Set from the render_* companion settings, like RenderOptions
public static class EffectOptions
{
    public static EffectIntensity BigSlashEffect { get; set; } = EffectIntensity.Reduced;
    public static EffectIntensity StarryImpactEffect { get; set; } = EffectIntensity.Reduced;
    public static bool DisablePurpleDoomOverlay { get; set; }
    public static bool DisableRadialBlurEffect { get; set; }
    public static bool DisableScreamEffect { get; set; }
    public static bool DisableSpookyScreamEffect { get; set; }
    public static bool DisableRegentAttackEffect { get; set; }
    public static bool DisableSovereignBladeMovement { get; set; }
    public static bool DisableDefectPowerUpAnimation { get; set; }
    public static bool HideHitParticles { get; set; }
    public static bool DisableInsatiableSandfalls { get; set; }
    public static bool DisableOtherInsatiableSandEffects { get; set; }
    public static bool DisableWaterfallGiantWaterfalls { get; set; }
    public static bool FreezeWaterfallGiantBackground { get; set; }
    public static bool DisableRainEffect { get; set; }
    public static bool FreezeBackgroundStars { get; set; }
    public static bool HideConfetti { get; set; }
    public static bool DisableUnlockShockwaves { get; set; }
    public static bool DisableRareCardGlow { get; set; }
    public static bool DisableRunHistoryScreenTransition { get; set; }
}

public static class EffectPatches
{
    private const string Vfx = "MegaCrit.Sts2.Core.Nodes.Vfx.";
    private const string Unlocks = "MegaCrit.Sts2.Core.Nodes.Screens.Timeline.UnlockScreens.";

    private static readonly Color Faded = new(1f, 1f, 1f, 0.3f);

    public static void Apply(Harmony harmony)
    {
        Patch(harmony, Vfx + "NBigSlashVfx", "_Ready", postfix: nameof(BigSlashReadyPostfix));
        Patch(harmony, Vfx + "NBigSlashImpactVfx", "_Ready", postfix: nameof(BigSlashImpactReadyPostfix));
        Patch(harmony, Vfx + "NDoomOverlayVfx", "PlayVfx", prefix: nameof(DoomOverlayPrefix));
        Patch(harmony, Vfx + "NRadialBlurVfx", "Activate", prefix: nameof(RadialBlurPrefix));
        Patch(harmony, Vfx + "NScreamVfx", "_Ready", prefix: nameof(ScreamPrefix));
        Patch(harmony, Vfx + "NSpookyScreamVfx", "_Ready", prefix: nameof(SpookyScreamPrefix));
        Patch(harmony, Vfx + "NRegentVfx", "Attack", prefix: nameof(RegentAttackPrefix));
        Patch(harmony, Vfx + "NSovereignBladeVfx", "_Process", prefix: nameof(SovereignBladeProcessPrefix));
        Patch(harmony, Vfx + "NStarryImpactVfx", "_Ready", prefix: nameof(StarryImpactPrefix), postfix: nameof(StarryImpactPostfix));
        Patch(harmony, "MegaCrit.Sts2.Core.Commands.CreatureCmd", "TriggerAnim", prefix: nameof(TriggerAnimPrefix));
        foreach (var method in new[] { "PlayOnCreatureCenters", "PlayOnCreatureCenter", "PlayOnCreatures", "PlayOnCreature", "PlayOnSide", "PlayVfx" })
            Patch(harmony, "MegaCrit.Sts2.Core.Commands.VfxCmd", method, prefix: nameof(PlayVfxPrefix));

        Patch(harmony, "MegaCrit.Sts2.Core.Nodes.Rooms.NCombatBackground", "Create", postfix: nameof(CombatBackgroundPostfix));
        Patch(harmony, "MegaCrit.Sts2.Core.Nodes.Combat.NCreatureVisuals", "_Ready", postfix: nameof(CreatureVisualsReadyPostfix));
        Patch(harmony, Vfx + "NRainVfx", "Create", postfix: nameof(RainPostfix));

        Patch(harmony, "MegaCrit.Sts2.Core.Nodes.Screens.Timeline.NTimelineScreen", "_Ready", postfix: nameof(TimelineReadyPostfix));
        Patch(harmony, Vfx + "NEpochHighlightVfx", "Create", postfix: nameof(EpochHighlightPostfix));
        Patch(harmony, Vfx + "NEpochOffscreenVfx", "Create", postfix: nameof(EpochOffscreenCreatePostfix));
        Patch(harmony, Vfx + "NEpochOffscreenVfx", "_Process", postfix: nameof(EpochOffscreenProcessPostfix));
        foreach (var screen in new[] { "NUnlockCardsScreen", "NUnlockCharacterScreen", "NUnlockMiscScreen", "NUnlockPotionsScreen", "NUnlockRelicsScreen" })
            Patch(harmony, Unlocks + screen, "Open", prefix: nameof(UnlockScreenOpenPrefix));

        Patch(harmony, Vfx + "Cards.NCardRareGlow", "Create", postfix: nameof(CardGlowPostfix));
        Patch(harmony, Vfx + "Cards.NCardUncommonGlow", "Create", postfix: nameof(CardGlowPostfix));
        Patch(harmony, "MegaCrit.Sts2.Core.Nodes.Cards.NCard", "ActivateRewardScreenGlow", postfix: nameof(RewardScreenGlowPostfix));
        foreach (var method in new[] { "OnLeftButtonButtonReleased", "OnRightButtonButtonReleased" })
            Patch(harmony, "MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen.NRunHistory", method, postfix: nameof(RunHistoryPagePostfix));
    }

    // One missing or changed method only disables its own option
    private static void Patch(Harmony harmony, string type, string method, string? prefix = null, string? postfix = null)
    {
        try
        {
            RenderPatches.Patch(harmony, AccessTools.TypeByName(type), method, typeof(EffectPatches), prefix, postfix);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Effect patch {type}.{method} disabled: {exception.Message}");
        }
    }

    // Big Slash (Perfected Strike, Sovereign Blade, Mecha Knight). The VFX is pooled, so it is hidden instead of skipping _Ready.
    private static void BigSlashReadyPostfix(Node2D __instance)
    {
        if (EffectOptions.BigSlashEffect == EffectIntensity.Disabled)
            __instance.Visible = false;
        else if (EffectOptions.BigSlashEffect == EffectIntensity.Reduced && __instance.GetNodeOrNull<CanvasItem>("vfx_slash_core") is { } core)
            core.Modulate = Faded;
    }

    private static void BigSlashImpactReadyPostfix(Node2D __instance)
    {
        if (EffectOptions.BigSlashEffect == EffectIntensity.Disabled)
        {
            __instance.Visible = false;
            return;
        }
        if (EffectOptions.BigSlashEffect != EffectIntensity.Reduced) return;
        foreach (var side in new[] { "left", "right" })
        {
            if (__instance.GetNodeOrNull<GpuParticles2D>($"impact_core_pivot/vfx_big_slash_impact_side_smoke_{side}") is { } smoke)
                smoke.Preprocess = 0.06f;
        }
        foreach (var path in new[] { "impact_core_pivot/vfx_big_slash_impact_core", "vfx_common_hit_flare" })
        {
            if (__instance.GetNodeOrNull<CanvasItem>(path) is { } item)
                item.Modulate = Faded;
        }
    }

    // Purple screen overlay when an enemy dies to Doom (the void hole that pulls the enemy down stays)
    private static bool DoomOverlayPrefix(Node __instance)
    {
        if (!EffectOptions.DisablePurpleDoomOverlay) return true;
        Traverse.Create(__instance).Method("OnTweenFinished").GetValue();
        return false;
    }

    // Bygone Effigy, Ceremonial Beast, Mecha Knight, Shrinker Beetle, Vantom
    private static bool RadialBlurPrefix() => !EffectOptions.DisableRadialBlurEffect;

    // Ceremonial Beast, Devoted Sculptor, Terror Eel, The Insatiable
    private static bool ScreamPrefix() => !EffectOptions.DisableScreamEffect;

    // Haunted Ship, Soul Fysh
    private static bool SpookyScreamPrefix() => !EffectOptions.DisableSpookyScreamEffect;

    // Swords and daggers above the Regent during some attacks
    private static bool RegentAttackPrefix() => !EffectOptions.DisableRegentAttackEffect;

    private static MethodInfo? _getAnimationState, _getCurrent, _getAnimationName, _setTimeScale;
    private static PropertyInfo? _orbitProgress;

    // Counteracts the Sovereign Blade orbit and stops its bobbing
    private static void SovereignBladeProcessPrefix(Node __instance, double delta, Path2D? ____orbitPath, object? ____hoverTip, object? ____animController)
    {
        if (!EffectOptions.DisableSovereignBladeMovement) return;

        if (____animController != null)
        {
            _getAnimationState ??= AccessTools.Method(____animController.GetType(), "GetAnimationState");
            var state = _getAnimationState?.Invoke(____animController, null);
            if (state != null)
            {
                _getCurrent ??= AccessTools.Method(state.GetType(), "GetCurrent");
                var track = _getCurrent?.Invoke(state, new object[] { 0 });
                if (track != null)
                {
                    _getAnimationName ??= AccessTools.Method(track.GetType(), "GetAnimationName");
                    _setTimeScale ??= AccessTools.Method(track.GetType(), "SetTimeScale");
                    if (_getAnimationName?.Invoke(track, null) as string == "idle_loop")
                        _setTimeScale?.Invoke(track, new object[] { 0f });
                }
            }
        }

        if (____orbitPath?.Curve == null || ____hoverTip != null) return;
        _orbitProgress ??= AccessTools.Property(__instance.GetType(), "OrbitProgress");
        if (_orbitProgress?.GetValue(__instance) is double progress)
            _orbitProgress.SetValue(__instance, progress - 60.0 * delta / ____orbitPath.Curve.GetBakedLength());
    }

    // TriggerAnim returns a Task the card's action awaits: when skipping it, hand back a finished task, since a
    // null result left the action waiting forever (Charge Battery froze the game)
    private static bool TriggerAnimPrefix(object creature, string triggerName, ref Task __result)
    {
        if (!EffectOptions.DisableDefectPowerUpAnimation || triggerName != "PowerUp") return true;
        var modelId = Traverse.Create(creature).Property("ModelId").GetValue();
        if (Traverse.Create(modelId).Property("Entry").GetValue() as string != "DEFECT") return true;
        __result = Task.CompletedTask;
        return false;
    }

    // Particle bursts on hits that drop frames on slow GPUs: Gremlin Merc coin explosions and the slime impact
    // of Twig and Leaf Slimes (also played when they add a Slimed card)
    private static readonly string[] HeavyHitParticles = { "coin_explosion", "slime_impact" };

    private static bool PlayVfxPrefix(string path)
    {
        if (!EffectOptions.HideHitParticles || path == null) return true;
        foreach (var name in HeavyHitParticles)
        {
            if (path.Contains(name)) return false;
        }
        return true;
    }

    private static bool StarryImpactPrefix(Node2D __instance)
    {
        if (EffectOptions.StarryImpactEffect != EffectIntensity.Disabled) return true;
        __instance.Visible = false;
        __instance.QueueFree();
        return false;
    }

    private static void StarryImpactPostfix(Node2D __instance)
    {
        if (EffectOptions.StarryImpactEffect != EffectIntensity.Reduced) return;
        if (__instance.GetNodeOrNull<CanvasItem>("vfx_starry_impact_core") is { } core)
            core.SelfModulate = new Color(1f, 1f, 1f, 0.2f);
        if (__instance.GetNodeOrNull<CanvasItem>("vfx_common_ring_polar_b") is { } ring)
            ring.SelfModulate = new Color(1f, 1f, 1f, 0.4f);
    }

    private static readonly string[] VerticalWaterfalls =
    {
        "gpu waterfall", "gpu waterfall 1", "gpu waterfall2", "gpu waterfall 2", "gpu waterfall 3",
        "WATERFALL TYPE 24", "waterfall sparkles2", "oil 1", "oil 2", "oil 7", "oil 8"
    };

    private static readonly string[] WaterfallBottoms =
        { "waterfall bottom", "waterfall bottom2", "waterfall bottom3", "waterfall bottom4" };

    // The Insatiable sandfalls and the Waterfall Giant waterfalls
    private static void CombatBackgroundPostfix(Node __result)
    {
        if (__result == null) return;
        if (__result.SceneFilePath.Contains("waterfall_giant_boss"))
        {
            if (EffectOptions.DisableWaterfallGiantWaterfalls)
            {
                foreach (var prefix in VerticalWaterfalls) HideAndDisable(__result, $"{prefix}*", remainVisible: false);
                foreach (var prefix in WaterfallBottoms) HideAndDisable(__result, $"{prefix}*", remainVisible: true);
            }
            if (EffectOptions.FreezeWaterfallGiantBackground)
            {
                __result.ProcessMode = Node.ProcessModeEnum.Disabled;
                // Not stopped by ProcessMode, but cheap to hide
                foreach (var prefix in VerticalWaterfalls) HideAndDisable(__result, $"{prefix}*", remainVisible: false);
                HideAndDisable(__result, "water_reflection*", remainVisible: false);
            }
        }
        if (__result.SceneFilePath.Contains("the_insatiable_boss"))
        {
            if (EffectOptions.DisableInsatiableSandfalls) HideAndDisable(__result, "gpu waterfall*", remainVisible: false);
            if (EffectOptions.DisableOtherInsatiableSandEffects) HideAndDisable(__result, "*sand*", remainVisible: false);
        }
    }

    // Swirling sand around The Insatiable
    private static void CreatureVisualsReadyPostfix(Node __instance)
    {
        if (EffectOptions.DisableOtherInsatiableSandEffects
            && __instance.GetNodeOrNull<Node2D>("Visuals/SandSlotNode/GroundSandMasterTransform") is { } sand)
            sand.ProcessMode = Node.ProcessModeEnum.Disabled;
    }

    // Rain in the Slippery Bridge event
    private static void RainPostfix(CanvasItem __result)
    {
        if (EffectOptions.DisableRainEffect && __result != null)
            __result.SelfModulate = Colors.Transparent;
    }

    private static void TimelineReadyPostfix(Node __instance)
    {
        if (!EffectOptions.FreezeBackgroundStars) return;
        foreach (var name in new[] { "StarsBg", "StarsFg" })
        {
            if (__instance.GetNodeOrNull<GpuParticles2D>(name) is { } stars)
                stars.SpeedScale = 0f;
        }
    }

    // Expanding shockwave on unlocked epochs; the border still pulses
    private static void EpochHighlightPostfix(CanvasItem __result)
    {
        if (EffectOptions.DisableUnlockShockwaves && __result != null)
            __result.Visible = false;
    }

    // Replaces the off-screen epoch shockwave with an arrow pointing at it
    private static void EpochOffscreenCreatePostfix(CanvasItem __result)
    {
        if (!EffectOptions.DisableUnlockShockwaves || __result == null) return;
        __result.SelfModulate = Colors.Transparent;
        foreach (var child in __result.GetChildren())
        {
            if (child is CanvasItem item)
                item.Visible = false;
        }
        __result.AddChild(new Sprite2D
        {
            Texture = ResourceLoader.Load<Texture2D>("res://images/ui/combat/targeting_arrow_head.png"),
            Name = "OffscreenEpochArrow",
            Modulate = new Color("EE82EE"),
            Visible = false,
            TopLevel = true
        });
    }

    private static void EpochOffscreenProcessPostfix(CanvasItem __instance, bool ____showVfx)
    {
        if (!EffectOptions.DisableUnlockShockwaves) return;
        var arrow = __instance.GetNodeOrNull<Sprite2D>("OffscreenEpochArrow");
        if (arrow?.Texture == null) return;

        var screen = __instance.GetViewportRect().Size;
        var halfWidth = arrow.Texture.GetWidth() / 2f;
        const float margin = 20f;
        // A third of the way down, so a partly visible epoch is not covered
        var left = __instance.GetGlobalTransformWithCanvas().Origin.X < screen.X / 2f;
        arrow.RotationDegrees = left ? -90f : 90f;
        arrow.GlobalPosition = new Vector2(left ? halfWidth + margin : screen.X - halfWidth - margin, screen.Y / 3f);
        arrow.Visible = ____showVfx;
    }

    private static void UnlockScreenOpenPrefix(Node __instance)
    {
        if (!EffectOptions.HideConfetti || __instance.GetNodeOrNull<GpuParticles2D>("GPUParticles2D") is not { } confetti) return;
        confetti.ProcessMode = Node.ProcessModeEnum.Disabled;
        confetti.Visible = false;
        confetti.Emitting = false;
    }

    // Rare and uncommon card glows; hidden and stopped rather than removed, since callers expect the node
    private static void CardGlowPostfix(object? __result)
    {
        if (!EffectOptions.DisableRareCardGlow || __result is not CanvasItem glow) return;
        glow.Visible = false;
        glow.ProcessMode = Node.ProcessModeEnum.Disabled;
    }

    private static void RewardScreenGlowPostfix(GpuParticles2D? ____sparkles)
    {
        if (EffectOptions.DisableRareCardGlow && ____sparkles != null)
            ____sparkles.Visible = false;
    }

    private static void RunHistoryPagePostfix(Tween? ____screenTween, Control? ____screenContents)
    {
        if (!EffectOptions.DisableRunHistoryScreenTransition || ____screenContents == null) return;
        ____screenTween?.Kill();
        ____screenContents.Position = Vector2.Zero;
        ____screenContents.Modulate = ____screenContents.Modulate with { A = 1f };
    }

    private static void HideAndDisable(Node root, string pattern, bool remainVisible)
    {
        foreach (var child in root.FindChildren(pattern, recursive: true, owned: false))
        {
            if (child is not CanvasItem item) continue;
            item.ProcessMode = Node.ProcessModeEnum.Disabled;
            if (!remainVisible)
                item.Visible = false;
        }
    }
}
