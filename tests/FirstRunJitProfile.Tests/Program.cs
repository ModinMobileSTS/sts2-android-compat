using System;
using System.IO;
using System.Linq;
using System.Reflection;
using STS2Mobile.Patches;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0]))
            throw new ArgumentException("usage: FirstRunJitProfile.Tests path/to/v0.115.0/sts2.dll");

        Assembly original = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        if (!FirstRunJitProfile.IsCompatible(original))
            throw new InvalidOperationException("v0.115.0 sts2 MVID was not recognized");
        if (FirstRunJitProfile.IsCompatible(typeof(Program).Assembly) ||
            FirstRunJitProfile.Resolve(typeof(Program).Assembly, FirstRunJitProfile.MethodTokens[0]) != null)
            throw new InvalidOperationException("non-game assembly unexpectedly passed MVID gate");
        if (FirstRunJitProfile.MethodTokens.Distinct().Count() != FirstRunJitProfile.MethodTokens.Length)
            throw new InvalidOperationException("profile token selection is not deterministic/deduplicated");

        MethodInfo first = null;
        int eligible = 0;
        foreach (int token in FirstRunJitProfile.MethodTokens)
        {
            MethodInfo method = FirstRunJitProfile.Resolve(original, token);
            if (method == null)
                throw new InvalidOperationException($"profile token 0x{token:x8} did not resolve");
            if (FirstRunJitProfile.IsSafeMethod(method, original))
            {
                eligible++;
                first ??= method;
            }
        }
        if (first == null)
            throw new InvalidOperationException("profile selected no eligible methods");

        MethodInfo combatManagerMethod = original.ManifestModule.ResolveMethod(0x0600602b) as MethodInfo;
        if (combatManagerMethod == null || combatManagerMethod.DeclaringType?.TypeInitializer == null ||
            FirstRunJitProfile.IsSafeMethod(combatManagerMethod, original))
            throw new InvalidOperationException(".cctor owner was not rejected");
        Console.WriteLine($"profile ok: {FirstRunJitProfile.MethodTokens.Length} tokens, eligible={eligible}, first={first.DeclaringType.FullName}.{first.Name}");
        return 0;
    }
}
