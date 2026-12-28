using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using STS2Mobile.Patches;

namespace CombatHotPathTests;

// Use a fresh process per real RitsuLib variant. The index subscribes to AssemblyLoad
// and the test drives its partial-load transitions; neither belongs in a shared host.
internal static class RitsuHookFilterTest
{
    private static int _observed;
    private static void Observe() => ++_observed;

    internal static void Run(string path, string references)
    {
        path = Path.GetFullPath(path);
        var variant = Path.GetDirectoryName(path);
        var shared = Path.GetFullPath(Path.Combine(variant, "../../shared"));
        AssemblyLoadContext.Default.Resolving += (context, name) => {
            foreach (var dir in new[] { variant, shared, Path.GetFullPath(references) })
            {
                string file = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(file)) return context.LoadFromAssemblyPath(file);
            }
            return null;
        };
        var runtime = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        CheckQueryChanges();
        var index = runtime.GetType("STS2RitsuLib.Performance.ModelHookIndex", true);
        var query = runtime.GetType("STS2RitsuLib.Performance.HookQueryFilter", true);
        var ctor = query.GetConstructors(AccessTools.all).Single(c => !c.IsStatic);
        var active = ctor.Invoke([Activator.CreateInstance(ctor.GetParameters()[0].ParameterType), null, false]);
        AccessTools.Method(typeof(RitsuHookFilterTest), nameof(Exercise)).MakeGenericMethod(query).Invoke(null, [index, active]);
        Console.WriteLine($"PASS: {runtime.GetName()} {Path.GetFileName(variant)} dynamic discovery, recovery, thread isolation and late MODs.");
    }

    private readonly record struct Query(bool Active);

    // A new callback after the scan must still run, even when filtering is blocked.
    private static class TrackedIndex
    {
        private static readonly Lock DetourGate = new();
        private static readonly HashSet<Assembly> PartialLoadAssemblies = [typeof(Program).Assembly];
        private static Assembly[] _dynamicAssemblies = [AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Tracked"), AssemblyBuilderAccess.Run)];
        private static int _hasUninspectedCapabilityAssembly = 1;
        internal static int Checked, Scanned;

        internal static bool CanFilterQuery(Query query)
        {
            RefreshDynamicAssemblies();
            ++Checked;
            if (Volatile.Read(ref _hasUninspectedCapabilityAssembly) != 0 || !query.Active) return false;
            return true;
        }

        private static void RefreshDynamicAssemblies()
        {
            foreach (var assembly in Volatile.Read(ref _dynamicAssemblies)) ScanAssemblyForCapabilities(assembly);
        }

        private static void ScanAssemblyForCapabilities(Assembly assembly)
        {
            ++Scanned;
            _ = assembly.GetTypes();
        }

        internal static void Recover()
        {
            lock (DetourGate)
            {
                PartialLoadAssemblies.Clear();
                Volatile.Write(ref _hasUninspectedCapabilityAssembly, 0);
            }
        }
    }

    // A changed refresh that can resolve pending static assemblies must run.
    private static class RecoveringIndex
    {
        private static readonly Lock DetourGate = new();
        private static readonly HashSet<Assembly> PartialLoadAssemblies = [typeof(Program).Assembly];
        private static Assembly[] _dynamicAssemblies = [];
        private static int _hasUninspectedCapabilityAssembly = 1;

        internal static bool CanFilterQuery(Query query)
        {
            if (!query.Active) return false;
            RefreshDynamicAssemblies();
            if (Volatile.Read(ref _hasUninspectedCapabilityAssembly) != 0 || !query.Active) return false;
            return true;
        }

        private static void RefreshDynamicAssemblies()
        {
            foreach (var assembly in Volatile.Read(ref _dynamicAssemblies)) ScanAssemblyForCapabilities(assembly);
            lock (DetourGate)
            {
                PartialLoadAssemblies.Clear();
                Volatile.Write(ref _hasUninspectedCapabilityAssembly, 0);
            }
        }

        private static void ScanAssemblyForCapabilities(Assembly assembly) => _ = assembly.GetTypes();
    }

    private static void CheckQueryChanges()
    {
        var harmony = new Harmony("test.ritsu.recovery");
        try
        {
            Func<Query, bool> Install(Type index)
            {
                RitsuHookFilter.TryInstall(harmony, index);
                return AccessTools.Method(index, "CanFilterQuery").CreateDelegate<Func<Query, bool>>();
            }

            var tracked = Install(typeof(TrackedIndex));
            if (tracked(new(true)) || TrackedIndex.Checked != 1 || TrackedIndex.Scanned != 0)
                throw new Exception("Blocked query must skip only the redundant scan");
            TrackedIndex.Recover();
            if (!tracked(new(true)) || TrackedIndex.Checked != 2 || TrackedIndex.Scanned != 1)
                throw new Exception("Dynamic discovery did not resume after recovery");
            if (!Install(typeof(RecoveringIndex))(new(true)))
                throw new Exception("Skipped static assembly recovery in a changed refresh");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static void Exercise<T>(Type index, T active) where T : struct
    {
        var gate = (Lock)AccessTools.Field(index, "DetourGate").GetValue(null);
        var pending = (HashSet<Assembly>)AccessTools.Field(index, "PartialLoadAssemblies").GetValue(null);
        var update = AccessTools.Method(index, "UpdateUninspectedFlagLocked").CreateDelegate<Action>();
        var filter = AccessTools.Method(index, "CanFilterQuery");
        var refresh = AccessTools.Method(index, "RefreshDynamicAssemblies");
        var compat = new Harmony("test.ritsu.compat");
        var mod = new Harmony("test.ritsu.other");
        var observer = new HarmonyMethod(typeof(RitsuHookFilterTest), nameof(Observe));
        var fixedAssembly = typeof(Program).Assembly;
        var dynamicAssembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("LaterCapability"), AssemblyBuilderAccess.Run);
        var module = dynamicAssembly.DefineDynamicModule("Main");
        module.DefineType("Initial").CreateType();
        var live = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "LaterCapability");
        void Pending(params Assembly[] assemblies)
        {
            lock (gate)
            {
                pending.Clear();
                pending.UnionWith(assemblies);
                update();
            }
        }
        long Measure()
        {
            var check = filter.CreateDelegate<Func<T, bool>>();
            Pending(fixedAssembly);
            if (check(active)) throw new Exception("Partial static assembly permitted filtering");
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 256; i++)
                if (check(active)) throw new Exception("Lost the full listener fallback");
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
        try
        {
            mod.Patch(filter, postfix: observer);
            if (RitsuHookFilter.TryInstall(compat, index)) throw new Exception("Existing MOD overwritten");
            mod.UnpatchAll(mod.Id);
            long before = Measure();
            if (!RitsuHookFilter.TryInstall(compat, index)) throw new Exception("Unrecognized RitsuLib index");
            long after = Measure();
            if (after >= before) throw new Exception($"Blocked queries still scan: {before} -> {after}");
            if (Task.Run(Measure).GetAwaiter().GetResult() < before) throw new Exception("Worker skipped original scan");
            var check = filter.CreateDelegate<Func<T, bool>>();
            module.DefineType("AddedAfterBlock").CreateType();
            Pending(fixedAssembly, live);
            if (check(active) || pending.Contains(live)) throw new Exception("Mixed pending set skipped dynamic discovery");
            Pending(live);
            if (check(default) || !pending.Contains(live)) throw new Exception("Inactive query refreshed the index");
            if (!check(active) || pending.Contains(live)) throw new Exception("Dynamic completion did not re-enable filtering");
            Pending();
            if (!check(active)) throw new Exception("Stale static rejection after recovery");
            Pending(fixedAssembly);
            mod.Patch(refresh, prefix: observer);
            _observed = 0;
            if (check(active) || _observed != 1) throw new Exception("Late scan owner was skipped");
            Console.WriteLine($"Static fallback, 256 queries: {before} -> {after} bytes.");
        }
        finally
        {
            compat.UnpatchAll(compat.Id);
            mod.UnpatchAll(mod.Id);
        }
    }
}
