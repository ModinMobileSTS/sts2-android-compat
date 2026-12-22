using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
#if STS2_TARGET_1130
using MegaCrit.Sts2.Core.Saves;
#endif

namespace STS2Mobile.Patches;

internal static class FirstRunCodeWarmup
{
    private static CombatJitPlan _activePlan;
    private static readonly HashSet<Type> Ready = new();
    private static readonly Dictionary<Type, HashSet<Type>> ModelPowers = new();
    private static bool _probe, _scanning, _requested;
    private static int _rooms;

    internal static void Install(Harmony harmony)
    {
        if (!CombatJitPlan.Supported()) return;
        // The game has already materialized the chosen characters here. Don't
        // consume the caller's IEnumerable twice or wait for cache misses.
        PatchHelper.Patch(harmony, typeof(PreloadManager), "LoadAssetSets",
            prefix: PatchHelper.Method(typeof(FirstRunCodeWarmup), nameof(AssetSetPrefix)));
        PatchHelper.Patch(harmony, typeof(NCombatRoom), "_Ready",
            postfix: PatchHelper.Method(typeof(FirstRunCodeWarmup), nameof(CombatReady)));
        PatchHelper.Patch(harmony, typeof(NPlayerHand), "OnCombatEnded",
            postfix: PatchHelper.Method(typeof(FirstRunCodeWarmup), nameof(AfterCombat)));
    }

    private static HashSet<int> PatchedTokens(Assembly assembly)
    {
        var patched = new HashSet<int>();
        foreach (var method in Harmony.GetAllPatchedMethods())
            if (method.Module == assembly.ManifestModule && Harmony.GetPatchInfo(method)?.Owners.Count > 0)
                patched.Add(method.MetadataToken);
        return patched;
    }

