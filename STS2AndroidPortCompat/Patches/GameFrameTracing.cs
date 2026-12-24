using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace STS2Mobile.Patches;

// Context is a breadcrumb, never a timer. Measure only synchronous methods or
// individual MoveNext calls: the time between two continuations is not work.
internal static class GameFrameTracing
{
    private static Harmony _pending;
    private static bool _listening;
    private static FrameTrace.Scope _draw;
    private static readonly Dictionary<MethodBase, string> Phases = new();

    internal static void Ready(Harmony harmony)
    {
        _pending = harmony;
        Resume();
    }

    private static void BeforeDraw()
    {
        if (!FrameTrace.Active) return;
        FrameTrace.SampleAllocations();
        if (!FrameTrace.DrawUnavailable)
        {
            // Sample what is about to be drawn, not the state when a loading
            // Task completed. Keep the cost of the probes out of godot.draw.
            using var snapshot = FrameTrace.Measure("trace.snapshot");
            var transition = NGame.Instance?.Transition;
            int mask = FrameMask.Read(transition, GodotObject.IsInstanceValid(transition) && transition.InTransition,
                out int progress, out int maskFlags);
            FrameLocation.Read(out string room, out string screen, out string action,
                out int floor, out int round, out int gameFlags, out int act);
#if STS2_TARGET_1130 || STS2_TARGET_1110
            CardSelectionTrace.BeforeDraw(screen, mask);
#endif
            FrameTrace.Draw(Engine.GetProcessFrames(), mask, progress, maskFlags, floor, round, gameFlags, act,
                room, screen, action);
        }
        _draw = FrameTrace.Measure("godot.draw");
    }
    private static void AfterDraw()
    {
        _draw.Dispose();
        _draw = default;
    }

