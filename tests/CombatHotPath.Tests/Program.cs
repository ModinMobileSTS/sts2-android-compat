using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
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
            Console.WriteLine("PASS: v0.115 delayed pool hook, invalid poolable fallback, replay bytes, reset and growth beyond reservation.");
            return 0;
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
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
