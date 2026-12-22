using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Unlocks;

namespace STS2Mobile.Patches;

// Each RemoveAll predicate rebuilds Epoch.Cards for *every* candidate.
// Keep the game's unlock branches and source list; share only a single predicate's input.
internal static class EpochFilterPatches
{
    internal static bool TryInstall(Harmony harmony)
    {
        if (!PerformanceGameBuild.IsCompatible(typeof(CardPoolModel).Assembly) || HasConflict()) return false;
        Type[] pools = { typeof(IroncladCardPool), typeof(SilentCardPool), typeof(RegentCardPool),
            typeof(NecrobinderCardPool), typeof(DefectCardPool) };
        var filters = pools.Select(t => AccessTools.DeclaredMethod(t, "FilterThroughEpochs")).ToArray();
        if (filters.Any(m => m == null || Harmony.GetPatchInfo(m)?.Owners.Count > 0)) return false;
        var patch = new HarmonyMethod(typeof(EpochFilterPatches), nameof(ReuseEpochCards));
        foreach (var filter in filters) harmony.Patch(filter, transpiler: patch);
        return true;
    }

    private static bool HasConflict()
    {
        // Include closed generic ModelDb lookups and compiler-generated predicates.
        // GetAllPatchedMethods also returns previously unpatched keys.
        foreach (var method in Harmony.GetAllPatchedMethods())
        {
            var type = method.DeclaringType;
            bool dependency = type == typeof(ModelDb) && (method.Name == "Card" || method.Name.StartsWith("Get", StringComparison.Ordinal)) ||
                type == typeof(Dictionary<ModelId, AbstractModel>) && method.Name == "get_Item" ||
                type == typeof(ModelId) || type == typeof(StringHelper) || type == typeof(CardPoolModel) ||
                type == typeof(AbstractModel) && method.Name == "get_Id" ||
                type == typeof(UnlockState) && method.Name == nameof(UnlockState.IsEpochRevealed) ||
                type == typeof(List<CardModel>) && method.Name == nameof(List<CardModel>.RemoveAll) ||
                type == typeof(Enumerable) && method.Name == nameof(Enumerable.Any) ||
                typeof(EpochModel).IsAssignableFrom(type) || method.Name.StartsWith("<FilterThroughEpochs>", StringComparison.Ordinal);
            if (dependency && Harmony.GetPatchInfo(method)?.Owners.Count > 0) return true;
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> ReuseEpochCards(IEnumerable<CodeInstruction> instructions,
        MethodBase original, ILGenerator generator)
    {
        // A later owner rebuilding this filter must receive the original predicate body.
        if (Harmony.GetPatchInfo(original)?.Owners.Count > 0) return instructions;
        var code = instructions.ToList();
        var allowed = generator.DeclareLocal(typeof(bool?));
        var remove = AccessTools.DeclaredMethod(typeof(List<CardModel>), nameof(List<CardModel>.RemoveAll));
        int count = 0;
        for (int i = code.Count - 1; i >= 0; --i)
        {
            if (code[i].operand is not MethodInfo check || check.DeclaringType != typeof(UnlockState) ||
                check.Name != nameof(UnlockState.IsEpochRevealed)) continue;
            if (check.GetGenericArguments() is not [var epoch] || i + 13 >= code.Count)
                throw new InvalidOperationException("Unrecognized epoch check.");
            var getter = AccessTools.DeclaredPropertyGetter(epoch, "Cards");
            // The 0.106.1 reference stores !IsEpochRevealed in a local before
            // branching. Both forms end in the same cached predicate and RemoveAll.
            int branch = i + 1, predicate = i + 3;
            if (code[branch].LoadsConstant(0) && code[i + 2].opcode == OpCodes.Ceq &&
                code[i + 3].IsStloc() && code[i + 4].IsLdloc() && code[i + 5].opcode == OpCodes.Brfalse_S &&
                code[i + 6].opcode == OpCodes.Nop)
            {
                branch = i + 5;
                predicate = i + 8;
            }
            else if (code[branch].opcode != OpCodes.Brtrue_S)
                throw new InvalidOperationException("Unrecognized epoch branch.");
            if (getter?.ReturnType != typeof(List<CardModel>) || !getter.IsStatic || predicate + 10 >= code.Count ||
                !code[predicate - 1].IsLdloc() || code[predicate].opcode != OpCodes.Ldsfld ||
                !code[predicate + 9].Calls(remove) || code[predicate + 10].opcode != OpCodes.Pop)
                throw new InvalidOperationException("Unrecognized epoch removal branch.");

            // Stack: the original List<CardModel>, after the IsEpochRevealed branch.
            var stock = generator.DefineLabel();
            code[predicate].labels.Add(stock);
            code.InsertRange(predicate, new CodeInstruction[] {
                new(OpCodes.Dup), new(OpCodes.Ldloca, allowed),
                CodeInstruction.Call(typeof(EpochFilterPatches), nameof(CanReuse)),
                new(OpCodes.Brfalse_S, stock), new(OpCodes.Call, getter),
                CodeInstruction.Call(typeof(EpochFilterPatches), nameof(RemoveLocked)),
                new(OpCodes.Br_S, code[branch].operand)
            });
            ++count;
        }
        if (count != 3) throw new InvalidOperationException("Unrecognized epoch filter.");
        return code;
    }

    private static bool CanReuse(List<CardModel> cards, ref bool? allowed)
    {
        // No predicate invocation (and hence no lookup) on an empty or exhausted pool.
        if (cards.Count == 0) return false;
        return allowed ??= RunManager.Instance.NetService?.GetType() == typeof(NetSingleplayerGameService) &&
            !HasConflict() && cards.TrueForAll(static card => card?.GetType().Assembly == typeof(CardModel).Assembly);
    }

    private static void RemoveLocked(List<CardModel> cards, List<CardModel> locked)
    {
        cards.RemoveAll(card => {
            foreach (var entry in locked)
                if (entry.Id == card.Id) return true;
            return false;
        });
    }
}
