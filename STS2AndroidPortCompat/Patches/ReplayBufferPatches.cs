using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Replay;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace STS2Mobile.Patches;

// The first v0.115 replay grew 1 -> 2 -> 4 -> 8 -> 16 -> 32 KiB during
// victory. Reserve once on the replay's own writer, not on network writers.
internal static class ReplayBufferPatches
{
    private static Action<PacketWriter, int> _reserveBits;

    internal static void Apply(Harmony harmony)
    {
        if (!PerformanceGameBuild.IsCompatible(typeof(CombatReplayWriter).Assembly)) return;
        var resize = AccessTools.DeclaredMethod(typeof(PacketWriter), "ResizeBufferIfNecessary", new[] { typeof(int) });
        var write = AccessTools.DeclaredMethod(typeof(CombatReplayWriter), nameof(CombatReplayWriter.WriteReplay),
            [typeof(string), typeof(bool)]);
        if (resize?.ReturnType != typeof(void) || resize.IsStatic || write?.ReturnType != typeof(void) || write.IsStatic ||
            Harmony.GetPatchInfo(write)?.Owners.Count > 0 ||
            Harmony.GetPatchInfo(resize)?.Owners.Count > 0 ||
            AccessTools.DeclaredField(typeof(CombatReplayWriter), "_writer")?.FieldType != typeof(PacketWriter)) return;
        _reserveBits = resize.CreateDelegate<Action<PacketWriter, int>>();
        harmony.Patch(write, prefix: new HarmonyMethod(typeof(ReplayBufferPatches), nameof(BeforeReplay)));
    }

    private static void BeforeReplay(CombatReplayWriter __instance, PacketWriter ____writer)
    {
        if (__instance.IsEnabled && __instance.IsRecordingReplay)
            Reserve(____writer);
    }

    internal static void Reserve(PacketWriter writer)
    {
        // The stock writer doubles while required bytes >= capacity. It retains
        // the buffer on Reset and is still free to grow past the hint.
        if (writer.BitPosition == 0 && writer.Buffer.Length == 1024)
            _reserveBits(writer, (32 * 1024 - 1) * 8);
    }
}
