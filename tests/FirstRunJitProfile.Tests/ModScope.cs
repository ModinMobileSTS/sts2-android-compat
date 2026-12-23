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
        if (!mono) return;
        var native = new CombatJitPlan(game, patched, scope);
        Join(native.EnqueueOwners(new() { owner }, room: false));
        if (native.BackgroundCompiled != expected.Count || native.ModAttempts != expected.Count)
            throw new InvalidOperationException("Paired VM failed to compile approved mod methods");
    }
}
