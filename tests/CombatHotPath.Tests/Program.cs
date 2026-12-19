using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using STS2Mobile.Patches;

namespace CombatHotPathTests;

internal static class Program
{
    private static int Main()
    {
        Assembly sts2 = typeof(NodePool).Assembly;
        if (!FirstRunJitProfile.IsCompatible(sts2))
            throw new InvalidOperationException($"Expected v0.115 sts2 MVID, got {sts2.ManifestModule.ModuleVersionId}.");

        var harmony = new Harmony("sts2.pool-signal.strategy-test");
        try
        {
            PoolSignalPatches.Apply(harmony);

            MethodInfo free = typeof(NodePool).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .SingleOrDefault(method => method.Name == nameof(NodePool.Free)
                    && !method.IsGenericMethodDefinition
                    && method.GetParameters() is { Length: 1 } parameters
                    && parameters[0].ParameterType == typeof(IPoolable));
            Require(free != null, "non-generic NodePool.Free(IPoolable) was not found");
            Require(!HasOwner(free, harmony.Id), "NodePool.Free must remain vanilla until NGame._Ready probes the native helper");

            MethodInfo genericCleanup = AccessTools.Method(typeof(NodePool<>), "DisconnectIncomingAndOutgoingSignals");
            Require(genericCleanup != null, "generic cleanup method was not found");
            Require(!HasOwner(genericCleanup, harmony.Id), "generic NodePool<T> cleanup must never be detoured");

            MethodInfo ready = AccessTools.Method(typeof(MegaCrit.Sts2.Core.Nodes.NGame), "_Ready");
            Require(HasOwner(ready, harmony.Id), "NGame._Ready cache hook was not installed");

            // Exercise the invalid poolable boundary without starting Godot.
            var patchType = typeof(PoolSignalPatches);
            MethodInfo prefix = patchType.GetMethod("FreePrefix", BindingFlags.Static | BindingFlags.NonPublic);
            bool runOriginal = (bool)prefix.Invoke(null, new object[] { null });
            Require(runOriginal, "null IPoolable unexpectedly entered the NCard replacement path");

            ReplayBufferPatches.Apply(harmony);
            CheckReplayEncoding();
            CheckListenerSnapshots(harmony);
            Console.WriteLine("PASS: v0.115 delayed pool hook, invalid poolable fallback, replay bytes, reset and growth beyond reservation.");
            return 0;
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static List<AbstractModel> _observed;

    // Another owner may keep a reference to a list from a suspended iterator.
    private static void ObserveSnapshot(object __instance, bool __result)
    {
        if (!__result || _observed != null) return;
        var cursor = __instance.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(f => f.FieldType == typeof(List<AbstractModel>.Enumerator)).GetValue(__instance);
        _observed = (List<AbstractModel>)AccessTools.Field(cursor.GetType(), "_list").GetValue(cursor);
    }

    private static void CheckListenerSnapshots(Harmony harmony)
    {
        var first = (ModifierModel)RuntimeHelpers.GetUninitializedObject(typeof(AllStar));
        var last = (ModifierModel)RuntimeHelpers.GetUninitializedObject(typeof(AllStar));
        var models = new List<ModifierModel> { first, last };
        var state = new CombatState(modifiers: models);
        var other = new CombatState(modifiers: new[] { last });
        long Measure()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 512; i++)
            {
                using var sequence = state.IterateHookListeners().GetEnumerator();
                Require(sequence.MoveNext() && ReferenceEquals(sequence.Current, first) &&
                        sequence.MoveNext() && ReferenceEquals(sequence.Current, last) && !sequence.MoveNext(),
                    "reused snapshot changed modifier order or retained a previous listener");
            }
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        void CheckFault()
        {
            models.Add(null);
            try
            {
                state.IterateHookListeners().ToArray();
                throw new InvalidOperationException("original invalid model error was swallowed");
            }
            // The real Contains diagnostic calls GetType() on the bad entry.
            catch (NullReferenceException e) when (e.TargetSite?.DeclaringType == typeof(CombatState)) { }
            finally { models.RemoveAt(2); }
        }
        CheckFault();
        Measure();
        long before = Measure();
        var move = state.IterateHookListeners().GetType().GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance);
        var observer = new HarmonyMethod(typeof(Program), nameof(ObserveSnapshot));
        var mod = new Harmony("sts2.listener-snapshot.observer");
        try
        {
            mod.Patch(move, postfix: observer);
            Require(!CombatListenerSnapshots.TryInstall(harmony), "existing iterator owner must opt out");
            mod.UnpatchAll(mod.Id);
            Require(CombatListenerSnapshots.TryInstall(harmony), "v0.115 iterator contract did not match");
            Measure();
            long after = Measure();
            Require(after < before, "full enumerations still allocate the original snapshot and sizing lists");

            using var outer = state.IterateHookListeners().GetEnumerator();
            Require(outer.MoveNext() && ReferenceEquals(outer.Current, first), "first listener");
            models.RemoveAt(1);
            Require(ReferenceEquals(state.IterateHookListeners().Single(), first), "nested listener set was stale");
            Require(outer.MoveNext() && ReferenceEquals(outer.Current, last) && !outer.MoveNext(), "nested enumeration overwrote suspended snapshot");
            models.Add(last);
            var shortRead = state.IterateHookListeners().GetEnumerator();
            Require(shortRead.MoveNext(), "short read");
            shortRead.Dispose();
            shortRead.Dispose();
            CheckFault();
            Measure();
            Require(new CombatState().IterateHookListeners().Count() == 0, "empty combat leaked a listener");
            var large = new CombatState(modifiers: Enumerable.Repeat(first, 513).ToArray());
            Require(large.IterateHookListeners().Count() == 513, "capacity limit truncated listeners");

            bool fail = false;
            ModHelper.SubscribeForCombatStateHooks("nested-listener", combat => {
                if (!ReferenceEquals(combat, state)) return Array.Empty<AbstractModel>();
                if (fail) throw new ApplicationException("subscriber");
                return other.IterateHookListeners();
            });
            void CheckOrder() => Require(state.IterateHookListeners().SequenceEqual(new[] { first, last, last },
                ReferenceEqualityComparer.Instance), "subscriber order, multiplicity or reentry changed");
            CheckOrder();
            fail = true;
            try
            {
                state.IterateHookListeners().ToArray();
                throw new InvalidOperationException("subscriber exception was swallowed");
            }
            catch (ApplicationException e) when (e.Message == "subscriber") { }
            fail = false;
            CheckOrder();
            mod.Patch(move, postfix: observer);
            CheckOrder();
            Require(_observed != null && _observed.SequenceEqual(models, ReferenceEqualityComparer.Instance),
                "late owner observed a recycled list");
            Console.WriteLine($"PASS: real combat listeners, nested updates, early disposal, faults, oversize and late MOD. 512 enumerations: {before} -> {after} bytes.");
        }
        finally { mod.UnpatchAll(mod.Id); }
    }

