using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;
using STS2Mobile.Patches;

namespace CombatHotPathTests;

internal static class CombatQueriesTest
{
    private static IReadOnlyList<NHandCardHolder> _holders;
    private static NHandCardHolder _hidden;
    private static int _visits, _sizing, _streams;
    private static AbstractModel _extra;

    private static bool SupplyHand(ref IReadOnlyList<NHandCardHolder> __result)
    {
        __result = _holders;
        return false;
    }

    private static bool Visible(NHandCardHolder __0, ref bool __result)
    {
        ++_visits;
        __result = !ReferenceEquals(_hidden, __0);
        return false;
    }

    private static void RosterRead() => ++_sizing;

    private static void Wrap(ref IEnumerable<AbstractModel> __result)
    {
        ++_streams;
        __result = Append(__result);
    }

    private static IEnumerable<AbstractModel> Append(IEnumerable<AbstractModel> source)
    {
        foreach (var item in source) yield return item;
        yield return _extra;
    }

    private static T Identity<T>() where T : class
    {
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    internal static void Run()
    {
        var mod = new Harmony("test.combat.queries.mod");
        var compat = new Harmony("test.combat.queries.optimized");
        try
        {
            var first = Identity<Player>();
            var second = Identity<Player>();
            var modifier = Identity<AllStar>();
            var combat = new CombatState(modifiers: [modifier]);
            var a = new Creature(first, 1, 1);
            var b = new Creature(second, 1, 1);
            var allies = (List<Creature>)combat.Allies;
            var enemies = (List<Creature>)combat.Enemies;
            allies.Add(a);
            enemies.Add(new Creature((Player)null, 1, 1));
            enemies.Add(b);
            var players = AccessTools.DeclaredPropertyGetter(typeof(CombatState), nameof(CombatState.Players));
            var readPlayers = players.CreateDelegate<Func<IReadOnlyList<Player>>>(combat);

            // Exercise the actual hand getter and its original predicate call sites
            // without invoking a native Godot method on the desktop CLR.
            var hand = Identity<NPlayerHand>();
            var visible = Identity<NHandCardHolder>();
            var hidden = Identity<NHandCardHolder>();
            var input = new List<NHandCardHolder> { visible, hidden, visible };
            _holders = input;
            _hidden = hidden;
            var active = AccessTools.DeclaredPropertyGetter(typeof(NPlayerHand), nameof(NPlayerHand.ActiveHolders));
            var readHand = active.CreateDelegate<Func<IReadOnlyList<NHandCardHolder>>>(hand);
            var predicate = PatchProcessor.GetOriginalInstructions(active).Single(i => i.opcode == OpCodes.Ldftn);
            mod.Patch(AccessTools.DeclaredPropertyGetter(typeof(NPlayerHand), "Holders"),
                prefix: new HarmonyMethod(typeof(CombatQueriesTest), nameof(SupplyHand)));
            mod.Patch((MethodInfo)predicate.operand, prefix: new HarmonyMethod(typeof(CombatQueriesTest), nameof(Visible)));
            long rosterBefore = Measure(readPlayers), handBefore = Measure(readHand);
            CombatQueryLists.Install(compat);
            long rosterAfter = Measure(readPlayers), handAfter = Measure(readHand);
            if (rosterAfter >= rosterBefore || handAfter >= handBefore)
                throw new Exception($"Snapshot allocation did not shrink: players {rosterBefore}->{rosterAfter}, hand {handBefore}->{handAfter}");

            _visits = 0;
            var before = readHand();
            _hidden = visible;
            _holders = input.AsReadOnly();
            var after = readHand();
            if (_visits != 6 || input.Count != 3 || before.Count != 2 || before[0] != visible || before[1] != visible ||
                after.Count != 1 || after[0] != hidden)
                throw new Exception("MOD visibility, duplicate holders or private hand snapshots changed");
            var oldPlayers = readPlayers();
            var oldCreatures = combat.Creatures;
            enemies.RemoveAt(0);
            allies.Clear();
            enemies.Add(a);
            var newPlayers = readPlayers();
            if (oldCreatures.Count != 3 || oldCreatures[0] != a || oldCreatures[2] != b ||
                !oldPlayers.SequenceEqual([first, second]) || !newPlayers.SequenceEqual([second, first]))
                throw new Exception("Roster snapshots did not preserve player filtering and live side order");

            // Both factories are wrapped, but neither MOD replaces MoveNext.
            // The second wrapper runs only when the run reaches its child combat.
            var run = Identity<RunState>();
            AccessTools.DeclaredField(typeof(RunState), "_players").SetValue(run, new List<Player> { first });
            _extra = Identity<AllStar>();
            var wrap = new HarmonyMethod(typeof(CombatQueriesTest), nameof(Wrap));
            var factory = AccessTools.DeclaredMethod(typeof(CombatState), nameof(CombatState.IterateHookListeners));
            mod.Patch(factory, postfix: wrap);
            mod.Patch(AccessTools.DeclaredMethod(typeof(RunState), nameof(RunState.IterateHookListeners)), postfix: wrap);
            mod.Patch(players, postfix: new HarmonyMethod(typeof(CombatQueriesTest), nameof(RosterRead)));
            if (CombatListenerSnapshots.TryInstall(compat, false)) throw new Exception("Disabled optimizations changed a wrapped factory");
            IEnumerable<AbstractModel> Dispatch() => run.IterateHookListeners(combat);
            long stock = Measure(Dispatch);
            if (!CombatListenerSnapshots.TryInstall(compat, true)) throw new Exception("Postfix wrapper prevented private buffer reuse");
            long combatOnly = Measure(Dispatch);
            CombatListenerSnapshots.InstallRun(compat);
            long both = Measure(Dispatch);
            if (combatOnly >= stock || both >= combatOnly)
                throw new Exception($"Wrapped combat and run allocations: {stock}->{combatOnly}->{both}");
            _sizing = _streams = 0;
            using var suspended = Dispatch().GetEnumerator();
            if (_streams != 1 || _sizing != 0 || !suspended.MoveNext() || suspended.Current != modifier ||
                !Dispatch().SequenceEqual([modifier, _extra, _extra]) || !suspended.MoveNext() || suspended.Current != _extra ||
                !suspended.MoveNext() || suspended.Current != _extra || suspended.MoveNext() || _streams != 4 || _sizing != 2)
                throw new Exception("Wrapped streams changed lazy sizing, listener order, multiplicity or reentrancy");
            Console.WriteLine($"PASS: live hand/roster and wrapped listeners. 512 calls (bytes): hand {handBefore}->{handAfter}, roster {rosterBefore}->{rosterAfter}, wrapped run+combat {stock}->{combatOnly}->{both}.");
        }
        finally
        {
            compat.UnpatchAll(compat.Id);
            mod.UnpatchAll(mod.Id);
            _holders = null;
            _hidden = null;
            _extra = null;
        }
    }

    private static long Measure<T>(Func<IEnumerable<T>> read)
    {
        _ = read().Count();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 512; ++i) _ = read().Count();
        return GC.GetAllocatedBytesForCurrentThread() - start;
    }
}
