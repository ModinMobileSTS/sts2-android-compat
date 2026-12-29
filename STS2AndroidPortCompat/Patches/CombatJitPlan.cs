using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace STS2Mobile.Patches;

// Only metadata snapshots cross the selection boundary. The workers use CLR
// metadata and the VM's method preparation API, never Godot or Harmony.
internal sealed class CombatJitPlan
{
    internal const int DefaultStartupBudget = 5000;
    internal const int DefaultTotalBudget = 7000;
    // Reserve headroom for cards, encounters and mods instead of eagerly
    // preparing the entire catalogue on top of CoreCLR's own tiering workers.
    internal const int CoreStartupBudget = 3072;
    internal const int CoreTotalBudget = 5500;
    private const int ReplayBudget = 1024;
    private const int AsyncReplayBudget = 384;
    internal const int PoolBudget = 500;
    internal const int RoomBudget = 200;
    internal readonly record struct Work(RuntimeMethodHandle Handle, int Token, bool Observer = false);
    internal readonly record struct Workers(Thread First, Thread Second)
    {
        internal int Count => First == null ? 0 : Second == null ? 1 : 2;
    }

    // Fill from both ends so even a large stock pool cannot hide the selected
    // mod character. Mods go first but can use at most half of this batch.
    private sealed class Selection(int capacity, int budget)
    {
        internal readonly Type[] Owners = new Type[capacity];
        internal int At, StockEnd, ModStart = capacity, ModAt = capacity;
        internal int Remaining = budget, ModRemaining = budget / 2;
    }

    private readonly object _gate = new();
    private readonly Queue<Selection> _rooms = new(), _pools = new();
    private readonly Queue<Selection> _hand = new();
    private readonly HashSet<Type> _drawn = new();
    private readonly PriorityQueue<Work, (int Rank, int Order)> _startup = new();
    private readonly HashSet<RuntimeMethodHandle> _claimed = new();
    private readonly HashSet<Type> _scanned = new();
    // At most the tail of an interrupted owner, not every method of a pool.
    private readonly Dictionary<Type, Queue<Work>> _pending = new();
    private FirstRunJitProfile _profile;
    private JitCallEdges _edges;
    private readonly Assembly _game;
    private readonly JitModScope _mods;
    private HashSet<(Module, int)> _patched;
    private bool _selecting, _singleWorker;
    private volatile bool _cancelled;
    private int _workers, _compiled, _attempted, _startupAttempts, _modAttempts;
    private int _learned, _dispatchers, _startupEdges, _observers, _observerEdges, _firstPlay;

    internal CombatJitPlan(Assembly game, HashSet<(Module, int)> patched, JitModScope mods = null,
        int startupBudget = DefaultStartupBudget, int totalBudget = DefaultTotalBudget)
    {
        _game = game;
        _mods = mods;
        _profile = new FirstRunJitProfile(game, mods);
        _edges = new JitCallEdges(game);
        _patched = patched;
        TotalBudget = totalBudget;
        StartupBudget = Math.Min(startupBudget, totalBudget);
        ModBudget = Math.Min(1000, totalBudget / 5);
    }

    internal int ProcessorCount { private get; init; } = Environment.ProcessorCount;
    internal Func<ThreadStart, Thread> CreateThread { private get; init; } = static run => new Thread(run);
    internal Action<Thread> StartThread { private get; init; } = static thread => thread.Start();
    internal int StartupBudget { get; private set; }
    internal int TotalBudget { get; private set; }
    internal int ModBudget { get; }
    internal int ModAttempts => Volatile.Read(ref _modAttempts);
    internal bool Allows(Assembly assembly) => assembly == _game || (ModAttempts < ModBudget && _mods?.Contains(assembly) == true);
    internal int Count { get; private set; }
    internal int Patched { get; private set; }
    internal int StartupAttempts => Volatile.Read(ref _startupAttempts);
    internal int BackgroundCompiled => Volatile.Read(ref _compiled);
    internal int BackgroundAttempted => Volatile.Read(ref _attempted);
    internal bool Cancelled => _cancelled;
    internal bool Exhausted => Cancelled || BackgroundAttempted >= TotalBudget;
    internal int ScannedOwners { get { lock (_gate) return _scanned.Count; } }
    internal string Coverage => $"dispatchers={_dispatchers} learned={_learned} edges={_startupEdges} patched={Patched} observers={_observers} observer_edges={_observerEdges} first_play={_firstPlay}";
    // Attempts include the last jobs *before* they publish code. Awaiting an
    // empty queue or Exhausted here would leak the slowest job into gameplay.
    internal bool Busy => Volatile.Read(ref _workers) != 0;

