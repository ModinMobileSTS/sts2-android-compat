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
            var runtime = patch.PatchMethod.Module.Assembly;
            if (runtime.GetType("STS2RitsuLib.RitsuLibFramework")?
                    .GetProperty("IsActive", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is not true) continue;
            var version = runtime.GetName().Version;
            if (!TryInstall(harmony, runtime.GetType("STS2RitsuLib.Performance.ModelHookIndex")))
            {
                PatchHelper.Log($"Skipping RitsuLib listener filter: incompatible or patched index ({version}).");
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
            PatchHelper.Log($"RitsuLib static listener filter fallback enabled. runtime={version} pending_at_install={count}" +
                (pending == null ? "" : $" assembly={pending.GetName().Name} dynamic={pending.IsDynamic}"));
            return;
        }
    }

    internal static bool TryInstall(Harmony harmony, Type index)
    {
        var filter = index?.GetMethod("CanFilterQuery", Static);
        if (filter?.ReturnType != typeof(bool) || filter.ContainsGenericParameters ||
            Harmony.GetPatchInfo(filter)?.Owners.Count > 0) return false;
        var refresh = index.GetMethod("RefreshDynamicAssemblies", Static, Type.EmptyTypes);
        var scan = index.GetMethod("ScanAssemblyForCapabilities", Static, [typeof(Assembly)]);
        var gate = index.GetField("DetourGate", Static);
        var pending = index.GetField("PartialLoadAssemblies", Static);
        var flag = index.GetField("_hasUninspectedCapabilityAssembly", Static);
        if (refresh?.ReturnType != typeof(void) || scan?.ReturnType != typeof(void) ||
            gate?.FieldType != typeof(Lock) || !gate.IsInitOnly || pending?.FieldType != typeof(HashSet<Assembly>) ||
            !pending.IsInitOnly || flag?.FieldType != typeof(int) || Harmony.GetPatchInfo(refresh) != null ||
            Harmony.GetPatchInfo(scan) != null || !Recognized(PatchProcessor.GetOriginalInstructions(filter), refresh, flag) ||
            !ScansDynamicOnly(refresh, scan)) return false;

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

    // Match the work we'd skip, not the release number. A refresh that also
    // retries static failures or publishes other state must run even if blocked.
    private static bool ScansDynamicOnly(MethodInfo refresh, MethodInfo scan)
    {
        var source = refresh.DeclaringType.GetField("_dynamicAssemblies", Static);
        if (source?.FieldType != typeof(Assembly[])) return false;
        bool loaded = false, scanned = false;
        foreach (var op in PatchProcessor.GetOriginalInstructions(refresh))
        {
            if (op.operand is not MemberInfo member) continue;
            if (op.LoadsField(source, true) || op.LoadsField(source)) loaded = true;
            else if (loaded && op.Calls(scan)) scanned = true;
            else if (member.DeclaringType != typeof(Volatile) || member.Name != nameof(Volatile.Read)) return false;
        }
        var getTypes = typeof(Assembly).GetMethod(nameof(Assembly.GetTypes), Type.EmptyTypes);
        return scanned && PatchProcessor.GetOriginalInstructions(scan).Any(op => op.Calls(getTypes));
    }

    // The scan must precede the incomplete-index rejection. Other checks and
    // callbacks between them are immaterial: none of them will be skipped.
    private static bool Recognized(List<CodeInstruction> code, MethodInfo refresh, FieldInfo flag)
    {
        int call = code.FindIndex(c => c.Calls(refresh));
        int read = code.FindIndex(c => c.LoadsField(flag, true) || c.LoadsField(flag));
        if (call < 0 || read <= call || call != code.FindLastIndex(c => c.Calls(refresh)) ||
            code[call].blocks.Count != 0 || code[call + 1].blocks.Count != 0) return false;

        int Next(int i)
        {
            while (i < code.Count && code[i].opcode == OpCodes.Nop) ++i;
            return i;
        }
        int test = Next(read + 1);
        if (code[read].LoadsField(flag, true))
        {
            if (test >= code.Count || !code[test].Calls(typeof(Volatile).GetMethod(nameof(Volatile.Read), [typeof(int).MakeByRefType()]))) return false;
            test = Next(test + 1);
        }
        if (test >= code.Count) return false;
        var branch = code[test];
        int reject;
        if (branch.opcode == OpCodes.Brtrue || branch.opcode == OpCodes.Brtrue_S)
            reject = code.FindIndex(c => c.labels.Contains((Label)branch.operand));
        else if (branch.opcode == OpCodes.Brfalse || branch.opcode == OpCodes.Brfalse_S)
            reject = test + 1;
        else return false;
        if (reject <= read) return false;
        reject = Next(reject);
        int ret = Next(reject + 1);
        return ret < code.Count && code[reject].LoadsConstant(0) && code[ret].opcode == OpCodes.Ret;
    }

    private static IEnumerable<CodeInstruction> GuardRefresh(IEnumerable<CodeInstruction> instructions, MethodBase original, ILGenerator generator)
    {
        // A subsequent Harmony owner rebuilding this method gets the untouched body.
        if (!Equals(original, _installing)) return instructions;
        var code = instructions.ToList();
        var index = original.DeclaringType;
        var refresh = index.GetMethod("RefreshDynamicAssemblies", Static, Type.EmptyTypes);
        int call = code.FindIndex(c => c.Calls(refresh));
        var flag = index.GetField("_hasUninspectedCapabilityAssembly", Static);
        var resume = generator.DefineLabel();
        code[call + 1].labels.Add(resume);
        code.InsertRange(call, [
            new CodeInstruction(OpCodes.Ldsflda, flag).MoveLabelsFrom(code[call]),
            CodeInstruction.Call(typeof(RitsuHookFilter), nameof(AlreadyBlocked)),
            new CodeInstruction(OpCodes.Brtrue, resume)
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
