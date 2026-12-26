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
    private enum Kind { Material, Shader, ParticleCopy, DefaultCanvas, NativeParticle, CanvasGroup, ClipChildren, LearnedParticle }
    // The low four bits are independent canvas draw uses, not shader masks.
    private const int NativeParticle = 16;
    private static GodotObject _engine;
    private static StringName _inputs;
    private static StringName _owner;
    private static GlesWarmupScope _scope;
    private static StringName _prepare;
    private static StringName _stats;
    private static StringName _drain;
    private static GlesShaderProfile _profile;
    private static bool _scoped;
    private bool _startup;
    private static bool _maleoon;
    // A resource reloaded at the same path needs another scan. Keep only native
    // identities, never a Resource reference or a process-wide path blacklist.
    private static readonly HashSet<ulong> Scanned = new();
    private static int _generation;
    internal static bool Available => _engine != null && PreloadPolicy.GlesEnabled;

    internal static void Reset()
    {
        _generation++;
        Scanned.Clear();
    }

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
        if (!Available || __1.Length is < 2 or > 4 || ReferenceEquals(__1[1], AssetSets.MainMenuSet)
            || !PreloadManager.Enabled || !PreloadPolicy.RuntimeEnabled || !TransitionWarmup.SinglePlayer()
            || __1[^1] is not IReadOnlyCollection<string> paths) return;
        __result = PrepareLoadedAsync(__result, __0, paths, __1.Length == 2 && ReferenceEquals(__1[0], AssetSets.CommonAssets), ++_generation);
    }

    private static async Task<AssetLoadingSession> PrepareLoadedAsync(Task<AssetLoadingSession> loading, string phase,
        IReadOnlyCollection<string> paths, bool enteringRun, int generation)
    {
        var session = await loading;
        await session.WaitForCompletion();
        try
        {
            bool Active() => generation == _generation && PreloadManager.Enabled && TransitionWarmup.SinglePlayer();
            if (!Active()) return session;
            ulong limit = Time.GetTicksUsec() + 35_000;
            var inputs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                if (Time.GetTicksUsec() >= limit) break;
                if (IsInput(path)) inputs.Add(path);
            }
            // Include mounted common inputs even inside stock roots. This
            // live pass only borrows resources the game actually loaded.
            if (enteringRun)
                foreach (string path in AssetSets.CommonAssets)
                {
                    if (Time.GetTicksUsec() >= limit) break;
                    if (IsInput(path) && (!WarmAssetPolicy.StockRoot(path) ||
                        path.StartsWith("res://scenes/vfx/", StringComparison.Ordinal) ||
                        IsStartupInput(path) && _scope.External(path))) inputs.Add(path);
                }
            if (inputs.Count != 0 && Time.GetTicksUsec() < limit)
                await new GlesProgramWarmup().RunAsync(phase, inputs, null, false, limit, Active);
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
            _prepare = "_sts2_gles_prepare_2d_v3";
            _scoped = engine.HasMethod(_prepare);
            if (!_scoped) _prepare = "_sts2_gles_prepare_2d";
            if (!engine.HasMethod(_inputs) || !engine.HasMethod(_prepare)) return;
            _engine = engine;
            _owner = "_sts2_gles_input_owner";
            _scope = engine.HasMethod(_owner) ? new GlesWarmupScope(InputOwner) : default;
            _stats = "_sts2_gles_stats";
            _maleoon = RenderingServer.GetVideoAdapterName().Contains("Maleoon", StringComparison.OrdinalIgnoreCase);
            ulong start = Time.GetTicksMsec();
            string root = Path.Combine(AppPaths.DataDir, "shader_cache");
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string path in AssetSets.CommonAssets)
                if (IsStartupInput(path)) paths.Add(path);
            RenderWarmupPatches.CollectResources("res://scenes", paths, scenesOnly: false);
            RenderWarmupPatches.CollectResources("res://materials", paths, scenesOnly: false);
            RenderWarmupPatches.CollectResources("res://shaders", paths, scenesOnly: false);
            int total = paths.Count;
            string scope = _scope.Select(paths);
            PatchHelper.Log($"GLES startup scope: required={paths.Count} external={total - paths.Count} elapsed_ms={Time.GetTicksMsec() - start}");
            using var combat = _scoped && engine.HasMethod(_owner) ? PowerShaderWarmupCpu.Select(engine) : null;
            string fingerprint = Fingerprint(gpu, contentContext, combat == null ? scope : scope + ":combat-v1");
            if (_scoped && PreloadPolicy.LearningEnabled && fingerprint != null)
            {
                _drain = "_sts2_gles_drain_misses";
                string file = Path.Combine(AppPaths.DataDir, "launcher", "preload-gles.json");
                _profile = await Task.Run(() => new GlesShaderProfile(file, fingerprint));
                await ReplayAsync(_profile);
            }
            if (fingerprint != null && await Task.Run(() => GlesWarmupRecord.Matches(root, fingerprint)))
            {
                PatchHelper.Log($"GLES precompile cache hit: skipped all startup scenes, elapsed_ms={Time.GetTicksMsec() - start} {Stats()}");
                return;
            }
            screen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在准备着色器...", "Preparing shaders..."),
                AndroidStartupLoadingScreen.Localize("正在扫描场景、材质和着色器", "Scanning scenes, materials and shaders"), 0f);
            var pass = new GlesProgramWarmup();
            await pass.RunAsync("startup", paths, screen, true, combat: combat);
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

    // A valid disk receipt covers the static scan only. Replay dynamic misses even
    // when skipping that scan. Native code checks the generated version and mask
    // before linking; a stale or unsupported input cannot invalidate the receipt.
    private static async Task ReplayAsync(GlesShaderProfile profile)
    {
        int attempted = 0, prepared = 0;
        var tree = (SceneTree)Engine.GetMainLoop();
        ulong deadline = Time.GetTicksUsec() + 5_000;
        foreach (var miss in profile.Entries(_scope))
        {
            attempted++;
            using (FrameTrace.Measure("gles.learned", miss.Path))
            {
                if (miss.ParticleKey != 0)
                {
                    if (Replay(miss.ParticleKey, Kind.LearnedParticle, miss)) prepared++;
                }
                else
                {
                    using Variant path = miss.Path;
                    using var value = _engine.Call(_inputs, path, true, default(Variant));
                    if (value.VariantType == Variant.Type.Array)
                    {
                        using var pair = value.AsGodotArray();
                        if (pair.Count == 2)
                        {
                            using var resource = pair[1];
                            if (resource.AsGodotObject() is Shader shader && shader.GetMode() is Shader.Mode.CanvasItem or Shader.Mode.Particles &&
                                Replay(shader.GetRid(), Kind.Shader, miss)) prepared++;
                        }
                    }
                }
            }
            if (Time.GetTicksUsec() >= deadline)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                deadline = Time.GetTicksUsec() + 5_000;
            }
        }
        if (attempted != 0) PatchHelper.Log($"GLES learned programs: requested={attempted} prepared={prepared}");

        static bool Replay(Variant input, Kind kind, GlesMiss miss)
        {
            using Variant path = miss.Path;
            using Variant program = miss.Program;
            using var result = _engine.Call(_prepare, input, (int)kind, 0, path, true, program, miss.Mask);
            return !string.IsNullOrEmpty(result.AsString());
        }
    }

    internal static void BeginLearning()
    {
        if (_profile == null) return;
        _ = LearnAsync(_profile);
        _profile = null;
    }

    private static async Task LearnAsync(GlesShaderProfile profile)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        _engine.Call(_drain, true).Dispose();
        while (GodotObject.IsInstanceValid(tree))
        {
            var timer = tree.CreateTimer(5, ignoreTimeScale: true);
            await tree.ToSignal(timer, SceneTreeTimer.SignalName.Timeout);
            string[] batch;
            using (var result = _engine.Call(_drain, true)) batch = result.AsStringArray();
            if (batch.Length == 0) continue;
            try
            {
                if (await profile.RecordAsync(batch, _scope))
                    PatchHelper.Log($"GLES learned programs saved: batch={batch.Length}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                PatchHelper.Log($"GLES learning save skipped: {error.Message}");
            }
        }
    }

    private static int InputOwner(string path)
    {
        using Variant name = path;
        using var result = _engine.Call(_owner, name);
        return result.AsInt32();
    }

    private static string Fingerprint(string gpu, Func<string> contentContext, string scope)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppPaths.GameDir, ".payload_manifest.json")));
            var game = doc.RootElement.GetProperty("game");
            string version = game.GetProperty("release_info").GetProperty("version").GetString();
            string dll = game.GetProperty("sts2_dll_sha256").GetString();
            string pck = game.GetProperty("pck_sha256_after_patch").GetString();
            if (string.IsNullOrWhiteSpace(version) || dll?.Length != 64 || pck?.Length != 64) return null;
            string effects = ShaderCompatibilityPatches.PowerSavingEnabled ? "particles-v1" : "stock";
            return $"{gpu}:{version}:{dll}:{pck}:{contentContext()}:{AndroidSettingsBridge.GetBool("shader_compatibility_mode", false)}:{effects}:{scope}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            PatchHelper.Log($"GLES cache identity unavailable: {error.Message}");
            return null;
        }
    }

    internal static bool IsInput(string path) => WarmAssetPolicy.SafePath(path) && WarmAssetPolicy.ProgramExtension(path);

    private static bool IsStartupInput(string path) => IsInput(path) &&
        (path.StartsWith("res://scenes/", StringComparison.Ordinal) || path.StartsWith("res://materials/", StringComparison.Ordinal) ||
         path.StartsWith("res://shaders/", StringComparison.Ordinal));

    private static ulong CachedId(string path) => ResourceLoader.GetCachedRef(path)?.GetInstanceId() ?? 0;

    private static string Stats()
    {
        using var result = _engine.Call(_stats);
        return result.AsString();
    }

    internal static Task PrepareExtraAsync(IReadOnlyCollection<string> paths, ulong limit, Func<bool> active) =>
        _engine == null ? Task.CompletedTask : new GlesProgramWarmup().RunAsync("targeted", paths, null, false, limit, active);

    private async Task RunAsync(string phase, IReadOnlyCollection<string> paths, AndroidStartupLoadingScreen screen, bool startup,
        ulong limit = ulong.MaxValue, Func<bool> active = null, StringName combat = null)
    {
        bool Expired() => active != null && (Time.GetTicksUsec() >= limit || !active());
        if (Expired()) return;
        _startup = startup;
        ulong started = Time.GetTicksMsec();
        PatchHelper.Log($"GLES prepare begin: phase={phase} inputs={paths.Count} {Stats()}");
        var tree = (SceneTree)Engine.GetMainLoop();
        if (startup)
        {
            Prepare(default, Kind.ParticleCopy, "particle copy");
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
        List<ulong> deferred = null;
        foreach (string path in paths)
        {
            if (Expired()) return;
            ulong id = startup ? 0 : CachedId(path);
            if (!startup && (id == 0 || Scanned.Contains(id))) continue;
            // Private scans supply sampler identities, not procedural pixels.
            // Drop the array before yielding; live resources are borrowed and
            // only CanvasItemMaterial needs to survive its deferred shader update.
            using (var source = Inputs(path))
            {
                if (source.VariantType == Variant.Type.Nil)
                {
                    if (startup) Miss(path);
                }
                else
                {
                    using var materials = source.AsGodotArray();
                    bool needsFlush = false;
                    bool checkCombat = combat != null && path is PowerShaderWarmupCpu.Card or PowerShaderWarmupCpu.Bar;
                    for (int i = 0; i < materials.Count; i += 2)
                    {
                        if (Expired()) return;
                        using var mode = materials[i];
                        using var value = materials[i + 1];
                        int uses = mode.AsInt32();
                        // The private scan deduplicates by generator key, not
                        // by texture, and may only expose a placeholder ramp.
                        // Prepare the alternate key once per turbulent shape;
                        // only the validated live host can select it for drawing.
                        if (startup && uses == NativeParticle && ShaderCompatibilityPatches.PowerSavingEnabled &&
                            value.AsGodotObject() is ParticleProcessMaterial { TurbulenceEnabled: true,
                                CollisionMode: ParticleProcessMaterial.CollisionModeEnum.Disabled,
                                SubEmitterMode: ParticleProcessMaterial.SubEmitterModeEnum.Disabled } turbulent)
                        {
                            using var light = PowerParticles.Ballistic(turbulent);
                            Prepare(light, Kind.NativeParticle, path);
                        }
                        if (uses == NativeParticle && !_maleoon)
                            Prepare(value, Kind.NativeParticle, path);
                        else if (value.AsGodotObject() is Resource resource)
                        {
                            needsFlush |= resource is CanvasItemMaterial;
                            Visit(resource, uses);
                            if (checkCombat && resource is ShaderMaterial anchor)
                            {
                                if (Time.GetTicksUsec() >= deadline) await Yield();
                                if (PowerShaderWarmupCpu.Match(path, anchor, InputOwner))
                                {
                                    checkCombat = false;
                                    using var trace = FrameTrace.Measure("gles.prepare", path);
                                    using var prepared = _engine.Call(combat, anchor.Shader.GetRid(), path == PowerShaderWarmupCpu.Bar);
                                    string file = prepared.AsString();
                                    bool accepted = !string.IsNullOrEmpty(file);
                                    if (accepted) _files.Add(file);
                                    PatchHelper.Log($"GLES combat program: prepared={accepted} {path}");
                                }
                            }
                        }
                        if (i + 2 < materials.Count && Time.GetTicksUsec() >= deadline && !Expired()) await Yield();
                    }
                    // A deadline can interrupt the two-frame CanvasItemMaterial
                    // flush. Leave unfinished inputs eligible for the next pass.
                    if (!startup && !Expired())
                    {
                        if (needsFlush) (deferred ??= new()).Add(id);
                        else Scanned.Add(id);
                    }
                    done++;
                }
            }
            if (Time.GetTicksUsec() >= deadline && !Expired()) await Yield();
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
                if (Time.GetTicksUsec() >= deadline && !Expired()) await Yield();
            }
            _canvas.Clear();
        }
        // A deferred material can share the default shader's disk key but own
        // a different set of live programs. Write the complete command set last.
        if (startup) Prepare(default, Kind.DefaultCanvas, "default canvas");
        if (deferred != null && !Expired()) Scanned.UnionWith(deferred);
        PatchHelper.Log($"GLES prepare end: phase={phase} inputs={done} files={_files.Count} failed_targets={_failed} elapsed_ms={Time.GetTicksMsec() - started} {Stats()}");

        Variant Inputs(string path)
        {
            using var trace = FrameTrace.Measure("gles.inputs", path);
            using Variant name = path;
            return _engine.Call(_inputs, name, startup, seen);
        }

        async Task Yield()
        {
            screen?.SetStatus(AndroidStartupLoadingScreen.Localize("正在准备着色器...", "Preparing shaders..."),
                AndroidStartupLoadingScreen.Localize($"资源 {done}/{paths.Count} · {_files.Count} 个缓存文件", $"Resources {done}/{paths.Count} · {_files.Count} cache files"),
                0.55f * done / paths.Count);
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
                // Power programs are selected by the shader below, including
                // anonymous private inputs. Also cover ordinary compatibility
                // for hosts that must keep their own drawing contract.
                var replacement = ShaderCompatibilityPatches.ResolveWarmupMaterial(material, includePower: false);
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
                if (ShaderCompatibilityPatches.PowerWarmupShader(standalone) is { } reduced)
                    Visit(reduced, uses);
                break;
        }
    }

    private void Prepare(Variant input, Kind kind, string path, int uses = 0)
    {
        using var trace = FrameTrace.Measure("gles.prepare", path);
        using Variant name = _scoped ? path : default(Variant);
        using Variant expected = _scoped ? "" : default(Variant);
        using var result = _scoped
            ? _engine.Call(_prepare, input, (int)kind, uses, name, _startup, expected, 0)
            : _engine.Call(_prepare, input, (int)kind, uses);
        string file = result.AsString();
        if (string.IsNullOrEmpty(file)) Miss(path);
        else _files.Add(file);
    }

    private void Miss(string path)
    {
        if (++_failed <= 8) PatchHelper.Log($"GLES program not persisted: {path}");
    }
}
