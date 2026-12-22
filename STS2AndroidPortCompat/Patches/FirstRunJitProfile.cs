using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace STS2Mobile.Patches;

internal static class FirstRunJitProfile
{
    private const string Core = "MegaCrit.Sts2.Core.";
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static bool IsGame(Assembly assembly) => assembly != null && !assembly.IsDynamic &&
        string.Equals(assembly.GetName().Name, "sts2", StringComparison.Ordinal);

    private static bool IsGameplayType(Type type, Module module)
    {
        if (type == null || type.Module != module || type.ContainsGenericParameters ||
            type.Namespace is not string ns || !ns.StartsWith(Core, StringComparison.OrdinalIgnoreCase))
            return false;

        for (Type owner = type; owner != null; owner = owner.DeclaringType)
            if (owner.Name.Contains("AutoSlay", StringComparison.OrdinalIgnoreCase)) return false;

        // The shipped TopBar namespace spells the prefix "MegaCrit.sts2".
        ReadOnlySpan<char> path = ns.AsSpan(Core.Length);
        int dot = path.IndexOf('.');
        ReadOnlySpan<char> root = dot < 0 ? path : path[..dot];
        if (root is not ("Combat" or "Commands" or "Hooks" or "GameActions" or "Entities" or "Models" or
            "Saves" or "Multiplayer" or "Replay" or "Runs" or "Nodes" or "RichTextTags" or "Rooms" or
            "MonsterMoves" or "Rewards" or "CardSelection" or "Factories" or "ValueProps" or "Map" or
            "Events" or "HoverTips" or "Animation" or "Helpers" or "Odds" or "Random" or "Unlocks"))
            return false;
        while (dot >= 0)
        {
            path = path[(dot + 1)..];
            dot = path.IndexOf('.');
            ReadOnlySpan<char> segment = dot < 0 ? path : path[..dot];
            if (segment is "Debug" or "Test" or "Tests" or "Mock" or "Mocks" or "AutoSlay" or "Mod" or "Mods" or "Modding")
                return false;
        }
        return true;
    }

    internal static bool IsDispatcher(MethodInfo method) => method?.Name is
        "InvokeGodotClassMethod" or "InvokeGodotClassStaticMethod" or "HasGodotClassMethod" or
        "SetGodotClassPropertyValue" or "GetGodotClassPropertyValue" or
        "RaiseGodotClassSignalCallbacks" or "HasGodotClassSignal";

    private static bool IsStockArgument(Type type, Module module) =>
        type != null && !type.IsAbstract && !type.IsGenericType && !type.HasElementType && !type.IsByRefLike &&
        !type.Name.StartsWith('<') && IsGameplayType(type, module);

    internal enum Group { Unsafe, Other, Power, Monster, Relic, Orb, MainDispatcher }

    // Resolve identities against the actual game and GodotSharp modules. These
    // are candidate ancestors only; the menu thread still checks VM state.
    internal static IEnumerable<Type> MenuBases(Assembly game, Assembly godot)
    {
        if (!IsGame(game) || godot.GetName().Name != "GodotSharp") yield break;
        foreach (string name in new[] { "AbstractModel", "PowerModel", "MonsterModel", "RelicModel", "OrbModel" })
            if (game.GetType(Core + "Models." + name) is Type model && model.Module == game.ManifestModule)
                yield return model;
        foreach (string name in new[] { "GodotObject", "Node", "CanvasItem", "Node2D", "Control", "RichTextEffect" })
            if (godot.GetType("Godot." + name) is Type framework && framework.Module == godot.ManifestModule)
                yield return framework;
    }

    internal static Group SafeOwners(Type type, Module module, IReadOnlySet<Type> ready)
    {
        var group = Group.Other;
        // A MoveNext has its own declaring chain. A verified root may terminate
        // an ancestor walk, never excuse the owner itself or an intermediate type.
        for (Type owner = type; owner != null; owner = owner.DeclaringType)
        {
            if (owner.ContainsGenericParameters || owner.TypeInitializer != null && ready?.Contains(owner) != true) return Group.Unsafe;
            if (owner.IsConstructedGenericType)
                foreach (Type argument in owner.GetGenericArguments())
                    if (!IsStockArgument(argument, module)) return Group.Unsafe;
            for (Type current = owner.BaseType; current != null; current = current.BaseType)
            {
                if (ready?.Contains(current) == true)
                {
                    if (owner == type && current.Module == module)
                        group = current.Name switch
                        {
                            "PowerModel" => Group.Power, "MonsterModel" => Group.Monster,
                            "RelicModel" => Group.Relic, "OrbModel" => Group.Orb, _ => Group.Other
                        };
                    break;
                }
                if (current.TypeInitializer != null) return Group.Unsafe;
            }
        }
        return group;
    }

