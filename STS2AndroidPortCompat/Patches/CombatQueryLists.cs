using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace STS2Mobile.Patches;

// Only fuse the last two LINQ calls. In particular Players must still read
// PlayerCreatures, and ActiveHolders must still read Holders on every access.
internal static class CombatQueryLists
{
    [ThreadStatic] private static MethodInfo _target;

    internal static void Install(Harmony harmony)
    {
        var state = typeof(CombatState);
        if (!PerformanceGameBuild.IsCompatible(state.Assembly)) return;
        Patch(state, nameof(CombatState.Creatures));
        Patch(state, nameof(CombatState.PlayerCreatures));
        Patch(state, nameof(CombatState.Players));
        Patch(typeof(NPlayerHand), nameof(NPlayerHand.ActiveHolders));

        void Patch(Type owner, string name)
        {
            var getter = AccessTools.DeclaredPropertyGetter(owner, name);
            if (getter == null || Harmony.GetPatchInfo(getter)?.Owners.Count > 0) return;
            try
            {
                _target = getter;
                harmony.Patch(getter, transpiler: new HarmonyMethod(typeof(CombatQueryLists), nameof(Materialize)));
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Skipping {owner.Name}.{name} snapshot: {error.Message}");
            }
            finally { _target = null; }
        }
    }

    private static IEnumerable<CodeInstruction> Materialize(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        if (!Equals(original, _target)) return instructions;
        var code = instructions.ToList();
        if (code.Count < 3 || code[^1].opcode != OpCodes.Ret || code[^2].labels.Count != 0 ||
            code[^2].blocks.Count != 0 || code[^3].blocks.Count != 0) return code;
        if (Fuse<Creature, IEnumerable<Creature>, Creature>(Enumerable.Concat, Combine) ||
            Fuse<Creature, Func<Creature, bool>, Creature>(Enumerable.Where, Filter) ||
            Fuse<Creature, Func<Creature, Player>, Player>(Enumerable.Select, Project) ||
            Fuse<NHandCardHolder, Func<NHandCardHolder, bool>, NHandCardHolder>(Enumerable.Where, Filter))
            code.RemoveAt(code.Count - 2);
        return code;

        bool Fuse<T, TArg, TResult>(Func<IEnumerable<T>, TArg, IEnumerable<TResult>> query,
            Func<IEnumerable<T>, TArg, List<TResult>> materialize)
        {
            Func<IEnumerable<TResult>, List<TResult>> toList = Enumerable.ToList;
            if (!code[^3].Calls(query.Method) || !code[^2].Calls(toList.Method)) return false;
            code[^3].operand = materialize.Method;
            return true;
        }
    }

    private static List<Creature> Combine(IEnumerable<Creature> allies, IEnumerable<Creature> enemies)
    {
        if (allies?.GetType() != typeof(List<Creature>) || enemies?.GetType() != typeof(List<Creature>))
            return allies.Concat(enemies).ToList();
        var result = new List<Creature>(((List<Creature>)allies).Count + ((List<Creature>)enemies).Count);
        result.AddRange(allies);
        result.AddRange(enemies);
        return result;
    }

    // Match ListWhereIterator/Select's span traversal, including the game's
    // own visibility and player predicates. A MOD can supply an
    // arbitrary sequence instead, or keep the input or result of any getter.
    private static List<T> Filter<T>(IEnumerable<T> source, Func<T, bool> predicate)
    {
        if (source?.GetType() != typeof(List<T>)) return source.Where(predicate).ToList();
        var items = CollectionsMarshal.AsSpan((List<T>)source);
        var result = new List<T>(items.Length);
        foreach (var item in items)
            if (predicate(item)) result.Add(item);
        return result;
    }

    private static List<Player> Project(IEnumerable<Creature> source, Func<Creature, Player> selector)
    {
        if (source?.GetType() != typeof(List<Creature>)) return source.Select(selector).ToList();
        var items = CollectionsMarshal.AsSpan((List<Creature>)source);
        var result = new List<Player>(items.Length);
        foreach (var item in items) result.Add(selector(item));
        return result;
    }
}
