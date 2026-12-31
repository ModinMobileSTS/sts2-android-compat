using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using STS2Mobile.Android;

namespace STS2Mobile.Patches;

public static class LifecycleAndPerformancePatches
{
    private enum Startup { NotStarted, Scheduled, CommonSetPrepared, Complete }
    private static Startup _startup;
    private static Task _serializedStartup;
    private static string _preloadPhase = "startup";
    private static readonly object PostPreloadMissLock = new object();
    private static readonly Dictionary<string, int> PostPreloadMissCategoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
    private static readonly HashSet<string> PostPreloadMissLoggedPaths = new HashSet<string>(StringComparer.Ordinal);
    private static readonly HashSet<string> LearnedWarmAssetPaths = new HashSet<string>(StringComparer.Ordinal);
    private static readonly object ProtectedWarmCacheLock = new object();
    private static readonly HashSet<string> AndroidRuntimePinnedAssetPaths = new(StringComparer.Ordinal)
    {
        "res://images/packed/combat_ui/end_turn_button.png",
        "res://images/packed/combat_ui/end_turn_button_glow.png",
        "res://scenes/cards/holders/hand_card_holder.tscn",
        "res://scenes/cards/holders/selected_hand_card_holder.tscn",
        "res://scenes/cards/card_portrait_blur_material.tres",
        "res://scenes/cards/card_canvas_group_blur_material.tres",
        "res://scenes/cards/card_canvas_group_mask_blur_material.tres",
        "res://scenes/cards/card_canvas_group_mask_material.tres",
        "res://materials/cards/banners/card_banner_common_mat.tres",
        "res://materials/cards/banners/card_banner_uncommon_mat.tres",
        "res://materials/cards/banners/card_banner_rare_mat.tres",
        "res://materials/cards/banners/card_banner_curse_mat.tres",
        "res://materials/cards/banners/card_banner_status_mat.tres",
        "res://materials/cards/banners/card_banner_event_mat.tres",
        "res://materials/cards/banners/card_banner_quest_mat.tres",
        "res://materials/cards/banners/card_banner_ancient_mat.tres",
        "res://materials/cards/frames/card_frame_red_mat.tres",
        "res://materials/cards/frames/card_frame_green_mat.tres",
        "res://materials/cards/frames/card_frame_blue_mat.tres",
        "res://materials/cards/frames/card_frame_pink_mat.tres",
        "res://materials/cards/frames/card_frame_orange_mat.tres",
        "res://materials/cards/frames/card_frame_colorless_mat.tres",
        "res://materials/cards/frames/card_frame_curse_mat.tres",
        "res://materials/cards/frames/card_frame_quest_mat.tres",
        "res://scenes/ui/multiplayer_vote_icon.tscn",
    };

    // Publish a new snapshot only when pinning new resources, not on every room change.
    private static volatile HashSet<string> _protectedPaths = AndroidRuntimePinnedAssetPaths;
    private static int _postPreloadMissCount;
    private static bool _learnedWarmAssetsLoaded;
    private static bool _learnedWarmAssetSaveScheduled;
    private static bool _learnedWarmAssetSaveDirty;
    private const int MaxLearnedWarmAssetPaths = 512;
    private static Harmony _pendingCombatPatches;

    public static void Apply(Harmony harmony)
    {
        // v0.106.1 beta safety: do not patch OneTimeInitialization/NGame startup
        // methods. Those early Harmony lookups/replacements can initialize
        // GodotSharp ResourceFormatLoader MethodName statics too early and abort
        // Godot 4.5 with StringName refcount errors (_recognize_path/_reset_state).
        // Start a visible, serialized preload later from NMainMenu._Ready instead.
        PatchHelper.Log("Android startup Harmony overrides disabled; safe deferred preload will run after scene startup.");
        // Wait for MOD initializers and deferred patch jobs before inspecting ownership.
        _pendingCombatPatches = harmony;
        PatchHelper.Patch(harmony, typeof(NMainMenu), "_Ready", postfix: PatchHelper.Method(typeof(LifecycleAndPerformancePatches), nameof(MainMenuReadyPostfix)));
        PatchHelper.Patch(harmony, typeof(PreloadManager), "LoadCommonAndMainMenuAssets", prefix: PatchHelper.Method(typeof(LifecycleAndPerformancePatches), nameof(LoadCommonAndMainMenuAssetsPrefix)));
        // Gate only the load operation, after the original LoadAssetSets eviction.
        PatchHelper.Patch(harmony, typeof(PreloadManager), "LoadAssets", prefix: PatchHelper.Method(typeof(LifecycleAndPerformancePatches), nameof(LoadAssetsPrefix)));
        GlesProgramWarmup.Install(harmony);
        var cacheLoadAsset = AccessTools.Method(typeof(AssetCache), "LoadAsset", new[] { typeof(string) });
        if (cacheLoadAsset != null)
        {
            harmony.Patch(cacheLoadAsset, prefix: new HarmonyMethod(PatchHelper.Method(typeof(LifecycleAndPerformancePatches), nameof(AssetCacheLoadAssetPrefix))));
            PatchHelper.Log("Patched AssetCache.LoadAsset for Android preload diagnostics.");
        }
        var cacheUnloadAssets = AccessTools.Method(typeof(AssetCache), "UnloadAssets", new[] { typeof(IEnumerable<string>) });
        if (cacheUnloadAssets != null)
        {
            harmony.Patch(cacheUnloadAssets, prefix: new HarmonyMethod(PatchHelper.Method(typeof(LifecycleAndPerformancePatches), nameof(AssetCacheUnloadAssetsPrefix))));
            PatchHelper.Log("Patched AssetCache.UnloadAssets for Android protected warm cache.");
        }
        var cacheUnloadMissedAssets = AccessTools.Method(typeof(AssetCache), "UnloadMissedCacheAssets");
        if (cacheUnloadMissedAssets != null)
        {
            harmony.Patch(cacheUnloadMissedAssets, prefix: new HarmonyMethod(PatchHelper.Method(typeof(LifecycleAndPerformancePatches), nameof(AssetCacheUnloadMissedCacheAssetsPrefix))));
            PatchHelper.Log("Patched AssetCache.UnloadMissedCacheAssets for Android protected warm cache.");
        }
    }

