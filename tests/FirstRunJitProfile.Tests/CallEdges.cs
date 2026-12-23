using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using STS2Mobile.Patches;
using Candidate = STS2Mobile.Patches.FirstRunJitProfile.Candidate;

internal static partial class Program
{
    private static void ExerciseCallEdges(Assembly game)
    {
        var edges = new JitCallEdges(game);
        Type Stock(string path) => game.GetType(Core + path, true);
        Candidate Async(string path, string name)
        {
            var entry = Stock(path).GetMethods(Declared).Single(m => m.Name == name &&
                m.IsDefined(typeof(AsyncStateMachineAttribute), false));
            var state = entry.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType;
            return new(entry, state.GetMethod("MoveNext", Declared));
        }

        var bash = Async("Models.Cards.Bash", "OnPlay");
        var state = bash.Target.DeclaringType;
        var start = edges.From(new(bash.Entry, bash.Entry)).ToArray();
        var builder = start.Single(e => e.Target.DeclaringType == typeof(AsyncTaskMethodBuilder) && e.Target.Name == "Start");
        if (builder.Entry != bash.Entry || !builder.Target.GetGenericArguments().SequenceEqual(new[] { state }) ||
            !start.Any(e => e.Entry == builder.Target && e.Target.DeclaringType.FullName == "System.Runtime.CompilerServices.AsyncMethodBuilderCore" &&
                e.Target.Name == "Start" && e.Target.GetGenericArguments() is [Type t] && t == state) ||
            start.Any(e => e.Target.Module == game.ManifestModule))
            throw new InvalidOperationException("OnPlay did not stay on its own closed Start path");

        var body = edges.From(bash).ToArray();
        var power = Stock("Models.Powers.VulnerablePower");
        var attack = Stock("Commands.Builders.AttackCommand");
        foreach (var result in new[] { attack, power })
        {
            var awaitCall = body.Single(e => e.Target.DeclaringType == typeof(AsyncTaskMethodBuilder) &&
                e.Target.Name == "AwaitUnsafeOnCompleted" && e.Target.GetGenericArguments() is [Type awaiter, Type machine] &&
                machine == state && awaiter.GetGenericTypeDefinition() == typeof(TaskAwaiter<>) && awaiter.GetGenericArguments()[0] == result);
            if (awaitCall.Entry != bash.Entry || !body.Any(e => e.Entry == awaitCall.Target && e.Target.IsStatic &&
                e.Target.Name == "AwaitUnsafeOnCompleted" && e.Target.GetGenericArguments().SequenceEqual(awaitCall.Target.GetGenericArguments())) ||
                !body.Any(e => e.Entry == awaitCall.Target && e.Target.Name == "GetStateMachineBox" &&
                    e.Target.GetGenericArguments() is [Type machine] && machine == state))
                throw new InvalidOperationException($"Lost builder forwarding context or patch veto for {result}");
        }
        var apply = (MethodInfo)body.Single(e => e.Target.DeclaringType == Stock("Commands.PowerCmd") && e.Target.Name == "Apply").Target;
        if (apply.GetGenericArguments() is not [Type applied] || applied != power ||
            !body.Any(e => e.Target.DeclaringType == attack && e.Target.Name == "Execute"))
            throw new InvalidOperationException("Lost Bash's attack or its exact power command");

        // The same generic argument travels through !!0 in Apply<T> and !0
        // in the resulting state machine. Neither may resolve to the open type.
        var command = new FirstRunJitProfile(game).MethodsForOwner(power).Single(e =>
            e.Entry.MethodHandle == apply.MethodHandle && e.Target.Name == "MoveNext");
        if (!edges.From(new(apply, apply)).Any(e => e.Target.Name == "Start" &&
                e.Target.GetGenericArguments() is [Type m] && m == command.Target.DeclaringType) ||
            !edges.From(command).Any(e => e.Target.Name == "AwaitUnsafeOnCompleted" && e.Entry == command.Entry &&
                e.Target.GetGenericArguments() is [_, Type m] && m == command.Target.DeclaringType))
            throw new InvalidOperationException("Lost the closed Apply<T> context in entry or continuation");

        var play = edges.From(Async("Models.CardModel", "OnPlayWrapper")).ToArray();
        var queue = edges.From(Async("Combat.CombatManager", "WaitUntilQueueIsEmptyOrWaitingOnNonPlayerDrivenAction")).ToArray();
        if (!play.Any(e => e.Target.DeclaringType.Name == "<>c" && e.Target.Name.StartsWith("<OnPlayWrapper>b__", StringComparison.Ordinal)) ||
            !queue.Any(e => e.Target.DeclaringType.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal) &&
                e.Target.Name.Contains("g__", StringComparison.Ordinal)))
            throw new InvalidOperationException("Lost a noncapturing lambda or captured local function via ldftn");

        foreach (var edge in start.Concat(body).Concat(play).Concat(queue))
        {
            var target = edge.Target;
            bool valid = target.Module == game.ManifestModule
                ? edge.Entry == target && FirstRunJitProfile.IsSafeMethod(target, game)
                : target.Module == typeof(object).Module && target.IsGenericMethod &&
                    target.Name is "Start" or "AwaitUnsafeOnCompleted" or "AwaitOnCompleted" or "GetStateMachineBox";
            if (!valid || target.Name is ".cctor" or "MoveNext" || target.ContainsGenericParameters)
                throw new InvalidOperationException($"Unsafe direct dependency {target.DeclaringType}.{target}");
        }
        foreach (var invalid in new[] { bash.Target, builder.Target, apply.GetGenericMethodDefinition(),
            Stock("Nodes.Cards.NCard").TypeInitializer, typeof(Program).GetMethod(nameof(ExerciseCallEdges), Declared) })
            if (edges.From(new(invalid, invalid)).Any())
                throw new InvalidOperationException($"Expanded an orphan, open or non-stock root: {invalid}");

        // A switch target can contain call-looking bytes; an invalid count
        // must not overflow into a fake method operand after the jump table.
        ReadOnlySpan<byte> branches = [0x45, 1, 0, 0, 0, 0x28, 0, 0, 0, 0xfe, 6, 1, 0, 0, 6];
        ReadOnlySpan<byte> malformed = [0x45, 0, 0, 0, 0x40, 0x28, 1, 0, 0, 6];
        if (!JitMethodTokens.TryRead(ref branches, out int token) || token != 0x06000001 || !branches.IsEmpty ||
            JitMethodTokens.TryRead(ref malformed, out _))
            throw new InvalidOperationException("Mistook a switch operand for a method reference");
    }
}
