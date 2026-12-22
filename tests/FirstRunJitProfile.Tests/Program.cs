using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using STS2Mobile.Patches;

internal static class Program
{
    private const string Core = "MegaCrit.Sts2.Core.";
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--mono") || !File.Exists(args[0]))
            throw new ArgumentException("usage: FirstRunJitProfile.Tests path/to/sts2.dll [--mono]");

        Assembly game = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        Type Stock(string path) => game.GetType(Core + path, throwOnError: true);
        MethodInfo Method(string path, string name) => Stock(path).GetMethod(name, Declared) ??
            throw new MissingMethodException(path, name);
        if (FirstRunJitProfile.FirstPlayMethods(typeof(Program).Assembly).Any())
            throw new InvalidOperationException("Selected methods from a non-game assembly");

        Assembly godot = Stock("Nodes.Cards.NCard").BaseType.Assembly;
        var ready = FirstRunJitProfile.MenuBases(game, godot).ToHashSet();
        var coreNodes = new[] { "Nodes.Cards.NCard", "Nodes.Combat.NPlayerHand", "Nodes.Rooms.NCombatRoom",
            "Nodes.Combat.NCreature", "Nodes.Screens.Map.NMapScreen", "Nodes.Vfx.NDamageNumVfx" }.Select(Stock).ToHashSet();
        Type spark = Stock("Nodes.Vfx.NHitSparkVfx"), weak = Stock("Models.Powers.WeakPower");
        if (FirstRunJitProfile.FirstPlayMethods(game).Any(c => c.Group != FirstRunJitProfile.Group.Other ||
            c.Entry.DeclaringType == spark || c.Entry.DeclaringType == weak))
            throw new InvalidOperationException("Relaxed owner checks before initialization");

        // Model the completed menu boundary for metadata checks only. The
        // stand-alone compiler below has no scene tree and uses cold rules.
        int rejected = 0;
        var entries = new HashSet<MethodInfo>();
        var bodies = new HashSet<MethodInfo>();
        var main = new HashSet<MethodInfo>();
        var handles = new HashSet<RuntimeMethodHandle>();
        foreach (var (entry, target, group) in FirstRunJitProfile.FirstPlayMethods(game, ready, () => rejected++))
        {
            handles.Add(target.MethodHandle);
            if (group == FirstRunJitProfile.Group.MainDispatcher)
            {
                if (entry != target || !FirstRunJitProfile.IsDispatcher(target) || !coreNodes.Contains(target.DeclaringType) ||
                    FirstRunJitProfile.IsSafeMethod(target, game, ready) || !main.Add(target))
                    throw new InvalidOperationException($"Wrong main-thread assignment: {target.DeclaringType}.{target.Name}");
                continue;
            }
            if (!FirstRunJitProfile.IsSafeMethod(target, game, ready) || target.ContainsGenericParameters ||
                target.ReflectedType != target.DeclaringType || target.Module != game.ManifestModule ||
                (target.GetMethodImplementationFlags() & MethodImplAttributes.Synchronized) != 0 ||
                target.IsDefined(typeof(UnmanagedCallersOnlyAttribute), false))
                throw new InvalidOperationException($"Unsafe discovery: {target.DeclaringType}.{target.Name}");
            if (entry == target)
            {
                if (target.Name == nameof(IAsyncStateMachine.MoveNext) ||
                    typeof(IAsyncStateMachine).IsAssignableFrom(target.DeclaringType))
                    throw new InvalidOperationException($"Orphan state machine: {target.DeclaringType}");
                entries.Add(entry);
                continue;
            }

            Type state = entry.GetCustomAttribute<AsyncStateMachineAttribute>(false)?.StateMachineType ??
                entry.GetCustomAttribute<IteratorStateMachineAttribute>(false)?.StateMachineType;
            if (state?.IsGenericTypeDefinition == true) state = state.MakeGenericType(entry.GetGenericArguments());
            if (!entries.Contains(entry) || state != target.DeclaringType || target.Name != nameof(IAsyncStateMachine.MoveNext))
                throw new InvalidOperationException($"Wrong async parent: {entry} -> {target.DeclaringType}");
            bodies.Add(entry);
        }

