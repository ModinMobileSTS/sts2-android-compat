using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace STS2Mobile.Patches;

// First plays are selected by their stock method identities. The separate
// first-run trace (jitA/cpuB/cpuC) is only valid for the exact v0.115.0 module.
internal static class FirstRunJitProfile
{
    internal static readonly Guid ModuleVersionId = new("6672e056-6803-48b0-bd60-8036a84e7fbd");

    // Median main-thread JIT time, descending, for methods in >12.5 ms
    // post-menu submission gaps in all three traces. Exclude synthetic driver
    // work, generated dispatchers and the existing named warmup. Runtime safety
    // checks still apply, including to the owners of generated MoveNext methods.
    // The runtime also skips patched methods; later entries fill those slots.
    internal static readonly int[] MethodTokens =
    {
        0x0600a904, 0x06001029, 0x0600c21a, 0x06000985, 0x060056df, 0x0600d817,
        0x06001602, 0x0600c57e, 0x0600cb73, 0x0600a90e, 0x0600158a, 0x0600da61,
        0x0600c1a7, 0x0600c5a6, 0x06009dee, 0x06000b2c, 0x06006208, 0x0600c712,
        0x0600c704, 0x06005929, 0x06007f77, 0x06001762, 0x0600c62e, 0x0600c699,
        0x06008aa8, 0x06001664, 0x0600c695, 0x0600a6fa, 0x0600589d, 0x060056fc,
        0x06005527, 0x0600d52f, 0x06000d3a, 0x060010e7, 0x0600c68d, 0x0600ba8a,
        0x0600c1eb, 0x06005eed, 0x0600a882, 0x0600c159, 0x06007f4a, 0x0600cc19,
        0x0600c71e, 0x060095d6, 0x0600566b, 0x0600a6ea, 0x0600b99b, 0x06001767,
        0x06005efb, 0x0600d59d, 0x0600b3a2, 0x0600a9f2, 0x06001661, 0x0600de90,
        0x06008676, 0x06007f73, 0x06005efc, 0x0600cb8f, 0x0600c706, 0x0600c708,
        0x0600c71a, 0x06000dbd, 0x0600a923, 0x0600a646, 0x0600c59a, 0x0600c6f0,
        0x06001582, 0x060052e4, 0x0600c6fa, 0x0600a710, 0x0600c555, 0x0600c1e1,
        0x06000c6f, 0x0600c6f2, 0x0600c1c1, 0x0600b3e6, 0x06001960, 0x0600c1c3,
        0x0600a6fc, 0x0600de5e, 0x0600c736, 0x0600c58e, 0x0600c6e6, 0x0600c2c9,
        0x0600a728, 0x06005675, 0x06005662, 0x060099df, 0x0600de53, 0x0600cb75,
        0x060086c2, 0x0600d9fb, 0x0600a908, 0x06005891, 0x06001a6d, 0x0600cc12,
        0x0600003e, 0x06005f38, 0x060056c3, 0x06005af7, 0x06008ab7, 0x06005525,
        0x06002fb4, 0x06005496, 0x0600ce37, 0x0600aae4, 0x06000dc0, 0x0600175f,
        0x06009f7e, 0x0600bf71, 0x0600a70a, 0x0600609a, 0x0600106c, 0x0600df29,
        0x06007459, 0x0600603f, 0x0600c6e0, 0x06006cd4, 0x06000dcc, 0x0600c15d,

        // Second pass: remaining methods from the same three slow-frame
        // captures, ordered by measured in-combat JIT cost (>= 200 us).
        0x06009068, 0x06005ae2, 0x0600c2e1, 0x0600dbcb, 0x0600cc67, 0x06006030,
        0x0600c58a, 0x0600c722, 0x0600a921, 0x0600565c, 0x06007465, 0x06006034,
        0x06000ef4, 0x0600c2e4, 0x0600be1e, 0x0600c244, 0x060054a6, 0x06009a20,
        0x0600c614, 0x0600aa9e, 0x0600d073, 0x0600b3e8, 0x06001585, 0x060096e9,
        0x0600c151, 0x060056be, 0x0600b9f5, 0x0600cf1e, 0x0600dbc9, 0x0600c14f,
        0x060056c0, 0x0600ce45, 0x060010e5, 0x06003409, 0x0600120f, 0x0600c580,
        0x06000f3a, 0x0600b3a4, 0x0600534f, 0x06001657, 0x06006534, 0x0600c1c7,
        0x060013b2, 0x0600c2cb, 0x060097e7, 0x060097dc, 0x060067eb, 0x0600cd13,
        0x0600b019, 0x0600c179, 0x060013b6, 0x06005200, 0x0600cdfe, 0x0600c153,
        0x06004af6, 0x0600d13f, 0x0600616c, 0x060008e8, 0x060042ad, 0x06005f7a,
        0x06006d43, 0x0600debd, 0x060056bf, 0x060008e6, 0x06005658, 0x0600c1df,
        0x06009b3b, 0x0600cd44, 0x0600d029, 0x0600c165, 0x06001a9e, 0x0600d022,
        0x0600158b, 0x0600c710, 0x0600b3a0, 0x0600592a, 0x06000c71, 0x0600c1d1,
        0x0600de92, 0x0600c6fc, 0x0600c169, 0x0600c187, 0x06000ba4, 0x060067ec,
        0x06004da8, 0x06002d2a, 0x06006089, 0x06007457, 0x06006716, 0x0600b12e,
        0x0600c584, 0x0600592c, 0x0600c1e7, 0x0600c17b, 0x0600cc6e, 0x0600c62c,
        0x0600aedb, 0x0600c157, 0x0600c15f, 0x0600c19b, 0x0600c173, 0x0600c58c,
        0x06005435, 0x060013c1, 0x0600c1bf, 0x0600c163, 0x06009a34, 0x06009bbf,
        0x06009946, 0x0600988b, 0x06007db4, 0x06006c5e, 0x06009a21, 0x060099de,
        0x06005ed6, 0x06008dbb, 0x060099e0, 0x06009071, 0x06002ad8, 0x0600aaa2,
        0x0600c236, 0x06006a87, 0x060096f8, 0x0600099f, 0x0600cbe6, 0x06006723,
        0x0600b3a6, 0x0600605f, 0x0600c19f, 0x0600b08d, 0x06009069, 0x060096ef,
        0x06005b55, 0x06006037, 0x06000bea, 0x060054a0, 0x06005acf, 0x06004f3b,
        0x0600c67b, 0x0600c720, 0x0600c69d, 0x0600c16d, 0x0600544c, 0x06005469,
        0x060041e1, 0x060095d4, 0x060058d4, 0x060056f4, 0x060096f6, 0x060099be,
        0x06006866, 0x0600336a, 0x06003362, 0x060067dd, 0x06000a17, 0x0600c2e2,
        0x0600cfc3, 0x060096e8, 0x06005eec, 0x0600547e, 0x0600b12c, 0x0600d071,
        0x06003361, 0x06005eee, 0x0600c6af, 0x060067ad, 0x06005a5c, 0x0600c18f,
    };

