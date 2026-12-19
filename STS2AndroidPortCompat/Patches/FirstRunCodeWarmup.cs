using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
#if STS2_TARGET_1130
using MegaCrit.Sts2.Core.Saves;
#endif

namespace STS2Mobile.Patches;

// A finite set of generated dispatchers at run/room boundaries. Mono spends
// considerably more time compiling some of these than running their callers.
// Do not scan arbitrary scripts or compile all accessors on every node: e.g.
// the large property reader on a map screen isn't on the normal display path.
internal static class FirstRunCodeWarmup
{
    [Flags]
    private enum Glue { Invoke = 1, Set = 2, Get = 4, Signal = 8, Has = 16 }

    private const Glue Bind = Glue.Invoke | Glue.Set;
    private const Glue ReadWrite = Bind | Glue.Get;
    private static readonly (string Path, Glue Operations)[] Scripts =
    {
        ("NRun", ReadWrite), ("NActBanner", Glue.Get), ("Audio.NRunMusicController", Glue.Invoke),
        ("CommonUi.NGlobalUi", Bind), ("CommonUi.NTopBar", Bind), ("CommonUi.NCommonBanner", ReadWrite),
        ("CommonUi.NProceedButton", ReadWrite), ("GodotExtensions.NClickableControl", Glue.Signal),
        ("Screens.NRunSubmenuStack", Glue.Set), ("Screens.Map.NMapScreen", Bind | Glue.Has),
        ("Screens.Map.NMapDrawings", Glue.Invoke), ("Screens.Map.NMapMarker", ReadWrite | Glue.Has),
        ("Screens.Map.NNormalMapPoint", Bind), ("Screens.Map.NMapPoint", Bind),
        ("Screens.Map.NBossMapPoint", Glue.Set), ("Screens.Map.NMapShareButton", Bind | Glue.Has),
        ("Screens.Map.NMapLegendItem", Glue.Invoke), ("Screens.Map.NMapDrawButton", Glue.Invoke),
        ("Screens.Map.NMapEraseButton", Glue.Invoke), ("Screens.CharacterSelect.NRegentCharacterSelectBg", Bind),
        ("CommonUi.NMultiplayerVoteContainer", Glue.Invoke), ("CommonUi.NBlitzTopBarMap", Glue.Invoke),
        ("Multiplayer.NMultiplayerPlayerStateContainer", Glue.Invoke), ("Debug.NParticleCounter", Bind),
        ("MegaCrit.Sts2.Core.Debug.NBgLayerDebug", Bind),
        ("Rooms.NCombatRoom", Bind), ("Rooms.NCombatBackground", Glue.Invoke),
        ("Combat.NTargetingArrow", Glue.Invoke), ("Combat.NTargetManager", Glue.Invoke),
        ("Combat.NCombatUi", Bind), ("Combat.NCombatCardPile", ReadWrite),
        ("Combat.NPlayerHand", ReadWrite), ("Combat.NEndTurnButton", ReadWrite),
        ("Combat.NPingButton", ReadWrite), ("Combat.NCardPlayQueue", Glue.Invoke),
        ("Combat.NCreature", Bind | Glue.Has), ("Combat.NCreatureVisuals", Bind),
        ("Combat.NCreatureStateDisplay", ReadWrite), ("Combat.NHealthBar", Bind),
        ("Combat.NEnergyCounter", ReadWrite), ("Combat.NStarCounter", Bind),
        ("Combat.NPlayerTurnBanner", ReadWrite), ("Combat.NEnemyTurnBanner", ReadWrite),
        ("Combat.NCombatStartBanner", Bind), ("Combat.NEndTurnLongPressBar", Glue.Invoke),
        ("Combat.NPowerContainer", Glue.Invoke), ("Cards.NUpgradePreview", Bind),
        ("HoverTips.NHoverTipSet", Glue.Invoke), ("HoverTips.NHoverTipCardContainer", Glue.Invoke),
        ("Combat.NIntent", Bind), ("Combat.NPower", ReadWrite), ("Combat.NExhaustPileButton", ReadWrite),
        ("Cards.NCard", Glue.Invoke | Glue.Get), ("Cards.NCardHighlight", Glue.Invoke),
        ("Cards.Holders.NHandCardHolder", Glue.Invoke | Glue.Signal),
        ("Cards.Holders.NCardHolder", ReadWrite | Glue.Signal), ("Cards.Holders.NGridCardHolder", ReadWrite),
        ("CommonUi.NCardPreviewContainer", Glue.Invoke), ("CommonUi.NMessyCardPreviewContainer", Glue.Invoke),
        ("Vfx.NRadialBlurVfx", Glue.Invoke),
        ("Potions.NPotion", ReadWrite), ("Potions.NPotionHolder", Glue.Invoke),
        ("Vfx.NDamageNumVfx", ReadWrite), ("Vfx.NCardFlyVfx", Glue.Invoke),
        ("Vfx.NCardTrailVfx", ReadWrite), ("Vfx.NCardFlyShuffleVfx", ReadWrite),
        ("Vfx.NBlockSparkVfx", ReadWrite), ("Vfx.NMapCircleVfx", Glue.Get | Glue.Set),
        ("Vfx.Utilities.NSpriteAnimator", ReadWrite), ("Vfx.NPowerAppliedVfx", Glue.Set),
        ("Vfx.Cards.NCardExhaustVfx", Bind), ("Rewards.NRewardButton", Bind | Glue.Signal),
        ("Screens.NRewardsScreen", Bind), ("Screens.CardSelection.NCardRewardSelectionScreen", Bind),
        ("Screens.CardSelection.NCardRewardAlternativeButton", Glue.Invoke),
        ("Screens.NCapstoneSubmenuStack", Bind), ("TopBar.NTopBarDeckButton", Bind),
        ("TopBar.NTopBarButton", Bind), ("TopBar.NTopBarMapButton", Bind),
        ("TopBar.NRunTimer", Glue.Invoke), ("TopBar.NTopBarPauseButton", Glue.Invoke),
        // These classes use a different namespace casing in the shipped assembly.
        ("MegaCrit.sts2.Core.Nodes.TopBar.NTopBarHp", Glue.Invoke), ("MegaCrit.sts2.Core.Nodes.TopBar.NTopBarGold", Glue.Invoke),
        ("MegaCrit.sts2.Core.Nodes.TopBar.NTopBarRoomIcon", Glue.Invoke), ("MegaCrit.sts2.Core.Nodes.TopBar.NTopBarFloorIcon", Glue.Invoke),
        ("MegaCrit.sts2.Core.Nodes.TopBar.NTopBarBossIcon", Glue.Invoke),
        ("Relics.NRelicInventory", Glue.Invoke), ("Relics.NRelicInventoryHolder", Bind), ("Relics.NRelic", Glue.Set),
        ("Potions.NPotionContainer", Glue.Invoke), ("CommonUi.NSaveIndicator", Glue.Set | Glue.Get),
        ("CommonUi.NGridCardPreviewContainer", Glue.Invoke), ("Orbs.NOrbManager", Glue.Invoke),
        ("Combat.NFoolCombatUi", Bind), ("Combat.NPeekButton", Bind),
        ("Combat.NSelectedHandCardContainer", Glue.Invoke), ("Combat.NCombatPilesContainer", Glue.Set),
        ("Combat.NDrawPileButton", Glue.Get), ("Combat.NDiscardPileButton", Glue.Get),
        ("Vfx.NRegentVfx", Bind), ("Vfx.NGoopyImpactVfx", Glue.Invoke), ("Vfx.NPotionFlashVfx", Glue.Invoke),
        ("Vfx.NStarryImpactVfx", Glue.Invoke), ("Vfx.NDamageBlockedVfx", ReadWrite), ("Vfx.NHitSparkVfx", ReadWrite),
        ("Vfx.Cards.NCardUncommonGlow", ReadWrite), ("Vfx.Utilities.NParticlesContainer", Glue.Invoke),
        ("Vfx.NCardTrail", Glue.Invoke), ("Vfx.NBlockBrokenVfx", Glue.Invoke), ("Vfx.NPowerRemovedVfx", Glue.Set),
        ("Vfx.Ui.NPowerAppliedBuffVfx", Glue.Invoke), ("Vfx.Ui.NPowerAppliedDebuffVfx", Glue.Invoke),
        ("Vfx.Utilities.NVfxParticleSystem", Bind), ("Vfx.NMapNodeSelectVfx", Bind),
        ("MegaCrit.Sts2.Core.RichTextTags.AbstractMegaRichTextEffect", Glue.Invoke),
        ("MegaCrit.Sts2.Core.RichTextTags.RichTextGreen", Glue.Invoke), ("MegaCrit.Sts2.Core.RichTextTags.RichTextBlue", Glue.Invoke),
        ("MegaCrit.Sts2.Core.RichTextTags.RichTextGold", Glue.Invoke), ("MegaCrit.Sts2.Core.RichTextTags.RichTextSine", Glue.Invoke),
    };

