using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace STS2Mobile.Patches;

// Reflection, VM probes and Harmony ownership checks belong to the game thread.
// The sole compiler receives only handles and tokens, never scenes or callbacks.
internal sealed class CombatJitPlan
{
    internal readonly record struct Work(int Token, RuntimeMethodHandle Handle);
    private readonly List<Work> _mainDispatchers = new();
    private readonly List<Work> _critical = new();
    private readonly object _gate = new();
    private readonly Queue<Work> _urgent = new();
    private readonly Queue<int> _play = new();
    private readonly Queue<int> _remaining = new();
    // Broad run/act selections reference slots rather than consuming them.
    // A later, narrower room selection can still move a pending job to urgent.
    private readonly Queue<int> _pool = new();
    private readonly Dictionary<Type, List<int>> _byOwner = new();
    private readonly List<Work> _slots = new();
    private Thread _worker;
    private int _planned;
    internal int Count => ForegroundCount + _planned;
    internal int ForegroundCount => _mainDispatchers.Count + _critical.Count;
    internal int MainDispatchers => _mainDispatchers.Count;
    internal int BackgroundDispatchers { get; private set; }
    internal int Dispatchers => MainDispatchers + BackgroundDispatchers;
    internal int Power { get; private set; }
    internal int Monster { get; private set; }
    internal int Relic { get; private set; }
    internal int Orb { get; private set; }
    internal string Coverage => $"power={Power} monster={Monster} relic={Relic} orb={Orb} dispatchers={Dispatchers} main_dispatchers={MainDispatchers} background_dispatchers={BackgroundDispatchers} unsafe_dispatchers={RejectedDispatchers}";
    internal int RejectedDispatchers { get; private set; }
    internal int Patched { get; private set; }
    internal int BackgroundCompiled { get; private set; }
    internal List<Type> Deferred { get; } = new();
    internal Type[] Types { get; private set; }

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_warm_token_v1")]
    private static extern void SetWarmToken(int token);

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_cctor_completed_v1")]
    private static extern int CctorCompleted(IntPtr method);

    internal static bool IsInitialized(Type type)
    {
        for (Type current = type; current != null; current = current.BaseType)
            if (current.TypeInitializer is { } ctor && CctorCompleted(ctor.MethodHandle.Value) == 0)
                return false;
        return true;
    }

    [DllImport("libc", EntryPoint = "setpriority", SetLastError = true)]
    private static extern int SetPriority(int which, int who, int priority);

