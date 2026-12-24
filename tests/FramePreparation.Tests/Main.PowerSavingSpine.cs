using System.IO;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using STS2Mobile.Android;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Nodes.Combat
{
    // Stand in only for the game binding. Lifecycle, user signals, resources,
    // controller scripts and rendering are native Godot, not a simulated tree.
    public partial class NCreatureVisuals : Node2D
    {
        public sealed record Binding(GodotObject BoundObject);
        public Binding SpineBody { get; private set; }
        public override void _Ready()
        {
            var body = GetNode<Node2D>("Visuals");
            SpineBody = body.HasSignal("animation_event") ? new Binding(body) : null;
        }
    }
}

public partial class Main
{
    private static T AddArt<T>(Node owner, Node parent, T child) where T : Node
    {
        parent.AddChild(child);
        child.Owner = owner;
        return child;
    }

    private static NCreatureVisuals CreatureArt(string path, out Node2D body, bool spine = true)
    {
        var actor = new NCreatureVisuals { SceneFilePath = path };
        body = AddArt(actor, actor, new Node2D { Name = "Visuals" });
        if (spine)
        {
            body.AddUserSignal("animation_event");
            body.AddUserSignal("animation_completed");
        }
        return actor;
    }

    private async Task CheckPowerSavingSpine(NGame game)
    {
        bool saving = System.Environment.GetEnvironmentVariable("STS2_FRAME_POWER_SAVING") == "1";
        bool compatibility = AndroidSettingsBridge.Enabled;
        int fps = Engine.MaxFps;
        var viewport = new SubViewport { Size = new Vector2I(96, 64), World2D = new World2D(), Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        game.AddChild(viewport);
        try
        {
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            var menu = new NMainMenu();
            game.AddChild(menu);
            menu.Free();
            CheckSpineSand(viewport, saving);
            CheckSpineModEmitters(viewport, saving);
            await CheckSpineFire(viewport, saving);
            Require(Engine.MaxFps == fps, "Spine art reduction must not change the frame limit.");
            GD.Print($"PASS: power saving Spine={saving}; stock sand, MOD emitters, reentry, attack/death signals and GLES flame pixels.");
        }
        finally
        {
            viewport.Free();
            AndroidSettingsBridge.Enabled = compatibility;
            ShaderCompatibilityPatches.RefreshSettings();
        }
    }

    private static void CheckSpineSand(SubViewport viewport, bool saving)
    {
        var actor = CreatureArt("res://scenes/creature_visuals/the_insatiable.tscn", out var body);
        var slot = AddArt(actor, body, new Node2D { Name = "SandSlotNode" });
        var ground = AddArt(actor, slot, new Node2D { Name = "GroundSandMasterTransform", Position = new Vector2(7, 6) });
        using var shared = new CanvasItemMaterial { ParticlesAnimation = true, ParticlesAnimHFrames = 4 };
        var sand = new CpuParticles2D[5];
        for (int i = 0; i < sand.Length; ++i)
        {
            bool cloud = i < 3;
            sand[i] = AddArt(actor, ground, new CpuParticles2D { Name = cloud ? "sand clouds" + (i + 2) : "sand" + i,
                Amount = cloud ? 150 : 100, Material = cloud ? shared : null, Lifetime = cloud ? 1 : 0.5,
                Preprocess = cloud ? 1 : 5, LocalCoords = true, FixedFps = 0 });
        }
        var saliva = AddArt(actor, body, new CpuParticles2D { Name = "SalivaCloudParticles", Amount = 50, Emitting = false, Material = shared });
        var blast = AddArt(actor, body, new GpuParticles2D { Name = "BaseBlastParticles", Amount = 1000, Emitting = false,
            ProcessMaterial = new ParticleProcessMaterial(), FixedFps = 0 });
        int attacks = 0, deaths = 0;
        body.Connect("animation_event", Callable.From(() => { ++attacks; saliva.Restart(); blast.Emitting = true; }));
        body.Connect("animation_completed", Callable.From(() =>
        {
            ++deaths;
            saliva.Emitting = blast.Emitting = false;
            foreach (var p in sand) p.Emitting = false;
        }));
        for (int pass = 1; pass <= 2; ++pass)
        {
            viewport.AddChild(actor);
            int total = 0;
            foreach (var p in sand)
            {
                Require(p.Visible && p.Emitting && p.FixedFps == 0 && p.LocalCoords && p.GetParent() == ground,
                    "Continuous sand lost its transform, playback or native frame rate.");
                total += p.Amount;
            }
            Require(total == (saving ? 80 : 650) && sand[0].Material == shared && sand[4].Lifetime == 0.5 && sand[4].Preprocess == 5 &&
                ground.Position == new Vector2(7, 6) && !saliva.Emitting && !blast.Emitting,
                "Sand reduction compounded, changed phase or prematurely started an attack.");
            body.EmitSignal("animation_event");
            Require(attacks == pass && saliva.Emitting && blast.Emitting && saliva.Material == shared && shared.ParticlesAnimHFrames == 4 &&
                saliva.Amount == 50 && blast.Amount == 1000 && blast.FixedFps == 0, "Attack signal or shared particle material was intercepted.");
            body.EmitSignal("animation_completed");
            Require(deaths == pass && !saliva.Emitting && !blast.Emitting && !sand[0].Emitting,
                "The original death controller must still stop the emitters.");
            viewport.RemoveChild(actor);
            if (pass == 1)
            {
                foreach (var p in sand) p.Emitting = true;
                actor.RequestReady();
            }
        }
        actor.Free();
    }

    private static void CheckSpineModEmitters(SubViewport viewport, bool saving)
    {
        using var process = new ParticleProcessMaterial { ParticleFlagDisableZ = true };
        var actor = CreatureArt("res://mods/Example/人物/warrior.tscn", out var body);
        var slot = AddArt(actor, body, new Node2D { Name = "CloakBone" });
        GpuParticles2D Dust(string name) => new() { Name = name, ProcessMaterial = process, Amount = 48, FixedFps = 90,
            Interpolate = false, SpeedScale = 0.75, Lifetime = 3 };
        var dust = AddArt(actor, slot, Dust("Ambient_Dust_Particles"));
        var mist = AddArt(actor, slot, new CpuParticles2D { Name = "AmbientMist", Amount = 80, FixedFps = 60 });
        var shot = AddArt(actor, slot, Dust("ambient dust2"));
        shot.OneShot = true;
        var burst = AddArt(actor, slot, Dust("ambient dust3"));
        burst.Explosiveness = 0.5f;
        var custom = AddArt(actor, slot, Dust("ambient dust4"));
        custom.Material = new ShaderMaterial();
        var collision = AddArt(actor, slot, Dust("ambient dust5"));
        collision.ProcessMaterial = new ParticleProcessMaterial { CollisionMode = ParticleProcessMaterial.CollisionModeEnum.Rigid };
        var paused = AddArt(actor, slot, Dust("ambient dust6"));
        paused.Emitting = false;
        var watched = AddArt(actor, slot, Dust("ambient dust7"));
        int finished = 0;
        watched.Finished += () => ++finished;
        var nested = AddArt(actor, slot, Dust("ambient dust8"));
        nested.AddChild(new Node2D());
        var dynamic = Dust("ambient dust9");
        slot.AddChild(dynamic);
        var attack = AddArt(actor, slot, Dust("AttackDust"));
        attack.Preprocess = 1;
        var intent = AddArt(actor, actor, Dust("AmbientDust"));
        var otherScene = AddArt(actor, slot, Dust("ambient dust10"));
        otherScene.SceneFilePath = "res://mods/Example/hit_effect.tscn";
        viewport.AddChild(actor);
        Require(dust.Amount == (saving ? 12 : 48) && mist.Amount == (saving ? 16 : 80) && mist.FixedFps == 60 &&
            dust.FixedFps == 90 && !dust.Interpolate && dust.Lifetime == 3 && dust.SpeedScale == 0.75 && dust.ProcessMaterial == process,
            "MOD ambient density must follow the startup switch, not the shader switch, without retiming particles.");
        foreach (var p in new[] { shot, burst, custom, collision, paused, watched, nested, dynamic, attack, intent, otherScene })
            Require(p.Amount == 48 && !p.Interpolate && p.FixedFps == 90, "Reduced a protected MOD emitter: " + p.Name);
        watched.EmitSignal(GpuParticles2D.SignalName.Finished);
        Require(finished == 1 && !paused.Emitting, "A particle completion observer or dormant effect changed.");
        actor.Free();

        using var script = new GDScript { SourceCode = "extends CPUParticles2D\nfunc _ready():\n    amount = 99\n" };
        Require(script.Reload() == Error.Ok, "Could not create scripted particle.");
        foreach (bool spine in new[] { false, true })
        {
            var guarded = CreatureArt("res://Example/other.tscn", out var rig, spine);
            var smoke = AddArt(guarded, rig, new CpuParticles2D { Name = "AmbientSmoke", Amount = 120 });
            if (spine) smoke.SetScript(script);
            viewport.AddChild(guarded);
            Require(smoke.Amount == (spine ? 99 : 120), "Script-owned or non-Spine art must not be rewritten.");
            guarded.Free();
        }
    }

    private static Shader SpineShader(string name)
    {
        using var reader = new StreamReader(typeof(Main).Assembly.GetManifestResourceStream(name));
        var shader = new Shader { Code = reader.ReadToEnd() };
        shader.TakeOverPath("res://shaders/mobile_compat/" + name + ".gdshader");
        return shader;
    }

    // The optional final floor test mounts the original pack. Check the same
    // generated shader identity used in a live game, without loading its scripts.
    private static void CheckOriginalSpineShader(NGame game)
    {
        if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("STS2_FRAME_FLOOR_PCK"))) return;
        bool saving = System.Environment.GetEnvironmentVariable("STS2_FRAME_POWER_SAVING") == "1";
        const string scene = "res://scenes/creature_visuals/ironclad.tscn";
        var original = ResourceLoader.Load<Shader>("res://shaders/vfx/vfx_stepped_shader_fire_flat.tres");
        Require(original != null, "Could not read the original stepped flame shader.");
        using var variant = SpineShader("spine_flame_compat");
        using var texture = RenderWarmupWhiteTexture();
        using var shared = new ShaderMaterial { Shader = original };
        shared.TakeOverPath(scene + "::ShaderMaterial_xlhoc");
        shared.SetShaderParameter("Noise1Texture", texture);
        shared.SetShaderParameter("NoiseMask", texture);
        var actor = CreatureArt(scene, out var body);
        var eye = AddArt(actor, body, new TextureRect { Name = "EyeFire", Texture = texture, Material = shared });
        game.AddChild(actor);
        Require(((ShaderMaterial)eye.Material).Shader == (saving ? variant : original) && shared.Shader == original,
            "The original Ironclad shader must resolve independently of the deferred compatibility pass.");
        actor.Free();
    }

    private async Task CheckSpineFire(SubViewport viewport, bool saving)
    {
        using var flat = SpineShader("stepped_fire_flat_compat");
        using var dark = SpineShader("stepped_fire_dark_compat");
        using var additive = SpineShader("stepped_fire_add_compat");
        using var glow = SpineShader("fire_shader_1_compat");
        using var flame = SpineShader("spine_flame_compat");
        using var eyes = SpineShader("spine_eye_fire_compat");
        using var white = RenderWarmupWhiteTexture();
        using var grayImage = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        grayImage.Fill(new Color(0.6f, 0.6f, 0.6f));
        using var gray = ImageTexture.CreateFromImage(grayImage);
        ShaderMaterial Fire(string path, Shader shader)
        {
            var material = new ShaderMaterial { Shader = shader };
            material.TakeOverPath(path);
            material.SetShaderParameter("Noise1Texture", white);
            material.SetShaderParameter("Noise2Texture", gray);
            material.SetShaderParameter("NoiseMask", white);
            material.SetShaderParameter("Distortion1Strength", 0.1f);
            material.SetShaderParameter("Distortion2Strength", 0.2f);
            material.SetShaderParameter("OuterColor", shader == flat ? Colors.Red : Colors.Blue);
            material.SetShaderParameter("InnerColor", shader == flat ? Colors.Blue : shader == dark ? Colors.White : Colors.Black);
            material.SetShaderParameter("InnerColorStep", new Vector2(0.75f, 0.85f));
            return material;
        }

        const string scene = "res://scenes/creature_visuals/ironclad.tscn";
        using var shared = Fire(scene + "::ShaderMaterial_xlhoc", flat);
        var actor = CreatureArt(scene, out var body);
        var slot = AddArt(actor, body, new Node2D { Name = "EyeSlot", Material = shared });
        var eye = AddArt(actor, slot, new TextureRect { Name = "EyeFire", Material = shared, Texture = white, Size = white.GetSize(), Visible = false });
        var rider = AddArt(actor, slot, new TextureRect { Name = "IntentFire", Material = shared, Texture = white, Size = white.GetSize(), Position = new Vector2(16, 0) });
        body.Connect("animation_event", Callable.From(() => eye.Visible = true));
        body.Connect("animation_completed", Callable.From(() => eye.Visible = false));
        viewport.AddChild(new ColorRect { Color = Colors.Black, Size = viewport.Size });
        viewport.AddChild(actor);
        Require(!eye.Visible && slot.Material == shared && rider.Material == shared && shared.Shader == flat &&
            (eye.Material != shared) == saving && ((ShaderMaterial)eye.Material).Shader == (saving ? flame : flat),
            "Only the eye's draw may change, not its visibility, slot, shared resource or unrelated use.");

        const string mod = "res://ASeparatePack/fire.tscn";
        var other = CreatureArt(mod, out var rig);
        using var core = Fire(mod + "::ShaderMaterial_core", dark);
        using var rim = Fire(mod + "::ShaderMaterial_rim", additive);
        using var unknown = new Shader { Code = flat.Code };
        unknown.TakeOverPath("res://mods/Example/custom.gdshader");
        using var external = Fire(mod + "::ShaderMaterial_unknown", unknown);
        var custom = AddArt(other, rig, new TextureRect { Name = "EyeFire", Material = external, Texture = white, Visible = false });
        var head = AddArt(other, rig, new Sprite2D { Name = "SteppedFireMix_dark", Material = core, Texture = white, Position = new Vector2(40, 6) });
        var halo = AddArt(other, rig, new Sprite2D { Name = "SteppedFireAdd1", Material = rim, Texture = white, Position = new Vector2(56, 6) });
        using var pupil = new ShaderMaterial { Shader = glow };
        pupil.TakeOverPath(mod + "::ShaderMaterial_eye");
        foreach (string sampler in new[] { "NoiseTexture1", "NoiseTexture2", "MaskNoiseTexture", "Shape_Mask", "top_gradient" })
            pupil.SetShaderParameter(sampler, white);
        pupil.SetShaderParameter("ColorParameter", Colors.Green);
        var pupilArt = AddArt(other, rig, new ColorRect { Name = "eye_fire", Material = pupil, Size = new Vector2(12, 12), Position = new Vector2(64, 0) });
        viewport.AddChild(other);
        using var oldWarp = rim.GetShaderParameter("Distortion1Strength");
        using var warp = ((ShaderMaterial)halo.Material).GetShaderParameter("Distortion1Strength");
        Require(((ShaderMaterial)head.Material).Shader == (saving ? flame : dark) && ((ShaderMaterial)pupilArt.Material).Shader == (saving ? eyes : glow) &&
            (halo.Material != rim) == saving && oldWarp.AsSingle() == 0.1f && warp.AsSingle() == (saving ? 0 : 0.1f) && custom.Material == external,
            "Decorative MOD flame variants must retain the original blend families and leave the shared warp intact.");
        body.EmitSignal("animation_event");
        await RenderWarmupFrame();
        using (var image = viewport.GetTexture().GetImage())
            Require(eye.Visible && image.GetPixel(6, 6).IsEqualApprox(saving ? Colors.Magenta : Colors.Red) &&
                image.GetPixel(22, 6).IsEqualApprox(Colors.Red) && image.GetPixel(40, 6).IsEqualApprox(Colors.Blue) &&
                image.GetPixel(56, 6).IsEqualApprox(Colors.Blue) && image.GetPixel(70, 6).IsEqualApprox(Colors.Green),
                "The cast should show the animated flame without changing its shared neighbour, dark core, additive rim or eye glow.");
        body.EmitSignal("animation_completed");
        await RenderWarmupFrame();
        using (var image = viewport.GetTexture().GetImage())
            Require(!eye.Visible && image.GetPixel(6, 6).IsEqualApprox(Colors.Black), "Clear/death must hide the same eye node after optimization.");
        actor.Free();
        other.Free();

        using var script = new GDScript { SourceCode = """
            extends Node
            var cached: ShaderMaterial
            func _ready():
                cached = get_node("../../EyeFire").material
            func attack():
                cached.set_shader_parameter("OuterColor", Color.GREEN)
            """ };
        Require(script.Reload() == Error.Ok, "Could not create an external material controller.");
        var controlled = CreatureArt(scene, out var scriptedRig);
        var leaf = AddArt(controlled, scriptedRig, new TextureRect { Name = "EyeFire", Material = shared, Texture = white });
        var holder = AddArt(controlled, scriptedRig, new Node());
        var controller = AddArt(controlled, holder, new Node());
        controller.SetScript(script);
        viewport.AddChild(controlled);
        controller.Call("attack").Dispose();
        using var tint = ((ShaderMaterial)leaf.Material).GetShaderParameter("OuterColor");
        Require(leaf.Material == shared && tint.AsColor() == Colors.Green, "A sibling script's cached material was detached from its attack.");
        controlled.Free();
    }
}