    // Keep the token gate (also used by other patches) strictly v0.115.0.
    internal static bool SupportsFirstPlay(Assembly assembly)
    {
        Guid module = assembly.ManifestModule.ModuleVersionId;
        return (module == ModuleVersionId ||
                module == new Guid("5ea39e07-070b-4c4e-a0a4-4ba0e29ff9a5") || // 0.114.0
                module == new Guid("9d417b39-1d40-4fc7-b993-28acdc29e151")) && // 0.113.1
            string.Equals(assembly.GetName().Name, "sts2", StringComparison.Ordinal);
    }

    private const string Core = "MegaCrit.Sts2.Core.";
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    // The character has not been selected yet. Resolve the six stock decks
    // without constructing models, reading StartingDeck or walking mod types.
    private static readonly string[] Starters =
    {
        "StrikeIronclad", "DefendIronclad", "Bash",
        "StrikeSilent", "DefendSilent", "Neutralize", "Survivor",
        "StrikeRegent", "DefendRegent", "FallingStar", "Venerate",
        "StrikeNecrobinder", "DefendNecrobinder", "Bodyguard", "Unleash",
        "StrikeDefect", "DefendDefect", "Zap", "Dualcast",
        "StrikeFool", "DefendFool", "FoolishShot",
    };

    // Complement the existing attack execution, Damage and PlayVfx warmup.
    // These are declared methods only, including both GainBlock/Attack overloads.
    private static readonly (string Type, string[] Names)[] Shared =
    {
        ("Commands.CreatureCmd", new[] { "GainBlock", "ApplyDamageResults" }),
        ("Nodes.Vfx.NPowerAppliedVfx", new[] { "StartVfx" }),
        ("Nodes.Vfx.NBlockSparkVfx", new[] { "FlashAndFree" }),
        ("Nodes.Vfx.NHitSparkVfx", new[] { "FlashAndFree" }),
        ("Nodes.Vfx.NThinSliceVfx", new[] { "SelfDestruct" }),
        ("Commands.VfxCmd", new[] { "GetSideCenter" }),
        ("Commands.DamageCmd", new[] { "Attack" }),
        ("Commands.Builders.AttackCommand", new[] { "FromCard", "Targeting", "WithHitFx", "CreateContextAsync", "FromOsty", "FromArrow" }),
        ("Entities.Creatures.Creature", new[] { "DamageBlockInternal", "LoseHpInternal", "GainBlockInternal", "ApplyPowerInternal", "InvokePowerModified" }),
        ("Hooks.Hook", new[] { "BeforePowerAmountChanged", "ModifyPowerAmountGiven", "ModifyPowerAmountReceived",
            "AfterModifyingPowerAmountGiven", "AfterModifyingPowerAmountReceived", "AfterPowerAmountChanged",
            "BeforeBlockGained", "ModifyBlock", "AfterModifyingBlockAmount", "AfterBlockGained",
            "ModifyDamageInternal", "AfterModifyingDamageAmount", "ModifyHpLost", "AfterModifyingHpLostBeforeOsty",
            "AfterModifyingHpLostAfterOsty", "AfterDamageGiven" }),
    };

