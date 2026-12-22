using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using STS2Mobile.Android;
using File = System.IO.File;

namespace STS2Mobile.Patches;

// The Android GLES template runs the game on the context-owning GL thread. Only
// the matching custom engine can report a linked program and its actual cache key.
internal sealed class GlesProgramWarmup
{
    private enum Kind { Material, Shader, ParticleCopy, DefaultCanvas, NativeParticle, CanvasGroup, ClipChildren }
    // The low four bits are independent canvas draw uses, not shader masks.
    private const int NativeParticle = 16;
    private static GodotObject _engine;
    private static StringName _inputs;
    private static StringName _prepare;
    private static StringName _stats;
    private static bool _maleoon;
    private readonly Dictionary<ulong, int> _visited = new();
    private readonly HashSet<string> _files = new(StringComparer.Ordinal);
    private readonly List<CanvasItemMaterial> _canvas = new();
    private int _failed;

    internal static void Install(Harmony harmony)
    {
        var load = AccessTools.DeclaredMethod(typeof(PreloadManager), "LoadAssetSets", new[] { typeof(string), typeof(IEnumerable<string>[]) });
        if (load?.ReturnType == typeof(Task<AssetLoadingSession>))
            harmony.Patch(load, postfix: new HarmonyMethod(typeof(GlesProgramWarmup), nameof(AfterLoad)));
    }

    // Wrap only the original materialized Run, Act and Room sets. The game still
    // owns the session, including errors, cancellation, eviction and GC. Common
    // is deliberately fire-and-forget and must never acquire this extra wait.
    private static void AfterLoad(string __0, IEnumerable<string>[] __1, ref Task<AssetLoadingSession> __result)
    {
        if (_engine == null || __1.Length is < 2 or > 4 || ReferenceEquals(__1[1], AssetSets.MainMenuSet)
            || !PreloadManager.Enabled || !PreloadPolicy.RuntimeEnabled) return;
        __result = PrepareLoadedAsync(__result, __0, __1[^1], __1.Length == 2 && ReferenceEquals(__1[0], AssetSets.CommonAssets));
    }

    private static async Task<AssetLoadingSession> PrepareLoadedAsync(Task<AssetLoadingSession> loading, string phase, IEnumerable<string> paths, bool enteringRun)
    {
        var session = await loading;
        await session.WaitForCompletion();
        try
        {
            var pass = new GlesProgramWarmup();
            var inputs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
                if (IsInput(path) && ResourceLoader.HasCached(path)) inputs.Add(path);
            // Bind live common emitters along with the run set, not every
            // resident VFX scene. Other sets are bound as the game needs them.
            if (enteringRun)
                foreach (string path in AssetSets.CommonAssets)
                    if (path.StartsWith("res://scenes/vfx/", StringComparison.Ordinal) && IsInput(path)
                        && ResourceLoader.HasCached(path)) inputs.Add(path);
            if (inputs.Count != 0) await pass.RunAsync(phase, inputs, null, false);
        }
        catch (Exception error)
        {
            PatchHelper.Log($"GLES incremental preparation skipped ({phase}): {error.Message}");
        }
        return session;
    }

    internal static async Task StartupAsync(AndroidStartupLoadingScreen screen, Func<string> contentContext)
    {
        if (RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility" || !PreloadPolicy.GlesEnabled) return;
        try
        {
            var engine = Engine.GetSingleton("Engine");
            using var key = new StringName("_sts2_gles_cache_key");
            if (engine == null || !engine.HasMethod(key)) return;
            using var native = engine.Call(key);
            string gpu = native.AsString();
            if (string.IsNullOrEmpty(gpu))
            {
                PatchHelper.Log("GLES program cache unavailable or disabled; skipping precompile.");
                return;
            }
            _inputs = "_sts2_gles_inputs_2d_v2";
            _prepare = "_sts2_gles_prepare_2d";
            if (!engine.HasMethod(_inputs) || !engine.HasMethod(_prepare)) return;
            _engine = engine;
            _stats = "_sts2_gles_stats";
            _maleoon = RenderingServer.GetVideoAdapterName().Contains("Maleoon", StringComparison.OrdinalIgnoreCase);
            ulong start = Time.GetTicksMsec();
            string root = Path.Combine(AppPaths.DataDir, "shader_cache");
            string fingerprint = Fingerprint(gpu, contentContext);
            if (fingerprint != null && await Task.Run(() => GlesWarmupRecord.Matches(root, fingerprint)))
            {
                PatchHelper.Log($"GLES precompile cache hit: skipped all startup scenes, elapsed_ms={Time.GetTicksMsec() - start} {Stats()}");
                return;
            }
            screen?.SetStatus("Preparing shaders...", "Scanning scenes, materials and shaders", 0f);
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string path in AssetSets.CommonAssets)
                if (IsInput(path)) paths.Add(path);
            RenderWarmupPatches.CollectResources("res://scenes", paths, scenesOnly: false);
            RenderWarmupPatches.CollectResources("res://materials", paths, scenesOnly: false);
            RenderWarmupPatches.CollectResources("res://shaders", paths, scenesOnly: false);
            var pass = new GlesProgramWarmup();
            await pass.RunAsync("startup", paths, screen, true);
            bool recorded = pass._failed == 0 && fingerprint != null &&
                await Task.Run(() => GlesWarmupRecord.Publish(root, fingerprint, pass._files));
            PatchHelper.Log($"GLES precompile done: persisted={recorded} elapsed_ms={Time.GetTicksMsec() - start} {Stats()}");
        }
        catch (Exception error)
        {
            PatchHelper.Log($"GLES program preparation incomplete: {error}");
        }
        finally
        {
            StartupMemory.ReleaseAllocatorSlack();
        }
    }