        void Require(MethodInfo entry, bool asyncBody = false)
        {
            if (!entries.Contains(entry) || (asyncBody && !bodies.Contains(entry)))
                throw new InvalidOperationException($"Missing {(asyncBody ? "async body" : "entry")}: {entry.DeclaringType}.{entry}");
        }
        void Reject(MethodInfo method)
        {
            ArgumentNullException.ThrowIfNull(method);
            if (FirstRunJitProfile.IsSafeMethod(method, game, ready) || entries.Contains(method) || bodies.Contains(method) || main.Contains(method))
                throw new InvalidOperationException($"Allowed unsafe method: {method.DeclaringType}.{method}");
        }

        Require(Method("Combat.CombatState", "CloneCard"));
        Require(Method("GameActions.ActionExecutor", "ExecuteActions"));
        Require(Method("Hooks.Hook", "BeforeAttack"));
        Require(Method("Entities.Creatures.Creature", "DamageBlockInternal"));
        Require(Method("Saves.AncientStats", "IncrementWin"));
        Require(Method("Runs.CardCreationOptions", "ForRoom"));
        Require(Method("Multiplayer.Replay.CombatReplay", "Serialize"));
        Require(Method("Nodes.Vfx.PlayerHurtVignetteHelper", "Play"));
        Require(Method("Models.Cards.Bash", "OnPlay"), true);
        Require(Method("Models.Cards.Acrobatics", "OnPlay"), true);
        Require(Method("Models.Potions.AttackPotion", "OnUse"), true);
        if (!entries.Any(m => m.Name.Contains("g__", StringComparison.Ordinal)) ||
            !entries.Any(m => m.DeclaringType.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal)) ||
            !bodies.Any(m => m.GetCustomAttribute<IteratorStateMachineAttribute>() != null))
            throw new InvalidOperationException("Missing local functions, captured lambdas or iterator bodies");

        // Both single- and multi-target overloads must carry their own closed
        // MoveNext. None of these type arguments may be obtained from a model instance.
        void RequireCommand(string owner, string name, params string[] arguments)
        {
            var definitions = Stock(owner).GetMethods(Declared).Where(m => m.Name == name && m.IsGenericMethodDefinition).ToArray();
            if (definitions.Length == 0) throw new MissingMethodException(owner, name);
            foreach (var definition in definitions)
            {
                Reject(definition);
                foreach (string argument in arguments)
                    Require(definition.MakeGenericMethod(Stock(argument)), true);
            }
        }
        RequireCommand("Commands.PowerCmd", "Apply", "Models.Powers.VulnerablePower", "Models.Powers.WeakPower", "Models.Powers.StrengthPower");
        RequireCommand("Commands.OrbCmd", "Channel", "Models.Orbs.DarkOrb", "Models.Orbs.LightningOrb");

        foreach (string path in new[]
        {
            "Entities.Multiplayer.NetFullCombatState+CreatureState", "Entities.Multiplayer.NetFullCombatState+CombatPileState",
            "Entities.Multiplayer.NetFullCombatState+CardState", "Entities.Multiplayer.NetFullCombatState+PlayerState",
            "Multiplayer.Replay.CombatReplayEvent", "Multiplayer.Replay.ReplayChecksumData",
        })
        {
            Type packet = Stock(path);
            foreach (string name in new[] { "Write", "WriteList" })
                Require(Method("Multiplayer.Serialization.PacketWriter", name).MakeGenericMethod(packet));
            foreach (string name in new[] { "Read", "ReadList" })
                Require(Method("Multiplayer.Serialization.PacketReader", name).MakeGenericMethod(packet));
        }

        Require(Method("Models.Powers.WeakPower", "ModifyDamageMultiplicative"));
        Require(Method("Models.Orbs.DarkOrb", "Evoke"), true);
        Require(Method("Nodes.Vfx.NHitSparkVfx", "FlashAndFree"), true);
        foreach (string owner in new[] { "Nodes.CommonUi.NGlobalUi", "Nodes.Vfx.NHitSparkVfx", "RichTextTags.RichTextGold" })
            Require(Method(owner, "InvokeGodotClassMethod"));
        foreach (Type script in coreNodes)
            if (!main.Contains(script.GetMethod("InvokeGodotClassMethod", Declared)) ||
                !main.Contains(script.GetMethod("SetGodotClassPropertyValue", Declared)))
                throw new InvalidOperationException($"Missing main-thread dispatch on {script}");

        // Own, enclosing, intermediate game, and non-approved framework .cctors
        // must each still veto the method even after other ancestors are ready.
        Reject(Method("Combat.CombatManager", "DebugOnlyGetState"));
        Reject(Method("Nodes.Cards.NCard", "Reload"));
        Reject(Method("Nodes.NActBanner", "InvokeGodotClassMethod"));
        Reject(Method("Nodes.Screens.StatsScreen.NStatEntry", "InvokeGodotClassMethod"));
        Reject(Method("Nodes.Screens.Settings.NSettingsGradientMask", "InvokeGodotClassMethod"));
        var unsafePower = Method("Models.Powers.ShrinkPower", "AfterSideTurnEnd");
        Reject(unsafePower);
        Reject(unsafePower.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType
            .GetMethod(nameof(IAsyncStateMachine.MoveNext), Declared));
        var unconfirmed = new HashSet<Type>(ready);
        unconfirmed.Remove(Stock("Models.PowerModel"));
        unconfirmed.Remove(spark.BaseType);
        Type damage = Stock("Nodes.Vfx.NDamageNumVfx");
        if (FirstRunJitProfile.IsSafeMethod(Method("Models.Powers.WeakPower", "ModifyDamageMultiplicative"), game, unconfirmed) ||
            FirstRunJitProfile.IsSafeMethod(Method("Nodes.Vfx.NHitSparkVfx", "InvokeGodotClassMethod"), game, unconfirmed) ||
            FirstRunJitProfile.FirstPlayMethods(game, unconfirmed).Any(c => c.Entry.DeclaringType == damage))
            throw new InvalidOperationException("A ready grandparent bypassed an unconfirmed base");

        Reject(Method("AutoSlay.MemoryProfiler", "Reset"));
        Reject(Method("Modding.AssemblyInfo", "Init"));
        Reject(Method("Multiplayer.Serialization.PacketWriter", "get_BitPosition"));
        Reject(Method("Multiplayer.Serialization.IPacketSerializable", "Serialize"));
        Reject(Method("GameActions.Multiplayer.PlayerChoiceDelegate", "Invoke"));
        Reject(Stock("Multiplayer.Serialization.ContentSorter`1").GetMethods(Declared).First(m => m.Name == "Sort"));
        Reject(typeof(Program).GetMethod(nameof(Main), Declared));
        if (game.GetType(Core + "Debug.CrashSignalHandlers") is Type signals)
            foreach (var method in signals.GetMethods(Declared))
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) Reject(method);

        // Both the inherited method and the generic definition come from sts2.
        // A mod-owned reflected type or a mod type argument still disqualifies them.
        Type replay = Stock("Multiplayer.Replay.CombatReplay");
        Type external = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ExternalMod"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("ExternalMod").DefineType("ExternalReplay", TypeAttributes.Public, replay).CreateType();
        MethodInfo inherited = external.GetMethod("Serialize");
        if (inherited?.ReflectedType != external || inherited.DeclaringType != replay ||
            FirstRunJitProfile.IsSafeMethod(inherited, game, ready))
            throw new InvalidOperationException("Allowed a mod-owned reflected method");
        Reject(Method("Multiplayer.Serialization.PacketWriter", "Write").MakeGenericMethod(external));

        var plan = new CombatJitPlan();
        int scanned = plan.Discover(game, new HashSet<int>(), ready).Last();
        if (scanned != entries.Count + bodies.Count + main.Count || plan.Count != handles.Count ||
            plan.MainDispatchers != main.Count || plan.ForegroundCount > 6 * 7 + 8 ||
            plan.BackgroundDispatchers != entries.Count(FirstRunJitProfile.IsDispatcher) || plan.BackgroundDispatchers == 0 ||
            plan.RejectedDispatchers != rejected || rejected == 0)
            throw new InvalidOperationException($"Incorrect plan: {scanned} scanned, {plan.Count} planned; {plan.Coverage}");
        void CheckFamily(string name, int count)
        {
            Type model = Stock("Models." + name + "Model");
            int actual = entries.Concat(bodies).Count(m => m.DeclaringType.IsSubclassOf(model));
            if (actual == 0 || actual != count) throw new InvalidOperationException($"{name}: {actual} methods, reported {count}");
        }
        CheckFamily("Power", plan.Power);
        CheckFamily("Monster", plan.Monster);
        CheckFamily("Relic", plan.Relic);
        CheckFamily("Orb", plan.Orb);
        Console.WriteLine($"profile ok: entries={entries.Count} async={bodies.Count} {plan.Coverage}");

        // The same veto covers both dispatcher queues and an async entry's body.
        var patched = new HashSet<int> { Method("Models.Cards.Bash", "OnPlay").MetadataToken,
            Method("Nodes.Cards.NCard", "InvokeGodotClassMethod").MetadataToken,
            Method("Nodes.Vfx.NHitSparkVfx", "InvokeGodotClassMethod").MetadataToken };
        var filtered = new CombatJitPlan();
        if (filtered.Discover(game, patched, ready).Last() != scanned || filtered.Count != plan.Count - 4 || filtered.Patched != 4 ||
            filtered.MainDispatchers != main.Count - 1 || filtered.BackgroundDispatchers != plan.BackgroundDispatchers - 1)
            throw new InvalidOperationException($"Incorrect veto: {filtered.Count} planned, {filtered.Patched} vetoed");
        CheckIncremental(game, ready, plan, Stock("Nodes.Cards.NCard"), Method("Models.Cards.Bash", "OnPlay"));
        if (args.Length == 2) ExerciseMono(game, entries, patched);
        return 0;
    }

    private static void CheckIncremental(Assembly game, HashSet<Type> ready, CombatJitPlan plan, Type card, MethodInfo play)
    {
        var pool = plan.Deferred.Single(t => t.IsConstructedGenericType && t.GetGenericArguments()[0] == card);
        var completed = new HashSet<Type>(ready) { card, pool };
        var owners = new[] { card, pool };
        var methods = FirstRunJitProfile.FirstPlayMethods(game, completed, incremental: owners).ToArray();
        if (FirstRunJitProfile.FirstPlayMethods(game, ready, incremental: owners).Any() ||
            !methods.Any(m => m.Target.Name == "UpdateVisuals" && m.Target.DeclaringType == card) ||
            !methods.Any(m => m.Target.Name == "Get" && m.Target.DeclaringType == pool) ||
            methods.Any(m => FirstRunJitProfile.IsDispatcher(m.Target) || m.Target.ContainsGenericParameters))
            throw new InvalidOperationException("Cold/closed owner or foreground dispatch crossed the incremental boundary");
        var promoted = new[] { play.DeclaringType };
        var poolSelection = new[] { game.GetType(Core + "Models.Cards.Acrobatics", true), play.DeclaringType };
        if (!plan.TryTake(out _) || plan.Promote(poolSelection, pool: true) < 4 ||
            plan.Promote(promoted) < 2 || plan.Promote(promoted) != 0)
            throw new InvalidOperationException("Cannot promote after the worker started, or promoted a job twice");
        var seen = new HashSet<RuntimeMethodHandle>();
        var body = play.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared);
        while (plan.TryTake(out var job))
        {
            if (!seen.Add(job.Handle)) throw new InvalidOperationException("Queued duplicate work");
            if (seen.Count == 2 && (!seen.Contains(play.MethodHandle) || !seen.Contains(body.MethodHandle)))
                throw new InvalidOperationException("Selected play and its continuation must preempt outstanding normal work");
        }
        if (seen.Count != plan.Count - plan.ForegroundCount - 1) throw new InvalidOperationException("Promotion lost a job");
        int foreground = plan.ForegroundCount;
        var veto = new HashSet<int> { card.GetMethod("UpdateVisuals", Declared).MetadataToken };
        _ = plan.Discover(game, veto, completed, owners).Last();
        if (plan.ForegroundCount != foreground || !plan.TryTake(out var next) || veto.Contains(next.Token))
            throw new InvalidOperationException("Incremental work did not resume safely");
        while (plan.TryTake(out next))
            if (veto.Contains(next.Token)) throw new InvalidOperationException("Recompiled patched visuals");
    }

    private static int _initializations;
    private class ProbeBase
    {
        static ProbeBase()
        {
            if (CombatJitPlan.IsInitialized(typeof(ProbeBase))) throw new InvalidOperationException("Reported in-flight .cctor as complete");
            _initializations++;
        }
    }
    private sealed class ProbeChild : ProbeBase { }
    private sealed class FailedProbe
    {
        static FailedProbe() => throw new InvalidOperationException("Initialization rejected");
    }

    private static void ExerciseMono(Assembly game, HashSet<MethodInfo> entries, HashSet<int> patched)
    {
        if (!CombatJitPlan.Supported()) throw new InvalidOperationException("Requires the source-built Mono warm-token runtime");
        if (CombatJitPlan.IsInitialized(typeof(ProbeChild)) || _initializations != 0)
            throw new InvalidOperationException("Probe initialized a cold ancestor");
        RuntimeHelpers.RunClassConstructor(typeof(ProbeBase).TypeHandle);
        if (!CombatJitPlan.IsInitialized(typeof(ProbeChild)) || _initializations != 1)
            throw new InvalidOperationException("Probe missed completed initialization");
        try { RuntimeHelpers.RunClassConstructor(typeof(FailedProbe).TypeHandle); }
        catch (TypeInitializationException e) when (e.InnerException is InvalidOperationException) { }
        if (CombatJitPlan.IsInitialized(typeof(FailedProbe))) throw new InvalidOperationException("Accepted failed .cctor");

        // No Godot scene or ModelDb exists in this host. Do not execute any
        // game .cctor to manufacture the menu boundary. Android checks that path.
        var plan = new CombatJitPlan();
        _ = plan.Discover(game, patched, null).Last();
        if (plan.MainDispatchers != 0) throw new InvalidOperationException("Main dispatch without a menu");
        for (int i = 0; i < plan.ForegroundCount; i++)
            if (!plan.CompileForeground(i)) throw new InvalidOperationException("Foreground warmup failed");
        // The same cold module is requested from ordinary foreground execution
        // and a dedicated compiler. No card methods are invoked. Join only in the test.
        var foreground = entries.Where(m => m.Name == "OnPlay" && !patched.Contains(m.MetadataToken) &&
            FirstRunJitProfile.IsSafeMethod(m, game))
            .Select(m => m.MethodHandle).ToArray();
        var worker = plan.StartBackground();
        int requested = 0;
        foreach (var handle in foreground)
        {
            if (!worker.IsAlive) break;
            if (handle.GetFunctionPointer() == IntPtr.Zero) throw new InvalidOperationException("Null foreground entry");
            requested++;
        }
        if (!worker.Join(TimeSpan.FromSeconds(60))) throw new TimeoutException("Background JIT did not finish");
        if (requested == 0 || plan.BackgroundCompiled != plan.Count - plan.ForegroundCount)
            throw new InvalidOperationException($"Concurrent compilation incomplete: foreground={requested}, background={plan.BackgroundCompiled}");
        Console.WriteLine($"Mono concurrent JIT ok: foreground={requested}, background={plan.BackgroundCompiled}");
    }
}
