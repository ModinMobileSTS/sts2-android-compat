using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace STS2Mobile.Patches;

// The normal set subtraction and loading session always run first. Only the
// additional run set survives the next eviction; a room's extras do not.
internal static class TransitionWarmup
{
    private static readonly HashSet<string> Shared = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Missing = new(StringComparer.Ordinal);
    private static readonly HashSet<Type> Previewed = new();
    private static HashSet<string> _visuals;
    private static CombatRoom _combat;
    private static ulong _visualBudget;
    private static bool _firstCombat;
    private static int _generation;
    private static bool _installed;
    private static AccessTools.FieldRef<AssetCache, HashSet<string>> _failed;

    internal static void Install(Harmony harmony)
    {
        if (!PreloadPolicy.Optimized || !PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly) || OS.GetName() != "Android") return;
        var preload = typeof(PreloadManager);
        var run = AccessTools.DeclaredMethod(preload, "LoadRunAssets");
        var room = AccessTools.DeclaredMethod(preload, "LoadRoomAssets", [typeof(string), typeof(IEnumerable<string>)]);
        if (room?.ReturnType != typeof(Task) || run?.ReturnType != typeof(Task) ||
            AccessTools.DeclaredField(typeof(AssetCache), "_failedAssets")?.FieldType != typeof(HashSet<string>)) return;
        if (Harmony.GetPatchInfo(room) is { } patches)
            foreach (var owner in patches.Owners) if (owner != harmony.Id) return;
        _failed = AccessTools.FieldRefAccess<AssetCache, HashSet<string>>("_failedAssets");
        harmony.Patch(run, prefix: new HarmonyMethod(typeof(TransitionWarmup), nameof(BeginRun)));
        harmony.Patch(room, postfix: new HarmonyMethod(typeof(TransitionWarmup), nameof(AfterRoomLoad)));
        _installed = true;
        // RunManager awaits this task before resuming actions, publishing
        // RoomEntered and starting the reveal. Never intercept the fade itself.
        var enter = AccessTools.DeclaredMethod(typeof(AbstractRoom), nameof(AbstractRoom.Enter), [typeof(IRunState), typeof(bool)]);
        if (enter is { IsStatic: false, IsVirtual: false } && enter.ReturnType == typeof(Task) &&
            Harmony.GetPatchInfo(enter)?.Owners.Count is not > 0)
            harmony.Patch(enter, prefix: new HarmonyMethod(typeof(TransitionWarmup), nameof(BeforeEnter)),
                postfix: new HarmonyMethod(typeof(TransitionWarmup), nameof(AfterEnter)));
        if (AccessTools.DeclaredMethod(preload, "LoadAssets", [typeof(IEnumerable<string>), typeof(string)]) is { } load)
            harmony.Patch(load, prefix: new HarmonyMethod(typeof(TransitionWarmup), nameof(MenuRequests)));
        var screen = preload.Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen");
        if (screen != null && AccessTools.DeclaredMethod(screen, "_Ready", Type.EmptyTypes) is { } ready)
            harmony.Patch(ready, postfix: new HarmonyMethod(typeof(TransitionWarmup), nameof(GameOverReady)));
    }

    internal static bool Retain(string path) => Shared.Contains(path);

    internal static void Reset()
    {
        _generation++;
        _combat = null;
        _visuals = null;
        Shared.Clear();
        Missing.Clear();
        Previewed.Clear();
        GlesProgramWarmup.Reset();
    }

    private static void BeginRun()
    {
        Reset();
        _firstCombat = true;
    }

    internal static bool SinglePlayer() => RunManager.Instance.NetService?.Type == NetGameType.Singleplayer &&
        !RunManager.Instance.IsCleaningUp && OS.GetThreadCallerId() == OS.GetMainThreadId();

    private static bool Covered() => NGame.Instance?.Transition is { InTransition: true, MouseFilter: Control.MouseFilterEnum.Stop } fade &&
        fade.IsVisibleInTree();

    private static bool Opaque() => NGame.Instance?.Transition is { } fade && RunEntryCollection.Opaque(fade, fade.InTransition);

    private static void BeforeEnter(AbstractRoom __instance, IRunState __0, bool __1, out RunEntryCollection.RoomEntry? __state)
    {
        __state = null;
        if (!RunEntryCollection.CanCollectScene || __1 || __instance is MapRoom || __instance.GetType().Assembly != typeof(AbstractRoom).Assembly ||
            !SinglePlayer() || !PreloadManager.Enabled || RunManager.Instance.IsAbandoned ||
            __0?.CurrentRoom != __instance || !Opaque()) return;
        // Exactly one eligible LoadRoomAssets postfix must belong to this entry.
        __state = new RunEntryCollection.RoomEntry(_generation + 1);
    }

    private static void AfterEnter(AbstractRoom __instance, IRunState __0, ref Task __result,
        RunEntryCollection.RoomEntry? __state)
    {
        if (__state is { } entry && !__result.IsCanceled && !__result.IsFaulted)
            __result = FinishEntryAsync(__result, __0, __instance, entry);
    }

    private static async Task FinishEntryAsync(Task entering, IRunState state, AbstractRoom room, RunEntryCollection.RoomEntry entry)
    {
        // Includes the original scene's Ready stack, game hooks and any preview.
        // Keep the early pressure guard; only reconsider rooms it did not collect.
        await entering;
        await entry.CollectIfDue(() => entry.Generation == _generation && SinglePlayer() &&
            !RunManager.Instance.IsAbandoned && RunManager.Instance.DebugOnlyGetState() == state &&
            state.CurrentRoom == room && Opaque());
    }

    internal static Task PrepareRunAsync()
    {
        if (!_installed || !PreloadManager.Enabled || !SinglePlayer() || !Covered() ||
            RunManager.Instance.DebugOnlyGetState() is not { } state) return Task.CompletedTask;
        return PrepareAsync(state, null, _generation, 350_000);
    }

    private static void AfterRoomLoad(ref Task __result)
    {
        if (!_installed || !PreloadManager.Enabled || __result.IsCanceled || __result.IsFaulted || !SinglePlayer()) return;
        var state = RunManager.Instance.DebugOnlyGetState();
        var room = state?.CurrentRoom;
        if (room != null) FrameTrace.Context("room.loading", room.GetType().Name);
        if (room == null) return;
        try
        {
            if (room is CombatRoom { IsPreFinished: true } or CombatRoom { ParentEventId: not null }) return;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Room warmup unavailable: {error.Message}");
            return;
        }
        _combat = null;
        _visuals = null;
        __result = FinishRoomAsync(__result, state, room, ++_generation);
    }

    private static async Task FinishRoomAsync(Task loading, IRunState state, AbstractRoom room, int generation)
    {
        // Never recover a failed/cancelled stock load as a successful warmup.
        await loading;
        if (generation != _generation || state.CurrentRoom != room || !SinglePlayer() || !Covered()) return;
        ulong budget = room is not CombatRoom ? 60_000UL : _firstCombat ? 320_000UL : 120_000UL;
        if (room is CombatRoom && !_firstCombat)
        {
            try { if (room.RoomType is RoomType.Elite or RoomType.Boss) budget = 240_000; }
            catch (Exception error) { PatchHelper.Log($"Using ordinary combat budget: {error.Message}"); }
        }
        RunEntryCollection.TrimCoveredRoom(NGame.Instance.Transition);
        bool firstCombat = room is CombatRoom && _firstCombat;
        if (firstCombat) _firstCombat = false;
        await PrepareAsync(state, room, generation, budget, firstCombat);
    }

    private static async Task PrepareAsync(IRunState state, AbstractRoom room, int generation, ulong budget, bool firstCombat = false)
    {
        bool Current() => generation == _generation && SinglePlayer() && !RunManager.Instance.IsAbandoned &&
            RunManager.Instance.DebugOnlyGetState() == state && (room == null || state.CurrentRoom == room);
        bool Active() => Current() && Covered();
        ulong start = Time.GetTicksUsec();
        string stage = room?.GetType().Name ?? "run";
        var combat = room as CombatRoom;
        if (combat != null) stage = combat.Encounter.GetType().Name;
        FrameTrace.Context("preparing", stage);
        try
        {
            bool visual = combat != null && PreloadPolicy.VfxEnabled;
            // Reserve some of the extra transition time for the first draw.
            ulong deadline = start + (visual ? budget * 2 / 3 : budget);
            RoomAssetPlan plan;
            using (FrameTrace.Measure("warmup.plan", stage))
                plan = RoomAssetPlan.Collect(state, room, () => Time.GetTicksUsec() >= deadline);
            var inputs = GlesProgramWarmup.Available ? new HashSet<string>(StringComparer.Ordinal) : null;
            var visuals = visual ? new HashSet<string>(StringComparer.Ordinal) : null;
            var cache = PreloadManager.Cache;
            var failed = _failed(cache);
            // A hit in AssetCache isn't a hit in the live GLES program table.
            // Prioritize already-loaded combatants and orb subscenes, which can
            // have been satisfied by a different set, before other optional I/O.
            if (combat != null && inputs != null)
            {
                ulong limit = Math.Min(start + 35_000, deadline);
                AddCached(plan.Local);
                AddCached(plan.Shared);
                if (inputs.Count != 0 && Time.GetTicksUsec() < limit && Active())
                    await GlesProgramWarmup.PrepareExtraAsync(inputs, limit, Active);
                inputs.Clear();

                void AddCached(HashSet<string> paths)
                {
                    foreach (string path in paths)
                    {
                        if (Time.GetTicksUsec() >= limit) break;
                        if ((!WarmAssetPolicy.StockRoot(path) || path.StartsWith("res://scenes/creature_visuals/", StringComparison.Ordinal) ||
                            path.StartsWith("res://scenes/orbs/orb_visuals/", StringComparison.Ordinal)) &&
                            Allowed(path) && WarmAssetPolicy.ProgramExtension(path) && cache.ContainsKey(path))
                        {
                            inputs.Add(path);
                            if (visuals != null && RoomVisualWarmup.IsVisualPath(path)) visuals.Add(path);
                        }
                    }
                }
            }
#if STS2_TARGET_1130 || STS2_TARGET_1110
            if (firstCombat && Time.GetTicksUsec() < deadline && Active())
                await HandBatchPatches.WarmAsync(Math.Min(Time.GetTicksUsec() + 85_000, deadline), Active);
#endif
            if (!Current()) throw new OperationCanceledException("Room changed while preparing combat nodes.");
            if (!Covered()) return;
            int loaded = 0, skipped = 0;
            var slice = new WarmupSlice(Time.GetTicksUsec(), deadline);
            foreach (var candidates in new[] { plan.Local, plan.Shared })
            {
                foreach (string path in candidates)
                {
                    if (Time.GetTicksUsec() >= deadline) break;
                    if (Missing.Contains(path) || !Allowed(path) || failed.Contains(path)) continue;
                    if (!Shared.Contains(path) && !cache.ContainsKey(path))
                    {
                        if (slice.NeedsFrame(Time.GetTicksUsec()))
                        {
                            if (Time.GetTicksUsec() >= deadline) break;
                            await RunEntryCollection.WaitForDraw();
                            if (!Current()) throw new OperationCanceledException("Room changed while preparing assets.");
                            if (!Covered()) return;
                            slice.Restart(Time.GetTicksUsec());
                        }
                        if (Time.GetTicksUsec() >= deadline) break;
                        // After yielding, another owner may have satisfied the request.
                        if (!cache.ContainsKey(path))
                        {
                            if (!slice.Take(Time.GetTicksUsec())) break;
                            using var trace = FrameTrace.Measure("warmup.load", path);
                            if (!ResourceLoader.Exists(path))
                            {
                                Missing.Add(path);
                                skipped++;
                                continue;
                            }
                            if (Time.GetTicksUsec() >= deadline) break;
                            var resource = ResourceLoader.Load<Resource>(path, null, ResourceLoader.CacheMode.Reuse);
                            if (resource == null) { skipped++; continue; }
                            cache.SetAsset(path, resource);
                            loaded++;
                        }
                    }
                    // A cached item need not have belonged to the last LoadAssetSets.
                    // The GLES pass de-duplicates on actual native resource identity.
                    if (inputs != null && WarmAssetPolicy.ProgramExtension(path)) inputs.Add(path);
                    if (visuals != null && RoomVisualWarmup.IsVisualPath(path)) visuals.Add(path);
                    if (candidates == plan.Shared || plan.Shared.Contains(path)) Shared.Add(path);
                }
            }
            // Even a saturated asset slice can yield a useful partial snapshot.
            // Overlap its compilation with orb, GLES and preview preparation.
            if (PreloadPolicy.CombatCodeEnabled && Active()) FirstRunCodeWarmup.Prioritize(plan.Types);
#if STS2_TARGET_1130 || STS2_TARGET_1110
            if (room is EventRoom or MerchantRoom && Time.GetTicksUsec() < deadline && Active() && Opaque())
                await RewardDisplayWarmup.PrepareDeckAsync(deadline, () => Active() && Opaque());
#endif
            if (visual && Time.GetTicksUsec() < deadline && Active())
                await OrbReusePatches.WarmAsync(combat, plan.Types, Math.Min(Time.GetTicksUsec() + 45_000, deadline), Active);
            if (inputs is { Count: > 0 } && Active() && Time.GetTicksUsec() < deadline)
                await GlesProgramWarmup.PrepareExtraAsync(inputs, deadline, Active);
            ulong elapsed = Time.GetTicksUsec() - start;
            if (visual && elapsed < budget && Active() && (loaded != 0 || !Previewed.Contains(combat.Encounter.GetType())))
            {
                // Keep paths only, never the scene or the live creature nodes.
                _visuals = visuals;
                _combat = combat;
                _visualBudget = budget - elapsed;
            }
            PatchHelper.Log($"Transition warmup: stage={stage} loaded={loaded} skipped={skipped} shared={Shared.Count} elapsed_us={elapsed} budget_us={budget} cutoff={elapsed >= deadline - start}");
            if (combat != null && PreloadPolicy.CombatCodeEnabled)
                await FirstRunCodeWarmup.FinishCoveredAsync(stage, firstCombat ? 600 : 120, () => Current() && Opaque());
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            PatchHelper.Log($"Transition warmup skipped ({stage}): {error.Message}");
        }
        finally
        {
            if (generation == _generation) FrameTrace.Context(room == null ? "run" : "room", stage);
        }
        if (!Current()) throw new OperationCanceledException("Run changed during transition warmup.");
    }

    private static bool Allowed(string path) => LifecycleAndPerformancePatches.IsLoadableWarmPath(path) &&
        (PreloadPolicy.VfxEnabled || !path.Contains("/vfx/", StringComparison.OrdinalIgnoreCase));

    internal static async Task DrawAsync(NCombatRoom scene, IRunState state, CombatRoom room)
    {
        if (_combat != room || _visuals == null) return;
        var paths = _visuals;
        _combat = null;
        _visuals = null;
        int generation = _generation;
        bool Current() => generation == _generation && state.CurrentRoom == room && SinglePlayer() &&
            !RunManager.Instance.IsAbandoned && GodotObject.IsInstanceValid(scene) && !scene.IsQueuedForDeletion() &&
            scene.IsInsideTree() && NCombatRoom.Instance == scene;
        if (!Current() || !Covered()) return;
        ulong start = Time.GetTicksUsec();
        try
        {
            FrameTrace.Context("combat.preview", room.Encounter.GetType().Name);
            await RoomVisualWarmup.RunAsync(scene, paths, () => Current() && Covered(), start + _visualBudget);
            if (Current() && Covered() && Time.GetTicksUsec() - start < _visualBudget)
                Previewed.Add(room.Encounter.GetType());
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            PatchHelper.Log($"Transition preview skipped: {error.Message}");
        }
        if (!Current()) throw new OperationCanceledException("Combat changed during transition preview.");
        PatchHelper.Log($"Transition preview: elapsed_us={Time.GetTicksUsec() - start} budget_us={_visualBudget}");
    }

    private static void GameOverReady(Node __instance)
    {
        if (!PreloadManager.Enabled || !SinglePlayer()) return;
        int generation = ++_generation;
        _ = PrepareMenuAsync(__instance, generation);
    }

    // Only narrow the optional return queue. Preserve the game's atlas setup,
    // missed-cache eviction, set subtraction and the normal loading session.
    private static void MenuRequests(ref IEnumerable<string> __0, string __1)
    {
        if (__1 != "Common" || !SinglePlayer() || RunManager.Instance.DebugOnlyGetState() == null) return;
        __0 = System.Linq.Enumerable.Where(__0, path => !AssetSets.MainMenuSet.Contains(path) ||
            AssetSets.CommonAssets.Contains(path) || AssetSets.MainMenuEssentials.Contains(path) || WarmAssetPolicy.MenuShell(path));
    }

    private static IEnumerable<string> MenuCandidates()
    {
        // In the PC scene main_menu owns its backdrop and the backdrop owns
        // all three skeletons. Do not load or pin a second copy of that graph.
        const string background = "res://scenes/backgrounds/main_menu_bg.tscn";
        if (!ResourceLoader.HasCached(background)) yield return background;
        foreach (string path in AssetSets.MainMenuEssentials) yield return path;
        foreach (string path in AssetSets.MainMenuSet)
            if (!AssetSets.MainMenuEssentials.Contains(path) && !WarmAssetPolicy.MenuShell(path)) yield return path;
    }

    // At most one accepted Godot request in flight. No ownership transfer to
    // AssetCache after the user has left the results screen.
    private static async Task PrepareMenuAsync(Node owner, int generation)
    {
        bool Active() => generation == _generation && GodotObject.IsInstanceValid(owner) &&
            owner.IsInsideTree() && !owner.IsQueuedForDeletion() && SinglePlayer();
        try
        {
            await RunEntryCollection.WaitForDraw();
            var cache = PreloadManager.Cache;
            int loaded = 0;
            var slice = new WarmupSlice(Time.GetTicksUsec(), ulong.MaxValue);
            foreach (var path in MenuCandidates())
            {
                if (slice.NeedsFrame(Time.GetTicksUsec()))
                {
                    await RunEntryCollection.WaitForDraw();
                    slice.Restart(Time.GetTicksUsec());
                }
                if (!Active()) return;
                slice.Take(Time.GetTicksUsec());
                if (cache.ContainsKey(path) || !Allowed(path) || _failed(cache).Contains(path) || !ResourceLoader.Exists(path)) continue;
                using (FrameTrace.Measure("menu.request", path))
                    if (ResourceLoader.LoadThreadedRequest(path) != Error.Ok) continue;
                // Pair every accepted request with a get, even on a scene change.
                do { await RunEntryCollection.WaitForDraw(); }
                while (ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.InProgress);
                slice.Restart(Time.GetTicksUsec());
                slice.Take(Time.GetTicksUsec());
                Resource resource;
                using (FrameTrace.Measure("menu.collect", path)) resource = ResourceLoader.LoadThreadedGet(path);
                if (!Active()) return;
                if (resource == null || cache.ContainsKey(path)) continue;
                cache.SetAsset(path, resource);
                loaded++;
            }
            PatchHelper.Log($"Game over menu preparation: loaded={loaded}");
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Game over menu preparation skipped: {error.Message}");
        }
    }
}
