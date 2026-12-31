using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;
using STS2Mobile.Android;
using STS2Mobile.Patches;
using FileAccess = Godot.FileAccess;
using Environment = System.Environment;

namespace MegaCrit.Sts2.Core.Models
{
    public class AfflictionModel
    {
        public Control Scene;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public Control CreateOverlay() => Scene;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Vfx
{
    public partial class NMirrorVfx : Control
    {
        public override void _Ready() { }
    }
}

public partial class Main
{
    private const string PowerFolder = "res://shaders/mobile_compat/";
    private static readonly Dictionary<string, Shader> GamePrograms = new();
    private static bool HasPowerPack;
    private static bool HasPowerSource(string relative) => HasPowerPack && FileAccess.FileExists("res://" + relative);

    private static Shader PowerSource(string relative)
    {
        if (!HasPowerSource(relative)) return null;
        if (GamePrograms.TryGetValue(relative, out var cached)) return cached;
        string path = "res://" + relative;
        // Earlier tests intentionally take over stock paths with synthetic
        // programs. Read the real body without reusing one of those fixtures.
        var shader = relative.EndsWith(".gdshader", StringComparison.Ordinal)
            ? new Shader { Code = FileAccess.GetFileAsString(path) }
            : ResourceLoader.Load<Shader>(path, "", ResourceLoader.CacheMode.IgnoreDeep);
        Require(shader != null, "Cannot load original shader: " + path);
        shader.TakeOverPath(path);
        GamePrograms.Add(relative, shader);
        return shader;
    }

    private async Task CheckPowerPrograms(NGame game)
    {
        var pack = Environment.GetEnvironmentVariable("STS2_FRAME_POWER_PCK");
        if (!string.IsNullOrEmpty(pack))
            Require(ProjectSettings.LoadResourcePack(pack, false), "Could not mount the shader reference: " + pack);
        HasPowerPack = !string.IsNullOrEmpty(pack) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STS2_FRAME_FLOOR_PCK"));
        var sources = typeof(Main).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("power_", StringComparison.Ordinal)).ToArray();
        var resources = new List<Resource>();
        var view = new SubViewport { Size = new Vector2I(128, 128), Disable3D = true, World2D = new World2D(),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        var enabled = AndroidSettingsBridge.Enabled;
        try
        {
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            // Force real GLES draws, not just file loading. Each distinct
            // program has its own draw, including the historical blend modes.
            int draws = 0;
            foreach (string file in sources.OrderByDescending(n => n.EndsWith(".gdshaderinc", StringComparison.Ordinal)))
            {
                using var reader = new StreamReader(typeof(Main).Assembly.GetManifestResourceStream(file));
                if (file.EndsWith(".gdshaderinc", StringComparison.Ordinal))
                {
                    var include = new ShaderInclude { Code = reader.ReadToEnd() };
                    include.TakeOverPath(PowerFolder + file);
                    resources.Add(include);
                    continue;
                }
                var shader = new Shader { Code = reader.ReadToEnd() };
                shader.TakeOverPath(PowerFolder + file);
                resources.Add(shader);
                var cell = new ColorRect { Position = new Vector2(draws % 16 * 8, draws / 16 * 8), Size = new Vector2(8, 8),
                    Material = new ShaderMaterial { Shader = shader } };
                view.AddChild(cell);
                draws++;
            }
            await RenderWarmupFrame();
            using (var frame = view.GetTexture().GetImage())
            {
                var actual = view.GetRenderInfo(Viewport.RenderInfoType.Canvas, Viewport.RenderInfo.DrawCallsInFrame);
                Require(actual >= draws && !frame.IsEmpty(), $"Only {actual} of {draws} power effects submitted.");
            }
            GD.Print($"PASS: {draws} power shader GLES draws.");
            view.Free();
            await CheckParticleVariants(game);
            if (HasPowerPack)
            {
                CheckPackedPrograms();
                await CheckPowerArt(game);
            }
            await CheckPowerSavingEffects(game);
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            await CheckPowerScreens(game);
            await CheckPowerUi(game);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(view)) view.Free();
            AndroidSettingsBridge.Enabled = enabled;
            ShaderCompatibilityPatches.RefreshSettings();
            GC.KeepAlive(resources);
        }
    }