    private static readonly (Glue Operation, string Method)[] Dispatch =
    {
        (Glue.Invoke, "InvokeGodotClassMethod"), (Glue.Set, "SetGodotClassPropertyValue"),
        (Glue.Get, "GetGodotClassPropertyValue"), (Glue.Signal, "RaiseGodotClassSignalCallbacks"),
        (Glue.Has, "HasGodotClassMethod"),
    };

    internal static void Compile(MethodInfo method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters)
            return;
        // RuntimeHelpers.PrepareMethod on .NET 9 Mono validates the handle but
        // does not compile it. Request the managed entry point, never invoke it.
        _ = method.MethodHandle.GetFunctionPointer();
    }

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_warm_token_v1")]
    private static extern void SetWarmToken(int token);

    private static bool IsPatched(MethodInfo method)
    {
        if (Harmony.GetPatchInfo(method)?.Owners.Count > 0) return true;
        // A patch may target either this instantiation or the open definition.
        return (method.IsGenericMethod || method.DeclaringType.IsConstructedGenericType) &&
            Harmony.GetPatchInfo(method.Module.ResolveMethod(method.MetadataToken))?.Owners.Count > 0;
    }

    private static async Task WarmProfilesAsync(Assembly assembly, SceneTree tree)
    {
        if (!FirstRunJitProfile.SupportsFirstPlay(assembly)) return;
        var engine = Engine.GetSingleton("Engine");
        using var offer = new StringName("_sts2_offer_after_swap");
        if (!engine.HasMethod(offer)) return;
        try { SetWarmToken(0); }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            PatchHelper.Log("First-run JIT profiles require the paired Mono VM.");
            return;
        }

        // Named first plays take priority; token work only uses the remainder.
        // The wall-clock allowance includes reflection, compilation and frame waits.
        const ulong firstPlayBudget = 850_000;
        bool captured = FirstRunJitProfile.IsCompatible(assembly);
        using var firstPlay = FirstRunJitProfile.FirstPlayMethods(assembly).GetEnumerator();
        var covered = captured ? new HashSet<int>() : null;
        int index = 0, prepared = 0, submitted = 0, named = 0, scanned = 0;
        bool naming = true, limited = false;
        ulong started = Time.GetTicksUsec(), namedElapsed = 0;
        bool Pending() => (naming || (captured && index < FirstRunJitProfile.MethodTokens.Length && prepared < 160)) &&
            Time.GetTicksUsec() - started < 1_250_000;
        void Slice(long budget)
        {
            ulong slice = Time.GetTicksUsec();
            while (Pending() && Time.GetTicksUsec() - slice < (ulong)budget)
            {
                MethodInfo method;
                if (naming)
                {
                    limited = Time.GetTicksUsec() - started >= firstPlayBudget;
                    if (limited || !firstPlay.MoveNext())
                    {
                        namedElapsed = Time.GetTicksUsec() - started;
                        naming = false;
                        continue;
                    }
                    scanned++;
                    var (entry, target) = firstPlay.Current;
                    method = target;
                    // Only deduplicate against the non-generic captured pass.
                    // Closed generic instances share tokens but not identities.
                    covered?.Add(method.MetadataToken);
                    if (entry != method && IsPatched(entry)) continue;
                }
                else
                {
                    int token = FirstRunJitProfile.MethodTokens[index++];
                    if (covered.Contains(token)) continue;
                    method = FirstRunJitProfile.Resolve(assembly, token);
                }
                // Check entry and MoveNext independently: a Godot base class
                // may have a .cctor even when the nested state machine does not.
                if (!FirstRunJitProfile.IsSafeMethod(method, assembly) || IsPatched(method)) continue;
                try
                {
                    SetWarmToken(method.MetadataToken);
                    try { Compile(method); }
                    finally { SetWarmToken(0); }
                    if (naming) named++;
                    else prepared++;
                }
                catch (Exception error) when (error is NotSupportedException or InvalidProgramException or MemberAccessException or ArgumentException)
                {
                    PatchHelper.Log($"Cannot precompile {method.DeclaringType}.{method.Name}: {error.Message}");
                }
            }
        }

        // The callback only prepares methods. Continue startup from ProcessFrame,
        // never from JNI. A dropped swap or a saturated GPU cannot stall startup.
        using var work = Variant.From(Callable.From<long>(Slice));
        while (Pending())
        {
            int before = index + scanned;
            using var queued = engine.Call(offer, work);
            if (queued.AsBool())
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (index + scanned != before) { submitted++; continue; }
            }
            Slice(naming ? 5000 : 2000);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        ulong elapsed = Time.GetTicksUsec() - started;
        PatchHelper.Log($"First-play JIT: prepared={named} scanned={scanned} limited={limited || naming} elapsed={(naming ? elapsed : namedElapsed) / 1000}ms.");
        PatchHelper.Log($"First-run JIT profile: prepared={prepared} scanned={index} post_swap_slices={submitted} elapsed={elapsed / 1000}ms.");
    }

    internal static async Task RunAsync(AndroidStartupLoadingScreen screen)
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.NonPublic | BindingFlags.Instance;
        var assembly = typeof(AssetLoadingSession).Assembly;
        var tree = (SceneTree)Engine.GetMainLoop();
        int compiled = 0;
        await WarmProfilesAsync(assembly, tree);
        ulong started = Time.GetTicksUsec(), slice = started;
        for (int index = 0; index < Scripts.Length; index++)
        {
            var (path, operations) = Scripts[index];
            var type = assembly.GetType(path.StartsWith("MegaCrit.", StringComparison.Ordinal) ? path : "MegaCrit.Sts2.Core.Nodes." + path);
            if (type == null || (!typeof(Node).IsAssignableFrom(type) && !typeof(RichTextEffect).IsAssignableFrom(type)))
                continue;
            if (index % 4 == 0)
                screen?.SetStatus("Preparing map and combat...", $"{index + 1}/{Scripts.Length}", 0.3f * index / Scripts.Length);
            foreach (var (operation, name) in Dispatch)
            {
                if ((operations & operation) == 0)
                    continue;
                var method = type.GetMethod(name, flags);
                if (method == null || !method.IsVirtual || method.IsAbstract || method.ContainsGenericParameters)
                    continue;
                try
                {
                    Compile(method);
                    compiled++;
                }
                catch (Exception error) when (error is NotSupportedException or InvalidProgramException or MemberAccessException)
                {
                    PatchHelper.Log($"Cannot precompile {path}.{name}: {error.Message}");
                }
                // A single JIT call isn't preemptible; yield before starting another.
                if (Time.GetTicksUsec() - slice >= 5000)
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    slice = Time.GetTicksUsec();
                }
            }
        }
#if STS2_TARGET_1130
        // Do not freeze the resolver or serialize a dummy run. If the game has
        // already locked its options after mod initialization, reuse its cache.
        if (JsonSerializationUtility.Options.IsReadOnly)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            try
            {
                _ = JsonSerializationUtility.GetTypeInfo<SerializableRun>();
                PatchHelper.Log("Run save metadata warmed.");
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException)
            {
                PatchHelper.Log($"Run save metadata warmup skipped: {error.Message}");
            }
        }
#endif
        PatchHelper.Log($"First-run code warmup: dispatchers={compiled} elapsed={(Time.GetTicksUsec() - started) / 1000}ms.");
    }
}
