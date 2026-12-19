using System;
using System.Reflection;

namespace STS2Mobile.Patches;

// The profile was captured from the v0.115.0 first-run path (jitA/cpuB/cpuC).
// Tokens are metadata identities, not names: this keeps the warmup reproducible
// while refusing to guess when the shipped sts2 assembly changes.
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
    };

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