    // Only read shaders, never instantiate a packed commercial scene. Include
    // generated graphs whose live code may differ from the stored code field.
    private static void CheckPackedPrograms()
    {
        var matched = new HashSet<string>();
        foreach (string path in new[] {
            "shaders/vfx/vfx_stepped_shader_fire_add.tres", "shaders/vfx/vfx_stepped_shader_fire_flat.tres",
            "shaders/vfx/2d_sphere_shader.tres",
            "shaders/vfx/monsters/decimillipede_suck_shader.tres", "shaders/scrolling_smoke.tres",
            "images/vfx/simple_noise_flat_shader.tres", "scenes/rest_site/rest_site_light_shader.gdshader",
            "scenes/backgrounds/vantom_boss/oil.gdshader" })
        {
            if (PowerSource(path) is { } shader) Check(shader, path);
        }
        Scan("shaders");
        GD.Print($"PASS: {matched.Count} distinct power variants selected from original resources (saving={ExpectPowerSaving}).");

        void Check(Shader shader, string path)
        {
            var variant = ShaderCompatibilityPatches.PowerWarmupShader(shader);
            Require((variant != null) == ExpectPowerSaving, "Unexpected power selection for " + path);
            if (variant != null) matched.Add(variant.ResourcePath);
        }

        void Scan(string folder)
        {
            foreach (string file in DirAccess.GetFilesAt("res://" + folder))
            {
                if (!file.EndsWith(".gdshader", StringComparison.Ordinal)) continue;
                string path = folder + "/" + file;
                var code = FileAccess.GetFileAsString("res://" + path);
                if (PowerShaderCatalog.Lookup(ShaderCodeHash.Compute(code.ReplaceLineEndings("\n"))) != null)
                    Check(PowerSource(path), path);
            }
            foreach (string dir in DirAccess.GetDirectoriesAt("res://" + folder))
                if (dir is not ("mobile_compat" or "debug")) Scan(folder + "/" + dir);
        }
    }

