using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;

namespace CombatHotPathTests;

internal static class HandAnimationStepsTest
{
    internal static void Run(Harmony harmony)
    {
        if (PerformanceGameBuild.Series(typeof(NHandCardHolder).Assembly) == 103)
        {
            if (HandAnimationSteps.TryInstall(harmony))
                throw new InvalidOperationException("Direct signal waits must not be rewritten as helper awaits.");
            return;
        }
        if (!HandAnimationSteps.TryInstall(harmony)) throw new InvalidOperationException("Hand animation patch unavailable.");
        foreach (string name in new[] { "AnimPosition", "AnimScale", "AnimAngle" })
        {
            var entry = AccessTools.DeclaredMethod(typeof(NHandCardHolder), name);
            var type = entry.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType;

            // Resume the actual game state machine after ProcessFrame with no
            // live holder. No native tree or Godot objects are needed here.
            Task Resume(CancellationTokenSource token)
            {
                var machine = (IAsyncStateMachine)Activator.CreateInstance(type);
                AccessTools.DeclaredField(type, "<>1__state").SetValue(machine, 1);
                AccessTools.DeclaredField(type, "cancelToken").SetValue(machine, token);
                machine.MoveNext();
                var builder = (AsyncTaskMethodBuilder)AccessTools.DeclaredField(type, "<>t__builder").GetValue(machine);
                return builder.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }

            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            cancelled.Dispose(); // A second CancelAsync would fault.
            Resume(cancelled).GetAwaiter().GetResult();

            using var detached = new CancellationTokenSource();
            Resume(detached).GetAwaiter().GetResult();
            if (!detached.IsCancellationRequested) throw new InvalidOperationException($"{name} missed tree exit.");

            using var failing = new CancellationTokenSource();
            var error = new InvalidOperationException(name);
            using var callback = failing.Token.Register(() => throw error);
            try
            {
                Resume(failing).GetAwaiter().GetResult();
                throw new InvalidOperationException($"{name} did not await cancellation callbacks.");
            }
            catch (AggregateException failure) when (failure.InnerException == error) { }
        }
    }
}