    private static string Fingerprint(string gpu, Func<string> contentContext)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppPaths.GameDir, ".payload_manifest.json")));
            var game = doc.RootElement.GetProperty("game");
            string version = game.GetProperty("release_info").GetProperty("version").GetString();
            string dll = game.GetProperty("sts2_dll_sha256").GetString();
            string pck = game.GetProperty("pck_sha256_after_patch").GetString();
            if (string.IsNullOrWhiteSpace(version) || dll?.Length != 64 || pck?.Length != 64) return null;
            return $"{gpu}:{version}:{dll}:{pck}:{contentContext()}:{AndroidSettingsBridge.GetBool("shader_compatibility_mode", false)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            PatchHelper.Log($"GLES cache identity unavailable: {error.Message}");
            return null;
        }
    }

    internal static bool IsInput(string path) => path != null && path.StartsWith("res://", StringComparison.Ordinal)
        && !path.StartsWith("res://mods/", StringComparison.Ordinal) && !path.StartsWith("res://user/", StringComparison.Ordinal)
        && !path.StartsWith("res://scenes/debug/", StringComparison.OrdinalIgnoreCase)
        && (path.EndsWith(".tscn", StringComparison.Ordinal) || path.EndsWith(".scn", StringComparison.Ordinal)
            || path.EndsWith(".tres", StringComparison.Ordinal) || path.EndsWith(".res", StringComparison.Ordinal)
            || path.EndsWith(".gdshader", StringComparison.Ordinal));

    private static string Stats()
    {
        using var result = _engine.Call(_stats);
        return result.AsString();
    }

    internal static Task PrepareExtraAsync(IReadOnlyCollection<string> paths, ulong limit, Func<bool> active) =>
        _engine == null ? Task.CompletedTask : new GlesProgramWarmup().RunAsync("targeted", paths, null, false, limit, active);

    private async Task RunAsync(string phase, IReadOnlyCollection<string> paths, AndroidStartupLoadingScreen screen, bool startup,
        ulong limit = ulong.MaxValue, Func<bool> active = null)
    {
        bool Expired() => active != null && (Time.GetTicksUsec() >= limit || !active());
        ulong started = Time.GetTicksMsec();
        PatchHelper.Log($"GLES prepare begin: phase={phase} inputs={paths.Count} {Stats()}");
        var tree = (SceneTree)Engine.GetMainLoop();
        if (startup)
        {
            Prepare(default, Kind.ParticleCopy, "particle copy");
            Prepare(default, Kind.DefaultCanvas, "default canvas");
            Prepare(default, Kind.CanvasGroup, "canvas group");
            Prepare(default, Kind.ClipChildren, "child clipping");
        }
        // Only the covered loading screen gets a longer time slice. An
        // individual driver link is synchronous and may still overrun it.
        ulong slice = startup && screen != null ? 40_000UL : 5_000UL;
        ulong deadline = Time.GetTicksUsec() + slice;
        // Only deduplicate the disk pass. Maleoon's scene-specific energy
        // override must see both uses even if the source material keys match.
        using var keys = startup && !_maleoon ? new Godot.Collections.Dictionary() : null;
        using Variant seen = keys == null ? default : keys;
        int done = 0;
        Godot.Collections.Array pending = null;
        try
        {
            foreach (string path in paths)
            {
                if (Expired()) return;
                using var source = Inputs(path);
                if (source.VariantType == Variant.Type.Nil)
                {
                    if (startup) Miss(path);
                    if (Time.GetTicksUsec() >= deadline) await Yield();
                    continue;
                }
                using var materials = source.AsGodotArray();
                if (startup && materials.Count != 0) (pending ??= new()).Add(source);
                for (int i = 0; i < materials.Count; i += 2)
                {
                    if (Expired()) return;
                    using var mode = materials[i];
                    using var value = materials[i + 1];
                    int uses = mode.AsInt32();
                    if (uses == NativeParticle && !_maleoon)
                        Prepare(value, Kind.NativeParticle, path);
                    else if (value.AsGodotObject() is Resource resource)
                        Visit(resource, uses);
                    if (Time.GetTicksUsec() >= deadline) await Yield();
                }
                done++;
                if (Time.GetTicksUsec() >= deadline) await Yield();
            }
        }
        finally
        {
            ReleaseAfterUpdates();
        }
        if (_canvas.Count != 0 && !Expired())
        {
            // ResourceLoader defers CanvasItemMaterial._update_shader on the
            // message queue, not its dirty list. ProcessFrame precedes flush.
            await Yield();
            if (Expired()) return;
            await Yield();
            foreach (var material in _canvas)
            {
                if (Expired()) return;
                Prepare(material.GetRid(), Kind.Material, material.ResourcePath, _visited[material.GetInstanceId()]);
                if (Time.GetTicksUsec() >= deadline) await Yield();
            }
            _canvas.Clear();
        }
        PatchHelper.Log($"GLES prepare end: phase={phase} inputs={done} files={_files.Count} failed_targets={_failed} elapsed_ms={Time.GetTicksMsec() - started} {Stats()}");

        // Noise/gradient updates queued by loading use non-owning object IDs.
        // Retain the native material arrays until those callbacks have run, not
        // just until ProcessFrame (which precedes the queue flush). Never flush
        // the game's queue here or let a Mono finalizer race an in-flight upload.
        void ReleaseAfterUpdates()
        {
            if (pending == null) return;
            Callable.From(pending.Dispose).CallDeferred();
            pending = null;
        }

        Variant Inputs(string path)
        {
            using var trace = FrameTrace.Measure("gles.inputs", path);
            return _engine.Call(_inputs, path, startup, seen);
        }

        async Task Yield()
        {
            ReleaseAfterUpdates();
            screen?.SetStatus("Preparing shaders...", $"Resources {done}/{paths.Count} · {_files.Count} cache files", 0.55f * done / paths.Count);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            deadline = Time.GetTicksUsec() + slice;
        }
    }

    private void Visit(Resource resource, int uses)
    {
        ulong id = resource.GetInstanceId();
        _visited.TryGetValue(id, out int previous);
        if ((uses & ~previous) == 0) return;
        _visited[id] = previous | uses;
        using var script = resource.GetScript();
        if (script.VariantType != Variant.Type.Nil) return;
        switch (resource)
        {
            case ParticleProcessMaterial particles:
                // Match GPUParticles2D's default 3D -> 2D normalization, but
                // never change a shared process material or its subresources.
                bool normalize = !particles.ParticleFlagDisableZ && particles.Gravity == new Vector3(0, -9.8f, 0);
                bool reduce = _maleoon && particles.TurbulenceEnabled && ShaderCompatibilityPatches.IsEnergyWarmupMaterial(particles);
                if (normalize || reduce)
                {
                    using var copy = (ParticleProcessMaterial)particles.Duplicate();
                    if (normalize)
                    {
                        copy.ParticleFlagDisableZ = true;
                        copy.Gravity = new Vector3(0, 98, 0);
                    }
                    if (reduce) copy.TurbulenceEnabled = false;
                    Prepare(copy.GetRid(), Kind.Material, particles.ResourcePath);
                }
                else Prepare(particles.GetRid(), Kind.Material, particles.ResourcePath);
                break;
            case CanvasItemMaterial material:
                if (previous == 0) _canvas.Add(material);
                break;
            case ShaderMaterial material when material.Shader != null:
                var shader = FloorParticlePatches.WarmupShader(material);
                if (shader == null) return;
                Visit(shader, uses);
                var replacement = ShaderCompatibilityPatches.ResolveWarmupMaterial(material);
                if (replacement != material)
                {
                    using (replacement) Visit(((ShaderMaterial)replacement).Shader, uses);
                }
                break;
            case Shader standalone:
                // Spatial shaders are outside this GLES2D precompile contract.
                // In particular, the stock floor shader is intentionally replaced
                // on its checked particle materials and must never be submitted
                // in its original sampler-heavy form.
                if (standalone.GetMode() is not Shader.Mode.CanvasItem and not Shader.Mode.Particles)
                    break;
                if (standalone.ResourcePath == "res://shaders/vfx/particles_floor_collision.gdshader")
                    break;
                Prepare(standalone.GetRid(), Kind.Shader, standalone.ResourcePath, uses);
                break;
        }
    }

    private void Prepare(Variant input, Kind kind, string path, int uses = 0)
    {
        using var trace = FrameTrace.Measure("gles.prepare", path);
        using var result = _engine.Call(_prepare, input, (int)kind, uses);
        string file = result.AsString();
        if (string.IsNullOrEmpty(file)) Miss(path);
        else _files.Add(file);
    }

    private void Miss(string path)
    {
        if (++_failed <= 8) PatchHelper.Log($"GLES program not persisted: {path}");
    }
}
