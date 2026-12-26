using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

// Only the factory result is visited, before first draw. In particular the room's
// creatures, intent indicators, hand and pooled effects are NOT background layers.
internal static class PowerSavingBackgrounds
{
    private const string Backgrounds = "res://scenes/backgrounds/";
    internal const string LightScript = Backgrounds + "little_light_script.gd";
    private const string Specks = "res://scenes/vfx/common/vfx_common_specks.tscn";

    private static class Names
    {
        internal static readonly StringName Reduced = "_sts2_reduced_art";
        internal static readonly StringName Owner = "_sts2_gles_input_owner";
        internal static readonly GodotObject EngineObject = Engine.GetSingleton("Engine");
        internal static readonly bool CheckOwner = EngineObject.HasMethod(Owner);
    }

    internal static void Apply(Harmony harmony)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled) return;
        PatchHelper.Patch(harmony, typeof(NGame), "_Ready", prefix: PatchHelper.Method(typeof(PowerSavingBackgrounds), nameof(EnableTextures)));
        void Hook(string type, string method, string callback, bool prefix = false)
        {
            var target = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core." + type);
            if (target == null) return;
            var hook = PatchHelper.Method(typeof(PowerSavingBackgrounds), callback);
            PatchHelper.Patch(harmony, target, method, prefix: prefix ? hook : null, postfix: prefix ? null : hook);
        }
        Hook("Nodes.Rooms.NCombatBackground", "Create", nameof(Created));
        Hook("Models.ActModel", "CreateRestSiteBackground", nameof(Created));
        Hook("Nodes.Screens.MainMenu.NMainMenuBg", "_Ready", nameof(Menu), true);
        Hook("Nodes.Events.NAncientEventLayout", "InitializeVisuals", nameof(Ancient));
        Hook("Nodes.Vfx.NFireBurstVfx", "_Ready", nameof(ReduceSpecks), true);
        Hook("Nodes.Vfx.NHeavyBluntVfx", "_Ready", nameof(ReduceSpecks), true);
        Hook("Nodes.Vfx.NGrandFinaleImpactVfx", "_Ready", nameof(ReduceSpecks), true);
        ShaderCompatibilityPatches.PrepareSpineEffects(harmony);
    }

    private static void EnableTextures()
    {
        using var enable = new StringName("_sts2_reduce_art_textures");
        bool available = Names.EngineObject.HasMethod(enable);
        if (available) Names.EngineObject.Call(enable).Dispose();
        using var sprite = new StringName("SpineSprite");
        using var skinning = new StringName("_sts2_enable_gpu_skinning");
        if (ClassDB.ClassExists(sprite) && ClassDB.ClassHasMethod(sprite, skinning))
            ClassDB.ClassCallStatic(sprite, skinning).Dispose();
        PatchHelper.Log($"Power saving enabled: ambient interpolation, reduced effects, native texture reduction={available}.");
    }

    // NGame._Ready is too early to know whether another mod reads the root
    // viewport. The first menu is the existing post-mod art install boundary.
    internal static void EnableStockLayers()
    {
        if (!PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly) || ModManager.IsRunningModded() ||
            RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility") return;
        using var enable = new StringName("_sts2_enable_stock_layers");
        if (Names.EngineObject.HasMethod(enable)) Names.EngineObject.Call(enable).Dispose();
    }

    internal static bool IsStock(string path)
    {
        // Older engines don't have pack provenance. Always require an audited path at the caller.
        if (!Names.CheckOwner) return true;
        using Variant arg = path;
        using var owner = Names.EngineObject.Call(Names.Owner, arg);
        return owner.AsInt32() == 1;
    }

    private static void Created(Node __result) => Reduce(__result);
    private static void Menu(Node __instance) => Reduce(__instance);
    private static void Ancient(Node __instance)
    {
        var container = __instance.GetNodeOrNull<Node>("%AncientBgContainer");
        if (container == null) return;
        for (int i = 0; i < container.GetChildCount(); i++) Reduce(container.GetChild(i));
    }

    private static bool Background(string path)
    {
        if (!path.EndsWith(".tscn", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\')) return false;
        if (path.StartsWith(Backgrounds, StringComparison.Ordinal))
        {
            var name = path.AsSpan(Backgrounds.Length);
            if (name.SequenceEqual("main_menu_bg.tscn")) return true;
            int slash = name.IndexOf('/');
            if (slash < 0) return false;
            var file = name[(slash + 1)..];
            if (file.StartsWith("layers/")) file = file[7..];
            if (file.Contains('/') || !file.StartsWith(name[..slash], StringComparison.Ordinal)) return false;
            return name[..slash] is "overgrowth" or "underdocks" or "hive" or "glory" or "factory" or "the_architect_event_encounter" or
                "fake_merchant_event_encounter" or "the_insatiable_boss" or
                "waterfall_giant_boss" or "ceremonial_beast_boss" or "knowledge_demon_boss" or "lagavulin_matriarch_boss" or
                "queen_boss" or "soul_fysh_boss" or "test_subject_boss" or "the_kin_boss" or "vantom_boss" or "kaiser_crab_boss";
        }
        const string events = "res://scenes/events/background_scenes/";
        if (path.StartsWith(events, StringComparison.Ordinal))
            return path.AsSpan(events.Length) is "neow.tscn" or "orobas.tscn" or "vakuu.tscn" or "darv.tscn" or
                "tanx.tscn" or "tezcatara.tscn" or "nonupeipe.tscn" or "pael.tscn";
        return path is "res://scenes/rest_site/rest_site_smoke_normal.tscn" or "res://scenes/rest_site/rest_site_smoke_weak.tscn" or
            "res://scenes/rest_site/hive_little_lights.tscn" or "res://scenes/rest_site/overgrowth_rest_site.tscn" or
            "res://scenes/rest_site/hive_rest_site.tscn" or "res://scenes/rest_site/underdocks_rest_site.tscn" or
            "res://scenes/rest_site/glory_rest_site.tscn";
    }

    internal static void Reduce(Node root)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || root == null || root.HasMeta(Names.Reduced)) return;
        string path = root.SceneFilePath;
        if (!Background(path) || !IsStock(path)) return;
        root.SetMeta(Names.Reduced, true);
        var layers = new Layers();
        layers.Visit(root, root);
        PowerSavingScenery.Prepare(root);
        PowerWorldLayers.Prepare(root);
    }

    internal static bool Standard(GpuParticles2D emitter)
    {
        if (emitter.TrailEnabled || emitter.InterpToEnd != 0 || emitter.ProcessMaterial is not ParticleProcessMaterial material ||
            material.SubEmitterMode != ParticleProcessMaterial.SubEmitterModeEnum.Disabled ||
            material.CollisionMode != ParticleProcessMaterial.CollisionModeEnum.Disabled) return false;
        using var sub = emitter.SubEmitter;
        using var script = material.GetScript();
        return sub.IsEmpty && script.VariantType == Variant.Type.Nil;
    }

    private struct Layers
    {
        private int _mist, _lights;
        private bool? _stockLight;
        private ShaderCompatibilityPatches.PowerArt _art;

        internal void Visit(Node node, Node scene)
        {
            if (node != scene)
            {
                string path = node.SceneFilePath;
                if (path.Length != 0)
                {
                    if (!Background(path) || !IsStock(path)) return;
                    scene = node;
                }
                else if (node.Owner != scene) return; // Runtime additions, not authored scenery.
            }
            if (node is GpuParticles2D or CpuParticles2D) Ambient((CanvasItem)node, scene);
            if (node is CanvasItem item)
            {
                if (item is TextureRect { ClipChildren: CanvasItem.ClipChildrenMode.AndDraw } mask)
                    ShaderCompatibilityPatches.ReduceDockLights(mask);
                _art.Apply(item, scene);
            }
            int count = node.GetChildCount();
            for (int i = 0; i < count; i++) Visit(node.GetChild(i), scene);
        }

        private void Ambient(CanvasItem item, Node scene)
        {
            if (!item.Visible || item.Material is not (null or CanvasItemMaterial))
            {
                PowerParticles.Apply(item, scene, world: true);
                return;
            }
            using var script = item.GetScript();
            if (script.VariantType != Variant.Type.Nil && (script.AsGodotObject() is not Script { ResourcePath: LightScript } ||
                !(_stockLight ??= IsStock(LightScript)))) return;
            var gpu = item as GpuParticles2D;
            var cpu = item as CpuParticles2D;
            if (gpu != null ? !gpu.Emitting || gpu.OneShot || gpu.Explosiveness != 0 || !Standard(gpu)
                            : !cpu.Emitting || cpu.OneShot || cpu.Explosiveness != 0) return;

            using var key = item.Name;
            string name = key.ToString();
            if (name == "CPUParticles2D" && item is not CpuParticles2D { Texture.ResourcePath: "res://images/vfx/dot.png" }) return;
            bool mist = name.Contains("fog", StringComparison.OrdinalIgnoreCase) || name.StartsWith("clouds", StringComparison.Ordinal);
            bool light = name.StartsWith("light", StringComparison.Ordinal) || name.StartsWith("little_light", StringComparison.Ordinal);
            if (item.HasConnections(GpuParticles2D.SignalName.Finished) ||
                scene.SceneFilePath == "res://scenes/rest_site/hive_rest_site.tscn" &&
                    (name == "FireSparks" || name.StartsWith("fire_vfx_back_small", StringComparison.Ordinal)) ||
                scene.SceneFilePath == "res://scenes/events/background_scenes/tezcatara.tscn" && name == "sparks big2") return;

            // Do not hide a parent along with its children. Keep a mist layer and one in three lights.
            if ((mist && _mist++ > 0 || light && _lights++ % 3 != 0) && item.GetChildCount() == 0)
            {
                if (gpu != null) gpu.Emitting = false;
                else
                {
                    cpu.Emitting = false;
                    cpu.SetProcessInternal(false);
                }
                item.Visible = false;
                return;
            }
            if (PowerParticles.Apply(item, scene, world: true)) return;
            // Retain the legacy handling of scripted lights, tiny layers
            // and untextured effects. Never resize an unrecognized resource.
            int amount = gpu != null ? gpu.Amount : cpu.Amount;
            if (amount >= 4 && (gpu != null ? gpu.Texture : cpu.Texture) != null) return;
            if (!mist && !light && !name.StartsWith("stars", StringComparison.Ordinal) && !name.StartsWith("bugs", StringComparison.Ordinal) &&
                !name.StartsWith("oil ", StringComparison.Ordinal) && !name.StartsWith("ash", StringComparison.Ordinal) &&
                !name.StartsWith("fire_", StringComparison.Ordinal) && !name.Contains("sand", StringComparison.Ordinal) &&
                !name.Contains("spark", StringComparison.OrdinalIgnoreCase) && name is not ("fireflies" or "CPUParticles2D")) return;
            int reduced = mist ? Math.Min(2, amount) : (amount + 1) / 2;
            if (gpu != null)
            {
                if (amount != reduced) gpu.Amount = reduced;
                if (gpu.Lifetime >= 0.25 && gpu.FixedFps is 0 or > 30) gpu.FixedFps = 30;
                gpu.Interpolate = true;
            }
            else
            {
                if (amount != reduced) cpu.Amount = reduced;
                // Stock Godot has no CPUParticles2D interpolation. Do not step motion on older engines.
                PowerParticles.Interpolate(cpu);
            }
        }
    }

    // These three effects restart the specks and wait on timers, not particle completion.
    // NHitSparkVfx awaits its specks' Finished signal and must not be touched.
    internal static void ReduceSpecks(Node __instance)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || __instance.HasMeta(Names.Reduced)) return;
        string path = __instance.SceneFilePath;
        if (path is not ("res://scenes/vfx/vfx_fire_burst.tscn" or "res://scenes/vfx/vfx_heavy_blunt.tscn" or
            "res://scenes/vfx/vfx_grand_finale_impact.tscn") || !IsStock(path) || !IsStock(Specks)) return;
        __instance.SetMeta(Names.Reduced, true);
        var parent = path switch
        {
            "res://scenes/vfx/vfx_fire_burst.tscn" => __instance.GetNodeOrNull<Node>("center_pivot"),
            "res://scenes/vfx/vfx_grand_finale_impact.tscn" => __instance.GetNodeOrNull<Node>("hit_center_container"),
            _ => __instance
        };
        if (parent == null) return;
        for (int i = 0; i < parent.GetChildCount(); i++)
        {
            if (parent.GetChild(i) is not GpuParticles2D { OneShot: true, Emitting: false, SceneFilePath: Specks } p ||
                p.Owner != __instance || !Standard(p)) continue;
            using var script = p.GetScript();
            if (script.VariantType == Variant.Type.Nil && p.Amount >= 4) p.Amount = (p.Amount + 1) / 2;
        }
    }
}
