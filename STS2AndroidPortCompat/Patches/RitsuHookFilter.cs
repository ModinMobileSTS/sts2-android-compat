using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;

namespace STS2Mobile.Patches;

// RitsuLib checks whether to filter listeners once per pile. Its dynamic rescan
// cannot resolve a partially loaded *static* assembly (typically Steamworks.NET).
internal static class RitsuHookFilter
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private sealed record Guard(Lock Gate, HashSet<Assembly> Pending, MethodInfo Refresh, MethodInfo Scan);
    [ThreadStatic] private static Guard _guard;
    [ThreadStatic] private static MethodInfo _installing;

    internal static void Install(Harmony harmony)
    {
        // Follow the installed patch, not a loader facade or an inactive ABI variant.
        var factory = AccessTools.DeclaredMethod(typeof(CombatState), nameof(CombatState.IterateHookListeners));
        var iterator = factory?.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
        var move = iterator?.GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance);
        if (move == null || Harmony.GetPatchInfo(move) is not { } patches) return;
        foreach (var patch in patches.Transpilers)
        {
            if (patch.owner != "com.ritsukage.sts2-RitsuLib.framework-core") continue;
            var owner = patch.PatchMethod.DeclaringType;
            if (owner?.FullName != "STS2RitsuLib.Performance.Patches.HookListenerIndexPatches+IterateHookListenersCardsPatch") continue;
            var runtime = owner.Assembly;
            var identity = runtime.GetName();
            if (!Supported(identity))
            {
                PatchHelper.Log($"Skipping RitsuLib listener filter: unsupported runtime {identity.Name} {identity.Version}.");
                return;
            }
            if (runtime.GetType("STS2RitsuLib.RitsuLibFramework")?
                    .GetProperty("IsActive", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is not true) return;
            if (!TryInstall(harmony, runtime.GetType("STS2RitsuLib.Performance.ModelHookIndex")))
            {
                PatchHelper.Log($"Skipping RitsuLib listener filter: incompatible or patched index ({identity.Version}).");
                return;
            }

            // Report the initial blocker once, not on every pile query. Never log under DetourGate.
            var guard = _guard;
            int count;
            Assembly pending;
            lock (guard.Gate)
            {
                count = guard.Pending.Count;
                pending = count == 1 ? guard.Pending.First() : null;
            }
            PatchHelper.Log($"RitsuLib static listener filter fallback enabled. runtime={identity.Version} pending_at_install={count}" +
                (pending == null ? "" : $" assembly={pending.GetName().Name} dynamic={pending.IsDynamic}"));
            return;
        }
    }

    internal static bool Supported(AssemblyName name) => name.Name == "STS2-RitsuLib.Runtime" &&
        name.Version is { Major: 0, Minor: 6, Build: >= 17 and <= 24 or 26 or 27, Revision: 0 };

    internal static bool TryInstall(Harmony harmony, Type index)
    {
        var filter = index?.GetMethod("CanFilterQuery", Static);
        if (filter == null || filter.ReturnType != typeof(bool) || filter.ContainsGenericParameters ||
            filter.GetParameters() is not [{ ParameterType: { IsValueType: true, Name: "HookQueryFilter" } }] ||
            Harmony.GetPatchInfo(filter)?.Owners.Count > 0) return false;
        var refresh = index.GetMethod("RefreshDynamicAssemblies", Static, Type.EmptyTypes);
        var scan = index.GetMethod("ScanAssemblyForCapabilities", Static, [typeof(Assembly)]);
        var gate = index.GetField("DetourGate", Static);
        var pending = index.GetField("PartialLoadAssemblies", Static);
        var flag = index.GetField("_hasUninspectedCapabilityAssembly", Static);
        if (refresh?.ReturnType != typeof(void) || scan?.ReturnType != typeof(void) ||
            gate?.FieldType != typeof(Lock) || !gate.IsInitOnly || pending?.FieldType != typeof(HashSet<Assembly>) ||
            !pending.IsInitOnly || flag?.FieldType != typeof(int) || Harmony.GetPatchInfo(refresh) != null ||
            Harmony.GetPatchInfo(scan) != null || !Recognized(PatchProcessor.GetOriginalInstructions(filter), refresh, flag)) return false;

        var guard = new Guard((Lock)gate.GetValue(null), (HashSet<Assembly>)pending.GetValue(null), refresh, scan);
        try
        {
            _installing = filter;
            harmony.Patch(filter, transpiler: new HarmonyMethod(typeof(RitsuHookFilter), nameof(GuardRefresh)));
            _guard = guard;
            return true;
        }
        finally { _installing = null; }
    }

    // Require the original Volatile.Read(ref flag) != 0 -> return false branch
    // after the refresh. Never infer the meaning of a bit from its name alone.
    private static bool Recognized(List<CodeInstruction> code, MethodInfo refresh, FieldInfo flag)
    {
        int call = code.FindIndex(c => c.Calls(refresh));
        int read = code.FindIndex(c => c.LoadsField(flag, true));
        if (call < 0 || call != code.FindLastIndex(c => c.Calls(refresh)) || read <= call || read + 2 >= code.Count ||
            !code[read + 1].Calls(typeof(Volatile).GetMethod(nameof(Volatile.Read), [typeof(int).MakeByRefType()])) ||
            (code[read + 2].opcode != OpCodes.Brtrue_S && code[read + 2].opcode != OpCodes.Brtrue) ||
            code[read + 2].operand is not Label reject) return false;
        int target = code.FindIndex(c => c.labels.Contains(reject));
        return target > read && target + 1 < code.Count && code[target].LoadsConstant(0) && code[target + 1].opcode == OpCodes.Ret;
    }

    private static IEnumerable<CodeInstruction> GuardRefresh(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        // A subsequent Harmony owner rebuilding this method gets the untouched body.
        if (!Equals(original, _installing)) return instructions;
        var code = instructions.ToList();
        var index = original.DeclaringType;
        var refresh = index.GetMethod("RefreshDynamicAssemblies", Static, Type.EmptyTypes);
        int call = code.FindIndex(c => c.Calls(refresh));
        var flag = index.GetField("_hasUninspectedCapabilityAssembly", Static);
        int read = code.FindIndex(c => c.LoadsField(flag, true));
        code.InsertRange(call, [
            new CodeInstruction(OpCodes.Ldsflda, flag).MoveLabelsFrom(code[call]),
            CodeInstruction.Call(typeof(RitsuHookFilter), nameof(AlreadyBlocked)),
            new CodeInstruction(OpCodes.Brtrue, code[read + 2].operand)
        ]);
        return code;
    }

    private static bool AlreadyBlocked(ref int incomplete)
    {
        // Only the menu/game thread has a guard. Keep the original query and
        // rescan on workers, on recovery, and for any pending dynamic types.
        var guard = _guard;
        if (guard == null || Volatile.Read(ref incomplete) == 0) return false;
        if (Harmony.GetPatchInfo(guard.Refresh) != null || Harmony.GetPatchInfo(guard.Scan) != null)
        {
            _guard = null;
            return false;
        }
        lock (guard.Gate)
        {
            if (guard.Pending.Count == 0) return false;
            foreach (var assembly in guard.Pending)
                if (assembly.IsDynamic) return false;
            return true;
        }
    }
}
