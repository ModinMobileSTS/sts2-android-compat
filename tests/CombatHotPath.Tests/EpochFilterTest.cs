using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using MegaCrit.Sts2.Core.Unlocks;
using STS2Mobile.Patches;

namespace CombatHotPathTests;

internal static class EpochFilterTest
{
    private static int _reads;
    private static void ObserveCards() => ++_reads;

    // Through 0.111 the player constructor reads optional character statistics.
    // Exercise its no-profile branch without initializing Steam or touching disk.
    private static bool NoProfile() => false;

    internal static void Run(Harmony harmony)
    {
        (CardPoolModel Pool, CharacterModel Hero)[] classes = {
            (new IroncladCardPool(), new Ironclad()), (new SilentCardPool(), new Silent()),
            (new RegentCardPool(), new Regent()), (new NecrobinderCardPool(), new Necrobinder()),
            (new DefectCardPool(), new Defect())
        };
        // Only register the models used by these real pools and RunState.CreateForTest.
        var content = (Dictionary<ModelId, AbstractModel>)AccessTools.Field(typeof(ModelDb), "_contentById").GetValue(null);
        var added = new List<ModelId>();
        void Register(Type type)
        {
            var id = ModelDb.GetId(type);
            if (content.ContainsKey(id)) return;
            content.Add(id, (AbstractModel)Activator.CreateInstance(type));
            added.Add(id);
        }
        var encounters = AccessTools.Field(typeof(ModelDb), "_allEncounters");
        var badges = AccessTools.Field(typeof(ModelDb), "_badges");
        var net = AccessTools.Field(typeof(RunManager), "<NetService>k__BackingField");
        var previousEncounters = encounters.GetValue(null);
        var previousBadges = badges?.GetValue(null);
        var previousNet = RunManager.Instance.NetService;
        var mod = new Harmony("sts2.epoch-observer");
        try
        {
            encounters.SetValue(null, Array.Empty<EncounterModel>());
            badges?.SetValue(null, Activator.CreateInstance(badges.FieldType));
            // Its constructor queries the native Godot platform; only identity is used here.
            net.SetValue(RunManager.Instance, RuntimeHelpers.GetUninitializedObject(typeof(NetSingleplayerGameService)));
            var game = typeof(ModelDb).Assembly;
            if (PerformanceGameBuild.Series(game) < 113)
                harmony.Patch(AccessTools.PropertyGetter(game.GetType("MegaCrit.Sts2.Core.Saves.SaveManager"), "Instance"),
                    prefix: new HarmonyMethod(typeof(EpochFilterTest), nameof(NoProfile)));
            Register(game.GetType("MegaCrit.Sts2.Core.Models.MultiplayerScalingModel") ??
                game.GetType("MegaCrit.Sts2.Core.Models.Singleton.MultiplayerScalingModel", throwOnError: true));
            var comparisons = new List<Action>();
            foreach (var (pool, hero) in classes)
            {
                var generate = AccessTools.DeclaredMethod(pool.GetType(), "GenerateAllCards");
                foreach (var (_, operand) in PatchProcessor.ReadMethodBody(generate))
                    if (operand is MethodInfo m && m.DeclaringType == typeof(ModelDb) && m.Name == "Card") Register(m.ReturnType);
                var filter = AccessTools.DeclaredMethod(pool.GetType(), "FilterThroughEpochs");
                var epochs = PatchProcessor.ReadMethodBody(filter).Select(i => i.Value).OfType<MethodInfo>()
                    .Where(m => m.Name == nameof(UnlockState.IsEpochRevealed))
                    .Select(m => EpochModel.GetId(m.GetGenericArguments().Single())).ToArray();
                for (int mask = 0; mask < 8; ++mask)
                {
                    var state = new UnlockState(epochs.Where((_, i) => (mask & (1 << i)) != 0), [], 0);
                    var expected = Draw(pool, hero, state);
                    comparisons.Add(() => {
                        var actual = Draw(pool, hero, state);
                        if (!actual.Candidates.SequenceEqual(expected.Candidates, ReferenceEqualityComparer.Instance) ||
                            !actual.Rewards.SequenceEqual(expected.Rewards) || !Equals(actual.Rng, expected.Rng))
                            throw new InvalidOperationException($"Changed {pool.Id} candidates, rewards or RNG: {state.EpochUnlockCount()} unlocks.");
                    });
                }
            }
            var cards = AccessTools.DeclaredPropertyGetter(typeof(Ironclad2Epoch), nameof(Ironclad2Epoch.Cards));
            var observer = new HarmonyMethod(typeof(EpochFilterTest), nameof(ObserveCards));
            mod.Patch(cards, postfix: observer);
            if (EpochFilterPatches.TryInstall(harmony)) throw new InvalidOperationException("Ignored existing epoch getter owner.");
            mod.UnpatchAll(mod.Id);
            var before = classes.Select(c => Measure(c.Pool)).ToArray();
            if (!EpochFilterPatches.TryInstall(harmony)) throw new InvalidOperationException("Stock epoch filters not installed.");
            foreach (var compare in comparisons) compare();
            long after = 0;
            for (int i = 0; i < classes.Length; ++i)
            {
                long bytes = Measure(classes[i].Pool);
                if (bytes >= before[i]) throw new InvalidOperationException($"{classes[i].Pool.Id} still allocates per candidate.");
                after += bytes;
            }

            var ironclad = classes[0].Pool;
            var apply = AccessTools.DeclaredMethod(ironclad.GetType(), "FilterThroughEpochs")
                .CreateDelegate<Func<UnlockState, IEnumerable<CardModel>, IEnumerable<CardModel>>>(ironclad);
            var clone = Ironclad2Epoch.Cards[0].ToMutable();
            var missing = Ironclad5Epoch.Cards[0];
            content.Remove(missing.Id);
            try
            {
                if (apply(UnlockState.none, [clone, clone]).Any()) throw new InvalidOperationException("Expected both matching IDs removed.");
                if (!ReferenceEquals(apply(UnlockState.all, [clone]).Single(), clone)) throw new InvalidOperationException("Revealed clone was removed.");
                try
                {
                    apply(UnlockState.none, [missing]).ToArray();
                    throw new InvalidOperationException("A previous draw concealed a missing model.");
                }
                catch (KeyNotFoundException) { }
            }
            finally { content.Add(missing.Id, missing); }

            mod.Patch(cards, postfix: observer);
            _reads = 0;
            ironclad.GetUnlockedCards(UnlockState.none, CardMultiplayerConstraint.SingleplayerOnly).Count();
            if (_reads != ironclad.AllCards.Count()) throw new InvalidOperationException("Late MOD missed per-candidate calls.");
            Console.WriteLine($"PASS: five pools, all unlock masks, seeded rewards, RNG, exhausted pool and MOD fallback. Locked filters: {before.Sum()} -> {after} bytes.");
        }
        finally
        {
            mod.UnpatchAll(mod.Id);
            net.SetValue(RunManager.Instance, previousNet);
            badges?.SetValue(null, previousBadges);
            encounters.SetValue(null, previousEncounters);
            foreach (var id in added) content.Remove(id);
        }
    }

