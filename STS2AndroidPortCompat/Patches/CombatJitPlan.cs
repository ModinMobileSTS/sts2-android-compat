using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace STS2Mobile.Patches;

// Only stock Type snapshots cross the selection boundary. The workers use CLR
// metadata and the paired compile-only entry point, never Godot or Harmony.
internal sealed class CombatJitPlan
{
    internal const int DefaultStartupBudget = 5000;
    internal const int DefaultTotalBudget = 7000;
    internal const int PoolBudget = 500;
    internal const int RoomBudget = 200;
    internal readonly record struct Work(int Token, RuntimeMethodHandle Handle);

    private sealed class Selection(Type[] owners, int budget)
    {
        internal readonly Type[] Owners = owners;
        internal int At;
        internal int Remaining = budget;
    }

    private readonly object _gate = new();
    private readonly Queue<Selection> _rooms = new(), _pools = new();
    private readonly PriorityQueue<Work, (int Rank, int Order)> _startup = new();
    private readonly HashSet<RuntimeMethodHandle> _claimed = new();
    private readonly HashSet<Type> _scanned = new();
    // At most the tail of an interrupted owner, not every method of a pool.
    private readonly Dictionary<Type, Queue<Work>> _pending = new();
    private FirstRunJitProfile _profile;
    private HashSet<int> _patched;
    private bool _selecting;
    private int _workers, _compiled, _attempted, _startupAttempts;
    private int _learned, _dispatchers;

    internal CombatJitPlan(Assembly game, HashSet<int> patched, int startupBudget = DefaultStartupBudget, int totalBudget = DefaultTotalBudget)
    {
        _profile = new FirstRunJitProfile(game);
        _patched = patched;
        TotalBudget = totalBudget;
        StartupBudget = Math.Min(startupBudget, totalBudget);
    }

    internal int StartupBudget { get; }
    internal int TotalBudget { get; }
    internal int Count { get; private set; }
    internal int Patched { get; private set; }
    internal int StartupAttempts => Volatile.Read(ref _startupAttempts);
    internal int BackgroundCompiled => Volatile.Read(ref _compiled);
    internal int BackgroundAttempted => Volatile.Read(ref _attempted);
    internal bool Exhausted => BackgroundAttempted >= TotalBudget;
    internal int ScannedOwners { get { lock (_gate) return _scanned.Count; } }
    internal string Coverage => $"dispatchers={_dispatchers} learned={_learned} patched={Patched}";
    internal RuntimeMethodHandle GameAnchor { get; private set; }

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_prejit_method_v1")]
    private static extern int Prejit(IntPtr method);

    [DllImport("libc", EntryPoint = "setpriority", SetLastError = true)]
    private static extern int SetPriority(int which, int who, int priority);

