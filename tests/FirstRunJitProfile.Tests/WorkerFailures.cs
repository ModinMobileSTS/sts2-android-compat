using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using STS2Mobile.Patches;

internal static partial class Program
{
    private sealed class FailingMetadata(Type owner) : TypeDelegator(owner)
    {
        public override Module Module => throw new OutOfMemoryException();
    }

    private static void ExerciseWorkerFailures(Assembly game)
    {
        Type bash = game.GetType(Core + "Models.Cards.Bash", true);
        Type zap = game.GetType(Core + "Models.Cards.Zap", true);
        Type orb = game.GetType(Core + "Models.Orbs.LightningOrb", true);
        Type acrobatics = game.GetType(Core + "Models.Cards.Acrobatics", true);
        var compat = typeof(Program).GetMethod(nameof(ForegroundOnly), Declared);

        void CheckStopped(CombatJitPlan plan, int attempts)
        {
            if (CombatJitPlan.WaitCoveredAsync(() => plan.Busy, () => true,
                () => throw new InvalidOperationException("Waited for a missing JIT worker"), 900).GetAwaiter().GetResult() != 0 ||
                !plan.Cancelled || !plan.Exhausted || plan.BackgroundAttempted != attempts || plan.ScannedOwners != 0 ||
                plan.TryTake(out _) || plan.EnqueueCompat(compat) || plan.QueueDraw(bash) || plan.QueueOwners(new() { zap }, true) ||
                plan.EnqueueOwners(new() { orb }, false).Count != 0 || plan.StartBackground().Count != 0 || plan.Busy)
                throw new InvalidOperationException("Failed JIT cohort retained work or admitted a retry");
        }

        foreach (bool failCreate in new[] { true, false })
        foreach (int slot in new[] { 1, 2 })
        {
            int launches = 0;
            using var release = new ManualResetEventSlim();
            bool Fail() => launches == slot || launches == 4;
            var plan = new CombatJitPlan(game, new(), startupBudget: 16, totalBudget: 1024)
            {
                ProcessorCount = 8,
                CreateThread = run =>
                {
                    launches++;
                    if (failCreate && Fail()) throw new OutOfMemoryException();
                    return new Thread(() => { release.Wait(); run(); });
                },
                StartThread = thread =>
                {
                    if (!failCreate && Fail()) throw new OutOfMemoryException();
                    thread.Start();
                }
            };
            plan.Discover();
            var workers = plan.StartBackground();
            if (slot == 1)
            {
                CheckStopped(plan, 0);
                if (workers.Count != 0 || launches != 1) throw new InvalidOperationException("Retried first worker");
                continue;
            }
            // Hold the one real worker before TryTake. Another room and hand
            // must be serviced by it, not by a replacement or a phantom slot.
            try
            {
                if (workers.Count != 1 || !plan.Busy || plan.BackgroundAttempted != 0 || !plan.QueueDraw(bash) ||
                    plan.StartBackground().Count != 0 || plan.EnqueueOwners(new() { zap }, true).Count != 0)
                    throw new InvalidOperationException("Lost the surviving worker or started another cohort");
                int frames = CombatJitPlan.WaitCoveredAsync(() => plan.Busy, () => true, () =>
                {
                    release.Set();
                    Join(workers);
                    return Task.CompletedTask;
                }, 900).GetAwaiter().GetResult();
                if (frames != 1 || plan.Busy || plan.Cancelled || plan.StartupAttempts != 16 || plan.ScannedOwners != 2 ||
                    plan.BackgroundAttempted <= 16 || plan.BackgroundAttempted != plan.BackgroundCompiled)
                    throw new InvalidOperationException("Partial cohort failed to publish startup and live work");
            }
            finally { release.Set(); }

            int before = plan.BackgroundAttempted;
            var next = plan.EnqueueOwners(new() { orb }, false);
            Join(next);
            if (launches != 3 || next.Count != 1 || plan.Busy || plan.BackgroundCompiled <= before || !plan.QueueDraw(acrobatics))
                throw new InvalidOperationException("Reduced JIT concurrency was not preserved on resubmission");
            before = plan.BackgroundAttempted;
            if (plan.StartBackground().Count != 0) throw new InvalidOperationException("Reported an unstarted draw worker");
            CheckStopped(plan, before);
            if (launches != 4) throw new InvalidOperationException("Retried after losing the last worker");
        }

        var cancelled = new CombatJitPlan(game, new()) { ProcessorCount = 8 };
        Join(cancelled.EnqueueOwners(new() { new FailingMetadata(bash) }, true));
        CheckStopped(cancelled, 0);

        var unexpected = new ThreadStateException("invalid launch");
        var broken = new CombatJitPlan(game, new()) { StartThread = _ => throw unexpected };
        broken.EnqueueCompat(compat);
        try { broken.StartBackground(); throw new InvalidOperationException("Masked an unrelated thread error"); }
        catch (ThreadStateException error) when (error == unexpected) { }
        CheckStopped(broken, 0);
        Console.WriteLine("JIT worker failures ok: create/start slots 1+2, degraded restart, cancellation, error propagation");
    }
}