    public static void ExecuteVeryEarlyPostfix()
    {
        try
        {
            PreloadManager.Enabled = IsMasterPreloadEnabled();
            PatchHelper.Log($"Preload enabled from Android companion settings: {PreloadManager.Enabled}");
            LogPreloadSettings("ExecuteVeryEarly");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"ExecuteVeryEarlyPostfix failed: {exception.Message}");
        }
    }

    public static void MainMenuReadyPostfix(NMainMenu __instance)
    {
        FrameTrace.Context("menu");
        TransitionWarmup.Reset();
        if (_pendingCombatPatches is { } harmony)
        {
            _pendingCombatPatches = null;
            using var trace = FrameTrace.Measure("menu.install");
            try
            {
                TransitionWarmup.Install(harmony);
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Transition warmup unavailable: {error.Message}");
            }
            try
            {
                if (PreloadPolicy.Optimized && OS.GetName() == "Android") CardHotPathPatches.Apply(harmony);
                if (IsCombatCodeWarmupEnabled()) FirstRunCodeWarmup.Install(harmony);
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Combat hot path hooks unavailable: {error.Message}");
            }
            try
            {
                if (CombatListenerSnapshots.TryInstall(harmony, PreloadPolicy.Optimized && OS.GetName() == "Android"))
                    PatchHelper.Log("Combat listener snapshot reuse enabled.");
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Combat listener snapshot reuse unavailable: {error.Message}");
            }
            try
            {
                if (HandAnimationSteps.TryInstall(harmony, static () => PowerOptimizationPolicy.StockOnly))
                    PatchHelper.Log("Hand animation frame waits inlined.");
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Hand animation optimization unavailable: {error.Message}");
            }
            try
            {
                if (EpochFilterPatches.TryInstall(harmony))
                    PatchHelper.Log("Single-player reward epoch reuse enabled.");
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Reward epoch reuse unavailable: {error.Message}");
            }
            try
            {
                if (SineTextEnvironment.TryInstall(harmony))
                    PatchHelper.Log("Sine text environment lookup inlined.");
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Sine text optimization unavailable: {error.Message}");
            }
            if (PreloadPolicy.Optimized && OS.GetName() == "Android" && PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly))
            {
                Install(CombatListenerSnapshots.InstallRun);
                Install(CombatQueryLists.Install);
                Install(RitsuHookFilter.Install);
                Install(TextLayoutPatches.Install);
                Install(BestiaryPatches.Install);
                Install(LibraryGridPatches.Install);
                Install(CollectionListPatches.Install);
                Install(OrbReusePatches.Install);
#if STS2_TARGET_1130 || STS2_TARGET_1110
                if (PerformanceGameBuild.Series(typeof(NGame).Assembly) >= 111)
                {
                    CardSelectionPolicy.Snapshot(harmony);
                    Install(RewardDisplayWarmup.Install);
                    Install(CardSelectionPreview.Install);
                }
                Install(HandBatchPatches.Install);
                Install(CombatSpineVisibility.Install);
#endif
            }

            // Wait until the game has registered its mods and the original hand
            // animation helpers have been checked for third-party patches.
            if (OS.GetName() == "Android" && PowerOptimizationPolicy.StockOnly)
            {
                Install(PowerAudioCpu.Apply);
                Install(PowerHandCpu.Apply);
#if STS2_TARGET_1130
                Install(PowerIntentCpu.Apply);
                Install(PowerMapPathCpu.Apply);
#endif
                Install(static _ => PowerTextCpu.Enable());
            }

            void Install(Action<Harmony> install)
            {
                try { install(harmony); }
                catch (Exception error) { PatchHelper.Log($"{install.Method.DeclaringType?.Name} unavailable: {error.Message}"); }
            }
            GameFrameTracing.Ready(harmony);
        }
        StartSafeDeferredPreload("MainMenuReady", __instance);
    }

    public static void StartSafeDeferredPreload(string reason, Node owner = null)
    {
        if (_startup != Startup.NotStarted)
            return;
        if (!OS.GetName().Equals("Android", StringComparison.OrdinalIgnoreCase))
            return;
        PreloadManager.Enabled = IsMasterPreloadEnabled();
        LogPreloadSettings($"StartSafeDeferredPreload:{reason}");
        if (!ShouldRunAnyStartupPreload())
        {
            PatchHelper.Log($"Android safe preload not started ({reason}): startup preload settings disabled.");
            return;
        }
        _startup = Startup.Scheduled;
        PatchHelper.Log($"Android safe preload scheduled ({reason}).");
        // Godot Callable cannot marshal Task return values to Variant. Fire the
        // async preload from a statement-bodied void callable instead of passing
        // an async or expression-bodied Task-returning lambda.
        Callable.From(() =>
        {
            _ = RunSafeDeferredPreloadAsync(reason, owner);
        }).CallDeferred();
    }

    private static async Task RunSafeDeferredPreloadAsync(string reason, Node owner)
    {
        AndroidStartupLoadingScreen loadingScreen = null;
        try
        {
            await Task.Yield();
            await WaitForFramesAsync(2);
            FrameTrace.Context("startup.preload");
            loadingScreen = await ShowDeferredPreloadScreenAsync(owner);
            if (IsCombatCodeWarmupEnabled() && ModelDbInitPatch.ReadyForCombatWarmup && owner is NMainMenu &&
                GodotObject.IsInstanceValid(owner) && owner.IsInsideTree() && owner.IsNodeReady())
            {
                using var phase = EnterPreloadPhase("combat-code-warmup");
                await FirstRunCodeWarmup.StartAsync(loadingScreen, GetLearnedWarmAssetContext);
            }
            if (ShouldRunCommonMainMenuResourcePreload())
            {
                // A previously started load still owns its session. Otherwise
                // release transient compiler memory before loading textures.
                if (_serializedStartup != null) await _serializedStartup;
                if (PreloadPolicy.GlesEnabled)
                    await GlesProgramWarmup.StartupAsync(loadingScreen, GetLearnedWarmAssetContext);
                if (PreloadPolicy.VfxEnabled)
                    await CacheCombatEffectsAsync(loadingScreen);
                await (_serializedStartup ??= RunSerializedAndroidPreloadAsync(loadingScreen));
            }
            var vfxMode = GetVfxWarmupMode();
            if (!string.Equals(vfxMode, "off", StringComparison.OrdinalIgnoreCase))
                await AndroidStartupLoadingScreen.WarmupCriticalScenesAsync(loadingScreen, vfxMode, IsVfxTreeWarmupEnabled(), GetVfxTreeWarmupFrames(), IsVfxWarmupRetainCacheEnabled(), GetVfxTreeWarmupScope());
            if (RenderWarmupPatches.IsEnabled)
                await RenderWarmupPatches.RunStartupAsync(owner ?? loadingScreen);
            if (IsGameplayAssetPreloadEnabled() || IsLearnedWarmListEnabled())
                await RunGameplayWarmCachePreloadAsync(loadingScreen);
            if (IsMenuHotspotPreloadEnabled())
                await WarmMainMenuHotspotsAsync(FindGameNode(owner), loadingScreen);
            ProtectWarmCacheIfEnabled();
            if (PreloadPolicy.Optimized) await ChineseGlyphWarmup.PrepareAsync(loadingScreen);
            if (PreloadPolicy.Optimized && IsCombatCodeWarmupEnabled() && loadingScreen != null)
                await FirstRunCodeWarmup.FinishCoveredAsync("startup", 900, () => GodotObject.IsInstanceValid(loadingScreen) &&
                    !loadingScreen.IsQueuedForDeletion() && loadingScreen.IsVisibleInTree());
            await StartupMemory.TrimAsync();
            if (loadingScreen != null)
            {
                loadingScreen.SetStatus(AndroidStartupLoadingScreen.Localize("启动优化完成", "Startup optimization complete"),
                    AndroidStartupLoadingScreen.Localize("就绪", "Ready"), 1f);
                await WaitForFramesAsync(2);
            }
            MarkStartupPreloadCompleted(reason);
            FrameTrace.Context("menu");
            LogResourceStats($"android safe preload complete ({reason})");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android safe preload failed ({reason}): {exception}");
            LogResourceStats($"android safe preload failed ({reason})");
        }
        finally
        {
            if (_startup != Startup.Complete)
                _startup = Startup.NotStarted;
            _serializedStartup = null;
            if (loadingScreen != null && GodotObject.IsInstanceValid(loadingScreen))
                loadingScreen.QueueFree();
        }
        if (_startup == Startup.Complete)
        {
            FirstRunCodeWarmup.BeginLearning();
            GlesProgramWarmup.BeginLearning();
        }
    }

    private static async Task<AndroidStartupLoadingScreen> ShowDeferredPreloadScreenAsync(Node owner)
    {
        try
        {
            Node parent = owner ?? (Engine.GetMainLoop() as SceneTree)?.Root;
            if (parent == null || !GodotObject.IsInstanceValid(parent))
                return null;
            var loadingScreen = new AndroidStartupLoadingScreen { Name = "AndroidDeferredPreloadScreen" };
            parent.AddChild(loadingScreen);
            FrameMask.Track(loadingScreen, FrameMaskPolicy.Startup);
            loadingScreen.SetStatus(AndroidStartupLoadingScreen.Localize("正在优化启动...", "Optimizing startup..."),
                AndroidStartupLoadingScreen.Localize("正在准备资源预热", "Preparing resource warmup"), 0f);
            await loadingScreen.PresentAsync();
            return loadingScreen;
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android safe preload UI unavailable: {exception.Message}");
            return null;
        }
    }

    private static async Task WaitForFramesAsync(int frames)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree == null)
        {
            await Task.Yield();
            return;
        }
        for (int i = 0; i < frames; i++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    public static bool LaunchMainMenuPrefix(NGame __instance, bool skipLogo, ref Task __result)
    {
        if (!OS.GetName().Equals("Android", StringComparison.OrdinalIgnoreCase))
            return true;
        __result = LaunchMainMenuAndroidAsync(__instance, skipLogo);
        return false;
    }

    public static bool LoadCommonAndMainMenuAssetsPrefix(ref Task __result)
    {
        TransitionWarmup.Reset();
        FrameTrace.Context("menu.loading");
        if (!OS.GetName().Equals("Android", StringComparison.OrdinalIgnoreCase) || !ShouldRunAnyStartupPreload()
            || (_startup != Startup.NotStarted && ShouldUseOriginalCommonMainMenuPreload()))
        {
            if (IsPreloadDebugEnabled())
                PatchHelper.Log($"[PreloadDiag] LoadCommonAndMainMenuAssets using original flow; settings={GetPreloadSettingsSummary()}");
            return true;
        }
        __result = LoadCommonAndMainMenuAssetsAndroidAsync();
        return false;
    }

    public static bool LoadAssetsPrefix(ref AssetLoadingSession __result, string name)
    {
        if (!OS.GetName().Equals("Android", StringComparison.OrdinalIgnoreCase))
            return true;
        if (name != "Common") FrameTrace.Context("assets", name);
        // The first Common call only enqueues work; it does not wait for a session.
        // Keep the game's atlas setup and set eviction, but let the scheduled screen
        // load on the Godot thread. A worker entering Mono during script loading
        // can block the render thread on a Godot lock, even with a single session.
        if (name == "Common" && _startup is Startup.Scheduled or Startup.CommonSetPrepared)
        {
            _startup = Startup.CommonSetPrepared;
            __result = AssetLoadingSession.Empty();
            return false;
        }
        bool allow = ShouldAllowAssetSetPreload(name);
        if (IsPreloadDebugEnabled())
            PatchHelper.Log($"[PreloadDiag] LoadAssets name={name ?? "<null>"} allow={allow} phase={_preloadPhase} settings={GetPreloadSettingsSummary()}");
        if (allow)
            return true;
        __result = AssetLoadingSession.Empty();
        PatchHelper.Log($"Android preload skipped by preload settings: {name}");
        return false;
    }

    public static void AssetCacheLoadAssetPrefix(string path)
    {
        bool debugEnabled = IsPreloadDebugEnabled();
        bool learningEnabled = IsLearnedWarmListEnabled();
        if (!debugEnabled && !learningEnabled)
            return;
        try
        {
            bool postStartupPreload = _startup == Startup.Complete;
            string category = debugEnabled ? CategorizeAssetPath(path) : null;
            int postMissCount = 0;
            if (postStartupPreload && debugEnabled)
                postMissCount = RegisterPostPreloadCacheMiss(path, category);
            if (postStartupPreload && learningEnabled)
                RecordLearnedWarmAsset(path);
            if (debugEnabled)
                PatchHelper.Log($"[PreloadDiag] cache miss path={path} category={category} phase={_preloadPhase} preloadEnabled={PreloadManager.Enabled} postStartupPreload={postStartupPreload} postMisses={postMissCount:N0} cachedAssets={PreloadManager.Cache.GetCacheKeys().Count():N0}");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[PreloadDiag] cache miss log failed for {path}: {exception.Message}");
        }
    }

    public static void AssetCacheUnloadAssetsPrefix(ref IEnumerable<string> __0)
    {
        if (__0 == null)
            return;
        try
        {
            var protectedPaths = GetAndroidProtectedAssetPaths();
            __0 = __0.Where(path => !protectedPaths.Contains(path) && !TransitionWarmup.Retain(path));
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Protected Android runtime cache unload filter failed: {exception.Message}");
        }
    }

    public static void AssetCacheUnloadMissedCacheAssetsPrefix(AssetCache __instance)
    {
        if (__instance == null)
            return;
        try
        {
            var field = AccessTools.Field(typeof(AssetCache), "_missedCacheAssets");
            if (field?.GetValue(__instance) is not HashSet<string> missedAssets || missedAssets.Count == 0)
                return;
            var protectedPaths = GetAndroidProtectedAssetPaths();
            int removed = missedAssets.RemoveWhere(path => protectedPaths.Contains(path) || TransitionWarmup.Retain(path));
            if (removed > 0 && IsPreloadDebugEnabled())
                PatchHelper.Log($"[PreloadDiag] protected Android runtime cache kept {removed:N0} missed cache asset(s).");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Protected Android runtime missed-cache filter failed: {exception.Message}");
        }
    }

    private static async Task LaunchMainMenuAndroidAsync(NGame game, bool skipLogo)
    {
        PatchHelper.Log($"Android startup preload flow begin (skipLogo={skipLogo}, preload={PreloadManager.Enabled}).");
        Node logoAnimation = null;
        if (skipLogo)
        {
            await PreloadManager.LoadMainMenuEssentials();
        }
        else
        {
            await PreloadManager.LoadLogoAnimation();
            logoAnimation = CreateSceneNode("MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NLogoAnimation");
            if (logoAnimation != null)
                SetCurrentRootScene(game, logoAnimation);
            await PreloadManager.LoadMainMenuEssentials();
        }

        if (logoAnimation != null)
        {
            await TryPlayLogoAsync(game, logoAnimation);
        }

        AndroidStartupLoadingScreen startupLoadingScreen = await ShowStartupWarmupScreenAndLoadAssetsAsync(game, keepVisibleAfterWarmup: !PreloadManager.Enabled);

        if (startupLoadingScreen != null)
        {
            startupLoadingScreen.SetStatus(AndroidStartupLoadingScreen.Localize("正在加载主菜单...", "Loading main menu..."),
                AndroidStartupLoadingScreen.Localize("正在创建主菜单场景", "Creating main menu scene"), 0.95f);
            await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        await CallPrivateTask(game, "LoadMainMenu");
        await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
        await WarmMainMenuHotspotsAsync(game, startupLoadingScreen);

        if (startupLoadingScreen != null)
        {
            startupLoadingScreen.SetStatus(AndroidStartupLoadingScreen.Localize("启动完成", "Startup complete"),
                AndroidStartupLoadingScreen.Localize("正在启动主菜单", "Launching main menu"), 1f);
            await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
            await DismissStartupLoadingScreenAsync(game, startupLoadingScreen);
        }

        PatchHelper.Log($"Android startup preload flow complete at {Time.GetTicksMsec():N0}ms.");
        LogResourceStats(PreloadManager.Enabled ? "main menu loaded (startup warmup complete)" : "main menu loaded (essential)");
        _ = TaskHelper.RunSafely(LoadCommonAndMainMenuAssetsAndroidAsync());
        TryCheckCommandLineJoin(game);
    }

    private static async Task LoadCommonAndMainMenuAssetsAndroidAsync()
    {
        if (!ShouldRunAnyStartupPreload())
        {
            await Task.Yield();
            PatchHelper.Log("Android common/main-menu preload skipped by preload settings.");
            return;
        }

        try
        {
            if (_startup == Startup.Complete)
                await RunSerializedAndroidPreloadAsync(null);
            else
                await (_serializedStartup ??= RunSerializedAndroidPreloadAsync(null));
            LogResourceStats("android common/main-menu preload complete");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android common/main-menu preload failed; continuing without full cache: {exception}");
            LogResourceStats("android common/main-menu preload failed");
        }
    }

    private static async Task CacheCombatEffectsAsync(AndroidStartupLoadingScreen loadingScreen)
    {
        var paths = WarmAssetPolicy.CombatEffects;

        int loaded = 0;
        int cached = 0;
        int failed = 0;
        ulong started = Time.GetTicksMsec();
        foreach (string path in paths)
        {
            try
            {
                if (PreloadManager.Cache.ContainsKey(path))
                {
                    cached++;
                }
                else
                {
                    if (!ResourceLoader.Exists(path)) continue; // Not present in every payload version.
                    using var trace = FrameTrace.Measure("startup.vfx", path);
                    PackedScene scene = ResourceLoader.Load<PackedScene>(path, null, ResourceLoader.CacheMode.Reuse);
                    if (scene == null)
                    {
                        failed++;
                    }
                    else
                    {
                        // Cache the resource only. Never instantiate or enter the
                        // tree: VFX scripts and constructors are not a warmup API.
                        PreloadManager.Cache.SetAsset(path, scene);
                        loaded++;
                    }
                }
            }
            catch (Exception exception)
            {
                failed++;
                if (failed <= 8)
                    PatchHelper.Log($"Optimized VFX cache skipped {path}: {exception.Message}");
            }

            int completed = loaded + cached + failed;
            if ((completed & 7) == 0)
            {
                loadingScreen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在准备战斗特效...", "Preparing combat effects..."),
                    AndroidStartupLoadingScreen.Localize($"正在缓存 VFX 场景 {completed}/{paths.Count}", $"Caching VFX scenes {completed}/{paths.Count}"),
                    0.55f + 0.25f * completed / paths.Count);
                await WaitForFramesAsync(1);
            }
        }

        PinWarmAssets(paths.Where(PreloadManager.Cache.ContainsKey), "common combat effects");
        PatchHelper.Log($"Optimized VFX cache complete: discovered={paths.Count:N0} loaded={loaded:N0} cached={cached:N0} failed={failed:N0} elapsed_ms={Time.GetTicksMsec() - started}");
        await VulkanParticleWarmup.PrepareAsync(loadingScreen, WarmAssetPolicy.StandardHits);
    }

    private static async Task RunSerializedAndroidPreloadAsync(AndroidStartupLoadingScreen loadingScreen)
    {
        using var phase = EnterPreloadPhase("startup-common-main-menu");
        if (_startup != Startup.CommonSetPrepared)
            PreloadManager.Cache.UnloadMissedCacheAssets();
        var assetPaths = CollectCommonAndMainMenuAssetPaths();
        PatchHelper.Log($"Android common/main-menu preload begin: {assetPaths.Count:N0} resources.");
        if (IsPreloadDebugEnabled())
            LogAssetPathSummary("common/main-menu collection", assetPaths);
        float startProgress = PreloadPolicy.Optimized ? 0.8f : 0.05f;
        loadingScreen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在优化启动...", "Optimizing startup..."),
            AndroidStartupLoadingScreen.Localize($"正在准备 {assetPaths.Count:N0} 个资源", $"Preparing {assetPaths.Count:N0} resources"), startProgress);
        int loaded = 0;
        int cachedBefore = 0;
        int loadedNow = 0;
        int nullLoads = 0;
        int failed = 0;
        ulong started = Time.GetTicksMsec();
        ulong sliceStarted = Time.GetTicksUsec();
        foreach (string path in assetPaths)
        {
            try
            {
                if (PreloadManager.Cache.ContainsKey(path))
                {
                    cachedBefore++;
                }
                else
                {
                    using var trace = FrameTrace.Measure("startup.asset", path);
                    Resource resource = ResourceLoader.Load<Resource>(path, null, ResourceLoader.CacheMode.Reuse);
                    if (resource != null)
                    {
                        PreloadManager.Cache.SetAsset(path, resource);
                        loadedNow++;
                    }
                    else
                    {
                        nullLoads++;
                        PatchHelper.Log($"Android preload returned null: {path}");
                    }
                }
            }
            catch (Exception exception)
            {
                failed++;
                PatchHelper.Log($"Android preload skipped {path}: {exception.Message}");
            }
            loaded++;
            // A cache hit is cheap, but a cold scene can enqueue arbitrary
            // MessageQueue work. Yield on elapsed work, not an item count, so
            // eight fast hits do not buy a frame while one slow item can still
            // monopolize the UI thread.
            if (Time.GetTicksUsec() - sliceStarted >= 2_000 && loaded < assetPaths.Count)
            {
                float progress = startProgress + (0.92f - startProgress) * loaded / assetPaths.Count;
                loadingScreen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在优化启动...", "Optimizing startup..."),
                    AndroidStartupLoadingScreen.Localize($"正在预加载 {loaded:N0}/{assetPaths.Count:N0}：{GetResourceDisplayName(path)}",
                        $"Preloading {loaded:N0}/{assetPaths.Count:N0}: {GetResourceDisplayName(path)}"), progress);
                await WaitForFramesAsync(1);
                sliceStarted = Time.GetTicksUsec();
            }
        }
        loadingScreen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在优化启动...", "Optimizing startup..."),
            AndroidStartupLoadingScreen.Localize($"已预加载 {loaded:N0}/{assetPaths.Count:N0} 个资源", $"Preloaded {loaded:N0}/{assetPaths.Count:N0} resources"), 0.92f);
        PatchHelper.Log($"Android common/main-menu preload complete: visited={loaded:N0}/{assetPaths.Count:N0} loaded_now={loadedNow:N0} cached_before={cachedBefore:N0} null={nullLoads:N0} failed={failed:N0} elapsed={Time.GetTicksMsec() - started:N0}ms.");
        if (IsPreloadDebugEnabled())
            LogResourceStats("common/main-menu serialized preload detailed");
    }

    private static IReadOnlyList<string> CollectCommonAndMainMenuAssetPaths()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (IsStartupCommonPreloadEnabled())
        {
            AddAssetSet(result, "CommonAssets", () => AssetSets.CommonAssets);
            AddAssetSet(result, "CombatIcons", CombatIcons);
        }
        if (IsStartupMainMenuPreloadEnabled())
            AddAssetSet(result, "MainMenuSet", () => AssetSets.MainMenuSet);
        if (PreloadPolicy.Optimized)
        {
            foreach (string path in new[] { "res://scenes/screens/singleplayer_submenu.tscn", "res://scenes/screens/compendium_submenu.tscn",
                "res://scenes/screens/capstone_submenu_stack.tscn", "res://scenes/cards/card.tscn",
                "res://scenes/cards/holders/grid_card_holder.tscn",
                "res://scenes/screens/bestiary/bestiary_label_divider.tscn", "res://scenes/screens/bestiary/bestiary_move_button.tscn",
                "res://scenes/screens/bestiary/bestiary_character_filter.tscn", "res://scenes/screens/card_library/card_library_stats.tscn" })
                if (!result.Contains(path) && ResourceLoader.Exists(path)) result.Add(path);
        }
        if (IsShaderResourcePreloadEnabled())
            AddAssetSet(result, "ShaderResources", GetShaderWarmupPaths);
        return result.Where(path => !string.IsNullOrWhiteSpace(path)).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    // BigIcon uses the resolved standalone texture, not the small packed atlas icon.
    // Feed these through the normal common loader and shared-cache protection.
    private static IEnumerable<string> CombatIcons()
    {
        foreach (string path in WarmAssetPolicy.CombatPowerIcons)
            if (ResourceLoader.Exists(path)) yield return path;
        foreach (string path in new[]
        {
            "res://images/packed/sprite_fonts/star_icon.png",
            "res://images/packed/sprite_fonts/ironclad_energy_icon.png",
            "res://images/packed/sprite_fonts/silent_energy_icon.png",
            "res://images/packed/sprite_fonts/regent_energy_icon.png",
            "res://images/packed/sprite_fonts/necrobinder_energy_icon.png",
            "res://images/packed/sprite_fonts/defect_energy_icon.png",
            "res://images/packed/sprite_fonts/fool_energy_icon.png",
            "res://images/packed/sprite_fonts/colorless_energy_icon.png",
            "res://scenes/combat/power.tscn"
        })
            if (ResourceLoader.Exists(path)) yield return path;
    }

    private static async Task RunGameplayWarmCachePreloadAsync(AndroidStartupLoadingScreen loadingScreen)
    {
        using var phase = EnterPreloadPhase("gameplay-warm-cache");
        var assetPaths = CollectGameplayWarmAssetPaths();
        if (assetPaths.Count == 0)
        {
            PatchHelper.Log("Android gameplay warm cache skipped: no assets collected.");
            return;
        }

        PatchHelper.Log($"Android gameplay warm cache preload begin: {assetPaths.Count:N0} resources.");
        if (IsPreloadDebugEnabled())
            LogAssetPathSummary("gameplay warm cache collection", assetPaths);
        await LoadAndCacheAssetsAsync(assetPaths, loadingScreen,
            AndroidStartupLoadingScreen.Localize("正在预加载游戏资源...", "Preloading gameplay resources..."), 0.92f, 0.96f);
        if (IsProtectWarmCacheEnabled())
            PinWarmAssets(assetPaths, "gameplay warm cache");
    }

    private static IReadOnlyList<string> CollectGameplayWarmAssetPaths()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (IsGameplayAssetPreloadEnabled())
        {
            AddAssetSet(result, "GameplayStaticHotspots", GetStaticGameplayWarmPaths);
            AddAssetSet(result, "GameplayModelAssets", GetModelWarmAssetPaths);
            AddAssetSet(result, "GameplayVfxCache", GetRetainedVfxWarmPaths);
        }
        if (IsLearnedWarmListEnabled())
        {
            AddAssetSet(result, "LearnedWarmAssets", GetLearnedWarmAssetPaths);
        }
        return result.Where(CanPin).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    private static async Task LoadAndCacheAssetsAsync(IReadOnlyList<string> assetPaths, AndroidStartupLoadingScreen loadingScreen, string title, float progressStart, float progressEnd)
    {
        int loaded = 0;
        int cachedBefore = 0;
        int loadedNow = 0;
        int nullLoads = 0;
        int failed = 0;
        ulong started = Time.GetTicksMsec();
        for (int i = 0; i < assetPaths.Count; i++)
        {
            string path = assetPaths[i];
            try
            {
                if (PreloadManager.Cache.ContainsKey(path))
                {
                    cachedBefore++;
                }
                else
                {
                    using var trace = FrameTrace.Measure("startup.asset", path);
                    Resource resource = ResourceLoader.Load<Resource>(path, null, ResourceLoader.CacheMode.Reuse);
                    if (resource != null)
                    {
                        PreloadManager.Cache.SetAsset(path, resource);
                        loadedNow++;
                    }
                    else
                    {
                        nullLoads++;
                        if (nullLoads <= 20)
                            PatchHelper.Log($"Android warm cache returned null: {path}");
                    }
                }
            }
            catch (Exception exception)
            {
                failed++;
                if (failed <= 30)
                    PatchHelper.Log($"Android warm cache skipped {path}: {exception.Message}");
            }

            loaded++;
            if ((loaded % 8) == 0)
            {
                float progress = assetPaths.Count == 0 ? progressEnd : progressStart + ((progressEnd - progressStart) * loaded / assetPaths.Count);
                loadingScreen?.SetStatus(title,
                    AndroidStartupLoadingScreen.Localize($"{loaded:N0}/{assetPaths.Count:N0}：{GetResourceDisplayName(path)}",
                        $"{loaded:N0}/{assetPaths.Count:N0}: {GetResourceDisplayName(path)}"), progress);
                await WaitForFramesAsync(1);
            }
        }

        loadingScreen?.SetStatus(title,
            AndroidStartupLoadingScreen.Localize($"已预加载 {loaded:N0}/{assetPaths.Count:N0} 个游戏资源",
                $"Preloaded {loaded:N0}/{assetPaths.Count:N0} gameplay resources"), progressEnd);
        PatchHelper.Log($"Android gameplay warm cache preload complete: visited={loaded:N0}/{assetPaths.Count:N0} loaded_now={loadedNow:N0} cached_before={cachedBefore:N0} null={nullLoads:N0} failed={failed:N0} elapsed={Time.GetTicksMsec() - started:N0}ms.");
    }

    private static IEnumerable<string> GetStaticGameplayWarmPaths()
    {
        return new[]
        {
            "res://images/packed/sprite_fonts/ironclad_energy_icon.png",
            "res://images/packed/sprite_fonts/silent_energy_icon.png",
            "res://images/packed/sprite_fonts/regent_energy_icon.png",
            "res://images/packed/sprite_fonts/necrobinder_energy_icon.png",
            "res://images/packed/sprite_fonts/defect_energy_icon.png",
            "res://images/packed/sprite_fonts/colorless_energy_icon.png",
            "res://images/packed/map/drawing_clear.png",
            "res://images/packed/map/drawing_clear_glow.png",
            "res://images/atlases/intent_atlas.sprites/intent_attack.tres",
            "res://images/atlases/intent_atlas.sprites/intent_attack_buff.tres",
            "res://images/atlases/intent_atlas.sprites/intent_attack_debuff.tres",
            "res://images/atlases/intent_atlas.sprites/intent_attack_defend.tres",
            "res://images/atlases/intent_atlas.sprites/intent_buff.tres",
            "res://images/atlases/intent_atlas.sprites/intent_debuff.tres",
            "res://images/atlases/intent_atlas.sprites/intent_defend.tres",
            "res://images/atlases/intent_atlas.sprites/intent_escape.tres",
            "res://images/atlases/intent_atlas.sprites/intent_sleep.tres",
            "res://images/atlases/intent_atlas.sprites/intent_stun.tres",
            "res://images/atlases/intent_atlas.sprites/intent_unknown.tres",
            "res://materials/vfx/potion/potion_liquid_overlay.tres",
            "res://scenes/ui/card_hover_tip.tscn",
            "res://scenes/ui/abandon_run_confirm_popup.tscn",
        };
    }

    private static IEnumerable<string> GetModelWarmAssetPaths()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        // This legacy option runs at startup. MOD declarations belong only to the
        // selected run/room, never to an unbounded catalogue pass.
        TryAddModelAssets(result, "AllCards.RunAssetPaths", () => ModelDb.AllCards.Where(RoomAssetPlan.Stock).SelectMany(card => card.RunAssetPaths));
        TryAddModelAssets(result, "AllCharacters.AssetPaths", () => ModelDb.AllCharacters.Where(RoomAssetPlan.Stock).SelectMany(character => character.AssetPaths));
        TryAddModelAssets(result, "AllCharacters.CharacterSelect", () => ModelDb.AllCharacters.Where(RoomAssetPlan.Stock).SelectMany(character => character.AssetPathsCharacterSelect));
        TryAddModelAssets(result, "AllActs.AssetPaths", () => ModelDb.Acts.Where(RoomAssetPlan.Stock).SelectMany(act => act.AssetPaths));
        TryAddModelAssets(result, "AllPowers.IconPaths", () => ModelDb.AllPowers.Where(RoomAssetPlan.Stock).SelectMany(power => GetReflectedStringPaths(power, "IconPath", "PackedIconPath", "ResolvedBigIconPath")));
        TryAddModelAssets(result, "AllRelics.IconPaths", () => ModelDb.AllRelics.Where(RoomAssetPlan.Stock).SelectMany(relic => GetReflectedStringPaths(relic, "IconPath", "PackedIconPath", "ResolvedBigIconPath")));
        TryAddModelAssets(result, "AllPotions.ImagePaths", () => ModelDb.AllPotions.Where(RoomAssetPlan.Stock).SelectMany(potion => GetReflectedStringPaths(potion, "ImagePath", "OutlinePath")));
        TryAddModelAssets(result, "AllOrbs.AssetPaths", () => ModelDb.Orbs.Where(RoomAssetPlan.Stock).SelectMany(orb => orb.AssetPaths));
        TryAddModelAssets(result, "AllEvents.BasicAssetPaths", () => ModelDb.AllEvents.Where(RoomAssetPlan.Stock).SelectMany(GetEventWarmAssetPaths));
        TryAddModelAssets(result, "AllEncounters.StaticAssets", () => ModelDb.AllEncounters.Where(RoomAssetPlan.Stock).SelectMany(GetEncounterWarmAssetPaths));
        return result;
    }

    private static IEnumerable<string> GetRetainedVfxWarmPaths()
    {
        if (!IsVfxWarmupRetainCacheEnabled())
            return Array.Empty<string>();
        try
        {
            return AndroidStartupLoadingScreen.GetWarmupScenePathsForMode(GetVfxWarmupMode());
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Failed to collect retained VFX warm paths: {exception.Message}");
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> GetEventWarmAssetPaths(EventModel eventModel)
    {
        if (eventModel == null)
            return Array.Empty<string>();
        var result = new HashSet<string>(StringComparer.Ordinal);
        result.UnionWith(GetReflectedStringPaths(eventModel, "LayoutScenePath", "InitialPortraitPath", "BackgroundScenePath", "VfxPath"));
        return result;
    }

    private static IEnumerable<string> GetEncounterWarmAssetPaths(EncounterModel encounter)
    {
        if (encounter == null)
            return Array.Empty<string>();
        var result = new HashSet<string>(StringComparer.Ordinal);
        result.UnionWith(GetReflectedStringPaths(encounter, "ScenePath", "BossNodePath"));
        TryAddModelAssets(result, "Encounter.ExtraAssetPaths", () => encounter.ExtraAssetPaths);
        TryAddModelAssets(result, "Encounter.MapNodeAssetPaths", () => encounter.MapNodeAssetPaths);
        TryAddModelAssets(result, "Encounter.AllPossibleMonsters", () => encounter.AllPossibleMonsters.Where(RoomAssetPlan.Stock).SelectMany(monster => monster.AssetPaths));
        return result;
    }

    private static void TryAddModelAssets(HashSet<string> target, string label, Func<IEnumerable<string>> provider)
    {
        try
        {
            foreach (string path in provider())
            {
                if (!string.IsNullOrWhiteSpace(path))
                    target.Add(path);
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android gameplay warm asset collection failed for {label}: {exception.Message}");
        }
    }

    private static IEnumerable<string> GetReflectedStringPaths(object source, params string[] propertyNames)
    {
        if (source == null)
            yield break;
        Type type = source.GetType();
        foreach (string propertyName in propertyNames)
        {
            string value = null;
            try
            {
                var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (property != null && property.PropertyType == typeof(string))
                    value = property.GetValue(source) as string;
            }
            catch
            {
                value = null;
            }
            if (!string.IsNullOrWhiteSpace(value))
                yield return value;
        }
    }

    internal static bool IsLoadableWarmPath(string path)
    {
        if (!WarmAssetPolicy.SafePath(path)) return false;
        return WarmAssetPolicy.PlanExtension(path)
            || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);
    }

    private static void ProtectWarmCacheIfEnabled()
    {
        if (!IsProtectWarmCacheEnabled())
            return;
        try
        {
            var loaded = PreloadManager.Cache.GetLoadedCacheAssets();
            PinWarmAssets(loaded.Where(path => PreloadPolicy.Optimized || !AssetSets.MainMenuSet.Contains(path)
                || AssetSets.CommonAssets.Contains(path)), "shared startup cache");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android warm cache protection failed: {exception.Message}");
        }
    }

    // Explicit legacy preload selections may include stock audio and VFX.
    // Learned misses must pass the narrower allowlist in either mode.
    private static bool CanPin(string path) => PreloadPolicy.Optimized ? CanLearn(path) :
        IsLoadableWarmPath(path) && WarmAssetPolicy.StockRoot(path);

    private static bool CanLearn(string path) => WarmAssetPolicy.CanPin(path, PreloadPolicy.VfxEnabled) &&
        (!AssetSets.MainMenuSet.Contains(path) || AssetSets.CommonAssets.Contains(path) || WarmAssetPolicy.MenuShell(path));

    private static void PinWarmAssets(IEnumerable<string> paths, string reason)
    {
        try
        {
            var pathList = paths.Where(CanPin).Distinct(StringComparer.Ordinal).ToArray();
            if (pathList.Length == 0)
                return;
            lock (ProtectedWarmCacheLock)
            {
                var pathsWithPins = new HashSet<string>(_protectedPaths, StringComparer.Ordinal);
                pathsWithPins.UnionWith(pathList);
                _protectedPaths = pathsWithPins;
            }
            TryCallNativePinAssets(pathList);
            PatchHelper.Log($"Android warm cache protected {pathList.Length:N0} asset(s): {reason}.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android warm cache pin failed ({reason}): {exception.Message}");
        }
    }

    private static HashSet<string> GetAndroidProtectedAssetPaths() =>
        IsProtectWarmCacheEnabled() ? _protectedPaths : AndroidRuntimePinnedAssetPaths;

    private static void TryCallNativePinAssets(string[] pathList)
    {
        try
        {
            var method = typeof(AssetCache).GetMethod("PinAssets", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(IEnumerable<string>) }, null);
            method?.Invoke(PreloadManager.Cache, new object[] { pathList });
        }
        catch (Exception exception)
        {
            if (IsPreloadDebugEnabled())
                PatchHelper.Log($"Native AssetCache.PinAssets unavailable: {exception.Message}");
        }
    }

    private static string _learnedWarmAssetContext;

    // Called under PostPreloadMissLock; the loaded MOD order is stable by this phase.
    private static void LoadLearnedWarmAssets()
    {
        if (_learnedWarmAssetsLoaded)
            return;
        _learnedWarmAssetsLoaded = true;
        try
        {
            _learnedWarmAssetContext = GetLearnedWarmAssetContext();
            LearnedWarmAssetPaths.UnionWith(LearnedWarmAssetStore.Read(
                GetLearnedWarmAssetsPath(), _learnedWarmAssetContext, MaxLearnedWarmAssetPaths, CanLearn));
            PatchHelper.Log($"Loaded {LearnedWarmAssetPaths.Count:N0} learned warm asset path(s) for current payload/profile/MOD context.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Failed to load learned warm assets: {exception.Message}");
        }
    }

    private static IEnumerable<string> GetLearnedWarmAssetPaths()
    {
        lock (PostPreloadMissLock)
        {
            LoadLearnedWarmAssets();
            return LearnedWarmAssetPaths.ToArray();
        }
    }

    private static void RecordLearnedWarmAsset(string path)
    {
        // Rejected room-local misses must not crowd out usable entries in the
        // bounded snapshot or schedule a JSON rewrite on every first visit.
        if (!CanLearn(path))
            return;
        try
        {
            lock (PostPreloadMissLock)
            {
                LoadLearnedWarmAssets();
                if (_learnedWarmAssetContext == null)
                    return;
                if (!LearnedWarmAssetPaths.Add(path))
                    return;
                if (LearnedWarmAssetPaths.Count > MaxLearnedWarmAssetPaths)
                {
                    var trimmed = LearnedWarmAssetPaths.OrderBy(value => value, StringComparer.Ordinal).Take(MaxLearnedWarmAssetPaths).ToArray();
                    LearnedWarmAssetPaths.Clear();
                    foreach (string item in trimmed)
                        LearnedWarmAssetPaths.Add(item);
                }
                ScheduleLearnedWarmAssetsSaveLocked();
            }
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Failed to record learned warm asset {path}: {exception.Message}");
        }
    }

    private static void ScheduleLearnedWarmAssetsSaveLocked()
    {
        _learnedWarmAssetSaveDirty = true;
        if (_learnedWarmAssetSaveScheduled)
            return;
        _learnedWarmAssetSaveScheduled = true;
        _ = Task.Run(SaveLearnedWarmAssetsEventuallyAsync);
    }

    private static async Task SaveLearnedWarmAssetsEventuallyAsync()
    {
        while (true)
        {
            try
            {
                await Task.Delay(750);
                string[] snapshot;
                lock (PostPreloadMissLock)
                {
                    if (!_learnedWarmAssetSaveDirty)
                    {
                        _learnedWarmAssetSaveScheduled = false;
                        return;
                    }
                    _learnedWarmAssetSaveDirty = false;
                    snapshot = LearnedWarmAssetPaths.OrderBy(value => value, StringComparer.Ordinal).ToArray();
                }
                SaveLearnedWarmAssetsSnapshot(snapshot);
            }
            catch (Exception exception)
            {
                lock (PostPreloadMissLock)
                {
                    _learnedWarmAssetSaveScheduled = false;
                    _learnedWarmAssetSaveDirty = false;
                }
                PatchHelper.Log($"Failed to save learned warm assets: {exception.Message}");
                return;
            }
        }
    }

    private static void SaveLearnedWarmAssetsSnapshot(string[] paths)
    {
        try
        {
            string path = GetLearnedWarmAssetsPath();
            LearnedWarmAssetStore.Write(path, _learnedWarmAssetContext, paths);
            if (IsPreloadDebugEnabled())
                PatchHelper.Log($"Saved {paths.Length:N0} learned warm asset path(s).");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Failed to save learned warm assets: {exception.Message}");
        }
    }

    private static string GetLearnedWarmAssetsPath()
    {
        return Path.Combine(AppPaths.DataDir, "launcher", "preload-learned-assets.json");
    }

    private static string GetLearnedWarmAssetContext()
    {
        string profile = "";
        string launchContext = Path.Combine(AppPaths.DataDir, "launcher", "selected_instance.json");
        if (File.Exists(launchContext))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(launchContext));
            if (document.RootElement.TryGetProperty("selected_instance_id", out var id))
                profile = id.GetString();
        }
        var identity = new List<string>
        {
            profile, AppPaths.GameDir, AppPaths.ModsDir,
            typeof(PreloadManager).Assembly.ManifestModule.ModuleVersionId.ToString(),
            typeof(LifecycleAndPerformancePatches).Assembly.ManifestModule.ModuleVersionId.ToString(),
        };
        // Keep actual load order: two PCKs may override the same resource path.
        foreach (var mod in ModManager.GetLoadedMods())
        {
            identity.Add(mod.manifest?.id);
            identity.Add(mod.manifest?.version);
            identity.Add(mod.path);
            ModLoadEvidence.AppendFileIdentity(mod, identity);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(identity))));
    }

    private static void AddAssetSet(HashSet<string> target, string label, Func<IEnumerable<string>> provider)
    {
        try
        {
            int before = target.Count;
            int provided = 0;
            foreach (string path in provider())
            {
                provided++;
                if (!string.IsNullOrWhiteSpace(path))
                    target.Add(path);
            }
            if (IsPreloadDebugEnabled())
                PatchHelper.Log($"[PreloadDiag] asset set {label}: provided={provided:N0} unique_added={target.Count - before:N0} total_unique={target.Count:N0}");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android preload asset collection failed for {label}: {exception.Message}");
        }
    }

    private static async Task<AndroidStartupLoadingScreen> ShowStartupWarmupScreenAndLoadAssetsAsync(NGame game, bool keepVisibleAfterWarmup)
    {
        bool transitionVisible = false;
        if (game.Transition != null)
        {
            transitionVisible = game.Transition.Visible;
            game.Transition.Visible = false;
        }

        var startupLoadingScreen = new AndroidStartupLoadingScreen { Name = "AndroidStartupLoadingScreen" };
        game.AddChild(startupLoadingScreen);
        FrameMask.Track(startupLoadingScreen, FrameMaskPolicy.Startup);
        await startupLoadingScreen.PresentAsync();

        if (ShouldRunStartupWarmupScreen())
        {
            AssetLoadingSession session = await StartAndroidStartupWarmupAsync();
            await startupLoadingScreen.RunWarmup(session, GetVfxWarmupMode());
            LogResourceStats("startup warmup complete");
        }
        else
        {
            startupLoadingScreen.SetStatus("Loading main menu...", "Preload disabled", 0.25f);
            await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (!keepVisibleAfterWarmup)
        {
            startupLoadingScreen.QueueFree();
            if (game.Transition != null)
                game.Transition.Visible = transitionVisible;
            await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
            return null;
        }

        startupLoadingScreen.SetMeta("restore_transition_visible", transitionVisible);
        return startupLoadingScreen;
    }

    private static async Task DismissStartupLoadingScreenAsync(NGame game, AndroidStartupLoadingScreen startupLoadingScreen)
    {
        bool transitionVisible = startupLoadingScreen.HasMeta("restore_transition_visible") && (bool)startupLoadingScreen.GetMeta("restore_transition_visible");
        startupLoadingScreen.QueueFree();
        if (game.Transition != null)
            game.Transition.Visible = transitionVisible;
        await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static Task<AssetLoadingSession> StartAndroidStartupWarmupAsync()
    {
        PatchHelper.Log($"Startup warmup: skipping bulk asset preload; scene-only VFX warmup will run on the loading screen. settings={GetPreloadSettingsSummary()}");
        return Task.FromResult(AssetLoadingSession.Empty());
    }

    private static async Task WarmMainMenuHotspotsAsync(NGame game, AndroidStartupLoadingScreen startupLoadingScreen)
    {
        if (game == null || !IsMenuHotspotPreloadEnabled())
            return;
        try
        {
            object mainMenu = game.GetType().GetProperty("MainMenu", BindingFlags.Public | BindingFlags.Instance)?.GetValue(game);
            if (mainMenu == null)
                return;
            object submenuStack = mainMenu.GetType().GetProperty("SubmenuStack", BindingFlags.Public | BindingFlags.Instance)?.GetValue(mainMenu);
            if (submenuStack == null)
                return;
            MethodInfo getSubmenuType = submenuStack.GetType().GetMethod("GetSubmenuType", new[] { typeof(Type) });
            if (getSubmenuType == null)
                return;

            string[] hotTypeNames =
            {
                "MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NSingleplayerSubmenu",
                "MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMultiplayerSubmenu",
            };

            for (int i = 0; i < hotTypeNames.Length; i++)
            {
                Type submenuType = game.GetType().Assembly.GetType(hotTypeNames[i]);
                if (submenuType == null)
                    continue;
                startupLoadingScreen?.SetStatus("Loading main menu...", $"Preparing menu {i + 1}/{hotTypeNames.Length}", 0.975f + (0.01f * i));
                using var phase = EnterPreloadPhase($"menu-hotspot:{submenuType.Name}");
                getSubmenuType.Invoke(submenuStack, new object[] { submenuType });
                await game.ToSignal(game.GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            PatchHelper.Log("Main menu hotspot preload complete: singleplayer/multiplayer submenus instantiated.");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Main menu hotspot preload skipped: {exception.Message}");
        }
    }

    private static string GetResourceDisplayName(string path)
    {
        int index = path.LastIndexOf('/');
        string text = index >= 0 ? path.Substring(index + 1) : path;
        int extensionIndex = text.LastIndexOf('.');
        if (extensionIndex > 0)
            text = text.Substring(0, extensionIndex);
        return text.Replace('_', ' ');
    }

    private static void LogResourceStats(string context)
    {
        try
        {
            ulong staticMemoryUsage = OS.GetStaticMemoryUsage();
            ulong videoMemoryUsage = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed);
            int objectCount = (int)Performance.GetMonitor(Performance.Monitor.ObjectCount);
            int resourceCount = (int)Performance.GetMonitor(Performance.Monitor.ObjectResourceCount);
            int nodeCount = (int)Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
            int cachedAssets = PreloadManager.Cache.GetCacheKeys().Count();
            PatchHelper.Log($"[Startup] Resource stats ({context}): StaticMem={FormatBytes(staticMemoryUsage)}, VRAM={FormatBytes(videoMemoryUsage)}, Objects={objectCount:N0}, Resources={resourceCount:N0}, Nodes={nodeCount:N0}, CachedAssets={cachedAssets:N0}");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Resource stats failed ({context}): {exception.Message}");
        }
    }

    private static void MarkStartupPreloadCompleted(string reason)
    {
        _startup = Startup.Complete;
        if (IsPreloadDebugEnabled())
            PatchHelper.Log($"[PreloadDiag] startup preload completed reason={reason}; subsequent cache misses are post-startup-preload misses.");
    }

    private static int RegisterPostPreloadCacheMiss(string path, string category)
    {
        lock (PostPreloadMissLock)
        {
            _postPreloadMissCount++;
            if (!PostPreloadMissCategoryCounts.ContainsKey(category))
                PostPreloadMissCategoryCounts[category] = 0;
            PostPreloadMissCategoryCounts[category]++;

            bool firstPathLog = PostPreloadMissLoggedPaths.Add(path ?? "<null>");
            if (firstPathLog || _postPreloadMissCount % 25 == 0)
                PatchHelper.Log($"[PreloadDiag] post-preload cache miss summary total={_postPreloadMissCount:N0} categories={FormatPostPreloadMissCategories()} latest={path}");
            return _postPreloadMissCount;
        }
    }

    private static string FormatPostPreloadMissCategories()
    {
        return string.Join(", ", PostPreloadMissCategoryCounts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}:{pair.Value:N0}"));
    }

    private static string CategorizeAssetPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "unknown";
        if (path.Contains("/vfx/", StringComparison.OrdinalIgnoreCase))
            return path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ? "scene/vfx" : "resource/vfx";
        if (path.Contains("/cards/", StringComparison.OrdinalIgnoreCase))
            return PathCategoryByExtension(path, "cards");
        if (path.Contains("/monsters/", StringComparison.OrdinalIgnoreCase))
            return PathCategoryByExtension(path, "monsters");
        if (path.Contains("/rooms/", StringComparison.OrdinalIgnoreCase) || path.Contains("/events/", StringComparison.OrdinalIgnoreCase))
            return PathCategoryByExtension(path, "rooms-events");
        if (path.Contains("/characters/", StringComparison.OrdinalIgnoreCase))
            return PathCategoryByExtension(path, "characters");
        if (path.Contains("/ui/", StringComparison.OrdinalIgnoreCase) || path.Contains("/screens/", StringComparison.OrdinalIgnoreCase))
            return PathCategoryByExtension(path, "ui");
        return PathCategoryByExtension(path, "other");
    }

    private static string PathCategoryByExtension(string path, string prefix)
    {
        if (path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            return $"scene/{prefix}";
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return $"texture/{prefix}";
        if (path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".res", StringComparison.OrdinalIgnoreCase))
            return $"material/{prefix}";
        if (path.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase))
            return $"shader/{prefix}";
        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
            return $"audio/{prefix}";
        return $"resource/{prefix}";
    }

    private static string FormatBytes(ulong bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        int index = 0;
        double value = bytes;
        while (value >= 1024.0 && index < units.Length - 1)
        {
            value /= 1024.0;
            index++;
        }
        return $"{value:0.#}{units[index]}";
    }

    private static Node CreateSceneNode(string typeName)
    {
        var type = typeof(NGame).Assembly.GetType(typeName);
        var method = type?.GetMethod("Create", BindingFlags.Public | BindingFlags.Static);
        return method?.Invoke(null, null) as Node;
    }

    private static void SetCurrentRootScene(NGame game, Node scene)
    {
        var container = game.RootSceneContainer;
        if (container == null || scene is not Control control)
            return;
        container.SetCurrentScene(control);
    }

    private static async Task TryPlayLogoAsync(NGame game, Node logoAnimation)
    {
        try
        {
            var transition = game.Transition;
            var fadeIn = transition?.GetType().GetMethod("FadeIn", new[] { typeof(float), typeof(string), typeof(System.Threading.CancellationToken?) });
            if (fadeIn != null)
                await (Task)fadeIn.Invoke(transition, new object[] { 0.8f, "res://materials/transitions/fade_transition_mat.tres", null });
            var playAnimation = logoAnimation.GetType().GetMethod("PlayAnimation", new[] { typeof(System.Threading.CancellationToken) });
            if (playAnimation != null)
                await (Task)playAnimation.Invoke(logoAnimation, new object[] { System.Threading.CancellationToken.None });
            var fadeOut = transition?.GetType().GetMethod("FadeOut", new[] { typeof(float), typeof(string), typeof(System.Threading.CancellationToken?) });
            if (fadeOut != null)
                await (Task)fadeOut.Invoke(transition, new object[] { 0.8f, "res://materials/transitions/fade_transition_mat.tres", null });
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android logo flow failed; continuing to main menu: {exception.Message}");
        }
    }

    private static Task CallPrivateTask(object target, string methodName)
    {
        var method = target.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(bool) }, null)
            ?? target.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
        if (method == null)
        {
            PatchHelper.Log($"Android startup reflection failed: {target.GetType().Name}.{methodName} not found.");
            return Task.CompletedTask;
        }
        var parameters = method.GetParameters().Length == 1 ? new object[] { false } : null;
        return method.Invoke(target, parameters) as Task ?? Task.CompletedTask;
    }

    private static void TryCheckCommandLineJoin(NGame game)
    {
        try
        {
            var field = typeof(NGame).GetField("_joinCallbackHandler", BindingFlags.NonPublic | BindingFlags.Instance);
            var handler = field?.GetValue(game);
            handler?.GetType().GetMethod("CheckForCommandLineJoin", BindingFlags.Public | BindingFlags.Instance)?.Invoke(handler, null);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Android command-line join check failed: {exception.Message}");
        }
    }

    private static bool IsMasterPreloadEnabled() => PreloadPolicy.Enabled;

    private static bool IsStartupCommonPreloadEnabled() => PreloadPolicy.CommonEnabled;

    private static bool IsStartupMainMenuPreloadEnabled() => PreloadPolicy.MainMenuEnabled;

    private static bool IsMenuHotspotPreloadEnabled() => PreloadPolicy.LegacyEnabled && AndroidSettingsBridge.GetBool("preload_menu_hotspots_enabled", false);

    private static bool IsCombatCodeWarmupEnabled() => PreloadPolicy.CombatCodeEnabled;

    private static bool IsRuntimePreloadEnabled() => PreloadPolicy.RuntimeEnabled;

    private static bool IsPreloadDebugEnabled() => PreloadPolicy.LegacyEnabled && AndroidSettingsBridge.GetBool("preload_debug_enabled", false);

    private static bool IsVfxTreeWarmupEnabled() => PreloadPolicy.LegacyEnabled && AndroidSettingsBridge.GetBool("preload_vfx_tree_warmup_enabled", false);

    private static bool IsVfxWarmupRetainCacheEnabled() => PreloadPolicy.LegacyEnabled && AndroidSettingsBridge.GetBool("preload_vfx_retain_cache_enabled", false);

    private static bool IsProtectWarmCacheEnabled() => PreloadPolicy.ProtectCache;

    private static bool IsGameplayAssetPreloadEnabled() => PreloadPolicy.LegacyEnabled && AndroidSettingsBridge.GetBool("preload_gameplay_assets_enabled", false);

    private static bool IsLearnedWarmListEnabled() => PreloadPolicy.LearningEnabled;

    private static bool IsCombatHitEffectWarmupEnabled() => PreloadPolicy.LegacyEnabled && AndroidSettingsBridge.GetBool("preload_combat_hit_effect_warmup_enabled", false);

    private static int GetVfxTreeWarmupFrames()
    {
        if (!IsVfxTreeWarmupEnabled())
            return 0;
        return Math.Max(1, Math.Min(12, AndroidSettingsBridge.GetInt("preload_vfx_tree_warmup_frames", 3)));
    }

    private static string GetVfxTreeWarmupScope()
    {
        if (!IsVfxTreeWarmupEnabled())
            return "safe";
        var value = AndroidSettingsBridge.GetString("preload_vfx_tree_warmup_scope", "safe").Trim().ToLowerInvariant();
        return value == "all" ? "all" : "safe";
    }

    private static string GetVfxWarmupMode()
    {
        if (!PreloadPolicy.LegacyEnabled)
            return "off";
        var value = AndroidSettingsBridge.GetString("preload_vfx_mode", "off").Trim().ToLowerInvariant();
        return value == "hot" || value == "full" ? value : "off";
    }

    private static string GetShaderWarmupMode()
    {
        if (!PreloadPolicy.LegacyEnabled)
            return "off";
        var value = AndroidSettingsBridge.GetString("preload_shader_mode", "off").Trim().ToLowerInvariant();
        return value == "load_resources" ? value : "off";
    }

    private static bool IsShaderResourcePreloadEnabled() => GetShaderWarmupMode() == "load_resources";

    private static bool ShouldRunCommonMainMenuResourcePreload() => IsStartupCommonPreloadEnabled() || IsStartupMainMenuPreloadEnabled() || IsShaderResourcePreloadEnabled();

    private static bool ShouldUseOriginalCommonMainMenuPreload()
    {
        return IsMasterPreloadEnabled()
            && IsStartupCommonPreloadEnabled()
            && IsStartupMainMenuPreloadEnabled()
            && !IsShaderResourcePreloadEnabled();
    }

    private static bool ShouldRunStartupWarmupScreen() => IsMasterPreloadEnabled() && (IsCombatCodeWarmupEnabled() || GetVfxWarmupMode() != "off");

    private static bool ShouldRunAnyStartupPreload() => ShouldRunCommonMainMenuResourcePreload()
        || ShouldRunStartupWarmupScreen()
        || IsGameplayAssetPreloadEnabled()
        || IsLearnedWarmListEnabled()
        || RenderWarmupPatches.IsEnabled
        || IsMenuHotspotPreloadEnabled();

    private static bool ShouldAllowAssetSetPreload(string name)
    {
        if (!IsMasterPreloadEnabled())
            return false;
        if (string.Equals(name, "Common", StringComparison.Ordinal))
            return ShouldRunCommonMainMenuResourcePreload();
        if (string.Equals(name, "MainMenu", StringComparison.Ordinal))
            return IsStartupMainMenuPreloadEnabled();
        if (string.Equals(name, "MainMenuEssentials", StringComparison.Ordinal) || string.Equals(name, "IntroLogo", StringComparison.Ordinal))
            return true;
        return IsRuntimePreloadEnabled();
    }

    private static void LogPreloadSettings(string context)
    {
        PatchHelper.Log($"[PreloadDiag] PreloadPolicy at {context}: {GetPreloadSettingsSummary()}");
    }

    private static string GetPreloadSettingsSummary()
    {
        return $"policy={PreloadPolicy.Snapshot()} master={IsMasterPreloadEnabled()} startupCommon={IsStartupCommonPreloadEnabled()} startupMain={IsStartupMainMenuPreloadEnabled()} runtime={IsRuntimePreloadEnabled()} menuHotspots={IsMenuHotspotPreloadEnabled()} vfx={GetVfxWarmupMode()} combatCode={IsCombatCodeWarmupEnabled()} combatAnim={GetCombatAnimationWarmupMode()} combatAnimFrames={GetCombatAnimationWarmupFrames()} combatHitEffects={IsCombatHitEffectWarmupEnabled()} shader={GetShaderWarmupMode()} debug={IsPreloadDebugEnabled()} vfxTree={IsVfxTreeWarmupEnabled()} vfxTreeScope={GetVfxTreeWarmupScope()} vfxFrames={GetVfxTreeWarmupFrames()} vfxRetain={IsVfxWarmupRetainCacheEnabled()} protectWarmCache={IsProtectWarmCacheEnabled()} gameplayAssets={IsGameplayAssetPreloadEnabled()} learnedAssets={IsLearnedWarmListEnabled()}";
    }

    private static string GetCombatAnimationWarmupMode()
    {
        if (!PreloadPolicy.LegacyEnabled)
            return "off";
        return AndroidSettingsBridge.GetString("preload_combat_animation_warmup_mode", "off").Trim().ToLowerInvariant();
    }

    private static int GetCombatAnimationWarmupFrames()
    {
        if (!PreloadPolicy.LegacyEnabled)
            return 0;
        return Math.Max(1, Math.Min(12, AndroidSettingsBridge.GetInt("preload_combat_animation_warmup_frames", 1)));
    }

    private static void LogAssetPathSummary(string label, IReadOnlyList<string> paths)
    {
        try
        {
            int scenes = 0;
            int textures = 0;
            int shaders = 0;
            int materials = 0;
            int audio = 0;
            int other = 0;
            foreach (string path in paths)
            {
                if (path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                    scenes++;
                else if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                    textures++;
                else if (path.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase))
                    shaders++;
                else if (path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".res", StringComparison.OrdinalIgnoreCase))
                    materials++;
                else if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                    audio++;
                else
                    other++;
            }
            PatchHelper.Log($"[PreloadDiag] {label}: total={paths.Count:N0} scenes={scenes:N0} textures={textures:N0} shaders={shaders:N0} materials={materials:N0} audio={audio:N0} other={other:N0}");
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"[PreloadDiag] failed to summarize {label}: {exception.Message}");
        }
    }

    private static IDisposable EnterPreloadPhase(string phase)
    {
        return new PreloadPhaseScope(phase);
    }

    private sealed class PreloadPhaseScope : IDisposable
    {
        private readonly string _previous;

        public PreloadPhaseScope(string phase)
        {
            _previous = _preloadPhase;
            _preloadPhase = phase ?? "unknown";
            if (IsPreloadDebugEnabled())
                PatchHelper.Log($"[PreloadDiag] phase enter: {_preloadPhase}");
        }

        public void Dispose()
        {
            if (IsPreloadDebugEnabled())
                PatchHelper.Log($"[PreloadDiag] phase leave: {_preloadPhase}");
            _preloadPhase = _previous;
        }
    }

    private static IEnumerable<string> GetShaderWarmupPaths()
    {
        return new[]
        {
            "res://shaders/hsv.gdshader",
            "res://shaders/dark_blur.gdshader",
            "res://shaders/radial_blur.gdshader",
            "res://shaders/doom_overlay.gdshader",
            "res://shaders/vfx/distortion/vfx_screen_distortion_outward_shader.gdshader",
            "res://shaders/vfx/scream/vfx_scream_distortion_polar_shader.gdshader",
            "res://shaders/vfx/vfx_water_reflection_post.gdshader",
            "res://shaders/vfx/the_insatiable_sand_fall_2.gdshader",
            "res://shaders/blur/canvas_group_mask_blur.gdshader",
            "res://shaders/blur/Blur.gdshader",
            "res://shaders/overlay_blend.gdshader",
            "res://shaders/vfx/vfx_water_reflection.gdshader",
            "res://shaders/vfx/common/vfx_flipbook_shader.gdshader",
            "res://shaders/vfx/common/vfx_row_flipbook_shader.gdshader",
            "res://shaders/vfx/common/vfx_screen_chromatic_aberration_shader.gdshader",
            "res://shaders/scry_reveal.gdshader",
            "res://scenes/rest_site/rest_site_light_shader.gdshader",
            "res://scenes/backgrounds/vantom_boss/oil.gdshader",
            "res://shaders/mobile_compat/dark_blur_compat.gdshader",
            "res://shaders/mobile_compat/radial_blur_compat.gdshader",
            "res://shaders/mobile_compat/doom_overlay_compat.gdshader",
            "res://shaders/mobile_compat/screen_distortion_compat.gdshader",
            "res://shaders/mobile_compat/scream_distortion_compat.gdshader",
            "res://shaders/mobile_compat/water_reflection_post_compat.gdshader",
            "res://shaders/mobile_compat/sand_fall_post_compat.gdshader",
            "res://shaders/mobile_compat/card_portrait_blur_compat.gdshader",
            "res://shaders/mobile_compat/card_canvas_group_blur_compat.gdshader",
            "res://shaders/mobile_compat/overlay_blend_compat.gdshader",
            "res://shaders/mobile_compat/water_reflection_compat.gdshader",
            "res://shaders/mobile_compat/flipbook_compat.gdshader",
            "res://shaders/mobile_compat/row_flipbook_compat.gdshader",
            "res://shaders/mobile_compat/screen_chromatic_aberration_compat.gdshader",
            "res://shaders/mobile_compat/hsv_compat.gdshader",
            "res://shaders/mobile_compat/scry_reveal_compat.gdshader",
            "res://shaders/mobile_compat/rest_site_light_compat.gdshader",
            "res://shaders/mobile_compat/oil_compat.gdshader",
            "res://shaders/mobile_compat/stepped_fire_flat_compat.gdshader",
            "res://shaders/mobile_compat/stepped_fire_add_compat.gdshader",
            "res://shaders/mobile_compat/stepped_fire_dark_compat.gdshader",
            "res://shaders/mobile_compat/blood_wall_compat.gdshader",
            "res://shaders/mobile_compat/molten_fist_compat.gdshader",
            "res://shaders/mobile_compat/aeonglass_ray_compat.gdshader",
            "res://shaders/mobile_compat/slash_compat.gdshader",
            "res://shaders/mobile_compat/fire_shader_1_compat.gdshader",
            "res://shaders/mobile_compat/2d_sphere_compat.gdshader",
        };
    }

    private static NGame FindGameNode(Node owner)
    {
        if (owner is NGame direct)
            return direct;
        var current = owner;
        while (current != null)
        {
            if (current is NGame game)
                return game;
            current = current.GetParent();
        }
        return NGame.Instance;
    }

}