    // Keep six direct engine subclasses from the previous menu warmup.
    // Never relax the .cctor rule for their gameplay methods.
    private static bool IsMainThreadScript(Type type, IReadOnlySet<Type> ready) =>
        (type.BaseType?.FullName is "Godot.Control" or "Godot.Node2D") && ready?.Contains(type.BaseType) == true &&
        (type.FullName is Core + "Nodes.Cards.NCard" or Core + "Nodes.Combat.NPlayerHand" or
            Core + "Nodes.Rooms.NCombatRoom" or Core + "Nodes.Combat.NCreature" or
            Core + "Nodes.Screens.Map.NMapScreen" or Core + "Nodes.Vfx.NDamageNumVfx");

    internal static bool HasManagedBody(MethodInfo method)
    {
        // Mono may return a wrapper instead of the requested IL body for
        // synchronized methods and unmanaged entry points.
        const MethodImplAttributes unsupported = MethodImplAttributes.CodeTypeMask | MethodImplAttributes.Unmanaged |
            MethodImplAttributes.InternalCall | MethodImplAttributes.ForwardRef | MethodImplAttributes.Synchronized;
        return !method.IsAbstract && !method.IsSpecialName && !method.IsConstructor &&
            (method.Attributes & MethodAttributes.PinvokeImpl) == 0 &&
            (method.GetMethodImplementationFlags() & unsupported) == 0 &&
            !method.IsDefined(typeof(UnmanagedCallersOnlyAttribute), false) && method.GetMethodBody() != null;
    }

    internal static bool IsSafeMethod(MethodInfo method, Assembly assembly, IReadOnlySet<Type> ready = null) =>
        IsGame(assembly) && IsSafeMethod(method, assembly.ManifestModule, ready);

    private static bool IsSafeMethod(MethodInfo method, Module module, IReadOnlySet<Type> ready)
    {
        if (method == null || method.Module != module || method.ReflectedType != method.DeclaringType ||
            method.ContainsGenericParameters || !IsGameplayType(method.DeclaringType, module) ||
            SafeOwners(method.DeclaringType, module, ready) == Group.Unsafe) return false;
        if (method.IsGenericMethod)
            foreach (Type argument in method.GetGenericArguments())
                if (!IsStockArgument(argument, module)) return false;
        return HasManagedBody(method);
    }

