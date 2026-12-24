using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using STS2Mobile.Patches;

internal static partial class Program
{
    // Persist rather than Run: dynamic assemblies must be refused, and the
    // fixture needs to derive from the actual PowerModel of the supplied game.
    private static Assembly ModFixture(Assembly game, string name, AssemblyLoadContext context)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var module = builder.DefineDynamicModule(name);
        var power = game.GetType(Core + "Models.PowerModel", true);
        var owner = module.DefineType("Example.ModPower", TypeAttributes.Public, power);
        static void FailIfInvoked(ILGenerator il)
        {
            il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(Type.EmptyTypes));
            il.Emit(OpCodes.Throw);
        }
        FailIfInvoked(owner.DefineTypeInitializer().GetILGenerator());
        FailIfInvoked(owner.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator());
        FailIfInvoked(owner.DefineConstructor(MethodAttributes.Private, CallingConventions.Standard, new[] { typeof(int) }).GetILGenerator());
        foreach (var method in power.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(m => m.IsAbstract))
            FailIfInvoked(owner.DefineMethod(method.Name, MethodAttributes.Public | MethodAttributes.Virtual,
                method.ReturnType, method.GetParameters().Select(p => p.ParameterType).ToArray()).GetILGenerator());

        MethodBuilder Method(string methodName)
        {
            var method = owner.DefineMethod(methodName, MethodAttributes.Private | MethodAttributes.Static, typeof(void), Type.EmptyTypes);
            FailIfInvoked(method.GetILGenerator());
            return method;
        }
        var attr = module.DefineType("Example.ThrowingAttribute", TypeAttributes.Public, typeof(Attribute));
        var ctor = attr.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
        FailIfInvoked(ctor.GetILGenerator());
        attr.CreateType();
        // Mono's CustomAttributeBuilder cannot query a persisted ctor's parameter count.
        Method("Unpatched").SetCustomAttribute(ctor, new byte[] { 1, 0, 0, 0 });
        Method("Open").DefineGenericParameters("T");
        Method("Locked").SetImplementationFlags(MethodImplAttributes.Synchronized);
        Method("NativeEntry").SetCustomAttribute(new CustomAttributeBuilder(
            typeof(UnmanagedCallersOnlyAttribute).GetConstructor(Type.EmptyTypes), Array.Empty<object>()));
        owner.DefinePInvokeMethod("Imported", "unavailable", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PinvokeImpl,
            CallingConventions.Standard, typeof(void), Type.EmptyTypes, CallingConvention.Cdecl, CharSet.None);

        void StateMachine(string entry, Type contract, Type attribute)
        {
            var state = owner.DefineNestedType(entry + "State", TypeAttributes.NestedPrivate, typeof(object), new[] { contract });
            foreach (var method in contract.GetMethods())
                FailIfInvoked(state.DefineMethod(method.Name, MethodAttributes.Public | MethodAttributes.Virtual,
                    method.ReturnType, method.GetParameters().Select(p => p.ParameterType).ToArray()).GetILGenerator());
            state.CreateType();
            // A persisted TypeBuilder is not a runtime Type on Mono. Encode
            // the same-module Type argument as an ECMA-335 SerString.
            var blob = new BlobBuilder();
            blob.WriteUInt16(1);
            blob.WriteSerializedString(state.FullName);
            blob.WriteUInt16(0);
            Method(entry).SetCustomAttribute(attribute.GetConstructor(new[] { typeof(Type) }), blob.ToArray());
        }
        StateMachine("Async", typeof(IAsyncStateMachine), typeof(AsyncStateMachineAttribute));
        StateMachine("Iterator", typeof(IEnumerator), typeof(IteratorStateMachineAttribute));
        owner.CreateType();

        // Not a model: reachable only as an installed combat callback. A
        // dispatcher, its sibling and its own callee have different scopes.
        var hooks = module.DefineType("Example.Observers", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        FailIfInvoked(hooks.DefineTypeInitializer().GetILGenerator());
        MethodBuilder Hook(string method, Type result = null) => hooks.DefineMethod(method,
            MethodAttributes.Static | MethodAttributes.Public, result ?? typeof(void), Type.EmptyTypes);
        var second = Hook("SecondHop");
        FailIfInvoked(second.GetILGenerator());
        var direct = Hook("Dispatch");
        direct.GetILGenerator().Emit(OpCodes.Call, second);
        direct.GetILGenerator().Emit(OpCodes.Ret);
        var patched = Hook("Patched");
        FailIfInvoked(patched.GetILGenerator());
        var callback = Hook("Postfix");
        callback.SetCustomAttribute(ctor, new byte[] { 1, 0, 0, 0 });
        var il = callback.GetILGenerator();
        il.Emit(OpCodes.Call, direct);
        il.Emit(OpCodes.Call, patched);
        il.Emit(OpCodes.Call, typeof(GC).GetMethod(nameof(GC.Collect), Type.EmptyTypes));
        il.Emit(OpCodes.Ret);
        FailIfInvoked(Hook("Unused").GetILGenerator());
        FailIfInvoked(Hook("Factory", typeof(MethodInfo)).GetILGenerator());
        hooks.CreateType();
        var simulation = module.DefineType("RandomForeseer.InCombat.Simulation.CombatPredictionSimulator", TypeAttributes.Public);
        FailIfInvoked(simulation.DefineTypeInitializer().GetILGenerator());
        foreach (string action in new[] { "Predict", "Patched" })
            FailIfInvoked(simulation.DefineMethod(action, MethodAttributes.Public, typeof(void), Type.EmptyTypes).GetILGenerator());
        simulation.CreateType();
        using var bytes = new MemoryStream();
        builder.Save(bytes);
        bytes.Position = 0;
        return context.LoadFromStream(bytes);
    }

    private static void ExerciseMods(Assembly game, ModelWarmupDependencies dependencies, Assembly dynamicAssembly, bool mono)
    {
        var mod = ModFixture(game, "ContentMod", AssemblyLoadContext.Default);
        var foreign = ModFixture(game, "ForeignContent", AssemblyLoadContext.Default);
        var scope = new JitModScope();
        scope.Add(mod);
        scope.Add(game);
        scope.Add(typeof(Program).Assembly);
        scope.Add(dynamicAssembly);
        if (!scope.Contains(mod) || scope.Contains(game) || scope.Contains(typeof(Program).Assembly) || scope.Contains(dynamicAssembly))
            throw new InvalidOperationException("Invalid loaded mod assembly scope");
        var collectible = new AssemblyLoadContext("transient", isCollectible: true);
        var unloaded = ModFixture(game, "TransientContent", collectible);
        scope.Add(unloaded);
        if (scope.Contains(unloaded)) throw new InvalidOperationException("Retained a collectible assembly");
        collectible.Unload();

        var owner = mod.GetType("Example.ModPower", true);
        var profile = new FirstRunJitProfile(game, scope);
        if (profile.MethodsForOwner(owner, startup: true).Any() || profile.MethodsForOwner(foreign.GetType(owner.FullName, true)).Any() ||
            profile.MethodsForOwner(mod.GetType("Example.ThrowingAttribute", true)).Any() || dependencies.For(owner) != default)
            throw new InvalidOperationException("Expanded mod startup, foreign assembly, unrelated owner or mod IL");
        var candidates = profile.MethodsForOwner(owner).ToArray();
        var ctors = owner.GetConstructors(Declared).Where(c => !c.IsStatic).ToArray();
        MethodInfo Method(string name) => owner.GetMethod(name, Declared);
        MethodInfo Body(string entry) => owner.GetNestedType(entry + "State", BindingFlags.NonPublic).GetMethod("MoveNext", Declared);
        var expected = new HashSet<MethodBase>(ctors) { Method("Unpatched"), Method("Async"), Method("Iterator"), Body("Async"), Body("Iterator") };
        foreach (var getter in owner.GetMethods(Declared).Where(m => m.IsVirtual)) expected.Add(getter);
        if (!expected.SetEquals(candidates.Select(c => c.Target)) || candidates.Any(c => c.Entry.DeclaringType != owner) ||
            !candidates.Contains(new(Method("Async"), Body("Async"))) || !candidates.Contains(new(Method("Iterator"), Body("Iterator"))))
            throw new InvalidOperationException("Unsafe or incomplete mod method set: " + string.Join(", ",
                candidates.Select(c => $"{c.Entry.Name} -> {c.Target.DeclaringType.Name}.{c.Target.Name}")));

        var compat = typeof(Program).GetMethod(nameof(ForegroundOnly), Declared);
        var patched = new HashSet<(Module, int)> {
            (compat.Module, compat.MetadataToken), (mod.ManifestModule, ctors[0].MetadataToken),
            (mod.ManifestModule, Method("Async").MetadataToken), (mod.ManifestModule, Body("Iterator").MetadataToken),
            (game.ManifestModule, Method("Unpatched").MetadataToken) };
        var plan = new CombatJitPlan(game, patched, scope);
        if (plan.EnqueueCompat(compat)) throw new InvalidOperationException("Admitted patched compat method");
        plan.QueueOwners(new() { owner }, room: true);
        var taken = new HashSet<RuntimeMethodHandle>();
        while (plan.TryTake(out var job)) taken.Add(job.Handle);
        expected.ExceptWith(new MethodBase[] { ctors[0], Method("Async"), Body("Async"), Body("Iterator") });
        if (!taken.SetEquals(expected.Select(m => m.MethodHandle)) || plan.QueueOwners(new() { owner }, room: false))
            throw new InvalidOperationException("Cross-module token collision, patched mod entry/body or repeated mod submission");

        var stock = game.GetType(Core + "Models.Cards.Bash", true);
        var cap = new CombatJitPlan(game, new(), scope, startupBudget: 12, totalBudget: 20);
        cap.Discover();
        cap.QueueOwners(new() { stock, owner }, room: true);
        taken.Clear();
        while (cap.TryTake(out var job)) taken.Add(job.Handle);
        if (cap.ModAttempts != cap.ModBudget || cap.ModAttempts <= 0 || cap.ModAttempts >= cap.TotalBudget ||
            candidates.Count(c => taken.Contains(c.Target.MethodHandle)) != cap.ModBudget ||
            !taken.Contains(stock.GetMethod("OnPlay", Declared).MethodHandle) || cap.BackgroundAttempted > cap.TotalBudget ||
            cap.QueueOwners(new() { owner }, room: false))
            throw new InvalidOperationException("Mod attempts exceeded quota or starved stock work");
        ExerciseObservers(game, scope, mod, foreign, mono);
        var prediction = ModFixture(game, "RandomForeseer", AssemblyLoadContext.Default);
        scope.Add(prediction);
        var simulator = prediction.GetType("RandomForeseer.InCombat.Simulation.CombatPredictionSimulator", true);
        var predicted = simulator.GetMethod("Predict", Declared);
        patched.Add((prediction.ManifestModule, simulator.GetMethod("Patched", Declared).MetadataToken));
        var first = new CombatJitPlan(game, patched, scope, startupBudget: 80, totalBudget: 128);
        first.Discover(observers: new());
        while (first.TryTake(out var work))
        {
            if (!work.Observer) continue;
            if (work.Handle != predicted.MethodHandle || !CombatJitPlan.Compile(work.Handle))
                throw new InvalidOperationException("First play compiled a patched method, initializer or same-named foreign type");
        }
        if (first.ModAttempts != (STS2Mobile.ManagedRuntime.IsMono ? 0 : 1) || first.BackgroundAttempted != first.StartupBudget)
            throw new InvalidOperationException("First play escaped the CoreCLR-only quota or skipped a safe observer");
        if (!mono) return;
        var native = new CombatJitPlan(game, patched, scope);
        Join(native.EnqueueOwners(new() { owner }, room: false));
        if (native.BackgroundCompiled != expected.Count || native.ModAttempts != expected.Count)
            throw new InvalidOperationException("Paired VM failed to compile approved mod methods");
    }

    private static void ExerciseObservers(Assembly game, JitModScope scope, Assembly mod, Assembly foreign, bool mono)
    {
        MethodInfo Hook(string name) => mod.GetType("Example.Observers", true).GetMethod(name, Declared);
        var power = mod.GetType("Example.ModPower", true);
        MethodInfo Method(string name) => power.GetMethod(name, Declared);
        MethodInfo Body(string name) => power.GetNestedType(name + "State", BindingFlags.NonPublic).GetMethod("MoveNext", Declared);
        var attack = game.GetType(Core + "Hooks.Hook", true).GetMethod("BeforeAttack", Declared);
        var cold = game.GetType(Core + "Models.Cards.Bash", true).GetMethod("OnPlay", Declared);
        if (!FirstRunJitProfile.CombatObserverTarget(attack, game.ManifestModule) ||
            FirstRunJitProfile.CombatObserverTarget(cold, game.ManifestModule) ||
            FirstRunJitProfile.CombatObserverTarget(attack, mod.ManifestModule))
            throw new InvalidOperationException("Observer snapshot did not stay on the current game's shared combat targets");
        var veto = new HashSet<(Module, int)> {
            (attack.Module, attack.MetadataToken), (mod.ManifestModule, Hook("Patched").MetadataToken),
            (mod.ManifestModule, Body("Iterator").MetadataToken), (foreign.ManifestModule, Hook("Dispatch").MetadataToken) };
        var callbacks = new[] { Hook("Postfix"), Hook("Factory"), Method("Async"), Method("Iterator"),
            Method("NativeEntry"), Method("Open"), Method("Imported"), Method("Locked"), Body("Iterator"),
            foreign.GetType("Example.Observers", true).GetMethod("Postfix", Declared) }
            .Select(m => (m.Module.ModuleVersionId, m.MetadataToken)).ToHashSet();
        callbacks.Add((mod.ManifestModule.ModuleVersionId, 0x0600ffff));
        callbacks.Add((mod.ManifestModule.ModuleVersionId, power.MetadataToken));
        var plan = new CombatJitPlan(game, veto, scope, startupBudget: 128, totalBudget: 256);
        plan.Discover(observers: callbacks);
        var expected = new[] { Hook("Postfix"), Hook("Dispatch"), Method("Async"), Body("Async"), Method("Iterator") };
        var prepared = new HashSet<RuntimeMethodHandle>();
        var external = typeof(GC).GetMethod(nameof(GC.Collect), Type.EmptyTypes).MethodHandle;
        while (plan.TryTake(out var work))
        {
            if (work.Handle == attack.MethodHandle || work.Handle == external)
                throw new InvalidOperationException("Prepared a patched game hook or followed an external callback dependency");
            if (!work.Observer) continue;
            if (!prepared.Add(work.Handle) || (!STS2Mobile.ManagedRuntime.IsMono || mono) && !CombatJitPlan.Compile(work.Handle))
                throw new InvalidOperationException("Duplicate observer or failed observer preparation");
        }
        if (!prepared.SetEquals(expected.Select(m => m.MethodHandle)) || plan.ModAttempts != expected.Length ||
            plan.StartupAttempts != plan.StartupBudget || plan.BackgroundAttempted != plan.StartupBudget)
            throw new InvalidOperationException("Missing callback, dispatcher or continuation; unsafe observer expansion or incorrect charging");

        veto.Add((mod.ManifestModule, Hook("Postfix").MetadataToken));
        veto.Add((mod.ManifestModule, Method("Async").MetadataToken));
        var guarded = new CombatJitPlan(game, veto, scope, startupBudget: 128, totalBudget: 256);
        guarded.Discover(observers: callbacks);
        while (guarded.TryTake(out var work))
            if (work.Observer && work.Handle != Method("Iterator").MethodHandle)
                throw new InvalidOperationException("A patched observer leaked its continuation or dispatch helper");
        var limited = new CombatJitPlan(game, new(), scope, startupBudget: 32, totalBudget: 64);
        limited.Discover(observers: callbacks);
        while (limited.TryTake(out _)) { }
        if (limited.ModAttempts != 2 || limited.StartupAttempts != limited.StartupBudget)
            throw new InvalidOperationException("Observers displaced the stock startup quota");
    }
}
