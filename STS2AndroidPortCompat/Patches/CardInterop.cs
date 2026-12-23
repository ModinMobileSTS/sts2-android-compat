using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;

namespace STS2Mobile.Patches;

// Only used at audited game call sites. Never intercept GetChildren, EmitSignal
// or a Variant conversion globally: mods can retain arrays and Variant copies.
internal static class CardInterop
{
    internal static IEnumerable<CodeInstruction> HolderSnapshot(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        // Preserve the original container getter. Match only the contiguous
        // GetChildren(false).OfType<NHandCardHolder>().ToList() expression.
        var children = typeof(Node).GetMethod(nameof(Node.GetChildren), [typeof(bool)]);
        if (code.Count != 7 || !code[0].IsLdarg(0) || code[1].opcode != OpCodes.Call ||
            !code[2].LoadsConstant(0) || !code[3].Calls(children) ||
            !code[4].Calls(((Func<System.Collections.IEnumerable, IEnumerable<NHandCardHolder>>)Enumerable.OfType<NHandCardHolder>).Method) ||
            !code[5].Calls(((Func<IEnumerable<NHandCardHolder>, List<NHandCardHolder>>)Enumerable.ToList).Method) ||
            code[6].opcode != OpCodes.Ret || code.Any(i => i.labels.Count != 0 || i.blocks.Count != 0)) return code;
        code[2] = CodeInstruction.Call(typeof(CardInterop), nameof(Snapshot));
        code.RemoveRange(3, 3);
        return code;
    }

    private static List<NHandCardHolder> Snapshot(Node container)
    {
        // The caller owns a fresh snapshot, including on nested layouts. No
        // caching of holders, visibility, child order or the active predicate.
        int count = container.GetChildCount();
        var holders = new List<NHandCardHolder>(count);
        for (int i = 0; i < count; i++)
            if (container.GetChild(i) is NHandCardHolder holder) holders.Add(holder);
        return holders;
    }

    internal static IEnumerable<CodeInstruction> ObjectSignals(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var convert = typeof(Variant).GetMethod("op_Implicit", [typeof(GodotObject)]);
        var emit = typeof(GodotObject).GetMethod(nameof(GodotObject.EmitSignal), [typeof(StringName), typeof(Variant[])]);
        for (int i = 0; i + 7 < code.Count; ++i)
        {
            // Only a fresh, one-element params array with a direct object
            // conversion. Never take ownership of a caller-supplied Variant.
            if (!code[i].LoadsConstant(1) || code[i + 1].opcode != OpCodes.Newarr || !Equals(code[i + 1].operand, typeof(Variant)) ||
                code[i + 2].opcode != OpCodes.Dup || !code[i + 3].LoadsConstant(0) ||
                !(code[i + 4].IsLdarg(0) || code[i + 4].IsLdarg(1)) || !code[i + 5].Calls(convert) ||
                code[i + 6].opcode != OpCodes.Stelem || !Equals(code[i + 6].operand, typeof(Variant)) || !code[i + 7].Calls(emit) ||
                code[i].blocks.Count != 0 || code.Skip(i + 1).Take(7).Any(c => c.labels.Count != 0 || c.blocks.Count != 0)) continue;
            // MousePressed and MouseReleased branch to the same array creation.
            code[i] = code[i + 4].MoveLabelsFrom(code[i]);
            code[i + 1] = CodeInstruction.Call(typeof(CardInterop), nameof(EmitObject));
            code.RemoveRange(i + 2, 6);
        }
        return code;
    }

    internal static Error EmitObject(GodotObject owner, StringName signal, GodotObject payload)
    {
        // Both GodotSharp overloads forward to the same span-based icall.
        // Deferred connections copy their arguments in Godot, synchronously.
        // Keep each call's own Variant through dispatch, not the borrowed object.
        using Variant value = payload;
        return owner.EmitSignal(signal, new ReadOnlySpan<Variant>(in value));
    }
}