    internal static bool Supported()
    {
        try { SetWarmToken(0); return true; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    // Incremental discovery is restricted to newly admitted owners. It never
    // adds foreground work or replays an already scheduled method family.
    internal IEnumerable<int> Discover(Assembly assembly, HashSet<int> patched, IReadOnlySet<Type> ready,
        IEnumerable<Type> incremental = null, Action<MethodInfo> indexPowers = null)
    {
        int scanned = 0;
        // Some runtimes share MoveNext handles across closed reference types.
        // Preserve every owner index, but schedule the physical body only once.
        var shared = new Dictionary<RuntimeMethodHandle, int>();
        Types ??= FirstRunJitProfile.GameTypes(assembly);
        if (incremental == null) Deferred.AddRange(FirstRunJitProfile.PoolTypes(assembly, Types));
        foreach (var (entry, target, group) in FirstRunJitProfile.FirstPlayMethods(assembly, ready,
            () => RejectedDispatchers++, Types, Deferred, incremental))
        {
            int token = target.MetadataToken;
            if (patched.Contains(token) || (entry != target && patched.Contains(entry.MetadataToken)))
                Patched++;
            else
            {
                var work = new Work(token, target.MethodHandle);
                switch (group)
                {
                    case FirstRunJitProfile.Group.Power: Power++; break;
                    case FirstRunJitProfile.Group.Monster: Monster++; break;
                    case FirstRunJitProfile.Group.Relic: Relic++; break;
                    case FirstRunJitProfile.Group.Orb: Orb++; break;
                }
                if (group == FirstRunJitProfile.Group.MainDispatcher)
                {
                    if (_mainDispatchers.Count < 6 * 7) _mainDispatchers.Add(work);
                    else RejectedDispatchers++;
                }
                else if (incremental == null && _critical.Count < 8 && entry.Name is "ExecuteAction" or "ExecuteActions" or "TryManualPlay" or "OnPlayWrapper")
                    _critical.Add(work);
                else
                {
                    if (entry != target && (entry.Name is "OnPlay" or "OnUse" ||
                        group is FirstRunJitProfile.Group.Monster or FirstRunJitProfile.Group.Relic))
                        indexPowers?.Invoke(target);
                    if (FirstRunJitProfile.IsDispatcher(target)) BackgroundDispatchers++;
                    bool generic = target.IsGenericMethod || target.DeclaringType.IsConstructedGenericType;
                    if (incremental != null)
                    {
                        if (!generic || shared.TryAdd(work.Handle, 0)) EnqueueReady(work);
                    }
                    else
                    {
                        int index = _slots.Count;
                        if (generic && !shared.TryAdd(work.Handle, index)) index = shared[work.Handle];
                        Type owner = entry.IsGenericMethod ? entry.GetGenericArguments()[0] : FirstRunJitProfile.Root(entry.DeclaringType);
                        if (owner.Namespace is "MegaCrit.Sts2.Core.Models.Cards" or "MegaCrit.Sts2.Core.Models.Powers" or
                            "MegaCrit.Sts2.Core.Models.Monsters" or "MegaCrit.Sts2.Core.Models.Orbs" or "MegaCrit.Sts2.Core.Models.Relics" or
                            "MegaCrit.Sts2.Core.Models.Potions" or "MegaCrit.Sts2.Core.Models.Encounters")
                        {
                            if (!_byOwner.TryGetValue(owner, out var indices)) _byOwner.Add(owner, indices = new List<int>());
                            indices.Add(index);
                        }
                        if (index == _slots.Count)
                        {
                            bool play = FirstRunJitProfile.IsDispatcher(target) || entry.Name is "OnPlay" or "OnUse" ||
                                entry.DeclaringType.Namespace is "MegaCrit.Sts2.Core.Commands" or "MegaCrit.Sts2.Core.Combat" or "MegaCrit.Sts2.Core.Hooks";
                            (play ? _play : _remaining).Enqueue(index);
                            _slots.Add(work);
                            _planned++;
                        }
                    }
                }
            }
            yield return ++scanned;
        }
    }

    internal void EnqueueCompat(MethodInfo method) => EnqueueReady(new Work(method.MetadataToken, method.MethodHandle));

    private void EnqueueReady(Work work)
    {
        lock (_gate)
        {
            _urgent.Enqueue(work);
            _planned++;
        }
    }

    internal bool HasPendingModels { get { lock (_gate) return _byOwner.Count != 0; } }

    internal int Promote(IEnumerable<Type> owners, bool pool = false)
    {
        int promoted = 0;
        lock (_gate)
        {
            foreach (Type owner in owners)
            {
                if (!_byOwner.TryGetValue(owner, out var indices)) continue;
                if (!pool) _byOwner.Remove(owner);
                foreach (int index in indices)
                {
                    Work job = _slots[index];
                    if (job.Token == 0) continue;
                    if (pool) _pool.Enqueue(index);
                    else
                    {
                        _urgent.Enqueue(job);
                        _slots[index] = default;
                    }
                    promoted++;
                }
            }
        }
        return promoted;
    }

    internal bool TryTake(out Work job)
    {
        lock (_gate)
        {
            if (_urgent.TryDequeue(out job)) return true;
            while (_pool.TryDequeue(out int i) || _play.TryDequeue(out i) || _remaining.TryDequeue(out i))
            {
                job = _slots[i];
                if (job.Token == 0) continue;
                _slots[i] = default;
                return true;
            }
            _byOwner.Clear();
            _slots.Clear();
            _worker = null;
            return false;
        }
    }

    // PrepareMethod validates but does not compile on Mono. Never call the
    // entry point, and clear the thread-local warm token before taking more work.
    private static bool Compile(Work work)
    {
        try
        {
            SetWarmToken(work.Token);
            try { return work.Handle.GetFunctionPointer() != IntPtr.Zero; }
            finally { SetWarmToken(0); }
        }
        catch (Exception e) when (e is NotSupportedException or InvalidProgramException or MemberAccessException
            or ArgumentException or TypeLoadException or System.IO.FileNotFoundException or System.IO.FileLoadException
            or BadImageFormatException)
        {
            return false;
        }
    }

    internal bool CompileForeground(int index) => Compile(index < MainDispatchers
        ? _mainDispatchers[index] : _critical[index - MainDispatchers]);

    internal Thread StartBackground()
    {
        lock (_gate)
        {
            if (_worker != null || _urgent.Count + _pool.Count + _play.Count + _remaining.Count == 0) return _worker;
            _worker = new Thread(CompileRemaining)
            {
                Name = "STS2 Combat JIT", IsBackground = true, Priority = ThreadPriority.BelowNormal
            };
            _worker.Start();
            return _worker;
        }
    }

    private void CompileRemaining()
    {
        int niceness = SetPriority(0, 0, 10);
        long start = Stopwatch.GetTimestamp();
        int planned = 0, compiled = 0;
        while (TryTake(out var job))
        {
            planned++;
            if (Compile(job)) { compiled++; BackgroundCompiled++; }
        }
        Console.Error.WriteLine($"[STS2Mobile] Background combat JIT complete: planned={planned} compiled={compiled} failed={planned - compiled} nice_applied={niceness == 0} elapsed_ms={(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds}");
    }
}
