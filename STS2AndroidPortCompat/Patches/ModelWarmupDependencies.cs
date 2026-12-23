using System;
using System.Collections.Generic;
using System.Reflection;

namespace STS2Mobile.Patches;

// Asset planning runs on the game thread. Walk operand boundaries, not raw byte
// matches; only generic calls and the two direct OrbCmd tokens are relevant.
// Do not construct a Harmony instruction graph or resolve every field/string.
internal sealed class ModelWarmupDependencies
{
    internal readonly record struct Links(HashSet<Type> Powers, bool UsesOrbs);
    private readonly Dictionary<Type, Links> _index = new();
    private readonly HashSet<int> _orbCalls = new();
    private readonly Type _power, _orbCmd;

    internal ModelWarmupDependencies(Type power, Type orbCmd)
    {
        _power = power;
        _orbCmd = orbCmd;
        foreach (var method in orbCmd.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (method.Name is "Channel" or "AddSlots") _orbCalls.Add(method.MetadataToken);
    }

    internal Links For(Type owner)
    {
        if (owner == null || owner.Module != _power.Module) return default;
        if (_index.TryGetValue(owner, out var links)) return links;
        HashSet<Type> powers = null;
        bool orbs = false;
        foreach (var method in FirstRunJitProfile.MetadataBodies(owner))
        {
            ReadOnlySpan<byte> il = method.GetMethodBody()?.GetILAsByteArray();
            while (JitMethodTokens.TryRead(ref il, out int token))
            {
                if (_orbCalls.Contains(token)) orbs = true;
                else if (token >> 24 == 0x2b && owner.Module.ResolveMethod(token) is MethodInfo call && call.Module == owner.Module)
                {
                    if (call.DeclaringType == _orbCmd && _orbCalls.Contains(call.MetadataToken)) orbs = true;
                    else if (call.GetGenericArguments() is [Type power] && power.Module == owner.Module && power.IsSubclassOf(_power))
                        (powers ??= new()).Add(power);
                }
            }
        }
        return _index[owner] = new Links(powers, orbs);
    }
}