    internal static async Task<int> WaitCoveredAsync(Func<bool> pending, Func<bool> covered, Func<Task> draw, int budgetMs)
    {
        long start = Environment.TickCount64;
        int frames = 0;
        while (pending() && Environment.TickCount64 - start < budgetMs && covered())
        {
            await draw();
            frames++;
        }
        return frames;
    }
    internal RuntimeMethodHandle GameAnchor { get; private set; }

    [DllImport("libmonosgen-2.0.so", EntryPoint = "mono_sts2_prejit_method_v1")]
    private static extern int Prejit(IntPtr method);

    [DllImport("libc", EntryPoint = "setpriority", SetLastError = true)]
    private static extern int SetPriority(int which, int who, int priority);

    internal static bool Supported()
    {
        if (!ManagedRuntime.IsMono) return RuntimeFeature.IsDynamicCodeCompiled;
        try { return Prejit(IntPtr.Zero) == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    // Callers admit only closed, managed, unpatched methods and never .cctor.
    // The handle already describes the closed instantiation, including its owner.
    internal static bool Compile(RuntimeMethodHandle method)
    {
        if (ManagedRuntime.IsMono) return Prejit(method.Value) != 0;
        try
        {
            RuntimeHelpers.PrepareMethod(method);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or TypeLoadException or MissingMemberException
            or BadImageFormatException or InvalidProgramException or NotSupportedException or MemberAccessException
            or System.IO.FileNotFoundException or System.IO.FileLoadException)
        {
            // A missing optional dependency must not terminate a compiler thread.
            return false;
        }
    }

    private bool IsPatched(MethodBase method) => _patched.Contains((method.Module, method.MetadataToken));
    private bool PatchedEntry(FirstRunJitProfile.Candidate item) => IsPatched(item.Target) ||
        (item.Entry != item.Target && IsPatched(item.Entry));

    // Startup discovery finishes before publication. A MethodDef token never
    // identifies a closed generic method or the type argument of a node pool.
    internal void Discover(LearnedJitProfile learned = null, HashSet<(Guid, int)> observers = null)
    {
        var seen = new HashSet<RuntimeMethodHandle>();
        var roots = new List<FirstRunJitProfile.Candidate>();
        var selection = new List<FirstRunJitProfile.Candidate>();
        var secondary = new List<FirstRunJitProfile.Candidate>();
        // CoreCLR misses come from methods *outside* the last warm set. Replacing
        // the tail of that set every launch just trades one set of stalls for another.
        bool overlay = !ManagedRuntime.IsMono && learned?.HasReplay == true;
        if (learned != null && !overlay)
            foreach (var item in _profile.LearnedMethods(learned.Tokens)) Index(item, true);
        foreach (var item in _profile.StartupMethods()) Index(item, false);

        void Index(FirstRunJitProfile.Candidate item, bool replay)
        {
            MethodBase target = item.Target;
            if (PatchedEntry(item)) { Patched++; return; }
            if (!seen.Add(target.MethodHandle)) return;
            if (Count == 0) GameAnchor = target.MethodHandle;
            int cost = overlay || target.IsGenericMethod || target.DeclaringType.IsGenericType ? 0 : learned?.Cost(target.MetadataToken) ?? 0;
            if (!overlay && learned != null && item.Entry != target && !target.DeclaringType.IsGenericType)
                cost = Math.Max(cost, learned.Cost(target.DeclaringType.MetadataToken));
            if (cost > 0) _learned++;
            bool opensSelection = !replay && FirstRunJitProfile.OpensSelection(item.Entry);
            if (replay) roots.Add(item);
            else if (opensSelection) selection.Add(item);
            else if (FirstRunJitProfile.FirstTurn(item.Entry) && !item.Entry.IsSpecialName)
            {
                // Don't let hundreds of unrelated hook definitions displace
                // the first attack, damage application and initial hand.
                if (item.Entry.DeclaringType.Name != "Hook" || item.Entry.Name is "BeforeAttack" or "AfterAttack" or
                    "BeforeCardPlayed" or "AfterCardPlayed" or "AfterCardDrawn" or "AfterDamageGiven" or "AfterDamageReceived")
                    roots.Add(item);
                else secondary.Add(item);
            }
            if (FirstRunJitProfile.IsDispatcher(target)) _dispatchers++;
            _startup.Enqueue(new(target.MethodHandle, target.MetadataToken),
                (cost > 0 ? -cost : replay || opensSelection ? 1 : FirstRunJitProfile.Priority(item.Entry), Count++));
        }
        learned?.FinishRanking();
        // Do not let a large generic family consume all of startup. Only add
        // missing handles; reference-type sharing itself is decided by the VM.
        int allowance = Math.Min(1152, StartupBudget / 4);
        // Reserve at most 1/16 of the edge allowance, shared between reward
        // and deck continuations. Other edges retain the remainder.
        int limit = allowance / 16;
        foreach (var root in selection) ExpandRoot(root);
        limit = allowance;
        foreach (var root in roots) ExpandRoot(root);
        if (_startupEdges < allowance)
            foreach (var root in secondary) ExpandRoot(root);
        if (_mods != null && observers != null) AddObservers(observers, seen);
        if (overlay) AddReplay(learned, seen);

        void ExpandRoot(FirstRunJitProfile.Candidate root)
        {
            if (_startupEdges >= limit) return;
            foreach (var edge in _edges.From(root))
            {
                var target = edge.Target;
                if (target.Module == _game.ManifestModule && target.DeclaringType.Namespace?.StartsWith(
                    "MegaCrit.Sts2.Core.Models.", StringComparison.Ordinal) == true) continue;
                if (PatchedEntry(edge) || !seen.Add(target.MethodHandle)) continue;
                _startup.Enqueue(new(target.MethodHandle, target.MetadataToken), (1, Count++));
                if (++_startupEdges == limit) break;
            }
        }
    }

    // Use a bounded share of existing startup and MOD quotas. Prefer actual
    // installed callbacks and their continuations to their direct callees.
    private void AddObservers(HashSet<(Guid, int)> callbacks, HashSet<RuntimeMethodHandle> seen)
    {
        var modules = _mods.ObserverModules();
        var roots = new List<FirstRunJitProfile.Candidate>();
        // The first-play profile is CoreCLR-only. Charge the same two hard
        // limits as callbacks, without recursively expanding any of its IL.
        int remaining = ManagedRuntime.IsMono ? 0 : Math.Min(StartupBudget / 8, ModBudget / 2);
        foreach (var module in modules.Values)
        {
            if (remaining == 0) break;
            if (module == null) continue;
            foreach (var method in FirstRunJitProfile.FirstPlayMethods(module))
            {
                Add(method, false, firstPlay: true);
                if (remaining == 0) break;
            }
        }
        remaining = Math.Min(StartupBudget / 16, ModBudget / 4);
        foreach (var (id, token) in callbacks)
        {
            if (remaining == 0) return;
            if (token >> 24 != 0x06 || !modules.TryGetValue(id, out var module) || module == null) continue;
            try
            {
                if (module.ResolveMethod(token) is MethodInfo callback && callback.Module == module) Add(callback, true);
            }
            catch (Exception error) when (FirstRunJitProfile.UnavailableObserver(error)) { }
        }
        foreach (var root in roots)
        {
            if (remaining == 0) return;
            try
            {
                foreach (var method in JitCallEdges.ObserverCalls(root))
                {
                    Add(method, false);
                    if (remaining == 0) return;
                }
            }
            catch (Exception error) when (FirstRunJitProfile.UnavailableObserver(error)) { }
        }

        void Add(MethodInfo method, bool callback, bool firstPlay = false)
        {
            try
            {
                foreach (var item in _profile.ObserverMethods(method, callback))
                {
                    if (PatchedEntry(item)) { Patched++; continue; }
                    var target = item.Target;
                    if (!seen.Add(target.MethodHandle)) continue;
                    if (firstPlay) _firstPlay++;
                    else if (callback) { roots.Add(item); _observers++; }
                    else _observerEdges++;
                    _startup.Enqueue(new(target.MethodHandle, target.MetadataToken, Observer: true), (0, Count++));
                    if (--remaining == 0) return;
                }
            }
            catch (Exception error) when (FirstRunJitProfile.UnavailableObserver(error)) { }
        }
    }

    private void AddReplay(LearnedJitProfile profile, HashSet<RuntimeMethodHandle> catalogue)
    {
        var promoted = new HashSet<RuntimeMethodHandle>();
        int helpers = 0;
        foreach (var item in _profile.LearnedMethods(profile.Tokens))
        {
            if (PatchedEntry(item)) { Patched++; continue; }
            var target = item.Target;
            int hint = item.Target == item.Entry ? 0 : profile.Cost(target.DeclaringType.MetadataToken);
            int cost = Math.Max(hint, profile.Cost(target.MetadataToken));
            if (cost > 0 && _learned < ReplayBudget && Promote(target, cost)) _learned++;
            if (hint == 0 || helpers == AsyncReplayBudget) continue;
            // A TypeDef hint also needs the closed builder helpers from its IL.
            // Keep these separate from the first-turn edge allowance.
            foreach (var edge in _edges.From(item))
            {
                if (edge.Target.Module != typeof(object).Module || PatchedEntry(edge)) continue;
                if (Promote(edge.Target, hint) && ++helpers == AsyncReplayBudget) break;
            }
        }
        int extra = _learned + helpers;
        StartupBudget += extra;
        TotalBudget += extra;
        _startupEdges += helpers;

        bool Promote(MethodBase method, int rank)
        {
            var handle = method.MethodHandle;
            if (!promoted.Add(handle)) return false;
            // An existing job may be outside the cutoff. Its later, lower-ranked
            // queue entry is free: ClaimLocked charges only the first handle.
            _startup.Enqueue(new(handle, method.MetadataToken), (-rank, promoted.Count));
            if (catalogue.Add(handle)) Count++;
            return true;
        }
    }

    internal bool EnqueueCompat(MethodInfo method)
    {
        if (Exhausted || IsPatched(method) || method.ContainsGenericParameters || !FirstRunJitProfile.HasManagedBody(method)) return false;
        _startup.Enqueue(new(method.MethodHandle, method.MetadataToken), (0, Count++));
        return true;
    }

    // Materialize outside _gate: the render thread can submit a narrower
    // request without waiting on reflection, IL decoding or native compilation.
    private Queue<Work> Expand(Type owner, int limit)
    {
        var jobs = new Queue<Work>();
        var other = new Queue<Work>();
        var seen = new HashSet<RuntimeMethodHandle>();
        foreach (var item in _profile.MethodsForOwner(owner))
        {
            if (PatchedEntry(item)) continue;
            bool action = item.Entry.Name is "OnPlay" or "OnUse" or "OnDraw" || item.Target != item.Entry;
            var target = item.Target;
            // _selecting gives this worker exclusive access to the claimed set
            // while expanding. Cached edges must not eat a truncated tail.
            if (!_claimed.Contains(target.MethodHandle) && seen.Add(target.MethodHandle))
                (action ? jobs : other).Enqueue(new(target.MethodHandle, target.MetadataToken));
            if (action && owner.Assembly == _game)
            {
                foreach (var edge in _edges.From(item))
                {
                    if (PatchedEntry(edge) || _claimed.Contains(edge.Target.MethodHandle) || !seen.Add(edge.Target.MethodHandle)) continue;
                    jobs.Enqueue(new(edge.Target.MethodHandle, edge.Target.MetadataToken));
                    if (jobs.Count >= limit) break;
                }
            }
            if (jobs.Count >= limit || other.Count >= limit) break;
        }
        while (jobs.Count < limit && other.TryDequeue(out var job)) jobs.Enqueue(job);
        return jobs;
    }

    private void ReleaseLocked()
    {
        _rooms.Clear();
        _hand.Clear();
        _drawn.Clear();
        _edges = null;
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
            int limit;
            lock (_gate)
            {
                while (_selecting) Monitor.Wait(_gate);
                job = default;
                if (Exhausted) return false;
                // Live hand > room > learned > compat > character/act > remaining core.
                if (_hand.Count == 0 && _rooms.Count == 0 && _startup.TryPeek(out _, out var priority) &&
                    (priority.Rank <= 0 || _pools.Count == 0))
                {
                    job = _startup.Dequeue();
                    if (job.Observer && _modAttempts == ModBudget || !ClaimLocked(job)) continue;
                    if (job.Observer) _modAttempts++;
                    if (++_startupAttempts == StartupBudget || _startup.Count == 0)
                    {
                        _startup.Clear();
                        _startup.TrimExcess();
                    }
                    return true;
                }
                var batches = _hand.Count != 0 ? _hand : _rooms.Count != 0 ? _rooms : _pools;
                if (!batches.TryPeek(out var batch)) return false;
                bool mod = batch.ModAt > batch.ModStart && batch.ModRemaining > 0 && _modAttempts < ModBudget;
                if ((!mod && batch.At == batch.StockEnd) || batch.Remaining == 0)
                {
                    batches.Dequeue();
                    continue;
                }
                owner = batch.Owners[mod ? batch.ModAt - 1 : batch.At];
                if (_pending.TryGetValue(owner, out var jobs))
                {
                    job = jobs.Dequeue();
                    if (jobs.Count == 0) _pending.Remove(owner);
                    if (!ClaimLocked(job)) continue;
                    batch.Remaining--;
                    if (mod) { batch.ModRemaining--; _modAttempts++; }
                    return true;
                }
                if (!_scanned.Add(owner))
                {
                    if (mod) batch.ModAt--;
                    else batch.At++;
                    continue;
                }
                limit = mod ? ModBudget - _modAttempts : TotalBudget - _attempted;
                _selecting = true;
            }

            Queue<Work> selected = null;
            try { selected = Expand(owner, limit); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // One broken mod dependency or attribute must not end the cohort.
                Console.Error.WriteLine($"[STS2Mobile] Combat JIT skipped {owner.Name}: {error.GetType().Name}");
            }
            finally
            {
                lock (_gate)
                {
                    _selecting = false;
                    Monitor.PulseAll(_gate);
                    if (!Cancelled && selected?.Count > 0) _pending.Add(owner, selected);
                }
            }
        }
    }

    internal bool QueueOwners(HashSet<Type> owners, bool room)
    {
        lock (_gate)
        {
            if (Exhausted) return false;
            Selection batch = null;
            foreach (Type owner in owners)
            {
                if (owner == null || (_scanned.Contains(owner) && !_pending.ContainsKey(owner) && !_selecting)) continue;
                if (!Allows(owner.Assembly)) continue;
                batch ??= new Selection(owners.Count, room ? RoomBudget : PoolBudget);
                if (owner.Assembly != _game) batch.Owners[--batch.ModStart] = owner;
                else batch.Owners[batch.StockEnd++] = owner;
            }
            if (batch == null) return false;
            (room ? _rooms : _pools).Enqueue(batch);
            return true;
        }
    }

    // The draw observer never walks IL or retains the card. Promote even the
    // unfinished tail of a pool owner, but only once per actual card type.
    internal bool QueueDraw(Type owner)
    {
        lock (_gate)
        {
            if (Exhausted || (_scanned.Contains(owner) && !_pending.ContainsKey(owner) && !_selecting) ||
                !Allows(owner.Assembly) || _hand.Count >= 32 || !_drawn.Add(owner)) return false;
            var batch = new Selection(1, 32);
            if (owner.Assembly == _game) batch.StockEnd = 1;
            else batch.ModStart = 0;
            batch.Owners[0] = owner;
            _hand.Enqueue(batch);
            return true;
        }
    }

    internal Workers EnqueueOwners(HashSet<Type> owners, bool room) =>
        QueueOwners(owners, room) ? StartBackground() : default;

    internal Workers StartBackground()
    {
        lock (_gate)
        {
            if (_workers != 0 || Exhausted || !HasWorkLocked()) return default;
            Thread first = null, second = null;
            try
            {
                long start = Stopwatch.GetTimestamp();
                ThreadStart run = () => CompileRemaining(start);
                first = LaunchLocked(run, "STS2 JIT 1");
                if (!_singleWorker && _hand.Count == 0 && ProcessorCount >= 8)
                    second = LaunchLocked(run, "STS2 JIT 2");
            }
            catch (Exception error) when (error is OutOfMemoryException or ThreadStartException { InnerException: OutOfMemoryException })
            {
                // Keep a live compiler, but never retry the missing slot on
                // every new room or draw. No compiler means no future work.
                _singleWorker = true;
                Console.Error.WriteLine(first == null
                    ? "[STS2Mobile] Combat JIT disabled: insufficient memory to start a worker."
                    : "[STS2Mobile] Combat JIT limited to one worker: insufficient memory for a second.");
            }
            finally
            {
                if (_workers == 0)
                {
                    _cancelled = true;
                    ReleaseLocked();
                }
            }
            return new(first, second);
        }
    }

    private Thread LaunchLocked(ThreadStart run, string name)
    {
        var thread = CreateThread(run);
        thread.Name = name;
        thread.IsBackground = true;
        thread.Priority = ThreadPriority.BelowNormal;
        StartThread(thread);
        // TryTake and retirement need this same lock, so even a fast worker
        // cannot leave before its successful Start has been accounted for.
        _workers++;
        return thread;
    }

    private bool HasWorkLocked() => _hand.Count != 0 || _rooms.Count != 0 || _pools.Count != 0 || _startup.Count != 0;

    private void CompileRemaining(long start)
    {
        bool nice = SetPriority(0, 0, 10) == 0;
        int compiled = 0;
        while (true)
        {
            try
            {
                while (TryTake(out var job))
                    if (Compile(job.Handle)) compiled++;
            }
            catch (OutOfMemoryException)
            {
                // The other compiler may still be expanding an owner outside
                // the lock. Only the last worker can release its metadata.
                _cancelled = true;
            }
            lock (_gate)
            {
                // Retire under the same lock as submissions. A late selection
                // must either wake this cohort or start the next one.
                if (!Cancelled && HasWorkLocked()) continue;
                _compiled += compiled;
                if (--_workers != 0) return;
                if (Cancelled) ReleaseLocked();
                break;
            }
        }
        Console.Error.WriteLine(Cancelled ? "[STS2Mobile] Combat JIT cancelled: insufficient memory during preparation." :
            $"[STS2Mobile] Background combat JIT complete: startup={StartupAttempts}/{StartupBudget} mods={ModAttempts}/{ModBudget} attempted={BackgroundAttempted} compiled={BackgroundCompiled} total_budget={TotalBudget} nice_applied={nice} elapsed_ms={(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds}");
    }
}