    internal static bool Supported()
    {
        try { return Prejit(IntPtr.Zero) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    internal static bool Compile(RuntimeMethodHandle method) => Prejit(method.Value) != 0;

    private bool PatchedEntry(FirstRunJitProfile.Candidate item) => _patched.Contains(item.Target.MetadataToken) ||
        (item.Entry != item.Target && _patched.Contains(item.Entry.MetadataToken));

    // Startup discovery finishes before publication. A MethodDef token never
    // identifies a closed generic method or the type argument of a node pool.
    internal void Discover(LearnedJitProfile learned = null)
    {
        var seen = new HashSet<RuntimeMethodHandle>();
        foreach (var item in _profile.StartupMethods(learned?.Tokens ?? Array.Empty<int>()))
        {
            MethodBase target = item.Target;
            if (!seen.Add(target.MethodHandle)) continue;
            if (PatchedEntry(item)) { Patched++; continue; }
            if (Count == 0) GameAnchor = target.MethodHandle;
            int cost = target.IsGenericMethod || target.DeclaringType.IsGenericType ? 0 : learned?.Cost(target.MetadataToken) ?? 0;
            if (cost > 0) _learned++;
            if (FirstRunJitProfile.IsDispatcher(target)) _dispatchers++;
            _startup.Enqueue(new(target.MetadataToken, target.MethodHandle),
                (cost > 0 ? -cost : FirstRunJitProfile.Priority(item.Entry), Count++));
        }
    }

    internal void EnqueueCompat(MethodInfo method) =>
        _startup.Enqueue(new(method.MetadataToken, method.MethodHandle), (0, Count++));

    // Materialize outside _gate: the render thread can submit a narrower
    // request without waiting on reflection, IL decoding or native compilation.
    private Queue<Work> Expand(Type owner)
    {
        var jobs = new Queue<Work>();
        foreach (var item in _profile.MethodsForOwner(owner))
        {
            if (PatchedEntry(item)) continue;
            jobs.Enqueue(new(item.Target.MetadataToken, item.Target.MethodHandle));
        }
        return jobs;
    }

    private void ReleaseLocked()
    {
        _rooms.Clear();
        _pools.Clear();
        _startup.Clear();
        _startup.TrimExcess();
        _pending.Clear();
        _scanned.Clear();
        _claimed.Clear();
        _claimed.TrimExcess();
        _profile = null;
        _patched = null;
    }

    // Budgets count unique attempts, not requests. Promoting an already queued
    // card cannot spend two grants or charge the remaining startup budget.
    private bool ClaimLocked(Work work)
    {
        if (!_claimed.Add(work.Handle)) return false;
        if (++_attempted == TotalBudget) ReleaseLocked();
        return true;
    }

    internal bool TryTake(out Work job)
    {
        while (true)
        {
            Type owner;
            lock (_gate)
            {
                while (_selecting) Monitor.Wait(_gate);
                job = default;
                if (_attempted == TotalBudget) return false;
                // Room > learned > compat > character/act > remaining core.
                if (_rooms.Count == 0 && _startup.TryPeek(out _, out var priority) &&
                    (priority.Rank <= 0 || _pools.Count == 0))
                {
                    job = _startup.Dequeue();
                    if (!ClaimLocked(job)) continue;
                    if (++_startupAttempts == StartupBudget || _startup.Count == 0)
                    {
                        _startup.Clear();
                        _startup.TrimExcess();
                    }
                    return true;
                }
                var batches = _rooms.Count != 0 ? _rooms : _pools;
                if (!batches.TryPeek(out var batch)) return false;
                if (batch.At == batch.Owners.Length || batch.Remaining == 0)
                {
                    batches.Dequeue();
                    continue;
                }
                owner = batch.Owners[batch.At];
                if (_pending.TryGetValue(owner, out var jobs))
                {
                    job = jobs.Dequeue();
                    if (jobs.Count == 0) _pending.Remove(owner);
                    if (!ClaimLocked(job)) continue;
                    batch.Remaining--;
                    return true;
                }
                if (!_scanned.Add(owner)) { batch.At++; continue; }
                _selecting = true;
            }

            Queue<Work> selected = null;
            try { selected = Expand(owner); }
            catch (Exception error) when (error is TypeLoadException or MissingMemberException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"[STS2Mobile] Combat JIT skipped {owner.Name}: {error.Message}");
            }
            finally
            {
                lock (_gate)
                {
                    if (selected?.Count > 0) _pending.Add(owner, selected);
                    _selecting = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    internal Thread[] EnqueueOwners(HashSet<Type> owners, bool room)
    {
        lock (_gate)
        {
            if (_attempted == TotalBudget) return Array.Empty<Thread>();
            Type[] snapshot = null;
            int count = 0;
            foreach (Type owner in owners)
            {
                if (owner == null || (_scanned.Contains(owner) && !_pending.ContainsKey(owner) && !_selecting)) continue;
                snapshot ??= new Type[owners.Count];
                snapshot[count++] = owner;
            }
            if (snapshot == null) return Array.Empty<Thread>();
            Array.Resize(ref snapshot, count);
            (room ? _rooms : _pools).Enqueue(new(snapshot, room ? RoomBudget : PoolBudget));
            return StartWorkersLocked();
        }
    }

    internal Thread[] StartBackground()
    {
        lock (_gate) return StartWorkersLocked();
    }

    private Thread[] StartWorkersLocked()
    {
        if (_workers != 0 || !HasWorkLocked()) return Array.Empty<Thread>();
        _workers = Environment.ProcessorCount >= 8 ? 2 : 1;
        var threads = new Thread[_workers];
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() => CompileRemaining(start))
            {
                Name = $"STS2 JIT {i + 1}", IsBackground = true, Priority = ThreadPriority.BelowNormal
            };
            threads[i].Start();
        }
        return threads;
    }

    private bool HasWorkLocked() => _rooms.Count != 0 || _pools.Count != 0 || _startup.Count != 0;

    private void CompileRemaining(long start)
    {
        bool nice = SetPriority(0, 0, 10) == 0;
        int compiled = 0;
        while (true)
        {
            while (TryTake(out var job))
                if (Compile(job.Handle)) compiled++;
            lock (_gate)
            {
                // Retire under the same lock as submissions. A late selection
                // must either wake this cohort or start the next one.
                if (HasWorkLocked()) continue;
                _compiled += compiled;
                if (--_workers != 0) return;
                break;
            }
        }
        Console.Error.WriteLine($"[STS2Mobile] Background combat JIT complete: startup={StartupAttempts}/{StartupBudget} attempted={BackgroundAttempted} compiled={BackgroundCompiled} total_budget={TotalBudget} nice_applied={nice} elapsed_ms={(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds}");
    }
}