    private static (CardModel[] Candidates, ModelId[] Rewards, object Rng) Draw(CardPoolModel pool, CharacterModel hero, UnlockState state)
    {
        var player = (Player)typeof(Player).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([hero, 1UL, 60, 60, 3, 0, 3, 0, new RelicGrabBag(), state, null, null, null, null, null]);
        RunState.CreateForTest(players: [player], acts: [], seed: "EPOCH");
        // Uniform odds exercise the real factory without invoking the encounter logger's Godot OS calls.
        var options = CardCreationOptions.ForNonCombatWithUniformOdds([pool]);
        var candidates = options.GetPossibleCards(player).ToArray();
        var rewards = CardFactory.CreateForReward(player, 3, options).Select(r => r.Card.Id).ToArray();
        var rng = player.PlayerRng.Rewards;
        // Before SerializableRng the game saved a seed and a draw counter.
        object snapshot = rng.GetType().GetMethod("ToSerializable", Type.EmptyTypes)?.Invoke(rng, null) ??
            (rng.GetType().GetProperty("Seed").GetValue(rng), rng.GetType().GetProperty("Counter").GetValue(rng));
        return (candidates, rewards, snapshot);
    }

    private static long Measure(CardPoolModel pool)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        pool.GetUnlockedCards(UnlockState.none, CardMultiplayerConstraint.SingleplayerOnly).Count();
        return GC.GetAllocatedBytesForCurrentThread() - start;
    }
}