    internal static Type[] GameTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { return error.Types; }
    }

    // NodePool<T> owns a distinct .cctor per closed type. Never probe the
    // definition or guess arguments by trying MakeGenericType on every class.
    internal static IEnumerable<Type> PoolTypes(Assembly assembly, Type[] types)
    {
        var pool = assembly.GetType(Core + "Nodes.Pooling.NodePool`1");
        var contract = assembly.GetType(Core + "Nodes.Pooling.IPoolable");
        if (pool == null || contract == null || !pool.IsGenericTypeDefinition ||
            pool.GetGenericArguments() is not [Type parameter]) yield break;
        var constraints = parameter.GetGenericParameterConstraints();
        foreach (Type type in types)
        {
            if (type == null || !contract.IsAssignableFrom(type) || !IsStockArgument(type, pool.Module)) continue;
            bool valid = true;
            foreach (Type constraint in constraints)
                if (!constraint.IsAssignableFrom(type)) valid = false;
            if (valid) yield return pool.MakeGenericType(type);
        }
    }

    // Only single-argument contracts are expanded. Use their actual constraints,
    // never names of individual cards, powers, or packets. An argument is not a
    // declaring owner; e.g. Apply<T> and its state machine belong to PowerCmd.
    private static Type ClosureFamily(MethodInfo definition)
    {
        string expected = (definition.DeclaringType.FullName, definition.Name) switch
        {
            (Core + "Commands.PowerCmd", "Apply") or
            (Core + "Entities.Creatures.Creature", "HasPower" or "GetPower" or "GetPowerAmount") => Core + "Models.PowerModel",
            (Core + "Commands.OrbCmd", "Channel") => Core + "Models.OrbModel",
            (Core + "Multiplayer.Serialization.PacketWriter", "Write" or "WriteList") or
            (Core + "Multiplayer.Serialization.PacketReader", "Read" or "ReadList") =>
                Core + "Multiplayer.Serialization.IPacketSerializable",
            _ => null,
        };
        if (expected == null || definition.GetGenericArguments() is not [Type parameter] ||
            parameter.GetGenericParameterConstraints() is not [Type family] ||
            family.Module != definition.Module || family.FullName != expected) return null;
        return family;
    }

    internal static Type Root(Type type)
    {
        while (type.DeclaringType != null) type = type.DeclaringType;
        return type;
    }

    private static bool IsDeferredCandidate(Type type)
    {
        Type root = Root(type);
        return root.Name is "CombatManager" or "CardPileCmd" or "NCard" or "NPlayerHand" or "NCombatRoom" or
            "NRewardsScreen" or "NCreature" or "NMapScreen" or "NDamageNumVfx" or "Hook" or "NodePool" or
            "CardModel" or "Creature" or "RunManager" or "NHandCardHolder" ||
            root.Namespace is Core + "Models.Cards" or Core + "Models.Powers" or Core + "Models.Monsters" ||
            type.Name.StartsWith("<>c", StringComparison.Ordinal);
    }

    private static bool IsGodotScript(Type type)
    {
        for (Type parent = type.BaseType; parent != null; parent = parent.BaseType)
            if (parent.FullName == "Godot.GodotObject") return true;
        return false;
    }

    private static Type AsyncState(MethodInfo method) =>
        method.GetCustomAttribute<AsyncStateMachineAttribute>(false)?.StateMachineType ??
        method.GetCustomAttribute<IteratorStateMachineAttribute>(false)?.StateMachineType;

    private static IEnumerable<(MethodInfo Entry, Type State, Group Group)> Entries(
        Assembly assembly, IReadOnlySet<Type> ready, Action dispatcherExcluded, Type[] types,
        List<Type> deferred, IEnumerable<Type> incremental)
    {
        Module module = assembly.ManifestModule;
        var families = new Dictionary<Type, List<Type>>();
        foreach (Type type in incremental ?? types)
        {
            // Never scan a state machine as an independent script, even when
            // its parent is patched, generic, or otherwise ineligible.
            if (type == null || type.IsEnum || !IsGameplayType(type, module) ||
                typeof(IAsyncStateMachine).IsAssignableFrom(type) || typeof(IEnumerator).IsAssignableFrom(type)) continue;
            Group group = SafeOwners(type, module, ready);
            if (group == Group.Unsafe)
            {
                if (incremental != null) continue;
                if (deferred != null && IsDeferredCandidate(type)) deferred.Add(type);
                if (IsMainThreadScript(type, ready)) group = Group.MainDispatcher;
                else if (dispatcherExcluded == null || !IsGodotScript(type)) continue;
            }
            foreach (MethodInfo method in type.GetMethods(Declared))
            {
                // Generated closures and local functions are valid once their
                // declaring owner has completed its cctor. MoveNext is added
                // only through AsyncState and must not be scanned twice.
                if (method.Name == nameof(IAsyncStateMachine.MoveNext) ||
                    group == Group.MainDispatcher && !IsDispatcher(method) ||
                    incremental != null && IsDispatcher(method)) continue;
                if (group == Group.Unsafe || !HasManagedBody(method))
                {
                    if (dispatcherExcluded != null && IsDispatcher(method)) dispatcherExcluded();
                    continue;
                }
                if (!method.ContainsGenericParameters)
                {
                    yield return (method, group == Group.MainDispatcher ? null : AsyncState(method), group);
                    continue;
                }
                if (!method.IsGenericMethodDefinition || method.GetGenericArguments() is not [Type parameter]) continue;
                Type family = ClosureFamily(method);
                if (type.FullName == Core + "Nodes.Pooling.NodePool" && method.Name is "Get" or "Free")
                    family = assembly.GetType(Core + "Nodes.Pooling.IPoolable");
                if (type.FullName == Core + "Hooks.Hook" && parameter.GetGenericParameterConstraints() is [Type constraint]
                    && constraint.Module == module && constraint != assembly.GetType(Core + "Models.AbstractModel"))
                    family = constraint;
                if (family == null) continue;
                if (!families.TryGetValue(family, out var arguments))
                {
                    arguments = new List<Type>();
                    foreach (Type candidate in types)
                        if (candidate != null && family.IsAssignableFrom(candidate) && IsStockArgument(candidate, module))
                            arguments.Add(candidate);
                    families.Add(family, arguments);
                }
                Type state = AsyncState(method);
                foreach (Type argument in arguments)
                {
                    MethodInfo closed;
                    try { closed = method.MakeGenericMethod(argument); }
                    catch (ArgumentException) { continue; } // e.g. a packet without a public default constructor
                    yield return (closed, state, group);
                }
            }
        }
    }

    internal static IEnumerable<(MethodInfo Entry, MethodInfo Target, Group Group)> FirstPlayMethods(
        Assembly assembly, IReadOnlySet<Type> ready = null, Action dispatcherExcluded = null,
        Type[] types = null, List<Type> deferred = null, IEnumerable<Type> incremental = null)
    {
        if (!IsGame(assembly)) yield break;
        Module module = assembly.ManifestModule;
        types ??= GameTypes(assembly);
        foreach (var (entry, stateType, group) in Entries(assembly, ready, dispatcherExcluded, types, deferred, incremental))
        {
            yield return (entry, entry, group);
            Type state = stateType;
            if (state == null || state.Module != module || state.DeclaringType != entry.DeclaringType) continue;
            if (entry.IsGenericMethod)
            {
                if (!state.IsGenericTypeDefinition || state.GetGenericArguments().Length != 1) continue;
                state = state.MakeGenericType(entry.GetGenericArguments());
            }
            if (state.ContainsGenericParameters || (!typeof(IAsyncStateMachine).IsAssignableFrom(state) && !typeof(IEnumerator).IsAssignableFrom(state))) continue;
            MethodInfo body = state.GetMethod("MoveNext", Declared, null, Type.EmptyTypes, null);
            if (IsSafeMethod(body, module, ready)) yield return (entry, body, group);
        }
    }
}
