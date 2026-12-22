using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Models;
using STS2Mobile.Android;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
#endif

namespace STS2Mobile.Patches;

internal static class FirstRunCodeWarmup
{
    private static CombatJitPlan _activePlan;
    private static LearnedJitProfile _profile;
    private static readonly ModelWarmupDependencies Dependencies = new(typeof(PowerModel), typeof(OrbCmd));

    internal static void Install(Harmony harmony)
    {
        if (!CombatJitPlan.Supported()) return;
        PatchHelper.Patch(harmony, typeof(PreloadManager), "LoadAssetSets",
            prefix: PatchHelper.Method(typeof(FirstRunCodeWarmup), nameof(AssetSetPrefix)));
    }

    private static HashSet<int> PatchedTokens(Assembly assembly)
    {
        var patched = new HashSet<int>();
        foreach (var method in Harmony.GetAllPatchedMethods())
            if (method.Module == assembly.ManifestModule && Harmony.GetPatchInfo(method)?.Owners.Count > 0)
                patched.Add(method.MetadataToken);
        return patched;
    }

    internal static async Task StartAsync(AndroidStartupLoadingScreen screen, Func<string> contentContext)
    {
        if (_activePlan != null) return;
        if (!CombatJitPlan.Supported())
        {
            PatchHelper.Log("Combat JIT skipped: paired compile-only Mono VM unavailable.");
            return;
        }

        var assembly = typeof(AssetLoadingSession).Assembly;
        CombatJitPlan plan;
        ulong start = Time.GetTicksUsec();
        try
        {
            // Harmony ownership and all game/scene access stay on this thread.
            var patched = PatchedTokens(assembly);
            if (PreloadPolicy.LearningEnabled)
            {
                try
                {
                    _profile = new LearnedJitProfile(Path.Combine(AppPaths.DataDir, "launcher", "preload-jit.json"), contentContext());
                    string status = await Task.Run(_profile.Load);
                    PatchHelper.Log($"Combat JIT profile: {status} entries={_profile.Count}");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    PatchHelper.Log($"Combat JIT profile ignored: {error.Message}");
                }
            }

            screen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在准备战斗代码...", "Preparing combat code..."),
                AndroidStartupLoadingScreen.Localize("正在索引核心方法", "Indexing core methods"), 0f);
            var profile = _profile;
            plan = await Task.Run(() =>
            {
                var result = new CombatJitPlan(assembly, patched);
                result.Discover(profile);
                return result;
            });
            if (plan.Count == 0) return;
            QueueCompat(plan);
        }
        catch (Exception error) when (error is TypeLoadException or ReflectionTypeLoadException or FileNotFoundException
            or FileLoadException or BadImageFormatException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            PatchHelper.Log($"Combat JIT discovery skipped: {error.Message}");
            return;
        }

        _activePlan = plan;
        var workers = plan.StartBackground();
        PatchHelper.Log($"Combat JIT plan: discovered={plan.Count} startup_budget={plan.StartupBudget} total_budget={plan.TotalBudget} workers={workers.Length} {plan.Coverage} elapsed_ms={(Time.GetTicksUsec() - start) / 1000}");
#if STS2_TARGET_1130 || STS2_TARGET_1110
        // Do not freeze the game's resolver or run a synthetic save. Mods may
        // still attach converters while the options are writable.
        if (JsonSerializationUtility.Options.IsReadOnly)
        {
            WarmMetadata<RunHistory>();
            WarmMetadata<SerializableRun>();
        }
        else PatchHelper.Log("Combat JIT save metadata skipped: mutable options.");
#endif
    }

#if STS2_TARGET_1130 || STS2_TARGET_1110
    private static void WarmMetadata<T>()
    {
        try { _ = JsonSerializationUtility.GetTypeInfo<T>(); }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException)
        {
            PatchHelper.Log($"{typeof(T).Name} metadata warmup skipped: {error.Message}");
        }
    }
#endif

    internal static HashSet<Type> RelatedPowers(Type owner) => Dependencies.For(owner).Powers;
    internal static bool UsesOrbs(Type owner) => Dependencies.For(owner).UsesOrbs;

    internal static void Prioritize(HashSet<Type> owners)
    {
        if (_activePlan == null || _activePlan.Exhausted || owners.Count == 0) return;
        using var trace = FrameTrace.Measure("jit.select");
        _activePlan.EnqueueOwners(owners, room: true);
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

    private static void AssetSetPrefix(string __0)
    {
        var plan = _activePlan;
        if (plan == null || plan.Exhausted || string.IsNullOrEmpty(__0)) return;
        const string characters = "characters=", chapter = "Act=";
        bool run = __0.StartsWith(characters, StringComparison.Ordinal);
        if (!run && !__0.StartsWith(chapter, StringComparison.Ordinal)) return;
        try
        {
            using var trace = FrameTrace.Measure("jit.select", run ? "characters" : "act");
            var owners = new HashSet<Type>();
            if (run)
            {
                string[] ids = __0[characters.Length..].Split(',');
                foreach (var model in ModelDb.AllCharacters)
                {
                    if (model.GetType().Assembly != typeof(CharacterModel).Assembly || Array.IndexOf(ids, model.Id.Entry) < 0) continue;
                    foreach (CardModel card in model.CardPool.AllCards)
                        if (card.GetType().Assembly == typeof(CardModel).Assembly) owners.Add(card.GetType());
                }
            }
            else
            {
                foreach (var act in ModelDb.Acts)
                    if (act.GetType().Assembly == typeof(ActModel).Assembly && __0.AsSpan(chapter.Length).SequenceEqual(act.Id.Entry))
                        foreach (var monster in act.AllMonsters)
                            if (monster.GetType().Assembly == typeof(MonsterModel).Assembly) owners.Add(monster.GetType());
            }

            plan.EnqueueOwners(owners, room: false);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or TypeLoadException or MissingMemberException)
        {
            PatchHelper.Log($"Combat JIT selection skipped: {error.Message}");
        }
    }

    internal static void BeginLearning()
    {
        if (_activePlan == null || _profile == null) return;
        _ = LearnAsync(_profile, _activePlan.GameAnchor);
    }

    private static async Task LearnAsync(LearnedJitProfile profile, RuntimeMethodHandle anchor)
    {
        try
        {
            var tree = (SceneTree)Engine.GetMainLoop();
            profile.Begin(anchor);
            bool logged = false;
            while (GodotObject.IsInstanceValid(tree))
            {
                var timer = tree.CreateTimer(5, ignoreTimeScale: true);
                await tree.ToSignal(timer, SceneTreeTimer.SignalName.Timeout);
                int count = profile.Drain();
                if (count == 0) continue;
                bool saved = await Task.Run(() => profile.Save(count));
                if (saved && !logged)
                {
                    PatchHelper.Log($"Combat JIT profile saved: samples={count} entries={profile.Count}");
                    logged = true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or EntryPointNotFoundException)
        {
            PatchHelper.Log($"Combat JIT learning stopped: {error.Message}");
        }
    }
}
