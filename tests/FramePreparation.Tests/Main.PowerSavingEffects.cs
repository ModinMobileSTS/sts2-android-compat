using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;
using STS2Mobile.Android;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Nodes.Orbs
{
    public partial class NOrbVfx : Node2D
    {
        public GpuParticles2D Passive;
        public override void _Ready() => Passive = GetNode<GpuParticles2D>("passive_activated_particles/BackBufferCopy/Chromatic");
    }
}

public partial class Main
{
    private const string PowerRoom = "res://scenes/rooms/combat_room.tscn";
    private const string PowerVfx = "res://scenes/vfx/";

    private static readonly bool ExpectPowerSaving = System.Environment.GetEnvironmentVariable("STS2_FRAME_POWER_SAVING") != "0";
    // The actual process snapshot must survive changes to both settings.
    private async Task CheckPowerSavingEffects(NGame game)
    {
        bool saving = ExpectPowerSaving;
        var viewport = new SubViewport
        {
            // Godot GLES only allocates a screen back buffer if both dimensions exceed 40.
            Size = new Vector2I(64, 64), Disable3D = true, World2D = new World2D(),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        game.AddChild(viewport);
        var setting = AndroidSettingsBridge.PowerSaving;
        try
        {
            AndroidSettingsBridge.PowerSaving = !saving;
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            viewport.AddChild(new ColorRect { Size = viewport.Size, Color = Colors.Green });
            await CheckWaterLayers(viewport, saving);
            CheckScreenParticles(viewport, saving);
            await CheckRadialDraw(viewport, saving);
            GD.Print($"PASS: power saving={saving}; scoped screen copies, layer pixels, isolated radial tween and compatibility refresh.");
        }
        finally
        {
            viewport.Free();
            AndroidSettingsBridge.PowerSaving = setting;
            AndroidSettingsBridge.Enabled = true;
            ShaderCompatibilityPatches.RefreshSettings();
        }
    }

    private static ShaderMaterial ScreenPass(string path, string shaderPath)
    {
        // Without a local game pack, exercise same-path unknown code. Its
        // red/green exchange makes any unintended replacement visible on GLES.
        var shader = PowerSource(shaderPath[6..]) ?? new Shader { Code = """
            shader_type canvas_item;
            uniform sampler2D SCREEN_TEXTURE : hint_screen_texture, filter_linear_mipmap;
            uniform float blur_power = 0.0;
            void fragment() {
                vec4 sampled = textureLod(SCREEN_TEXTURE, SCREEN_UV, 0.0);
                COLOR = vec4(sampled.g, sampled.r, sampled.b, 1.0 - blur_power);
            }
            """ };
        if (shader.ResourcePath != shaderPath) shader.TakeOverPath(shaderPath);
        var material = new ShaderMaterial { Shader = shader };
        material.TakeOverPath(path);
        return material;
    }

    private async Task CheckRadialDraw(SubViewport viewport, bool saving)
    {
        using var reader = new StreamReader(typeof(Main).Assembly.GetManifestResourceStream("RadialBlurShader"));
        var variant = new Shader { Code = reader.ReadToEnd() };
        variant.TakeOverPath("res://shaders/mobile_compat/radial_blur_compat.gdshader");
        using var shared = ScreenPass(PowerRoom + "::ShaderMaterial_0pvaj", "res://shaders/radial_blur.gdshader");
        shared.SetShaderParameter("blur_power", 0f);
        saving &= HasPowerPack;
        var room = new NCombatRoom { SceneFilePath = PowerRoom };
        var radial = new NRadialBlurVfx { Name = "RadialBlur", Visible = false, CopyMode = BackBufferCopy.CopyModeEnum.Viewport };
        var rect = new ColorRect { Name = "Rect", Size = viewport.Size, Material = shared };
        room.AddChild(radial);
        radial.AddChild(rect);
        radial.Owner = rect.Owner = room;
        viewport.AddChild(room);
        var originalTarget = radial.TweenTarget;
        radial.Visible = true;
        await RenderWarmupFrame();
        using (var image = viewport.GetTexture().GetImage())
            Require(image.GetPixel(16, 16).IsEqualApprox(HasPowerPack ? Colors.Green : Colors.Red) &&
                radial.CopyMode == (saving ? BackBufferCopy.CopyModeEnum.Disabled : BackBufferCopy.CopyModeEnum.Viewport),
                "The idle radial pass must keep the underlying scene; only a verified replacement may disable its copy.");
        var prepared = (ShaderMaterial)ShaderCompatibilityPatches.ResolveWarmupMaterial(shared);
        Require(radial.Visible && rect.Visible && originalTarget == rect.Material && (originalTarget != shared) == saving &&
            prepared.Shader == originalTarget.Shader && (prepared != shared) == saving,
            "The private radial tween must use the warmed shader without changing visibility.");
        if (prepared != shared) prepared.Dispose();
        var tween = radial.CreateTween();
        tween.Pause();
        tween.TweenProperty(originalTarget, "shader_parameter/blur_power", 0.5f, 1.0);
        foreach (bool enabled in new[] { true, false, true })
        {
            AndroidSettingsBridge.Enabled = enabled;
            ShaderCompatibilityPatches.RefreshSettings();
            await RenderWarmupFrame();
            Require(radial.TweenTarget == rect.Material && (saving ? radial.TweenTarget == originalTarget && rect.VisibilityLayer != 0
                : radial.TweenTarget.Shader == variant && rect.VisibilityLayer != 0),
                "Compatibility refresh must not detach a running power-mode tween or re-enable the screen read.");
        }
        using var warm = (ShaderMaterial)ShaderCompatibilityPatches.ResolveWarmupMaterial(shared);
        Require(warm != shared && warm.Shader == (saving ? originalTarget.Shader : variant) && shared.Shader != variant,
            "Compatibility refresh must use the same program that was prepared for this mode.");
        if (saving)
        {
            tween.CustomStep(0.5);
            using var current = radial.TweenTarget.GetShaderParameter("blur_power");
            using var source = shared.GetShaderParameter("blur_power");
            Require(Mathf.IsEqualApprox(current.AsSingle(), 0.25f) && source.AsSingle() == 0,
                "The original tween must keep advancing without writing to another room's material.");
        }
        tween.Kill();
        room.Free();

        // Also enter with compatibility already active; there must be no
        // one-frame copy before the deferred material pass.
        var next = new NCombatRoom { SceneFilePath = PowerRoom };
        var nextBlur = new NRadialBlurVfx { CopyMode = BackBufferCopy.CopyModeEnum.Viewport };
        var nextRect = new ColorRect { Name = "Rect", Material = shared };
        next.AddChild(nextBlur);
        nextBlur.AddChild(nextRect);
        nextBlur.Owner = nextRect.Owner = next;
        viewport.AddChild(next);
        Require((nextBlur.CopyMode == BackBufferCopy.CopyModeEnum.Disabled) == saving &&
            nextRect.VisibilityLayer != 0 && (nextBlur.TweenTarget.Shader == variant) != saving,
            "The first ready pass must honor power saving independently of shader compatibility.");
        next.Free();
    }

    private static void CheckScreenParticles(SubViewport viewport, bool saving)
    {
        var room = new NCombatRoom { SceneFilePath = PowerRoom };
        var host = new Control { Name = "CombatVfxContainer" };
        room.AddChild(host);
        host.Owner = room;
        viewport.AddChild(room);
        NCombatRoom.Instance = room;
        try
        {
            const string outward = PowerVfx + "distortions/vfx_outward_screen_distortion.tscn";
            using var ring = ScreenPass("res://materials/vfx/distortion/vfx_screen_distortion_ring.tres",
                "res://shaders/vfx/distortion/vfx_screen_distortion_outward_shader.gdshader");
            using var scream = ScreenPass("res://materials/vfx/scream/vfx_scream_distortion_polar.tres",
                "res://shaders/vfx/scream/vfx_scream_distortion_polar_shader.gdshader");
            using var chromatic = ScreenPass("res://materials/vfx/common/vfx_screen_chromatic_aberration.tres",
                "res://shaders/vfx/common/vfx_screen_chromatic_aberration_shader.gdshader");
            using var custom = (ShaderMaterial)ring.Duplicate();
            custom.TakeOverPath("res://mods/ring.tres");
            saving &= HasPowerPack;
            bool glass = saving && HasPowerSource("shaders/vfx/common/vfx_screen_chromatic_aberration_shader.gdshader");
            Impact(PowerVfx + "vfx_heavy_blunt.tscn", outward, ring, saving);
            Impact(PowerVfx + "vfx_scream.tscn", PowerVfx + "scream/vfx_scream_distortion_polar.tscn", scream, saving);
            Impact(PowerVfx + "orbs/glass/vfx_glass_orb_evoke.tscn", PowerVfx + "common/vfx_screen_chromatic_aberration.tscn", chromatic, glass);
            Impact("res://mods/vfx_heavy_blunt.tscn", outward, ring, false);
            Impact(PowerVfx + "doom_overlay_vfx.tscn", outward, ring, false);
            Impact(PowerVfx + "vfx_heavy_blunt.tscn", outward, custom, false);
            Impact(PowerVfx + "vfx_heavy_blunt.tscn", "res://mods/ring.tscn", ring, false);
            Impact(PowerVfx + "vfx_heavy_blunt.tscn", outward, ring, false, extraChild: true);

            var orb = new NOrbVfx { SceneFilePath = "res://scenes/orbs/orb_visuals/glass_orb.tscn" };
            var passive = new Node2D { Name = "passive_activated_particles" };
            orb.AddChild(passive);
            var copy = MakeCopy(orb, passive, PowerVfx + "common/vfx_screen_chromatic_aberration.tscn", chromatic);
            room.AddChild(orb);
            Require(orb.Visible && (orb.Passive.Material != chromatic) == glass && orb.Passive.VisibilityLayer != 0 &&
                (copy.CopyMode == BackBufferCopy.CopyModeEnum.Disabled) == glass,
                "The glass orb must retain its passive emitter while only its chromatic draw and copy are gated.");
        }
        finally { NCombatRoom.Instance = null; room.Free(); }

        void Impact(string scene, string particlePath, ShaderMaterial material, bool reduced, bool extraChild = false)
        {
            var effect = new NVfxParticleSystem { SceneFilePath = scene };
            var spark = new GpuParticles2D { Emitting = false };
            effect.AddChild(spark);
            var copy = MakeCopy(effect, effect, particlePath, material);
            if (extraChild) copy.AddChild(new ColorRect());
            host.AddChild(effect);
            var leaf = copy.GetChild<GpuParticles2D>(0);
            leaf.Visible = false;
            leaf.Visible = true;
            leaf.Restart();
            Require(leaf.Visible && leaf.Emitting && (leaf.Material != material) == reduced && spark.VisibilityLayer != 0 && spark.Visible &&
                leaf.VisibilityLayer != 0 && (copy.CopyMode == BackBufferCopy.CopyModeEnum.Disabled) == reduced,
                $"Only a dedicated stock screen pass may be replaced; restart, visibility and ordinary particles must survive: {scene}.");
            effect.Free();
        }

        static BackBufferCopy MakeCopy(Node owner, Node parent, string particlePath, ShaderMaterial material)
        {
            var copy = new BackBufferCopy { Name = "BackBufferCopy", CopyMode = BackBufferCopy.CopyModeEnum.Viewport };
            var leaf = new GpuParticles2D { Name = "Chromatic", SceneFilePath = particlePath, Material = material,
                Amount = 1, OneShot = true, Emitting = false, ProcessMaterial = new ParticleProcessMaterial() };
            parent.AddChild(copy);
            copy.AddChild(leaf);
            copy.Owner = leaf.Owner = owner;
            return copy;
        }
    }

    private async Task CheckWaterLayers(SubViewport viewport, bool saving)
    {
        const string neow = "res://scenes/events/background_scenes/neow.tscn";
        const string pool = "res://scenes/backgrounds/glory/layers/glory_bg_03_a.tscn";
        using var texture = RenderWarmupWhiteTexture();
        using var post = ScreenPass(neow + "::ShaderMaterial_7es4v", "res://shaders/vfx/vfx_water_reflection_post.gdshader");
        using var local = ScreenPass(pool + "::ShaderMaterial_rxe5v", "res://shaders/vfx/vfx_water_reflection.gdshader");
        var background = new Control { SceneFilePath = neow };
        var sheet = new Sprite2D { Texture = texture, Material = post, Position = new Vector2(8, 8) };
        background.AddChild(sheet);
        sheet.Owner = background;
        var layer = new Control { SceneFilePath = pool };
        var water = new TextureRect { Texture = texture, Material = local, Position = new Vector2(30, 0), Size = new Vector2(12, 12) };
        var foreign = new TextureRect { Texture = texture, Material = local, Position = new Vector2(48, 0), Size = new Vector2(12, 12) };
        layer.AddChild(water);
        layer.AddChild(foreign); // not authored by the scene
        water.Owner = layer;
        PowerSavingBackgrounds.Reduce(background);
        PowerSavingBackgrounds.Reduce(layer);
        viewport.AddChild(background);
        viewport.AddChild(layer);
        await RenderWarmupFrame();
        using var image = viewport.GetTexture().GetImage();
        Color sheetPixel = image.GetPixel(8, 8), waterPixel = image.GetPixel(36, 6), foreignPixel = image.GetPixel(54, 6);
        bool enabled = saving && HasPowerPack;
        Require((sheet.Material != post) == enabled && (water.Material != local) == enabled &&
            (HasPowerPack ? waterPixel.IsEqualApprox(Colors.White) && foreignPixel.IsEqualApprox(Colors.White) :
                sheetPixel.IsEqualApprox(Colors.Red) && waterPixel.IsEqualApprox(Colors.Red) && foreignPixel.IsEqualApprox(Colors.Red)) &&
            foreign.Material == local && water.Texture == texture,
            $"Wrong water layers (saving={saving}): base={image.GetPixel(16, 20)}, post={sheetPixel}, pool={waterPixel}, MOD={foreignPixel}, shared={foreign.Material == local}, texture={water.Texture == texture}.");
        background.Free();
        layer.Free();
    }
}
