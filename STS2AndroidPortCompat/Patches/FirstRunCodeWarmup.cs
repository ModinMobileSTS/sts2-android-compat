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
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;
using STS2Mobile.Android;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using MegaCrit.Sts2.Core.Saves;
#endif

namespace STS2Mobile.Patches;

internal static class FirstRunCodeWarmup
{
    private static bool _started;
    private static CombatJitPlan _activePlan;
    private static LearnedJitProfile _profile;
    private static readonly ModelWarmupDependencies Dependencies = new(typeof(PowerModel), typeof(OrbCmd));

    internal static void Install(Harmony harmony)
    {
        if (!CombatJitPlan.Supported()) return;
        PatchHelper.Patch(harmony, typeof(PreloadManager), "LoadAssetSets",
            prefix: PatchHelper.Method(typeof(FirstRunCodeWarmup), nameof(AssetSetPrefix)));
        if (!PreloadPolicy.Optimized || PerformanceGameBuild.Series(typeof(NPlayerHand).Assembly) < 111) return;
        var add = AccessTools.DeclaredMethod(typeof(NPlayerHand), "Add", [typeof(NCard), typeof(int)]);
        if (add?.ReturnType == typeof(NHandCardHolder) && Harmony.GetPatchInfo(add)?.Owners.Count is not > 0)
            harmony.Patch(add, postfix: new HarmonyMethod(typeof(FirstRunCodeWarmup), nameof(CardInHand)));
    }

    private static void CardInHand(NCard __0)
    {
        var plan = _activePlan;
        if (plan == null || plan.Exhausted || !TransitionWarmup.SinglePlayer() || __0?.Model is not { } model) return;
        if (plan.QueueDraw(model.GetType())) plan.StartBackground();
    }

    private static JitModScope LoadedMods()
    {
        var mods = new JitModScope();
        // Legacy Mod has one assembly; newer versions include extra DLLs.
        var assemblies = typeof(Mod).GetField("assemblies");
        var assembly = typeof(Mod).GetField("assembly");
        ForEach(ModManager.GetLoadedMods(), mod =>
        {
            if (assembly?.GetValue(mod) is Assembly single) mods.Add(single);
            if (assemblies?.GetValue(mod) is IEnumerable<Assembly> extras) ForEach(extras, mods.Add);
        });
        return mods;
    }

    private static HashSet<(Module, int)> PatchedTokens(Assembly game, JitModScope mods, HashSet<(Guid, int)> observers)
    {
        var patched = new HashSet<(Module, int)>();
        // PatchMethod on deserialized Harmony patches may search every loaded
        // assembly in parallel. Read the stored identity instead and resolve it
        // only against the loaded MOD whitelist. Unknown layouts opt out.
        var guid = typeof(HarmonyLib.Patch).GetField("moduleGUID", InstanceField);
        var token = typeof(HarmonyLib.Patch).GetField("methodToken", InstanceField);
        bool supported = guid?.FieldType == typeof(string) && token?.FieldType == typeof(int);
        foreach (var method in Harmony.GetAllPatchedMethods())
        {
            var module = method.Module;
            if (module.Assembly != game && module.Assembly != typeof(object).Assembly && module.Assembly != typeof(FirstRunCodeWarmup).Assembly &&
                !mods.Contains(module.Assembly)) continue;
            if (method.DeclaringType == null || Harmony.GetPatchInfo(method) is not { Owners.Count: > 0 } patches) continue;
            patched.Add((module, method.MetadataToken));
            if (!supported || !FirstRunJitProfile.CombatObserverTarget(method, game.ManifestModule)) continue;
            // Only installed runtime callbacks. Never ask Harmony to invoke a
            // patch factory or enumerate the declaring type of a patch.
            Snapshot(patches.Prefixes);
            Snapshot(patches.Postfixes);
        }
        return patched;

        void Snapshot(IReadOnlyList<HarmonyLib.Patch> callbacks)
        {
            for (int i = 0; i < callbacks.Count; i++)
            {
                var patch = callbacks[i];
                if (Guid.TryParse(guid.GetValue(patch) as string, out var id) && id != Guid.Empty)
                    observers.Add((id, (int)token.GetValue(patch)));
            }
        }
    }

