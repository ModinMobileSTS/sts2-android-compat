using System;
using System.Collections.Generic;
using System.IO;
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
#if STS2_TARGET_1110 || STS2_TARGET_1130
using MegaCrit.Sts2.Core.Nodes.Animation;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Orbs;
#endif
using STS2Mobile.Patches;

namespace CombatHotPathTests;

internal static partial class Program
{
    private static int Main(string[] args)
    {
        Assembly sts2 = typeof(NodePool).Assembly;
        if (!PerformanceGameBuild.IsCompatible(sts2))
            throw new InvalidOperationException($"Unknown sts2 MVID: {sts2.ManifestModule.ModuleVersionId}.");
        if (args is ["--gles-only"])
        {
            CheckGlesWarmupRecord();
            CheckShaderLearning();
            Console.WriteLine("PASS: GLES pack isolation, shader learning and cache receipt validation.");
            return 0;
        }
        if (args is ["--ritsu", var runtime, var references])
        {
            RitsuHookFilterTest.Run(runtime, references);
            return 0;
        }

#if STS2_TARGET_1110 || STS2_TARGET_1130
        CheckSpineVisibility();
        Console.WriteLine("PASS: modded and vanilla Spine visibility, per-owner conflicts and creature wake pairing.");
        if (args is ["--visibility-only"]) return 0;
#endif
        CombatQueriesTest.Run();
        if (args is ["--queries-only"]) return 0;
        CheckPowerTextCpu(sts2);
        CheckGlesWarmupRecord();
        CheckShaderLearning();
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
            HandAnimationStepsTest.Run(harmony);
            EpochFilterTest.Run(harmony);
            Console.WriteLine("PASS: delayed pool hook, invalid poolable fallback, replay bytes, reset and growth beyond reservation.");
            return 0;
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

#if STS2_TARGET_1110 || STS2_TARGET_1130
    private static void Modded(ref bool __result) => __result = true;

    private static void CheckSpineVisibility()
    {
        var compat = new Harmony("test.visibility.compat");
        var mod = new Harmony("test.visibility.foreign");
        var trigger = AccessTools.DeclaredMethod(typeof(NCreature), nameof(NCreature.SetAnimationTrigger), [typeof(string)]);
        var creature = AccessTools.DeclaredMethod(typeof(NCreature), "_Ready", Type.EmptyTypes);
        var orb = AccessTools.DeclaredMethod(typeof(NOrbVfx), "_Ready", Type.EmptyTypes);
        var player = AccessTools.DeclaredMethod(typeof(NSpineAutoPlayer), "_Ready", Type.EmptyTypes);
        var running = AccessTools.DeclaredMethod(typeof(ModManager), nameof(ModManager.IsRunningModded));
        try
        {
            foreach (var conflict in new[] { trigger, creature, orb, player, null })
            {
                if (conflict != null)
                {
                    mod.Patch(running, postfix: new HarmonyMethod(typeof(Program), nameof(Modded)));
                    mod.Patch(conflict, prefix: new HarmonyMethod(typeof(Program), nameof(ObserveVisibility)));
                }
                CombatSpineVisibility.Install(compat);
                bool pair = conflict != creature && conflict != trigger;
                Require(HasOwner(creature, compat.Id) == pair && HasOwner(trigger, compat.Id) == pair,
                    "Creature visibility must require both a clean trigger and a clean Ready");
                Require(HasOwner(orb, compat.Id) == (conflict != orb) && HasOwner(player, compat.Id) == (conflict != player),
                    "An unrelated visibility conflict suppressed an independent watcher");
                Require(!HasOwner(typeof(Godot.Node).GetMethod("_Ready"), compat.Id), "Visibility patched inherited Node._Ready");
                compat.UnpatchAll(compat.Id);
                mod.UnpatchAll(mod.Id);
            }
        }
        finally
        {
            compat.UnpatchAll(compat.Id);
            mod.UnpatchAll(mod.Id);
        }
    }

    private static void ObserveVisibility(MethodBase __originalMethod) =>
        throw new InvalidOperationException($"Installing visibility executed {__originalMethod.Name}");
#endif

    private static void CheckShaderLearning()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string file = Path.Combine(root, "profile.json");
            string key = new string('a', 40);
            string particle = $"P:{key}:0:sts2-ppm:2097152";
            string canvas = $"C:{key}:17:res://shaders/common.gdshader";
            var profile = new GlesShaderProfile(file, "driver-A");
            bool Record(string[] batch) => profile.RecordAsync(batch, default).GetAwaiter().GetResult();
            Require(!Record([$"C:{key}:0:sts2-ppm:7", $"P:{key}:0:sts2-ppm:-1", $"P:{key}:0:res://shaders/vfx/particles_floor_collision.gdshader",
                $"C:{key}:0:res://shaders/../mods/test.gdshader", $"C:{key}:0:res://shaders/debug/test.gdshader", $"C:{key}:0:res://mods/test.gdshader",
                $"P:{key}:0:res://shaders/foo.tscn", $"P:{key}:-2:sts2-ppm:42", "bad"]), "Unsafe shader replay input accepted");
            Require(Record([particle, canvas, particle]) && !Record([canvas]), "Shader misses must be deduplicated");
            var saved = new GlesShaderProfile(file, "driver-A").Entries(default).ToArray();
            Require(saved.Length == 2 && saved.Any(m => m.ParticleKey == 2097152 && m.Program == "P:" + key) &&
                saved.Any(m => m.Mask == 17 && m.Path == "res://shaders/common.gdshader"), "Lost particle recipe or canvas specialization");
            Require(!new GlesShaderProfile(file, "driver-B").Entries(default).Any(), "Stale driver/context replayed");
            var mounted = new GlesWarmupScope(path => path.StartsWith("res://shaders/", StringComparison.Ordinal) ? 2 :
                throw new InvalidOperationException("A procedural key is not a resource path"));
            Require(profile.Entries(mounted).Single().ParticleKey == 2097152, "Replayed a shadowed shader or suppressed a particle recipe");
            Require(!profile.RecordAsync([$"C:{key}:0:res://shaders/new.gdshader"], mounted).GetAwaiter().GetResult(),
                "Mounted shader consumed a slot in the stock learning profile");
            Record(Enumerable.Range(1, 34).Select(i => $"P:{key}:0:sts2-ppm:{i}").ToArray());
            var retained = new GlesShaderProfile(file, "driver-A").Entries(default).Select(m => m.ParticleKey).ToHashSet();
            Require(retained.Count == 32 && retained.Contains(34) && !retained.Contains(1), "Unbounded shader learning or dropped newest miss");
            File.WriteAllText(file, "{\"schema\":[]}");
            Require(!new GlesShaderProfile(file, "driver-A").Entries(default).Any(), "Malformed snapshot broke startup");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CheckGlesWarmupRecord()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string suffix = $"/{new string('a', 64)}/{new string('b', 40)}.cache";
        string particles = "ParticlesShaderGLES3" + suffix;
        string canvas = "CanvasShaderGLES3" + suffix;
        string copy = "ParticlesCopyShaderGLES3" + suffix;
        string[] files = { particles, canvas, copy };
        bool Publish() => GlesWarmupRecord.Publish(root, "driver-A", files);
        bool Matches() => GlesWarmupRecord.Matches(root, "driver-A");

        // The same mask is independent across both files and variants, but unique within one variant.
        void WriteCache(string relative, params (ulong Mask, byte Payload)[][] variants)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write("GLSC"u8);
            writer.Write(3);
            writer.Write(variants.Length);
            foreach (var variant in variants)
            {
                writer.Write(variant.Length);
                foreach (var (mask, payload) in variant)
                {
                    writer.Write(mask);
                    writer.Write(1);
                    writer.Write(0x9130);
                    writer.Write(payload);
                }
            }
        }