    private static void CheckReplayEncoding()
    {
        var stock = new PacketWriter { WarnOnGrow = false };
        var replay = new PacketWriter { WarnOnGrow = false };
        ReplayBufferPatches.Reserve(replay);
        var storage = replay.Buffer;
        var bytes = new byte[4099];
        new Random(8).NextBytes(bytes);
        for (int pass = 0; pass < 2; pass++)
        {
            stock.Reset();
            replay.Reset();
            ReplayBufferPatches.Reserve(replay);
            foreach (var writer in new[] { stock, replay })
            {
                writer.WriteByte(5, 3);
                for (int i = 0; i < (pass == 0 ? 5 : 10); i++) writer.WriteBytes(bytes, bytes.Length);
                writer.WriteBool(true);
            }
            Require(replay.BitPosition == stock.BitPosition &&
                replay.Buffer.AsSpan(0, replay.BytePosition).SequenceEqual(stock.Buffer.AsSpan(0, stock.BytePosition)),
                "Replay buffer reservation changed the original bitstream.");
            Require(ReferenceEquals(storage, replay.Buffer) == (pass == 0),
                "A typical replay must fit without growth, but larger replays must still grow.");
        }
        var nonempty = new PacketWriter { WarnOnGrow = false };
        nonempty.WriteByte(7);
        storage = nonempty.Buffer;
        ReplayBufferPatches.Reserve(nonempty);
        Require(ReferenceEquals(storage, nonempty.Buffer) && nonempty.Buffer[0] == 7,
            "An already active writer must not be replaced.");
    }

    private static bool HasOwner(MethodBase method, string owner) =>
        Harmony.GetPatchInfo(method)?.Owners.Contains(owner) == true;

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
