using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    private static class EventControllers
    {
        internal static readonly Type Oil = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Vfx.NOilSpillVfx");
        internal static readonly Type Giant = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Vfx.NWaterfallGiantVfx");
    }

    // Harmony can regenerate a method later, e.g. after another owner is
    // removed. Keep the audited contract for each patched method, not mutable
    // thread-local setup state that disappears after the first compilation.
    private static readonly Dictionary<MethodBase, (int Amount, int Alternate, string[] Fields)> Writes = new();

    private static void InstallDynamic(Harmony harmony)
    {
        // Living Fog's attack and hurt sparks use trails. Leave both transitions alone.
        Hook(harmony, "Nodes.Vfx.NOilSpillVfx", nameof(Node._Ready), nameof(PrimeOil));
        Patch(EventControllers.Oil, "TurnOnSprayAttack", 2000, 0, "_sprayParticles");
        Patch(EventControllers.Oil, "TurnOnSlamSpray", 800, 0, "_rainDropParticles");
        Patch(EventControllers.Oil, "TurnOnDeathSpray", 500, 0, "_sprayParticles");
        string[] leaks = ["_steamLeakParticles1", "_steamLeakParticles2", "_steamLeakParticles3"];
        Patch(EventControllers.Giant, "Buildup1", 8, 10, leaks);
        Patch(EventControllers.Giant, "Buildup2", 15, 20, leaks);
        Patch(EventControllers.Giant, "Buildup3", 20, 28, leaks);

        void Patch(Type type, string name, int amount, int alternate, params string[] fields)
        {
            if (type?.BaseType != typeof(Node)) return;
            const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic;
            var method = type.GetMethod(name, 0, flags, null, Type.EmptyTypes, null);
            if (method is not { IsPrivate: true } || method.ReturnType != typeof(void) ||
                Harmony.GetPatchInfo(method)?.Owners.Count > 0) return;
            try
            {
                Writes.Add(method, (amount, alternate, fields));
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(PowerParticles), nameof(ScaleEventCount)));
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Skipping particle count for {type.Name}.{name}: {error.Message}");
            }
        }
    }

    // Change only the integer entering the game's assignment. The three steam
    // leaks share one RHS, before dup/stloc; never apply a second Amount write
    // or move the original OneShot, Restart, lifetime or emission transitions.
    private static IEnumerable<CodeInstruction> ScaleEventCount(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        if (!Writes.TryGetValue(original, out var contract)) return instructions;
        var (amount, alternate, fields) = contract;
        var code = instructions.ToList();
        var setter = AccessTools.DeclaredPropertySetter(typeof(GpuParticles2D), nameof(GpuParticles2D.Amount));
        if (setter == null || code.Count(i => i.Calls(setter)) != fields.Length) return code;
        int first = code.FindIndex(i => i.Calls(setter));
        bool steam = fields.Length == 3;
        int value = first - (steam ? 3 : 1);
        if (value < 2 * fields.Length || !(code[value].LoadsConstant(amount) || steam && code[value].LoadsConstant(alternate))) return code;
        if (steam)
        {
            int cursor = value + 1;
            for (int i = 1; i < fields.Length; i++)
            {
                if (cursor + 3 >= code.Count || code[cursor++].opcode != OpCodes.Dup || !code[cursor].IsStloc()) return code;
                int local = code[cursor++].LocalIndex();
                if (!code[cursor++].Calls(setter)) return code;
                // A setter may have a trailing sequence point in a debug build.
                while (cursor < code.Count && code[cursor].opcode == OpCodes.Nop) cursor++;
                if (cursor >= code.Count || !code[cursor].IsLdloc() || code[cursor++].LocalIndex() != local) return code;
            }
            if (cursor >= code.Count || !code[cursor].Calls(setter)) return code;
        }

        // Pass the actual receivers, not just a lookup by scene path: a mod
        // can replace a cached field without replacing the original child.
        var args = new List<CodeInstruction>(2 + 2 * fields.Length) { new(OpCodes.Ldarg_0) };
        for (int i = 0; i < fields.Length; i++)
        {
            int at = value - 2 * (fields.Length - i);
            if (!code[at].IsLdarg(0) || code[at + 1].opcode != OpCodes.Ldfld || code[at + 1].operand is not FieldInfo field ||
                field.DeclaringType != original.DeclaringType || field.FieldType != typeof(GpuParticles2D) || field.Name != fields[i]) return code;
            args.Add(new CodeInstruction(OpCodes.Ldarg_0));
            args.Add(new CodeInstruction(OpCodes.Ldfld, field));
        }
        args.Add(CodeInstruction.Call(typeof(PowerParticles), steam ? nameof(SteamCount) : nameof(OilCount)));
        code.InsertRange(value + 1, args);
        return code;
    }

    private static class EventPaths
    {
        internal static readonly NodePath Spray = new("Visuals/MouthSpraySlot/SprayParticles");
        internal static readonly NodePath Rain = new("Visuals/MouthSpraySlot/RainDropParticles");
        internal static readonly NodePath Leak1 = new("Visuals/SteamLeakSlot1/steamLeakParticles1");
        internal static readonly NodePath Leak2 = new("Visuals/SteamLeakSlot2/steamLeakParticles2");
        internal static readonly NodePath Leak3 = new("Visuals/SteamLeakSlot3/steamLeakParticles3");
    }

    private static bool EventEmitter(Node owner, GpuParticles2D emitter, NodePath path, string texture) =>
        emitter is { OneShot: false } && emitter.Texture?.ResourcePath == texture &&
        owner.GetNodeOrNull<Node>(path) == emitter && Eligible(emitter, owner);

    // Ready restarts the authored 2000-particle spray before turning it off.
    // A creature-root Ready visitor would miss that initial allocation.
    private static void PrimeOil(Node __instance)
    {
        if (__instance.Owner?.GetNodeOrNull<GpuParticles2D>(EventPaths.Spray) is not { Amount: 2000 } spray) return;
        int amount = OilCount(2000, __instance, spray);
        if (amount < 2000) spray.Amount = amount;
    }

    private static int OilCount(int amount, Node controller, GpuParticles2D emitter)
    {
        const string oil = "res://images/vfx/monsters/sludge_spinner/sludge_spinner_";
        if (controller.GetType() != EventControllers.Oil ||
            controller.Owner is not Node2D { SceneFilePath: "res://scenes/creature_visuals/sludge_spinner.tscn" } owner) return amount;
        bool rain = amount == 800;
        return EventEmitter(owner, emitter, rain ? EventPaths.Rain : EventPaths.Spray,
            rain ? oil + "drop_particle.png" : oil + "particle_1.png") ? Count(amount, Variant.Stream) : amount;
    }

    private static int SteamCount(int amount, Node controller, GpuParticles2D a, GpuParticles2D b, GpuParticles2D c)
    {
        const string steam = "res://images/vfx/monsters/the_insatiable/sand_cloud.png";
        return controller.GetType() == EventControllers.Giant &&
            controller.Owner is Node2D { SceneFilePath: "res://scenes/creature_visuals/waterfall_giant.tscn" } owner &&
            EventEmitter(owner, a, EventPaths.Leak1, steam) && EventEmitter(owner, b, EventPaths.Leak2, steam) &&
            EventEmitter(owner, c, EventPaths.Leak3, steam) ? Count(amount, Variant.Accent) : amount;
    }
}
