using System;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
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
    private enum Glue { Invoke = 1, Set = 2, Get = 4, Signal = 8 }

    private const Glue Bind = Glue.Invoke | Glue.Set;
    private const Glue ReadWrite = Bind | Glue.Get;
    private static readonly (string Path, Glue Operations)[] Nodes =
    {
        ("NRun", ReadWrite), ("NActBanner", Glue.Get), ("Audio.NRunMusicController", Glue.Invoke),
        ("CommonUi.NGlobalUi", Bind), ("CommonUi.NTopBar", Bind), ("CommonUi.NCommonBanner", ReadWrite),
        ("CommonUi.NProceedButton", ReadWrite), ("GodotExtensions.NClickableControl", Glue.Signal),
        ("Screens.NRunSubmenuStack", Glue.Set), ("Screens.Map.NMapScreen", Bind),
        ("Screens.Map.NMapDrawings", Glue.Invoke), ("Screens.Map.NMapMarker", ReadWrite),
        ("Screens.Map.NNormalMapPoint", Bind), ("Screens.Map.NMapPoint", Bind),
        ("Screens.Map.NBossMapPoint", Glue.Set), ("Screens.Map.NMapShareButton", Bind),
        ("Rooms.NCombatRoom", Bind), ("Rooms.NCombatBackground", Glue.Invoke),
        ("Combat.NTargetingArrow", Glue.Invoke), ("Combat.NTargetManager", Glue.Invoke),
        ("Combat.NCombatUi", Bind), ("Combat.NCombatCardPile", ReadWrite),
        ("Combat.NPlayerHand", ReadWrite), ("Combat.NEndTurnButton", ReadWrite),
        ("Combat.NPingButton", ReadWrite), ("Combat.NCardPlayQueue", Glue.Invoke),
        ("Combat.NCreature", Bind), ("Combat.NCreatureVisuals", Bind),
        ("Combat.NCreatureStateDisplay", ReadWrite), ("Combat.NHealthBar", Bind),
        ("Combat.NEnergyCounter", ReadWrite), ("Combat.NStarCounter", Bind),
        ("Combat.NPlayerTurnBanner", ReadWrite), ("Combat.NEnemyTurnBanner", ReadWrite),
        ("Combat.NIntent", Bind), ("Combat.NPower", ReadWrite), ("Combat.NExhaustPileButton", ReadWrite),
        ("Cards.NCard", Glue.Get), ("Cards.Holders.NHandCardHolder", Glue.Invoke),
        ("Cards.Holders.NCardHolder", Glue.Set | Glue.Get | Glue.Signal),
        ("Cards.Holders.NGridCardHolder", Glue.Set | Glue.Get),
        ("Potions.NPotion", ReadWrite), ("Potions.NPotionHolder", Glue.Invoke),
        ("Vfx.NDamageNumVfx", ReadWrite), ("Vfx.NCardFlyVfx", Glue.Invoke),
        ("Vfx.NCardTrailVfx", ReadWrite), ("Vfx.NCardFlyShuffleVfx", ReadWrite),
        ("Vfx.NBlockSparkVfx", ReadWrite), ("Vfx.NMapCircleVfx", Glue.Get | Glue.Set),
        ("Vfx.Utilities.NSpriteAnimator", ReadWrite), ("Vfx.NPowerAppliedVfx", Glue.Set),
        ("Vfx.Cards.NCardExhaustVfx", Bind), ("Rewards.NRewardButton", Bind | Glue.Signal),
        ("Screens.NRewardsScreen", Bind), ("Screens.CardSelection.NCardRewardSelectionScreen", Bind),
        ("Screens.CardSelection.NCardRewardAlternativeButton", Glue.Invoke),
        ("Screens.NCapstoneSubmenuStack", Glue.Invoke), ("TopBar.NTopBarDeckButton", Bind),
        ("Relics.NRelicInventory", Glue.Invoke), ("Relics.NRelicInventoryHolder", Glue.Set),
        ("Potions.NPotionContainer", Glue.Invoke), ("CommonUi.NSaveIndicator", Glue.Get),
        ("CommonUi.NGridCardPreviewContainer", Glue.Invoke), ("Orbs.NOrbManager", Glue.Invoke),
        ("Combat.NFoolCombatUi", Bind), ("Combat.NPeekButton", Glue.Set),
        ("Combat.NSelectedHandCardContainer", Glue.Invoke), ("Combat.NCombatPilesContainer", Glue.Set),
        ("Combat.NDrawPileButton", Glue.Get), ("Combat.NDiscardPileButton", Glue.Get),
        ("Vfx.NRegentVfx", Bind), ("Vfx.NGoopyImpactVfx", Glue.Invoke), ("Vfx.NPotionFlashVfx", Glue.Invoke),
        ("Vfx.NStarryImpactVfx", Glue.Invoke), ("Vfx.NDamageBlockedVfx", Glue.Get), ("Vfx.NHitSparkVfx", Glue.Get),
        ("Vfx.NCardTrail", Glue.Invoke), ("Vfx.NBlockBrokenVfx", Glue.Invoke), ("Vfx.NPowerRemovedVfx", Glue.Set),
        ("Vfx.Ui.NPowerAppliedBuffVfx", Glue.Invoke), ("Vfx.Ui.NPowerAppliedDebuffVfx", Glue.Invoke),
        ("Vfx.Utilities.NVfxParticleSystem", Bind), ("Vfx.NMapNodeSelectVfx", Glue.Invoke),
    };

    private static readonly (Glue Operation, string Method)[] Dispatch =
    {
        (Glue.Invoke, "InvokeGodotClassMethod"), (Glue.Set, "SetGodotClassPropertyValue"),
        (Glue.Get, "GetGodotClassPropertyValue"), (Glue.Signal, "RaiseGodotClassSignalCallbacks"),
    };

    internal static void Compile(MethodInfo method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters)
            return;
        // RuntimeHelpers.PrepareMethod on .NET 9 Mono validates the handle but
        // doesn't compile it. Request the managed entry point, never invoke it.
        _ = method.MethodHandle.GetFunctionPointer();
    }

    internal static async Task RunAsync(AndroidStartupLoadingScreen screen)
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.NonPublic | BindingFlags.Instance;
        var assembly = typeof(AssetLoadingSession).Assembly;
        var tree = (SceneTree)Engine.GetMainLoop();
        int compiled = 0;
        ulong started = Time.GetTicksUsec(), slice = started;
        // GetFunctionPointer can trigger type initialization on Mono. Stay on
        // the Godot thread, after ModelDb and the main menu have initialized.
        for (int index = 0; index < Nodes.Length; index++)
        {
            var (path, operations) = Nodes[index];
            var type = assembly.GetType("MegaCrit.Sts2.Core.Nodes." + path);
            if (type == null || !typeof(Node).IsAssignableFrom(type))
                continue;
            if (index % 4 == 0)
                screen?.SetStatus("Preparing map and combat...", $"{index + 1}/{Nodes.Length}", 0.3f * index / Nodes.Length);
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
