using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Candidate = STS2Mobile.Patches.FirstRunJitProfile.Candidate;

namespace STS2Mobile.Patches;

// Shared with asset dependency discovery. Only InlineMethod operands are
// references to invocations, constructors or delegate targets, not ldtoken.
internal static class JitMethodTokens
{
    private const sbyte Unknown = -1, Method = -2, Switch = -3;
    private static readonly sbyte[] Sizes = BuildSizes();

    private static sbyte[] BuildSizes()
    {
        var sizes = new sbyte[512];
        Array.Fill(sizes, Unknown);
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode code || code.OpCodeType == OpCodeType.Nternal) continue;
            sizes[(code.Size == 1 ? 0 : 256) + (byte)code.Value] = code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineMethod => Method,
                OperandType.InlineSwitch => Switch,
                _ => 4,
            };
        }
        return sizes;
    }

    internal static bool TryRead(ref ReadOnlySpan<byte> il, out int token)
    {
        token = 0;
        while (!il.IsEmpty)
        {
            int op = il[0];
            if (op == 0xfe)
            {
                if (il.Length < 2) return false;
                op = 256 + il[1];
            }
            il = il[(op >= 256 ? 2 : 1)..];
            int size = Sizes[op];
            if (size == Method || size == Switch)
            {
                if (il.Length < 4) return false;
                int value = BinaryPrimitives.ReadInt32LittleEndian(il);
                il = il[4..];
                if (size == Method) { token = value; return true; }
                if ((uint)value > (uint)il.Length / 4) return false;
                size = value * 4;
            }
            if ((uint)size > (uint)il.Length) return false;
            il = il[size..];
        }
        return false;
    }
}

// One hop from a vetted stock body. MethodSpec is the only source of generic
// instantiations; never guess arguments from a family, a model or a mod.
internal sealed class JitCallEdges(Assembly game)
{
    private static readonly Module Runtime = typeof(AsyncTaskMethodBuilder).Module;
    private readonly Module _stock = FirstRunJitProfile.IsGame(game) ? game.ManifestModule : null;

    private static bool Unsupported(Exception error) => error is ArgumentException or BadImageFormatException or
        NotSupportedException or TypeLoadException or MissingMemberException or FileNotFoundException or FileLoadException;

    // Keep the cursor on the stack in each iterator step. Generic calls inside
    // MoveNext refer to the declaring type's !n, those in the entry to !!n.
    private struct Calls
    {
        private readonly Module _module;
        private readonly Type[] _types, _methods;
        private readonly byte[] _body;
        private int _at;

        internal Calls(MethodBase source)
        {
            _module = source.Module;
            _types = source.DeclaringType.IsConstructedGenericType ? source.DeclaringType.GetGenericArguments() : null;
            _methods = source.IsGenericMethod ? source.GetGenericArguments() : null;
            _body = source.GetMethodBody()?.GetILAsByteArray();
        }

        // An observer often forwards to an event dispatcher or a local lambda.
        // Only same-module MethodDefs: no MemberRef resolution into dependencies,
        // generic specialization, or search of the rest of the MOD assembly.
        internal bool NextObserver(out MethodInfo call)
        {
            ReadOnlySpan<byte> il = _body.AsSpan(_at);
            while (JitMethodTokens.TryRead(ref il, out int token))
            {
                if (token >> 24 != 0x06) continue;
                try
                {
                    if (_module.ResolveMethod(token) is not MethodInfo method || method.Module != _module) continue;
                    _at = _body.Length - il.Length;
                    call = method;
                    return true;
                }
                catch (Exception error) when (Unsupported(error)) { }
            }
            call = null;
            return false;
        }

        internal bool Next(out MethodBase call)
        {
            ReadOnlySpan<byte> il = _body.AsSpan(_at);
            while (JitMethodTokens.TryRead(ref il, out int token))
            {
                int table = token >> 24;
                if (table != 0x2b && (_module == Runtime || table is not (0x06 or 0x0a))) continue;
                try
                {
                    call = _module.ResolveMethod(token, _types, _methods);
                    if (call == null) continue;
                    if (call.Module == Runtime)
                    {
                        if (table != 0x2b || call.ContainsGenericParameters || call.Name is not
                            ("Start" or "AwaitUnsafeOnCompleted" or "AwaitOnCompleted" or "GetStateMachineBox") ||
                            !FirstRunJitProfile.HasManagedBody(call)) continue;
                    }
                    else if (call.Module != _module || call.Name == nameof(IAsyncStateMachine.MoveNext) ||
                        !FirstRunJitProfile.IsSafeMethod(call, _module) ||
                        typeof(IAsyncStateMachine).IsAssignableFrom(call.DeclaringType) ||
                        typeof(IEnumerator).IsAssignableFrom(call.DeclaringType)) continue;
                    _at = _body.Length - il.Length;
                    return true;
                }
                catch (Exception error) when (Unsupported(error)) { } // Unavailable reference on this build.
            }
            call = null;
            return false;
        }
    }