    private async Task CheckPowerArt(NGame game)
    {
        var view = new SubViewport { Size = new Vector2I(96, 64), Disable3D = true, World2D = new World2D(),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(view);
        try
        {
            const string water = "shaders/vfx/vfx_water_reflection.gdshader";
            var shader = PowerSource(water);
            var saving = ExpectPowerSaving;
            using var original = new ShaderMaterial { Shader = shader };
            using var white = RenderWarmupWhiteTexture();
            original.SetShaderParameter("mask", white);
            original.SetShaderParameter("strength", 0.04f);
            var art = new Control { SceneFilePath = "res://scenes/backgrounds/underdocks/layers/underdocks_bg_03_a.tscn" };
            var pool = AddArt(art, art, new TextureRect { Size = view.Size, Texture = white, Material = original });
            var other = AddArt(art, art, new TextureRect { Size = view.Size, Texture = white, Material = original });
            PowerSavingBackgrounds.Reduce(art);
            var copy = (ShaderMaterial)pool.Material;
            Require((copy != original) == saving && (copy != other.Material) == saving && original.Shader == shader &&
                copy.GetShaderParameter("mask").AsGodotObject() == white, "Water must retain its mask and private parameters.");
            if (saving)
            {
                copy.SetShaderParameter("strength", 0.09f);
                using var warm = (ShaderMaterial)ShaderCompatibilityPatches.ResolveWarmupMaterial(original);
                Require(warm != original && copy.Shader == warm.Shader && warm.GetShaderParameter("strength").AsSingle() == 0.04f,
                    "Warmup must not use an animated instance's live parameters.");
            }
            view.AddChild(art);
            await RenderWarmupFrame();
            using (var image = view.GetTexture().GetImage()) Require(image.GetPixel(40, 30).IsEqualApprox(Colors.White), "Lost the pool artwork.");
            art.Free();

            var moved = new Shader { Code = shader.Code.ReplaceLineEndings("\r\n") };
            moved.TakeOverPath("res://shaders/vfx/another_location.gdshader");
            using var instance = new ShaderMaterial { Shader = moved };
            Require((ShaderCompatibilityPatches.ResolveWarmupMaterial(instance) != instance) == saving,
                "Content must survive relocation and line-ending changes.");
            moved.Code += "\n// updated by another pack";
            Require(ShaderCompatibilityPatches.ResolveWarmupMaterial(instance) == instance,
                "Editing a previously matching shader must invalidate the decision.");
            moved.Code = shader.Code;
            moved.TakeOverPath("res://mods/Example/renamed.gdshader");
            Require(ShaderCompatibilityPatches.ResolveWarmupMaterial(instance) == instance, "MOD paths must not match a stock shader by text alone.");
            var program = PowerSource("shaders/vfx/common/vfx_flipbook_shader.gdshader");
            using var particles = new ShaderMaterial { Shader = program };
            var effect = new NVfxParticleSystem { SceneFilePath = PowerVfx + "vfx_heavy_blunt.tscn" };
            using var process = new ParticleProcessMaterial();
            var leaf = AddArt(effect, effect, new GpuParticles2D { Amount = 1, Material = particles, ProcessMaterial = process, Emitting = false });
            var host = new Control { Name = "CombatVfxContainer" };
            var room = new NCombatRoom { SceneFilePath = PowerRoom };
            AddArt(room, room, host);
            view.AddChild(room);
            host.AddChild(effect);
            var draw = leaf.Material;
            host.RemoveChild(effect);
            host.AddChild(effect);
            Require((draw != particles) == saving && draw == leaf.Material && leaf.ProcessMaterial == process && !leaf.Emitting &&
                (ShaderCompatibilityPatches.PowerWarmupShader(program) == ((ShaderMaterial)draw).Shader) == saving,
                "Pooled particles must use their prepared draw program and keep process materials.");
            room.Free();
            if (saving)
            {
                var helper = ResourceLoader.Load<ShaderInclude>("res://shaders/vfx/_util/flipbook.gdshaderinc");
                string originalCode = helper.Code;
                try
                {
                    helper.Code += "\n// overridden helper";
                    Require(ShaderCompatibilityPatches.ResolveWarmupMaterial(particles) == particles,
                        "An edited include must invalidate the program even with an unchanged main body.");
                }
                finally { helper.Code = originalCode; }
                using var restored = (ShaderMaterial)ShaderCompatibilityPatches.ResolveWarmupMaterial(particles);
                Require(restored != particles && restored.Shader != program, "Restoring a supported helper must restore the matching program.");
            }

            var affliction = new Control { SceneFilePath = "res://scenes/cards/overlays/afflictions/bound.tscn" };
            var inner = AddArt(affliction, affliction, new Control { SceneFilePath = PowerVfx + "ui/card/afflictions/bound/vfx_ui_card_affliction_bound.tscn" });
            var bound = PowerSource("shaders/vfx/ui/card/afflictions/bound/vfx_ui_card_affliction_bound_main_shader.gdshader");
            using var chain = new ShaderMaterial { Shader = bound };
            var links = AddArt(inner, inner, new TextureRect { Material = chain });
            var dynamic = new TextureRect { Material = chain };
            inner.AddChild(dynamic);
            var overlay = new AfflictionModel { Scene = affliction }.CreateOverlay();
            var rendered = (ShaderMaterial)links.Material;
            Require((rendered != chain) == saving && dynamic.Material == chain &&
                rendered.Shader.Code.Contains("blend_add") == bound.Code.Contains("blend_add"),
                "Nested authored overlays must retain their blend mode without replacing dynamic children.");
            overlay.Free();
            await CheckDarkFlame(view);
            CheckPowerMirrors(view);
            GD.Print($"PASS: original power shader routing={saving}, isolated scene draws, content invalidation, nested cards and instance reuse.");
        }
        finally { view.Free(); }
    }

    private async Task CheckDarkFlame(SubViewport view)
    {
        var shader = PowerSource("shaders/vfx/vfx_stepped_shader_fire_dark.tres");
        if (shader == null) return;
        const string scene = "res://scenes/creature_visuals/necrobinder.tscn";
        using var fire = new ShaderMaterial { Shader = shader };
        fire.TakeOverPath(scene + "::ShaderMaterial_luk1i");
        using var white = RenderWarmupWhiteTexture();
        using var split = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        split.Fill(Colors.Black);
        split.FillRect(new Rect2I(0, 0, 8, 16), Colors.White);
        using var shape = ImageTexture.CreateFromImage(split);
        // Drive only the distortion phase, independent of frame time. At x=1/4
        // the moving field first bends the lit half out of view, then exposes it.
        fire.SetShaderParameter("Noise1Texture", white);
        fire.SetShaderParameter("Noise2Texture", white);
        fire.SetShaderParameter("NoiseMask", white);
        fire.SetShaderParameter("DistortionMask", white);
        fire.SetShaderParameter("Distortion1Texture", shape);
        fire.SetShaderParameter("Distortion1Strength", 0.5f);
        fire.SetShaderParameter("Distortion1Panning", Vector2.Zero);
        fire.SetShaderParameter("Distortion2Strength", 0f);
        fire.SetShaderParameter("OuterColor", Colors.Blue);
        fire.SetShaderParameter("InnerColor", Colors.White);
        var actor = CreatureArt(scene, out var body);
        var slot = AddArt(actor, body, new Node2D { Name = "HeadBoneNode" });
        var head = AddArt(actor, slot, new Sprite2D { Name = "SteppedFireMix_dark", Texture = shape, Material = fire, Centered = false });
        var merchant = new Node2D { SceneFilePath = "res://scenes/merchant/characters/necrobinder_merchant.tscn" };
        var shop = AddArt(merchant, merchant, new Sprite2D { Texture = shape, Material = fire, Centered = false, Position = new Vector2(24, 0) });
        ShaderCompatibilityPatches.PrepareArt(merchant);
        view.AddChild(actor);
        view.AddChild(merchant);
        foreach (bool lit in new[] { false, true })
        {
            foreach (var item in new[] { head, shop })
                ((ShaderMaterial)item.Material).SetShaderParameter("GlobalOffset", new Vector2(lit ? 0.5f : 0, 0));
            await RenderWarmupFrame();
            using var frame = view.GetTexture().GetImage();
            Require((frame.GetPixel(4, 4).B > 0.8f) == lit && (frame.GetPixel(28, 4).B > 0.8f) == lit,
                "Dark flame motion lost its per-pixel distortion on the rig or in the shop.");
        }
        actor.Free();
        merchant.Free();
    }

    private static void CheckPowerMirrors(SubViewport view)
    {
        const string scene = PowerVfx + "whole_screen/mirror_vfx.tscn";
        using var material = new ShaderMaterial { Shader = PowerSource("shaders/vfx/screencap.tres") };
        material.TakeOverPath(scene + "::ShaderMaterial_ece8p");
        using var texture = RenderWarmupWhiteTexture();
        texture.TakeOverPath("res://images/events/mirror_mask3.png");
        foreach (bool custom in new[] { true, false })
        {
            var root = new NMirrorVfx { SceneFilePath = scene };
            for (int i = 1; i <= 3; i++)
            {
                var mask = AddArt(root, root, new Sprite2D { Name = "Mask" + i, Texture = texture, ClipChildren = CanvasItem.ClipChildrenMode.Only });
                AddArt(root, mask, new ColorRect { Name = "Reflection", Material = material });
            }
            if (custom) root.GetChild(1).AddChild(new Node());
            view.AddChild(root);
            var middle = root.GetChild<Sprite2D>(1);
            Require((middle.VisibilityLayer == 0) == (ExpectPowerSaving && !custom) && middle.Visible &&
                root.GetChild<Sprite2D>(0).VisibilityLayer == 1 && root.GetChild<Sprite2D>(2).VisibilityLayer == 1,
                "Only the redundant mirror group is eligible; added children must opt out.");
            root.Free();
        }
    }
}
