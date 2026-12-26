#if STS2_TARGET_1130 || NATIVE_GODOT
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace STS2Mobile.Patches;

internal static class PowerIntentCpu
{
    // The stock refresh asks for one hit's damage from animation, texture and
    // label, in that order. Never retain a model, a localized label or a result
    // between refreshes. Identity guards live only on the synchronous UI path.
    [ThreadStatic] private static Refresh _current;
    private static bool _compatible;

    private struct Refresh
    {
        internal AttackIntent Intent;
        internal Creature Owner;
        internal IEnumerable<Creature> Targets;
        internal CombatState Combat;
        internal object Move, PlayerState;
        internal string Language;
        internal int Round, Side, Difficulty;
        internal int? Damage;
        internal bool Calculating;
    }

    internal static void Apply(Harmony harmony)
    {
        // Only the audited UpdateVisuals / GetSingleDamage / tracker contract.
        var game = typeof(NIntent).Assembly;
        bool compatible = PerformanceGameBuild.Series(game) == 115;
        if (!PowerOptimizationPolicy.EnabledForBuild(compatible)) return;
        var hooks = game.GetType("MegaCrit.Sts2.Core.Hooks.Hook");
        if (hooks == null) return;
        var modify = AccessTools.DeclaredMethod(hooks, "ModifyDamage");
        if (modify?.ReturnType != typeof(decimal) || !modify.IsStatic || Harmony.GetPatchInfo(modify)?.Owners.Count > 0) return;
        Install(harmony, compatible);
    }

    private static void Install(Harmony harmony, bool compatible)
    {
        if (!PowerOptimizationPolicy.EnabledForBuild(compatible)) return;
        try
        {
            var refresh = AccessTools.DeclaredMethod(typeof(NIntent), "UpdateVisuals", Type.EmptyTypes);
            var damage = AccessTools.DeclaredMethod(typeof(AttackIntent), "GetSingleDamage", [typeof(IEnumerable<Creature>), typeof(Creature)]);
            var change = AccessTools.DeclaredMethod(typeof(CombatStateTracker), "NotifyCombatStateChanged", [typeof(string)]);
            var room = AccessTools.DeclaredMethod(typeof(CombatStateTracker), "SetState", [typeof(CombatState)]);
            if (!Eligible(refresh, typeof(void)) || !Eligible(damage, typeof(int)) ||
                !Eligible(change, typeof(void)) || !Eligible(room, typeof(void)) ||
                AccessTools.DeclaredField(typeof(NIntent), "_intent")?.FieldType != typeof(AbstractIntent) ||
                AccessTools.DeclaredField(typeof(NIntent), "_targets")?.FieldType != typeof(IEnumerable<Creature>) ||
                AccessTools.DeclaredField(typeof(NIntent), "_owner")?.FieldType != typeof(Creature)) return;

            // Invalidate on notification, not the deferred CombatStateChanged
            // event. Install the only scope opener last so a failure stays inert.
            var clear = new HarmonyMethod(typeof(PowerIntentCpu), nameof(Clear));
            harmony.Patch(change, prefix: clear);
            harmony.Patch(room, prefix: clear);
            harmony.Patch(damage, prefix: new HarmonyMethod(typeof(PowerIntentCpu), nameof(Query)),
                postfix: new HarmonyMethod(typeof(PowerIntentCpu), nameof(Record)));
            harmony.Patch(refresh, prefix: new HarmonyMethod(typeof(PowerIntentCpu), nameof(Begin)), finalizer: clear);
            _compatible = compatible;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Intent damage reuse unavailable: {exception.Message}");
        }
    }

    private static bool Eligible(MethodInfo method, Type result) => method?.ReturnType == result &&
        !method.IsStatic && method.GetMethodBody() != null && Harmony.GetPatchInfo(method)?.Owners.Count is not > 0;

    private static void Clear() => _current = default;

    private static void Begin(NIntent __instance, AbstractIntent ____intent, IEnumerable<Creature> ____targets, Creature ____owner)
    {
        // A nested refresh supersedes its caller. Never restore a stale outer hit.
        Clear();
        if (__instance.GetType() != typeof(NIntent) || ____intent is not AttackIntent attack ||
            !PowerOptimizationPolicy.StockForBuild(_compatible) || ____owner?.CombatState is not CombatState combat ||
            combat.RunState.Players.Count != 1 || combat.RunState.Players[0].PlayerCombatState is not { } player ||
            ____owner.Monster?.NextMove is not { } move || LocManager.Instance?.Language is not { } language) return;
        var type = attack.GetType();
        // Only the int constructors' captured constants. Never elide an arbitrary
        // damage delegate. Multi-hit repeat calculations still run at every call.
        if ((type != typeof(SingleAttackIntent) && type != typeof(MultiAttackIntent)) ||
            attack.DamageCalc?.Target?.GetType().DeclaringType != type) return;
        _current = new Refresh
        {
            Intent = attack, Owner = ____owner, Targets = ____targets, Combat = combat, Move = move,
            PlayerState = player, Language = language, Round = combat.RoundNumber, Side = (int)combat.CurrentSide,
            Difficulty = combat.RunState.AscensionLevel
        };
    }

    private static bool Query(AttackIntent __instance, IEnumerable<Creature> __0, Creature __1, ref int __result)
    {
        ref var scope = ref _current;
        if (scope.Intent == null) return true;
        var combat = scope.Combat;
        if (scope.Calculating || !ReferenceEquals(__instance, scope.Intent) || !ReferenceEquals(__0, scope.Targets) ||
            !ReferenceEquals(__1, scope.Owner) || !ReferenceEquals(__1.CombatState, combat) ||
            !ReferenceEquals(__1.Monster?.NextMove, scope.Move) || combat.RoundNumber != scope.Round ||
            (int)combat.CurrentSide != scope.Side || combat.RunState.AscensionLevel != scope.Difficulty ||
            combat.RunState.Players.Count != 1 || !ReferenceEquals(combat.RunState.Players[0].PlayerCombatState, scope.PlayerState) ||
            LocManager.Instance?.Language != scope.Language || !PowerOptimizationPolicy.StockForBuild(_compatible))
        {
            Clear();
            return true;
        }
        if (scope.Damage is not int hit)
        {
            scope.Calculating = true;
            return true;
        }
        __result = hit;
        return false;
    }

    private static void Record(int __result)
    {
        // A tracker notification during the original query also cancels publication.
        if (!_current.Calculating) return;
        _current.Damage = __result;
        _current.Calculating = false;
    }
}
#endif
