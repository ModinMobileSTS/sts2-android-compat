using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

// Leave queue ownership, retries, cache writes, logging and completion in STS2.
// Yield only before removing the next item, never by pretending a queue is empty.
internal static class RuntimeAssetLoadingPatches
{
    private static Harmony _harmony;
    private static bool _installed;
    private static readonly string[] Phases = { "FinalizeLoading", "ProcessLoadingQueue", "CheckLoadingStatus", "ProcessVfxQueue" };
    private static readonly FrameBudget SharedBudget = new();

    internal static void Apply(Harmony harmony)
    {
        _harmony = harmony;
        PatchHelper.Patch(harmony, typeof(NGame), "_Ready", postfix: PatchHelper.Method(typeof(RuntimeAssetLoadingPatches), nameof(GameReadyPostfix)));
    }

    private static void GameReadyPostfix()
    {
        if (_installed || OS.GetName() != "Android") return;
        _installed = true;
        try
        {
            var methods = Phases.Select(name => AccessTools.DeclaredMethod(typeof(AssetLoadingSession), name)
                ?? throw new MissingMethodException(typeof(AssetLoadingSession).FullName, name)).ToArray();
            foreach (var method in methods) Validate(method, PatchProcessor.GetOriginalInstructions(method));
            if (AccessTools.DeclaredField(typeof(AssetLoadingSession), "_vfxLoading")?.FieldType != typeof(bool))
                throw new MissingFieldException(typeof(AssetLoadingSession).FullName, "_vfxLoading");
            SharedBudget.BindEngine();
            foreach (var method in methods)
            {
                _harmony.Patch(method,
                    prefix: method.Name == "ProcessVfxQueue" ? new HarmonyMethod(typeof(RuntimeAssetLoadingPatches), nameof(VfxPrefix)) : null,
                    transpiler: new HarmonyMethod(typeof(RuntimeAssetLoadingPatches), nameof(Transpiler)));
            }
            PatchHelper.Log("Runtime resource sessions share a cooperative frame budget: up to 2ms, 24 items, eight per phase with a reserved first item.");
#if STS2_TARGET_1130
            var loader = typeof(AssetLoadingSession).Assembly;
            if (loader.ManifestModule.ModuleVersionId == new Guid("6672e056-6803-48b0-bd60-8036a84e7fbd")) // 0.115.0
                RunEntryCollection.Install(_harmony, loader.GetType("MegaCrit.Sts2.Core.Assets.PreloadManager"));
#endif
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Runtime resource session budget unavailable: {exception}");
        }
    }

    private static int FindDequeue(IList<CodeInstruction> code)
    {
        for (int i = 3; i < code.Count; i++)
            if (code[i].operand is MethodInfo method && method.DeclaringType == typeof(Queue<string>) && method.Name == "TryDequeue")
                return i;
        return -1;
    }

    private static void Validate(MethodBase method, IList<CodeInstruction> code)
    {
        int index = FindDequeue(code);
        if (method is not MethodInfo { ReturnType: var result } || result != typeof(void)
            || method.GetMethodBody().ExceptionHandlingClauses.Count != 0 || index < 3
            || code[index - 3].opcode != OpCodes.Ldarg_0 || code[index - 2].opcode != OpCodes.Ldfld
            || code[index - 1].opcode != OpCodes.Ldloca_S && code[index - 1].opcode != OpCodes.Ldloca)
            throw new InvalidOperationException($"Unknown resource queue loop shape: {method}");
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod, ILGenerator generator)
    {
        var code = instructions.ToList();
        Validate(__originalMethod, code);
        int before = FindDequeue(code) - 3;
        int phase = Array.IndexOf(Phases, __originalMethod.Name);
        var queueField = code[before + 1].operand as FieldInfo
            ?? throw new InvalidOperationException($"Unknown resource queue field: {__originalMethod}");
        var proceed = generator.DefineLabel();
        var first = new CodeInstruction(OpCodes.Ldarg_0);
        first.labels.AddRange(code[before].labels);
        code[before].labels.Clear();
        code[before].labels.Add(proceed);
        code.InsertRange(before, new[]
        {
            first,
            new CodeInstruction(OpCodes.Ldfld, queueField),
            new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Queue<string>), nameof(Queue<string>.Count))),
            new CodeInstruction(OpCodes.Brfalse, proceed),
            new CodeInstruction(OpCodes.Ldc_I4, phase),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RuntimeAssetLoadingPatches), nameof(Allow))),
            new CodeInstruction(OpCodes.Brtrue, proceed),
            new CodeInstruction(OpCodes.Ret),
        });
        return code;
    }

    // Polling an in-flight VFX never reaches TryDequeue. Charge just that branch
    // here; cache hits and failed requests inside the loop each pay at dequeue.
    private static bool VfxPrefix(bool ____vfxLoading) => !____vfxLoading || Allow(3);
    private static bool Allow(int phase) => SharedBudget.Take(phase);

    private sealed class FrameBudget
    {
        private const int MaximumItems = 24;
        private const int MaximumPerPhase = 8;
        private readonly int[] _phaseItems = new int[Phases.Length];
        private GodotObject _engine;
        private StringName _budgetMethod;
        private ulong _frame = ulong.MaxValue;
        private ulong _deadline;
        private int _items;
        private int _startedPhases;

        internal void BindEngine()
        {
            // No Godot wrappers during early static initialization. The paired
            // renderer knows how much of this frame other nodes already spent.
            const string method = "_sts2_loading_budget_usec";
            var engine = Engine.GetSingleton("Engine");
            if (engine.HasMethod(method))
            {
                _engine = engine;
                _budgetMethod = new StringName(method);
            }
        }

        internal bool Take(int phase)
        {
            ResetForFrame(Engine.GetProcessFrames());
            ref int phaseItems = ref _phaseItems[phase];
            if (phaseItems >= MaximumPerPhase)
                return false;
            // Reserve one operation for every phase. A large finalization or request
            // queue must not prevent status/VFX progress in the same frame.
            if (phaseItems == 0)
                _startedPhases++;
            else if (_items >= MaximumItems - (Phases.Length - _startedPhases)
                || Time.GetTicksUsec() >= _deadline)
            {
                return false;
            }
            phaseItems++;
            _items++;
            return true;
        }

        private void ResetForFrame(ulong frame)
        {
            if (frame == _frame)
                return;
            _frame = frame;
            _deadline = Time.GetTicksUsec();
            if (_budgetMethod != null)
            {
                using var budget = _engine.Call(_budgetMethod);
                _deadline += budget.AsUInt64();
            }
            else
                _deadline += 2000;
            _items = 0;
            _startedPhases = 0;
            Array.Clear(_phaseItems, 0, _phaseItems.Length);
        }
    }
}
