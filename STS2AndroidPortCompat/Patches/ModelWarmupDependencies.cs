using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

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
    private static readonly OperandType[] Operands = BuildOperandTable();

    internal ModelWarmupDependencies(Type power, Type orbCmd)
    {
        _power = power;
        _orbCmd = orbCmd;
        foreach (var method in orbCmd.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (method.Name is "Channel" or "AddSlots") _orbCalls.Add(method.MetadataToken);
    }

    private static OperandType[] BuildOperandTable()
    {
        var table = new OperandType[512];
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.GetValue(null) is OpCode code)
                table[(code.Size == 1 ? 0 : 256) + (byte)code.Value] = code.OperandType;
        return table;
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
            while (!il.IsEmpty)
            {
                int op = il[0] == 0xfe ? 256 + il[1] : il[0];
                il = il[(op >= 256 ? 2 : 1)..];
                OperandType operand = Operands[op];
                if (operand == OperandType.InlineMethod)
                {
                    int token = BinaryPrimitives.ReadInt32LittleEndian(il);
                    if (_orbCalls.Contains(token)) orbs = true;
                    else if (token >> 24 == 0x2b && owner.Module.ResolveMethod(token) is MethodInfo call && call.Module == owner.Module)
                    {
                        if (call.DeclaringType == _orbCmd && _orbCalls.Contains(call.MetadataToken)) orbs = true;
                        else if (call.GetGenericArguments() is [Type power] && power.Module == owner.Module && power.IsSubclassOf(_power))
                            (powers ??= new()).Add(power);
                    }
                }
                int size = operand switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BinaryPrimitives.ReadInt32LittleEndian(il),
                    _ => 4,
                };
                il = il[size..];
            }
        }
        return _index[owner] = new Links(powers, orbs);
    }
}