    private static readonly (string Type, string[] Names)[] Specials =
    {
        ("Commands.PlayerCmd", new[] { "GainStars" }),
        ("Commands.OstyCmd", new[] { "Summon" }),
        ("Commands.OrbCmd", new[] { "Channel", "EvokeNext", "Evoke" }),
        ("Commands.CardSelectCmd", new[] { "FromHandForDiscard", "FromHand" }),
        ("Commands.CardCmd", new[] { "Discard", "DiscardAndDraw" }),
        ("Commands.ArrowCmd", new[] { "ShootArrowAtTarget", "TryShootArrow", "ImpaleTarget" }),
    };

    private static IEnumerable<MethodInfo> Commands(Assembly assembly, (string Type, string[] Names)[] groups)
    {
        foreach (var (path, names) in groups)
        {
            Type type = assembly.GetType(Core + path);
            if (type == null) continue;
            foreach (string name in names)
            foreach (MethodInfo method in type.GetMember(name, MemberTypes.Method, Declared))
            {
                if (!method.IsGenericMethodDefinition)
                {
                    yield return method;
                    continue;
                }

                // Bash, Neutralize and Falling Star use the single-target overload,
                // not Apply<T>(..., IEnumerable<Creature>, ...). Zap channels Lightning.
                if (path == "Commands.PowerCmd" && name == "Apply" &&
                    method.GetParameters()[1].ParameterType.FullName == Core + "Entities.Creatures.Creature")
                {
                    yield return method.MakeGenericMethod(assembly.GetType(Core + "Models.Powers.VulnerablePower"));
                    yield return method.MakeGenericMethod(assembly.GetType(Core + "Models.Powers.WeakPower"));
                }
                else if (path == "Commands.OrbCmd" && name == "Channel")
                    yield return method.MakeGenericMethod(assembly.GetType(Core + "Models.Orbs.LightningOrb"));
            }
        }
    }

    private static IEnumerable<MethodInfo> FirstPlayEntries(Assembly assembly)
    {
        foreach (var method in Commands(assembly, new[] { ("Commands.PowerCmd", new[] { "Apply", "ModifyAmount", "FindExistingInstanceForStacking" }) }))
            yield return method;
        Type[] signature = { assembly.GetType(Core + "GameActions.Multiplayer.PlayerChoiceContext"),
            assembly.GetType(Core + "Entities.Cards.CardPlay") };
        foreach (string name in Starters)
        {
            Type type = assembly.GetType(Core + "Models.Cards." + name);
            MethodInfo method = type?.GetMethod("OnPlay", Declared, null, signature, null);
            if (method != null) yield return method;
        }
        foreach (var method in Commands(assembly, Shared))
            yield return method;
        foreach (var method in Commands(assembly, Specials))
            yield return method;
    }