    internal static void Resume()
    {
        bool recording = FrameTrace.Active;
        if (_listening != recording)
        {
            _listening = recording;
            if (recording)
            {
                RenderingServer.FramePreDraw += BeforeDraw;
                RenderingServer.FramePostDraw += AfterDraw;
            }
            else
            {
#if STS2_TARGET_1130 || STS2_TARGET_1110
                CardSelectionTrace.Reset();
#endif
                RenderingServer.FramePreDraw -= BeforeDraw;
                RenderingServer.FramePostDraw -= AfterDraw;
                _draw = default;
            }
        }
        var harmony = _pending;
        if (harmony == null || !recording) return;
        _pending = null;
        using var trace = FrameTrace.Measure("trace.install");
        var game = typeof(NGame).Assembly;
        Observe(typeof(AssetCache), "LoadAsset", "asset.miss", nameof(Asset), [typeof(string)]);
        Observe(typeof(AssetCache), "UnloadAssets", "asset.evict");
        Observe(typeof(AssetCache), "UnloadMissedCacheAssets", "asset.evict_misses");
        Observe(typeof(AssetLoadingSession), "Process", "asset.session");
        Observe(typeof(PreloadManager), "LoadAssetSets", "asset.sets");
        Observe(typeof(NMainMenu), "Create", "menu.create");
        const string screens = "MegaCrit.Sts2.Core.Nodes.Screens.";
        Observe(game.GetType(screens + "MainMenu.NCompendiumSubmenu"), "OnSubmenuOpened", "compendium.open");
        Observe(game.GetType(screens + "CardLibrary.NCardLibraryGrid"), "InitGrid", "card_library.init_grid", parameters: Type.EmptyTypes);
        Observe(game.GetType(screens + "RelicCollection.NRelicCollection"), "LoadRelics", "relic_collection.load");
        Observe(game.GetType(screens + "PotionLab.NPotionLab"), "LoadPotions", "potion_lab.load");
        var bestiary = game.GetType(screens + "Bestiary.NBestiary");
        Observe(bestiary, "CreateEntries", "bestiary.create_entries");
        Observe(bestiary, "SelectMonster", "bestiary.select_monster");
        Observe(game.GetType("MegaCrit.Sts2.Core.Nodes.Combat.NCreature"), "Create", "creature.create");
        Observe(typeof(NSceneContainer), "SetCurrentScene", "scene.attach");
        Observe(typeof(NRun), "Create", "run.create");
        Observe(typeof(RunManager), "GenerateMap", "run.map");
        Observe(game.GetType("MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen"), "Open", "map.open");
        Observe(game.GetType("MegaCrit.Sts2.Core.Nodes.Combat.NCombatUi"), "ShowRewards", "combat.rewards");
        Observe(typeof(RunManager), "EnterMapPointInternal", "run.enter_map_point");
        Observe(typeof(RunManager), "OnEnded", "run.end");
        Observe(typeof(RunManager), "CleanUp", "run.cleanup");
        Observe(typeof(NCombatRoom), "Create", "combat.create");
        Observe(typeof(NCombatRoom), "AddCreature", "combat.add_creature");
        Observe(typeof(NCombatRoom), "SetUpBackground", "combat.background");
        Observe(typeof(CombatRoom), "StartCombat", "combat.start");
        Observe(typeof(CombatManager), "SetUpCombat", "combat.setup");
        Observe(typeof(CombatManager), "SetupPlayerTurn", "combat.player_turn");
        // Keep probes away from CanPlay, UpdateCard and UpdateVisuals: even a
        // passive owner there can disable game or MOD optimizations.
        if (PerformanceGameBuild.IsCompatible(game))
        {
            Observe(game.GetType("MegaCrit.Sts2.Core.Nodes.Combat.NPlayerHand"), "OnCombatStateChanged", "hand.refresh", nameof(BeginQuery));
            Observe(game.GetType("MegaCrit.Sts2.Core.Entities.Players.PlayerCombatState"), "HasEnoughResourcesFor", "combat.resources", nameof(BeginQuery));
            var hook = game.GetType("MegaCrit.Sts2.Core.Hooks.Hook");
            Observe(hook, "ShouldPlay", "combat.should_play", nameof(BeginQuery));
            Observe(hook, "ModifyEnergyCostInCombat", "combat.energy", nameof(BeginQuery));
            Observe(hook, "ModifyKeywordsInCombat", "combat.keywords", nameof(BeginQuery));
        }
        Observe(typeof(CardModel), "OnPlayWrapper", "card.play", nameof(Card));
        Observe(game.GetType("MegaCrit.Sts2.Core.GameActions.ActionExecutor"), "ExecuteActions", "combat.actions");
        Observe(game.GetType("MegaCrit.Sts2.Core.Nodes.Orbs.NOrb"), "UpdateVisuals", "combat.orb");
        Observe(typeof(NRun), "ShowGameOverScreen", "game_over.show");
        var summary = game.GetType("MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen");
        Observe(summary, "_Ready", "game_over.ready");
        Observe(summary, "AddScoreLine", "game_over.score");
        Observe(typeof(RunManager), "ToSave", "save.snapshot");
        Observe(typeof(RunSaveManager), "SaveRun", "save.run", parameters: [typeof(AbstractRoom)]);
        Observe(typeof(ProgressSaveManager), "SaveProgress", "save.progress");
#if STS2_TARGET_1130 || STS2_TARGET_1110
        const string picker = screens + "CardSelection.";
        var grid = game.GetType("MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid");
        Observe(grid, "InitGrid", "cards.grid_init", parameters: Type.EmptyTypes);
        Observe(grid, "UpdateGridNavigation", "cards.grid_navigation");
        Observe(game.GetType(picker + "NDeckCardSelectScreen"), "PreviewSelection", "cards.preview", parameters: Type.EmptyTypes);
        Observe(game.GetType(picker + "NCardRewardSelectionScreen"), "RefreshOptions", "cards.reward_refresh");
        Observe(game.GetType(picker + "NCardRewardSelectionScreen"), "InspectCard", "cards.inspect");
        Observe(game.GetType("MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder"), "Create", "cards.holder_create");
        Observe(typeof(CardModel), "GetDescriptionForPile", "cards.description", nameof(Description),
            [typeof(MegaCrit.Sts2.Core.Entities.Cards.PileType), typeof(MegaCrit.Sts2.Core.Entities.Creatures.Creature)]);
        try { CardSelectionTrace.Install(harmony); }
        catch (Exception error) { PatchHelper.Log($"Card selection probes unavailable: {error.Message}"); }
#endif
        PatchHelper.Log($"Frame trace: {Phases.Count} synchronous game probes installed.");

        void Observe(Type owner, string name, string phase, string prefix = nameof(Begin), Type[] parameters = null)
        {
            if (owner == null) return;
            try
            {
                var method = AccessTools.DeclaredMethod(owner, name, parameters);
                if (method == null || method.ContainsGenericParameters || method.IsAbstract) return;
                // The card entry carries the concrete card. Measure its initial
                // dispatch there; never reflect a boxed state machine per frame.
                if (prefix == nameof(Begin) && method.GetCustomAttribute<AsyncStateMachineAttribute>() is { } state)
                    method = AccessTools.DeclaredMethod(state.StateMachineType, nameof(IAsyncStateMachine.MoveNext));
                if (method == null || method.ContainsGenericParameters) return;
                if (Harmony.GetPatchInfo(method) is { } patches)
                    foreach (var id in patches.Owners) if (id != harmony.Id) return;
                Phases[method] = phase;
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(GameFrameTracing), prefix),
                    finalizer: new HarmonyMethod(typeof(GameFrameTracing), prefix == nameof(BeginQuery) ? nameof(EndQuery) : nameof(End)));
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Frame trace probe unavailable ({phase}): {error.Message}");
            }
        }
    }

    private static void BeginQuery(MethodBase __originalMethod, out (FrameTrace.Scope Trace, long Start) __state)
    {
        __state = default;
        if (FrameTrace.Active && Phases.TryGetValue(__originalMethod, out var phase))
            __state = (FrameTrace.Measure(phase), FrameTrace.ThreadBytes());
    }

    private static void EndQuery((FrameTrace.Scope Trace, long Start) __state)
    {
        // Allocations include nested work, unlike exclusive_ns. Only format a
        // detail for a large burst, not for each ordinary cost/keyword check.
        long bytes = __state.Start == 0 ? 0 : FrameTrace.ThreadBytes() - __state.Start;
        __state.Trace.Finish(bytes >= 65536 ? $"inclusive_bytes={bytes}" : null);
    }

    private static void Begin(MethodBase __originalMethod, out FrameTrace.Scope __state)
    {
        __state = default;
        if (!FrameTrace.Active || !Phases.TryGetValue(__originalMethod, out string phase)) return;
        if (phase is "run.end" or "game_over.show" or "game_over.ready" or "menu.create" or "map.open" or "combat.rewards"
            or "compendium.open" or "card_library.init_grid" or "relic_collection.load" or "potion_lab.load" or "bestiary.select_monster")
            FrameTrace.Context(phase);
        __state = FrameTrace.Measure(phase);
    }

    private static void Asset(string __0, out FrameTrace.Scope __state) =>
        __state = FrameTrace.Measure("asset.miss", __0?.StartsWith("res://", StringComparison.Ordinal) == true ? __0 : null);

    private static void Card(CardModel __instance, out FrameTrace.Scope __state) =>
        __state = FrameTrace.Active ? FrameTrace.Measure("card.play", __instance.GetType().Name) : default;

#if STS2_TARGET_1130 || STS2_TARGET_1110
    private static void Description(out FrameTrace.Scope __state) =>
        __state = CardSelectionTrace.Painting ? FrameTrace.Measure("cards.description") : default;
#endif

    private static void End(FrameTrace.Scope __state) => __state.Dispose();
}