    internal static async Task StartAsync(AndroidStartupLoadingScreen screen, Func<string> contentContext)
    {
        // Main-thread, once per process, including a failed launch. A later
        // menu must not rediscover and retry a resource-starved plan.
        if (_started) return;
        _started = true;
        if (!CombatJitPlan.Supported())
        {
            PatchHelper.Log("Combat JIT skipped: runtime does not support code preparation.");
            return;
        }

        var assembly = typeof(AssetLoadingSession).Assembly;
        CombatJitPlan plan;
        LearnedJitProfile profile = null;
        ulong start = Time.GetTicksUsec();
        try
        {
            // Harmony ownership and all game/scene access stay on this thread.
            var mods = LoadedMods();
            var observers = new HashSet<(Guid, int)>();
            var patched = PatchedTokens(assembly, mods, observers);
            if (PreloadPolicy.LearningEnabled)
            {
                try
                {
                    profile = new LearnedJitProfile(Path.Combine(AppPaths.DataDir, "launcher", LearnedJitProfile.FileName),
                        contentContext(), assembly.ManifestModule.ModuleVersionId);
                    string status = await Task.Run(profile.Load);
                    PatchHelper.Log($"Combat JIT profile: {status} entries={profile.Count}");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    PatchHelper.Log($"Combat JIT profile ignored: {error.Message}");
                }
            }

            screen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在准备战斗代码...", "Preparing combat code..."),
                AndroidStartupLoadingScreen.Localize("正在索引核心方法", "Indexing core methods"), 0f);
            plan = await Task.Run(() =>
            {
                var result = ManagedRuntime.IsMono ? new CombatJitPlan(assembly, patched, mods)
                    : new CombatJitPlan(assembly, patched, mods, CombatJitPlan.CoreStartupBudget, CombatJitPlan.CoreTotalBudget);
                result.Discover(profile, observers);
                return result;
            });
            if (plan.Count == 0) return;
            QueueCompat(plan);
        }
        catch (Exception error) when (error is OutOfMemoryException or TaskSchedulerException { InnerException: OutOfMemoryException })
        {
            PatchHelper.Log("Combat JIT discovery skipped: insufficient memory.");
            return;
        }
        catch (Exception error) when (error is TypeLoadException or ReflectionTypeLoadException or FileNotFoundException
            or FileLoadException or BadImageFormatException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            PatchHelper.Log($"Combat JIT discovery skipped: {error.Message}");
            return;
        }

        var workers = plan.StartBackground();
        if (plan.Cancelled) return;
        _activePlan = plan;
        _profile = profile;
        PatchHelper.Log($"Combat JIT plan: discovered={plan.Count} startup_budget={plan.StartupBudget} total_budget={plan.TotalBudget} workers={workers.Count} {plan.Coverage} elapsed_ms={(Time.GetTicksUsec() - start) / 1000}");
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