        try
        {
            WriteCache(particles, [(0, 1), (1UL << 32, 2)], [(0, 3)]);
            WriteCache(canvas, [(0, 4)]);
            WriteCache(copy, [(0, 5)]);
            Require(!GlesWarmupRecord.Publish(root, "driver-A", [canvas, copy])
                && !GlesWarmupRecord.Publish(root, "driver-A", [particles, copy]), "Copy cannot replace either required shader family.");
            Require(!GlesWarmupRecord.Publish(root, "driver-A", [particles, canvas, "./" + copy]) && !Matches(),
                "Noncanonical shader paths must not enter a warmup record.");
            Require(Publish() && Matches(), "Complete GLSC coverage should survive publication.");
            Require(!GlesWarmupRecord.Matches(root, "driver-B"), "A changed fingerprint must invalidate coverage.");
            const string scene = "res://scenes/room.tscn", added = "res://materials/transitions/new.tres",
                shadowed = "res://shaders/ui.gdshader", unknown = "res://materials/unresolved.tres";
            SortedSet<string> Inputs() => new([scene, added, shadowed, unknown], StringComparer.Ordinal);
            var mounted = new GlesWarmupScope(path => path switch { added or shadowed => 2, scene => 1, _ => 0 });
            var inputs = Inputs();
            string scope = mounted.Select(inputs);
            Require(inputs.SetEquals([scene, unknown]), "Only proven non-main inputs can be deferred to live rendering");
            var legacy = Inputs();
            Require(GlesWarmupRecord.Publish(root, scope, files) && GlesWarmupRecord.Matches(root, mounted.Select(Inputs()))
                && !GlesWarmupRecord.Matches(root, default(GlesWarmupScope).Select(legacy)) && legacy.SetEquals(Inputs()),
                "Legacy engines and isolated startup plans shared coverage");
            var restored = new GlesWarmupScope(path => path == added ? 2 : 1);
            Require(!GlesWarmupRecord.Matches(root, restored.Select(Inputs())), "Restored stock input skipped by a partial receipt");
            Require(Publish(), "Could not restore the driver receipt");
            File.WriteAllBytes(Path.Combine(root, canvas.Replace('b', 'c')), [0]);
            WriteCache(particles, [(1UL << 32, 2), (7, 6), (0, 1)], [(0, 3)]);
            Require(Matches(), "Unregistered files and added or reordered specializations must not force a new warmup.");
            WriteCache(particles, [(1UL << 32, 2), (7, 6), (0, 3)], [(0, 1)]);
            Require(!Matches(), "Same-size binaries swapped between variants must invalidate coverage.");
            WriteCache(particles, [(0, 1), (7, 2)], [(0, 3)]);
            Require(!Matches(), "An unrelated mask cannot replace a registered specialization.");
            WriteCache(particles, [(0, 1), (0, 2)]);
            Require(!Publish(), "Duplicate masks within a variant must not be recorded.");
            WriteCache(particles, [(0, 1)], []);
            Require(!Publish(), "An empty variant must not be recorded.");
            WriteCache(particles, [(0, 0)]);
            Require(!Publish(), "An all-zero binary must not be recorded.");
            WriteCache(particles, [(0, 1), (1UL << 32, 2)], [(0, 3)]);
            Require(Matches(), "A failed publication must leave the last complete record intact.");
            string copyPath = Path.Combine(root, copy);
            WriteCache(copy, [(0, 6)]);
            Require(!Matches(), "A one-byte change in a same-size registered cache must invalidate coverage.");
            WriteCache(copy, [(0, 5)]);
            using (var file = File.Open(copyPath, FileMode.Append))
                file.WriteByte(1);
            Require(!Publish() && !Matches(), "Trailing bytes cannot be treated as an extra specialization.");
            using (var writer = new BinaryWriter(File.Create(copyPath)))
            {
                writer.Write("GLSC"u8);
                writer.Write(3);
                writer.Write(1);
                writer.Write(1);
                writer.Write(0UL);
                writer.Write(0); // Godot writes only a zero length when it fails to obtain a binary.
            }
            Require(!Publish() && !Matches(), "A zero-length specialization is not a usable cache entry.");
            WriteCache(copy, [(0, 5)]);
            using (var file = File.OpenWrite(copyPath))
                file.SetLength(file.Length - 1);
            Require(!Matches() && !Publish(), "A partially written registered cache must invalidate coverage.");
            File.Delete(copyPath);
            Require(!Matches() && !Publish(), "A missing registered cache must invalidate coverage.");
            Require(GlesWarmupRecord.Publish(root, "driver-A", [particles, canvas]) && Matches(),
                "A new complete record must replace the old set without requiring copy shaders.");
            string marker = Directory.GetFiles(root).Single();
            using (var file = File.OpenWrite(marker))
                file.SetLength(file.Length - 1);
            Require(!Matches(), "An interrupted marker must not report completed warmup.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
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
            Require(!CombatListenerSnapshots.TryInstall(harmony, true), "existing iterator owner must opt out");
            mod.UnpatchAll(mod.Id);
            Require(CombatListenerSnapshots.TryInstall(harmony, true), "Iterator contract did not match");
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