    // The first turn checksum uses a distinct generic writer for every
    // nested value type. Resolve the actual v115 packet contracts; never
    // construct a game, serialize a dummy packet or advance the tracker.
    private static IEnumerable<MethodInfo> PacketMethods(Assembly assembly)
    {
        var writer = assembly.GetType(Core + "Multiplayer.Serialization.PacketWriter");
        var state = assembly.GetType(Core + "Entities.Multiplayer.NetFullCombatState");
        var replay = assembly.GetType(Core + "Multiplayer.Replay.CombatReplay");
        var packet = assembly.GetType(Core + "Multiplayer.Serialization.IPacketSerializable");
        var list = writer.GetMethod("WriteList", Declared);
        var write = writer.GetMethod("Write", Declared);
        foreach (Type type in state.GetNestedTypes(BindingFlags.Public))
        {
            if (!type.IsValueType || !packet.IsAssignableFrom(type)) continue;
            yield return list.MakeGenericMethod(type);
            yield return write.MakeGenericMethod(type);
            yield return type.GetMethod("Serialize", Declared);
        }
        foreach (var type in new[] { state, replay })
            yield return type.GetMethod("Serialize", Declared);
        foreach (var field in replay.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            var type = field.FieldType;
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(List<>)) continue;
            var element = type.GetGenericArguments()[0];
            if (packet.IsAssignableFrom(element)) yield return list.MakeGenericMethod(element);
        }
    }

    internal static IEnumerable<(MethodInfo Entry, MethodInfo Target)> FirstPlayMethods(Assembly assembly)
    {
        if (!SupportsFirstPlay(assembly)) yield break;
        if (IsCompatible(assembly))
            foreach (var method in PacketMethods(assembly)) yield return (method, method);
        foreach (MethodInfo entry in FirstPlayEntries(assembly))
        {
            yield return (entry, entry);
            // The state machine has its own generic definition, even for a
            // closed Apply<T>. Never guess compiler-generated names or ordinals.
            Type state = entry.GetCustomAttribute<AsyncStateMachineAttribute>(false)?.StateMachineType;
            if (state == null || state.DeclaringType != entry.DeclaringType) continue;
            if (state.IsGenericTypeDefinition)
                state = state.MakeGenericType(entry.GetGenericArguments());
            MethodInfo body = state.GetMethod(nameof(IAsyncStateMachine.MoveNext), Declared);
            if (body != null) yield return (entry, body);
        }
    }

    internal static bool IsCompatible(Assembly assembly)
    {
        return assembly.ManifestModule.ModuleVersionId == ModuleVersionId &&
            string.Equals(assembly.GetName().Name, "sts2", StringComparison.OrdinalIgnoreCase);
    }

    internal static MethodInfo Resolve(Assembly assembly, int token)
    {
        if (!IsCompatible(assembly))
            return null;
        try
        {
            return assembly.ManifestModule.ResolveMethod(token) as MethodInfo;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    internal static bool IsSafeMethod(MethodInfo method, Assembly assembly)
    {
        if (method == null || method.Module != assembly.ManifestModule || method.IsAbstract || method.IsConstructor ||
            method.ContainsGenericParameters || method.IsSpecialName ||
            (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
            return false;
        Type declaringType = method.DeclaringType;
        if (declaringType == null || declaringType.ContainsGenericParameters)
            return false;
        string ns = declaringType.Namespace;
        if (ns == null || !ns.StartsWith("MegaCrit.Sts2.Core.", StringComparison.Ordinal) ||
            ns.StartsWith("MegaCrit.Sts2.Core.AutoSlay", StringComparison.Ordinal))
            return false;

        // GetFunctionPointer may initialize a type. Reject an owner, nested
        // owner, or base type with an explicit initializer rather than changing
        // game state just to compile a profile method.
        for (Type owner = method.DeclaringType; owner != null; owner = owner.DeclaringType)
        {
            if (owner.ContainsGenericParameters || owner.TypeInitializer != null)
                return false;
        }
        for (Type baseType = method.DeclaringType.BaseType; baseType != null; baseType = baseType.BaseType)
        {
            if (baseType.TypeInitializer != null)
                return false;
        }
        return true;
    }
}
