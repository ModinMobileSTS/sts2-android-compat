using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Combat
{
    public sealed class CombatState
    {
        public int RoundNumber, CurrentSide;
        public readonly IntentRun RunState = new();
    }

    public sealed class IntentRun
    {
        public int AscensionLevel;
        public List<IntentPlayer> Players { get; } = [new()];
    }

    public sealed class IntentPlayer { public object PlayerCombatState = new(); }

    public sealed class CombatStateTracker
    {
        public CombatState Room;
        public string Pending;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void SetState(CombatState state) => Room = state;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void NotifyCombatStateChanged(string caller) => Pending = caller;
    }
}

namespace MegaCrit.Sts2.Core.Entities.Creatures
{
    public sealed class Creature
    {
        public CombatState CombatState = new();
        public readonly IntentEnemy Monster = new();
        public int Strength;
    }

    public sealed class IntentEnemy { public object NextMove = new(); }
}

namespace MegaCrit.Sts2.Core.MonsterMoves.Intents
{
    public abstract class AbstractIntent { }
    public abstract class AttackIntent : AbstractIntent
    {
        public Func<decimal> DamageCalc { get; protected set; }
        public int Queries;
        public Action DuringQuery;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public int GetSingleDamage(IEnumerable<Creature> targets, Creature owner)
        {
            Queries++;
            int damage = (int)DamageCalc() + owner.Strength;
            DuringQuery?.Invoke();
            return damage;
        }
    }

    public sealed class SingleAttackIntent : AttackIntent
    {
        public SingleAttackIntent(int damage) => DamageCalc = () => damage;
        public SingleAttackIntent(Func<decimal> damage) => DamageCalc = damage;
    }

    public sealed class MultiAttackIntent : AttackIntent
    {
        public MultiAttackIntent(int damage) => DamageCalc = () => damage;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Combat
{
    public sealed class NIntent(AbstractIntent intent, Creature owner)
    {
        private readonly AbstractIntent _intent = intent;
        private readonly Creature _owner = owner;
        private readonly IEnumerable<Creature> _targets = new List<Creature>();
        public int Animation, Texture, Label;
        public Action Between;
        public int ReadOutsideRefresh() => ((AttackIntent)_intent).GetSingleDamage(_targets, _owner);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void UpdateVisuals()
        {
            var attack = (AttackIntent)_intent;
            Animation = attack.GetSingleDamage(_targets, _owner);
            Between?.Invoke();
            Texture = attack.GetSingleDamage(_targets, _owner);
            Label = attack.GetSingleDamage(_targets, _owner);
        }
    }
}

public partial class Main
{
    private static void CheckPowerIntentCpu(Harmony harmony)
    {
        var refresh = AccessTools.DeclaredMethod(typeof(NIntent), "UpdateVisuals");
        PowerIntentCpu.Apply(harmony);
        Require(Harmony.GetPatchInfo(refresh)?.Owners.Count is not > 0, "Intent patch accepted an unknown game MVID");
        AccessTools.DeclaredMethod(typeof(PowerIntentCpu), "Install").Invoke(null, [harmony, true]);
        var tracker = new CombatStateTracker();
        var owner = new Creature();
        var attack = new SingleAttackIntent(7);
        var node = new NIntent(attack, owner);
        int expected = ExpectPowerSaving ? 1 : 3;
        node.UpdateVisuals();
        Require(attack.Queries == expected && node.Animation == 7 && node.Texture == 7 && node.Label == 7,
            "Intent consumers must agree without skipping the original when disabled");
        owner.Strength = 4;
        node.UpdateVisuals();
        Require(attack.Queries == expected * 2 && node.Label == 11, "Damage escaped one synchronous refresh");
        var multi = new MultiAttackIntent(3);
        new NIntent(multi, owner).UpdateVisuals();
        Require(multi.Queries == expected, "Multi-hit intent did not reuse its single-hit query");
        int changing = 0;
        var dynamicNode = new NIntent(new SingleAttackIntent(() => ++changing), owner);
        dynamicNode.UpdateVisuals();
        Require(dynamicNode.Animation == 5 && dynamicNode.Texture == 6 && dynamicNode.Label == 7,
            "Dynamic damage callback was elided");

        void Change(Action invalidate, string reason)
        {
            int first = 7 + owner.Strength;
            node.Between = () => { owner.Strength++; invalidate(); };
            node.UpdateVisuals();
            Require(node.Animation == first && node.Texture == first + 1 && node.Label == first + 1,
                "Reused stale intent after " + reason);
        }

        try
        {
            Change(() => tracker.NotifyCombatStateChanged("OnPowerIncreased"), "power change");
            Change(() => tracker.NotifyCombatStateChanged("OnCardValueChanged"), "card change");
            Change(() => owner.CombatState.RunState.Players[0].PlayerCombatState = new(), "player change");
            Change(() => owner.CombatState.RoundNumber++, "round");
            Change(() => owner.CombatState.CurrentSide++, "side");
            Change(() => owner.CombatState.RunState.AscensionLevel++, "difficulty");
            Change(() => owner.Monster.NextMove = new(), "move");
            Change(() => LocManager.Instance.Language = "zhs", "language");
            Change(() => tracker.SetState(owner.CombatState), "room re-entry");
            Change(() => owner.CombatState = new(), "combat replacement");
            Change(() => new NIntent(attack, owner).UpdateVisuals(), "nested refresh");
            Change(() => ModManager.Modded = true, "MOD activation");
            node.Between = null;
            int prior = attack.Queries;
            node.UpdateVisuals();
            Require(attack.Queries == prior + 3, "A modded query was skipped");
        }
        finally
        {
            ModManager.Modded = false;
            LocManager.Instance.Language = "eng";
        }

        attack.DuringQuery = () =>
        {
            attack.DuringQuery = null;
            owner.Strength++;
            tracker.NotifyCombatStateChanged("OnCreatureValueChanged");
        };
        node.UpdateVisuals();
        Require(node.Label == node.Animation + 1, "An invalidated query published its result");
        var fault = new InvalidOperationException("interrupted intent refresh");
        node.Between = () => throw fault;
        try { node.UpdateVisuals(); }
        catch (InvalidOperationException error) when (ReferenceEquals(error, fault)) { node.Between = null; }
        Require(node.Between == null, "Intent refresh suppressed an exception");
        owner.Strength++;
        Require(node.ReadOutsideRefresh() == owner.Strength + 7, "Stale damage after a failed refresh");
    }
}