    // Wait for publication, never Join a compiler from the game thread. The
    // ordinary scene/load task still owns cancellation and reveal ordering.
    internal static async Task FinishCoveredAsync(string stage, int budgetMs, Func<bool> covered)
    {
        var plan = _activePlan;
        if (plan == null || !plan.Busy) return;
        long start = System.Environment.TickCount64;
        int before = plan.BackgroundAttempted;
        int frames = await CombatJitPlan.WaitCoveredAsync(() => plan.Busy, covered, RunEntryCollection.WaitForDraw, budgetMs);
        if (frames != 0)
            PatchHelper.Log($"Combat JIT cover: stage={stage} frames={frames} elapsed_ms={System.Environment.TickCount64 - start} attempts={plan.BackgroundAttempted - before} pending={plan.Busy}");
    }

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
        int queued = 0;
        foreach (Type owner in new[] { typeof(MobileInputPolicyPatches), typeof(MobileTapPreviewPatches),
            typeof(MobileTooltipPatches), typeof(AndroidFontCoveragePatches), typeof(DisplaySettingsPatches),
            typeof(CombatVfxPoolPatches), typeof(IntentAnimationPatches), typeof(AndroidInputCompatPatches),
            typeof(CardHotPathPatches), typeof(MobileHandLayoutPatches), typeof(IdleFramePacingPatches),
#if STS2_TARGET_1130 || STS2_TARGET_1110
            typeof(MobileSelectionConfirmationPatches), typeof(CardSelectionPreview), typeof(CardSelectionPolicy),
            typeof(RewardDisplayWarmup), typeof(LibraryGridPatches),
#endif
            })
        {
            foreach (MethodInfo method in owner.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (method.Name is not ("Apply" or "TryInstall") && plan.EnqueueCompat(method)) queued++;
            }
        }
        PatchHelper.Log($"Combat JIT STS2Mobile: queued={queued}");
    }

    // A throwing getter or Current only loses its own model. If MoveNext or
    // Dispose fails, keep the prefix already collected and the outer sequence.
    private static void ForEach<T>(IEnumerable<T> models, Action<T> collect, Func<bool> stop = null)
    {
        if (models == null) return;
        try
        {
            using var iterator = models.GetEnumerator();
            while (stop?.Invoke() != true && iterator.MoveNext())
            {
                try { if (iterator.Current is { } model) collect(model); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    PatchHelper.Log($"Combat JIT skipped {typeof(T).Name}: {error.GetType().Name}");
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            PatchHelper.Log($"Combat JIT stopped {typeof(T).Name} enumeration: {error.GetType().Name}");
        }
    }

    private const BindingFlags InstanceField = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo CachedCards = typeof(CardPoolModel).GetField("_allCards", InstanceField);
    private static readonly FieldInfo CachedEncounters = typeof(ActModel).GetField("_allEncounters", InstanceField);

    private static void AssetSetPrefix(string __0)
    {
        var plan = _activePlan;
        if (plan == null || plan.Exhausted || string.IsNullOrEmpty(__0)) return;
        const string characters = "characters=", chapter = "Act=";
        bool run = __0.StartsWith(characters, StringComparison.Ordinal);
        if ((!run && !__0.StartsWith(chapter, StringComparison.Ordinal)) || !TransitionWarmup.SinglePlayer()) return;
        try
        {
            using var trace = FrameTrace.Measure("jit.select", run ? "characters" : "act");
            // Read the active objects first. ModelDb's canonical act can be cold
            // even when the run's mutable copy has already generated its rooms.
            var state = RunManager.Instance.DebugOnlyGetState();
            var owners = new HashSet<Type>();
            ulong deadline = Time.GetTicksUsec() + 5_000;
            Func<bool> stop = () => owners.Count >= CombatJitPlan.PoolBudget || Time.GetTicksUsec() >= deadline;
            if (run)
            {
                string[] ids = __0[characters.Length..].Split(',');
                void SelectCharacter(CharacterModel model)
                {
                    var type = model.GetType();
                    if (!plan.Allows(type.Assembly) || Array.IndexOf(ids, model.Id?.Entry) < 0 || !owners.Add(type)) return;
                    var pool = model.CardPool;
                    if (pool == null || !plan.Allows(pool.GetType().Assembly)) return;
                    // GetRunAssetPaths has already consumed AllCards. Do not
                    // trigger GenerateAllCards on a fresh, uncached mod pool.
                    if (pool.GetType().Assembly != typeof(CardPoolModel).Assembly && CachedCards?.GetValue(pool) == null &&
                        pool.GetType().GetProperty(nameof(CardPoolModel.AllCards))?.DeclaringType == typeof(CardPoolModel)) return;
                    ForEach(pool.AllCards, card => owners.Add(card.GetType()), stop);
                }
                if (state?.Players is { Count: > 0 } players)
                {
                    // A card pool can exhaust a batch well before the starting
                    // strikes, a saved deck or a selected mod relic are reached.
                    ForEach(players, player =>
                    {
                        if (Array.IndexOf(ids, player.Character.Id?.Entry) < 0) return;
                        ForEach(player.Deck.Cards, card => owners.Add(card.GetType()), stop);
                        ForEach(player.Relics, relic => owners.Add(relic.GetType()), stop);
                    }, stop);
                    ForEach(players, player => SelectCharacter(player.Character), stop);
                }
                else ForEach(ModelDb.AllCharacters, SelectCharacter, stop);
            }
            else
            {
                void SelectAct(ActModel act)
                {
                    var assembly = act.GetType().Assembly;
                    if (!plan.Allows(assembly) || !__0.AsSpan(chapter.Length).SequenceEqual(act.Id?.Entry)) return;
                    // AllMonsters flattens AllPossibleMonsters. Visit each
                    // encounter separately so one broken getter cannot hide
                    // the rest, and never generate encounters on a cold mod act.
                    var encounters = assembly == typeof(ActModel).Assembly ? act.AllEncounters :
                        CachedEncounters?.GetValue(act) as IEnumerable<EncounterModel>;
                    ForEach(encounters, encounter =>
                    {
                        if (plan.Allows(encounter.GetType().Assembly))
                            ForEach(encounter.AllPossibleMonsters, monster => owners.Add(monster.GetType()), stop);
                    }, stop);
                }
                if (state?.Act is { } current && __0.AsSpan(chapter.Length).SequenceEqual(current.Id?.Entry)) SelectAct(current);
                else ForEach(ModelDb.Acts, SelectAct, stop);
            }

            plan.EnqueueOwners(owners, room: false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            PatchHelper.Log($"Combat JIT selection skipped: {error.GetType().Name}");
        }
    }

    internal static void BeginLearning()
    {
        if (_activePlan == null || _profile == null) return;
        var profile = _profile;
        _profile = null;
        if (!_activePlan.Cancelled) _ = LearnAsync(profile, _activePlan.GameAnchor);
    }

    private static async Task LearnAsync(LearnedJitProfile profile, RuntimeMethodHandle anchor)
    {
        try
        {
            var tree = (SceneTree)Engine.GetMainLoop();
            using var core = ManagedRuntime.IsMono ? null : new CoreClrJitLearning(
                HarmonyAndroidCompat.CurrentRuntime() ?? throw new NotSupportedException("MonoMod runtime unavailable"),
                typeof(AssetLoadingSession).Module, profile.Capacity);
            if (ManagedRuntime.IsMono) profile.Begin(anchor);
            PatchHelper.Log($"Combat JIT learning: {LearnedJitProfile.FileName} rank={(core == null ? "compile_time" : "native_bytes")}");
            bool logged = false;
            while (!_activePlan.Cancelled && GodotObject.IsInstanceValid(tree))
            {
                var timer = tree.CreateTimer(5, ignoreTimeScale: true);
                await tree.ToSignal(timer, SceneTreeTimer.SignalName.Timeout);
                int count = core == null ? profile.Drain() : profile.Drain(core);
                if (count == 0) continue;
                bool saved = await Task.Run(() => profile.Save(count));
                if (saved && !logged)
                {
                    PatchHelper.Log($"Combat JIT profile saved: samples={count} entries={profile.Count}");
                    logged = true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or EntryPointNotFoundException
            or NotSupportedException or InvalidOperationException or MissingMemberException or ArgumentException or TargetInvocationException)
        {
            PatchHelper.Log($"Combat JIT learning stopped: {error.Message}");
        }
    }
}