    internal static async Task<CombatJitPlan> PrepareAsync(AndroidStartupLoadingScreen screen, bool menuAndModelsReady)
    {
        if (!CombatJitPlan.Supported())
        {
            PatchHelper.Log("Combat JIT skipped: paired Mono VM unavailable.");
            return null;
        }

        var assembly = typeof(AssetLoadingSession).Assembly;
        var tree = (SceneTree)Engine.GetMainLoop();
        var plan = new CombatJitPlan();
        ulong start = Time.GetTicksUsec();
        try
        {
            // Deferred PatchAll jobs and main menu compatibility hooks have
            // already run. Do not resolve patches from a compiler thread.
            var patched = PatchedTokens(assembly);
            Ready.Clear();
            ModelPowers.Clear();
            _probe = false;
            if (menuAndModelsReady)
            {
                try
                {
                    foreach (Type root in FirstRunJitProfile.MenuBases(assembly, typeof(GodotObject).Assembly))
                        if (CombatJitPlan.IsInitialized(root)) Ready.Add(root);
                    _probe = true;
                }
                catch (EntryPointNotFoundException)
                {
                    PatchHelper.Log("Combat JIT: older Mono has no initialization probe; using strict owner checks.");
                }
            }
            PatchHelper.Log($"Combat JIT boundary: menu_and_models_ready={menuAndModelsReady} initialized_bases={string.Join(",", Ready)}");
            using var scan = plan.Discover(assembly, patched, Ready, indexPowers: IndexPowers).GetEnumerator();
            while (true)
            {
                ulong slice = Time.GetTicksUsec();
                bool pending;
                using (FrameTrace.Measure("jit.discover"))
                    while ((pending = scan.MoveNext()) && ((scan.Current & 15) != 0 || Time.GetTicksUsec() - slice < 8000)) { }
                if (!pending) break;
                screen?.SetStatus("Preparing combat code...", $"{scan.Current} methods checked", 0.96f);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            if (_probe) QueueCompat(plan);
        }
        catch (Exception error) when (error is TypeLoadException or ReflectionTypeLoadException or System.IO.FileNotFoundException
            or System.IO.FileLoadException or BadImageFormatException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            PatchHelper.Log($"Combat JIT discovery skipped: {error.Message}");
            return null;
        }

        // Spend only a bounded number of startup swap gaps on first-use code.
        // No wait for a background compiler or reliance on a successful swap.
        int next = 0, compiled = 0, mainDispatchersCompiled = 0;
        void Slice(long budget)
        {
            using var trace = FrameTrace.Measure("jit.foreground");
            ulong deadline = Time.GetTicksUsec() + (ulong)budget;
            while (next < plan.ForegroundCount && Time.GetTicksUsec() < deadline)
            {
                int index = next++;
                if (!plan.CompileForeground(index)) continue;
                compiled++;
                if (index < plan.MainDispatchers) mainDispatchersCompiled++;
            }
        }
        var engine = Engine.GetSingleton("Engine");
        using var offer = new StringName("_sts2_offer_after_swap");
        using var work = Variant.From(Callable.From<long>(Slice));
        while (next < plan.ForegroundCount)
        {
            int before = next;
            if (engine.HasMethod(offer))
            {
                using var queued = engine.Call(offer, work);
                if (queued.AsBool()) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            if (before != next) continue;
            Slice(2000);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
#if STS2_TARGET_1130
        // Only reuse already frozen metadata. Never serialize a synthetic run.
        if (JsonSerializationUtility.Options.IsReadOnly)
        {
            try { _ = JsonSerializationUtility.GetTypeInfo<SerializableRun>(); }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException)
            {
                PatchHelper.Log($"Run save metadata warmup skipped: {error.Message}");
            }
        }
#endif
        PatchHelper.Log($"Combat JIT plan: foreground={compiled}/{next} background={plan.Count - next} {plan.Coverage} main_dispatchers_compiled={mainDispatchersCompiled} patched={plan.Patched} elapsed_ms={(Time.GetTicksUsec() - start) / 1000}");
        return plan.Count > next ? plan : null;
    }

    // The power applied by e.g. a strike need not share its name or namespace.
    // Read actual generic calls during budgeted discovery, not during the click.
    private static void IndexPowers(MethodInfo body)
    {
        Type owner = FirstRunJitProfile.Root(body.DeclaringType);
        if (!owner.IsSubclassOf(typeof(AbstractModel))) return;
        foreach (var instruction in PatchProcessor.ReadMethodBody(body))
        {
            if (instruction.Value is not MethodInfo { IsGenericMethod: true } call || call.Module != body.Module ||
                call.GetGenericArguments() is not [Type power] || power.Module != body.Module ||
                !power.IsSubclassOf(typeof(PowerModel))) continue;
            if (!ModelPowers.TryGetValue(owner, out var powers)) ModelPowers.Add(owner, powers = new HashSet<Type>());
            powers.Add(power);
        }
    }

    internal static HashSet<Type> RelatedPowers(Type owner) => ModelPowers.GetValueOrDefault(owner);

    internal static void Prioritize(HashSet<Type> owners)
    {
        if (_activePlan == null || owners.Count == 0) return;
        using var trace = FrameTrace.Measure("jit.select");
        int promoted = _activePlan.Promote(owners);
        if (promoted != 0) PatchHelper.Log($"Combat JIT priority: phase=targeted types={owners.Count} promoted={promoted}");
        ScheduleScan();
    }

    private static void QueueCompat(CombatJitPlan plan)
    {
        var patched = PatchedTokens(typeof(FirstRunCodeWarmup).Assembly);
        int queued = 0;
        foreach (Type owner in new[] { typeof(MobileInputPolicyPatches), typeof(MobileTapPreviewPatches),
            typeof(MobileTooltipPatches), typeof(AndroidFontCoveragePatches), typeof(DisplaySettingsPatches),
            typeof(CombatVfxPoolPatches), typeof(IntentAnimationPatches), typeof(AndroidInputCompatPatches),
            typeof(CardHotPathPatches), typeof(MobileHandLayoutPatches), typeof(IdleFramePacingPatches) })
        {
            if (!CombatJitPlan.IsInitialized(owner)) continue;
            foreach (MethodInfo method in owner.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (method.Name is "Apply" or "TryInstall" || method.ContainsGenericParameters ||
                    patched.Contains(method.MetadataToken) || !FirstRunJitProfile.HasManagedBody(method)) continue;
                plan.EnqueueCompat(method);
                queued++;
            }
        }
        PatchHelper.Log($"Combat JIT STS2Mobile: queued={queued}");
    }

    internal static void Start(CombatJitPlan plan)
    {
        _activePlan = plan;
        plan.StartBackground();
        ScheduleScan();
    }

    private static void AfterCombat()
    {
        if (_rooms <= 2) ScheduleScan();
    }

    private static void CombatReady()
    {
        if (_rooms++ < 2) ScheduleScan();
    }

    private static void AssetSetPrefix(string __0)
    {
        var plan = _activePlan;
        if (plan == null || string.IsNullOrEmpty(__0)) return;
        const string characters = "characters=", chapter = "Act=";
        bool run = __0.StartsWith(characters, StringComparison.Ordinal);
        if (!run && !__0.StartsWith(chapter, StringComparison.Ordinal)) return;
        try
        {
            if (plan.HasPendingModels)
            {
                var owners = new HashSet<Type>();
                if (run)
                {
                    string[] ids = __0[characters.Length..].Split(',');
                    foreach (var model in ModelDb.AllCharacters)
                    {
                        if (model.GetType().Assembly != typeof(CharacterModel).Assembly || Array.IndexOf(ids, model.Id.Entry) < 0) continue;
                        foreach (CardModel card in model.CardPool.AllCards)
                        {
                            Type type = card.GetType();
                            owners.Add(type);
                            if (ModelPowers.TryGetValue(type, out var powers)) owners.UnionWith(powers);
                        }
                    }
                }
                else
                {
                    foreach (var act in ModelDb.Acts)
                        if (act.GetType().Assembly == typeof(ActModel).Assembly && __0.AsSpan(chapter.Length).SequenceEqual(act.Id.Entry))
                            foreach (var monster in act.AllMonsters) owners.Add(monster.GetType());
                }
                int promoted = plan.Promote(owners, pool: true);
                PatchHelper.Log($"Combat JIT priority: phase={(run ? "run" : "act")} types={owners.Count} promoted={promoted}");
            }
            ScheduleScan();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or TypeLoadException or MissingMemberException)
        {
            PatchHelper.Log($"Combat JIT selection skipped: {error.Message}");
        }
    }

    private static void ScheduleScan()
    {
        if (!_probe || _activePlan == null || _activePlan.Deferred.Count == 0) return;
        _requested = true;
        if (!_scanning) _ = ScanAsync(_activePlan);
    }

    private static bool Admit(Type type)
    {
        for (Type owner = type; owner != null; owner = owner.DeclaringType)
        {
            if (Ready.Contains(owner)) continue;
            if (!CombatJitPlan.IsInitialized(owner)) return false;
            for (Type current = owner; current != null; current = current.BaseType)
                if (current.TypeInitializer != null) Ready.Add(current);
        }
        return FirstRunJitProfile.SafeOwners(type, type.Module, Ready) != FirstRunJitProfile.Group.Unsafe;
    }

    private static async Task ScanAsync(CombatJitPlan plan)
    {
        _scanning = true;
        try
        {
            var tree = (SceneTree)Engine.GetMainLoop();
            Assembly game = typeof(AssetLoadingSession).Assembly;
            var admitted = new List<Type>();
            while (_requested)
            {
                _requested = false;
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                admitted.Clear();
                var pending = plan.Deferred;
                ulong slice = Time.GetTicksUsec();
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    if (Admit(pending[i]))
                    {
                        admitted.Add(pending[i]);
                        pending[i] = pending[^1];
                        pending.RemoveAt(pending.Count - 1);
                    }
                    if ((i & 15) != 0 || Time.GetTicksUsec() - slice < 800) continue;
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    slice = Time.GetTicksUsec();
                }
                if (admitted.Count == 0) continue;
                int before = plan.Count;
                foreach (int scanned in plan.Discover(game, PatchedTokens(game), Ready, admitted))
                {
                    if ((scanned & 15) != 0 || Time.GetTicksUsec() - slice < 800) continue;
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    slice = Time.GetTicksUsec();
                }
                plan.StartBackground();
                PatchHelper.Log($"Combat JIT incremental: owners={admitted.Count} queued={plan.Count - before} deferred={pending.Count}");
            }
        }
        catch (Exception error) when (error is TypeLoadException or ReflectionTypeLoadException or FileNotFoundException
            or FileLoadException or BadImageFormatException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            PatchHelper.Log($"Combat JIT incremental scan skipped: {error.Message}");
        }
        finally { _scanning = false; }
    }
}
