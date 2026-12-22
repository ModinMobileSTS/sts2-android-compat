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
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using Cursor = System.Collections.Generic.List<MegaCrit.Sts2.Core.Models.AbstractModel>.Enumerator;

namespace STS2Mobile.Patches;

// The game builds a private list for each enumeration. Only the storage is
// reusable: the contents, Contains checks and MOD callbacks must stay live.
internal static class CombatListenerSnapshots
{
    [ThreadStatic] private static List<AbstractModel> _spare;
    [ThreadStatic] private static bool _installing;
    private static AccessTools.StructFieldRef<Cursor, List<AbstractModel>> _source;

    internal static bool TryInstall(Harmony harmony)
    {
        var state = typeof(CombatState);
        if (!PerformanceGameBuild.IsCompatible(state.Assembly)) return false;
        var factory = state.GetMethod(nameof(CombatState.IterateHookListeners), Type.EmptyTypes);
        var iterator = factory?.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
        if (iterator == null) return false;
        var move = AccessTools.DeclaredMethod(iterator, "MoveNext");
        // The list's capacity hint alone normally materializes Creatures,
        // PlayerCreatures and Players. Don't skip a MOD's custom getter.
        MethodInfo[] dependencies = {
            factory, move, AccessTools.PropertyGetter(state, nameof(CombatState.Players)),
            AccessTools.PropertyGetter(state, nameof(CombatState.PlayerCreatures)),
            AccessTools.PropertyGetter(state, nameof(CombatState.Creatures)),
            AccessTools.PropertyGetter(typeof(Creature), nameof(Creature.IsPlayer)),
            AccessTools.PropertyGetter(typeof(Creature), nameof(Creature.Player))
        };
        if (dependencies.Any(m => m == null || Harmony.GetPatchInfo(m)?.Owners.Count > 0)) return false;

        var source = AccessTools.StructFieldRefAccess<Cursor, List<AbstractModel>>("_list");
        var probe = new List<AbstractModel>();
        var cursor = probe.GetEnumerator();
        if (!ReferenceEquals(probe, source(ref cursor))) return false;
        _source = source;
        try
        {
            _installing = true;
            harmony.Patch(move, transpiler: new HarmonyMethod(typeof(CombatListenerSnapshots), nameof(ReuseStorage)));
            return true;
        }
        finally { _installing = false; }
    }

    private static IEnumerable<CodeInstruction> ReuseStorage(IEnumerable<CodeInstruction> instructions)
    {
        // Harmony rebuilds from the original body for subsequent owners. A new
        // transpiler could let the private list escape, so never reapply then.
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var players = AccessTools.PropertyGetter(typeof(CombatState), nameof(CombatState.Players));
        var count = AccessTools.PropertyGetter(typeof(IReadOnlyCollection<Player>), nameof(IReadOnlyCollection<Player>.Count));
        var ctor = typeof(List<AbstractModel>).GetConstructor(new[] { typeof(int) });
        int start = code.FindIndex(c => c.Calls(players));
        int store = code.FindIndex(c => c.opcode == OpCodes.Stfld && c.operand is FieldInfo f && f.FieldType == typeof(Cursor));
        int end = code.FindIndex(c => c.opcode == OpCodes.Initobj && Equals(c.operand, typeof(Cursor)));
        if (start < 0 || store <= start + 5 || end <= store + 7 || end + 3 >= code.Count) return code;
        // Only the 0.106.1 reference hoists the list itself. Remove its final
        // reference on exhaustion before handing the storage to another iterator.
        var hoisted = code[start + 5].opcode == OpCodes.Stfld ? code[start + 5].operand as FieldInfo : null;
        int cleanup = end, subscribers = end + 3;
        if (hoisted != null)
        {
            if (hoisted.FieldType != typeof(List<AbstractModel>) || !code[store - 2].LoadsField(hoisted) ||
                code[end - 3].opcode != OpCodes.Nop || code[end + 1].opcode != OpCodes.Nop || end + 5 >= code.Count ||
                code.Skip(store).Any(i => Equals(i.operand, hoisted))) return code;
            cleanup--;
            subscribers += 2;
        }
        else if (!code[start + 5].IsStloc()) return code;
        if (!code[start + 1].Calls(count) || !code[start + 2].LoadsConstant(50) || code[start + 3].opcode != OpCodes.Mul ||
            code[start + 4].opcode != OpCodes.Newobj || !Equals(code[start + 4].operand, ctor) ||
            !code[store - 1].Calls(AccessTools.DeclaredMethod(typeof(List<AbstractModel>), nameof(List<AbstractModel>.GetEnumerator))) ||
            !code[cleanup - 6].Calls(AccessTools.DeclaredMethod(typeof(Cursor), nameof(Cursor.MoveNext))) ||
            code[cleanup - 5].opcode.FlowControl != FlowControl.Cond_Branch ||
            code[cleanup - 3].operand is not MethodInfo { Name: "<>m__Finally1" } ||
            code[end - 1].opcode != OpCodes.Ldflda || !Equals(code[end - 1].operand, code[store].operand) ||
            !code[subscribers].Calls(AccessTools.DeclaredMethod(typeof(ModHelper), nameof(ModHelper.IterateAllCombatStateSubscribers))))
            throw new InvalidOperationException("Unrecognized combat listener snapshot lifetime.");

        code[start].opcode = OpCodes.Call;
        code[start].operand = AccessTools.DeclaredMethod(typeof(CombatListenerSnapshots), nameof(Rent));
        for (int i = start + 1; i <= start + 4; ++i)
        {
            code[i].opcode = OpCodes.Nop;
            code[i].operand = null;
        }
        code[end].opcode = OpCodes.Call;
        code[end].operand = AccessTools.DeclaredMethod(typeof(CombatListenerSnapshots), nameof(Release));
        if (hoisted != null)
            code.InsertRange(end, [new(OpCodes.Ldarg_0), new(OpCodes.Ldnull), new(OpCodes.Stfld, hoisted)]);
        return code;
    }

    private static List<AbstractModel> Rent(CombatState state)
    {
        var list = _spare;
        if (list == null) return new List<AbstractModel>(state.Players.Count * 50);
        _spare = null;
        return list;
    }

    // Only the normal exhaustion path resets this cursor inside MoveNext.
    // Abandonment, early disposal and exceptions leave the list to the GC.
    private static void Release(ref Cursor cursor)
    {
        var list = _source(ref cursor);
        cursor = default;
        if (_spare != null || list.Capacity > 512) return;
        list.Clear();
        _spare = list;
    }
}