    internal static IEnumerable<MethodInfo> ObserverCalls(Candidate root)
    {
        var calls = new Calls(root.Target);
        while (calls.NextObserver(out var method)) yield return method;
    }

    private static bool StockSignature(Type type, Module stock)
    {
        if (type.Module != Runtime && type.Module != stock) return false;
        if (type.IsConstructedGenericType)
            foreach (var argument in type.GetGenericArguments())
                if (!StockSignature(argument, stock)) return false;
        return true;
    }

    private static bool Builder(Candidate root, MethodBase call, out Type[] args)
    {
        args = null;
        if (call.IsStatic || !call.IsPublic) return false;
        Type owner = call.DeclaringType;
        Type definition = owner.IsConstructedGenericType ? owner.GetGenericTypeDefinition() : owner;
        if (definition != typeof(AsyncTaskMethodBuilder) && definition != typeof(AsyncTaskMethodBuilder<>) &&
            definition != typeof(AsyncValueTaskMethodBuilder) && definition != typeof(AsyncValueTaskMethodBuilder<>) &&
            definition != typeof(AsyncVoidMethodBuilder)) return false;
        args = call.GetGenericArguments();
        Module stock = root.Target.Module;
        if (args.Length == 0 || !StockSignature(owner, stock)) return false;
        Type state = args[^1];
        if (!state.IsValueType || state.Module != stock || !typeof(IAsyncStateMachine).IsAssignableFrom(state)) return false;
        if (call.Name == "Start")
        {
            Type host = root.Entry.DeclaringType;
            return args.Length == 1 && root.Entry == root.Target && StockSignature(state, stock) &&
                state.DeclaringType == (host.IsConstructedGenericType ? host.GetGenericTypeDefinition() : host);
        }
        return args.Length == 2 && root.Target.DeclaringType == state && args[0].IsValueType &&
            args[0].Module == Runtime && StockSignature(args[0], stock);
    }

    // Mono 9 forwards Await* through a static AsyncTaskMethodBuilder<TResult>
    // overload. Unwrap just that overload, not an arbitrary CoreLib call graph.
    private static IEnumerable<Candidate> Helpers(MethodBase builder, Type[] args)
    {
        var calls = new Calls(builder);
        while (calls.Next(out var method))
        {
            if (!method.IsStatic || method.Name != builder.Name) continue;
            var owner = method.DeclaringType;
            if (builder.Name == "Start")
            {
                if (owner.FullName == "System.Runtime.CompilerServices.AsyncMethodBuilderCore" &&
                    method.GetGenericArguments() is [Type state] && state == args[0]) yield return new(builder, method);
                continue;
            }
            if (!owner.IsConstructedGenericType || owner.GetGenericTypeDefinition() != typeof(AsyncTaskMethodBuilder<>) ||
                method.GetGenericArguments() is not [Type awaiter, Type machine] || awaiter != args[0] || machine != args[1]) continue;
            yield return new(builder, method);
            var forwarded = new Calls(method);
            while (forwarded.Next(out var helper))
            {
                if (!helper.IsStatic || helper.DeclaringType != owner || helper.GetGenericArguments() is not [Type argument]) continue;
                if ((helper.Name == "GetStateMachineBox" && argument == machine) ||
                    (helper.Name == builder.Name && argument == awaiter)) yield return new(builder, helper);
            }
        }
    }

    private bool SafeRoot(Candidate root)
    {
        try
        {
            if (!FirstRunJitProfile.IsSafeMethod(root.Target, _stock)) return false;
            if (root.Entry == root.Target) return root.Target.Name != nameof(IAsyncStateMachine.MoveNext);
            return root.Target.Name == nameof(IAsyncStateMachine.MoveNext) &&
                FirstRunJitProfile.IsSafeMethod(root.Entry, _stock);
        }
        catch (Exception error) when (Unsupported(error)) { return false; }
    }

    internal IEnumerable<Candidate> From(Candidate root)
    {
        if (!SafeRoot(root)) yield break;
        var calls = new Calls(root.Target);
        MethodBase lastBuilder = null;
        while (calls.Next(out var call))
        {
            if (call.Module != Runtime)
            {
                yield return new(call, call);
                continue;
            }
            if (call == lastBuilder || !Builder(root, call, out var args)) continue;
            lastBuilder = call;
            yield return new(root.Entry, call);
            foreach (var helper in Helpers(call, args)) yield return helper;
        }
    }
}
