using Godot;
using STS2Mobile.Patches;

public partial class Main
{
    private void CheckPowerSavingBackgrounds()
    {
        bool saving = System.Environment.GetEnvironmentVariable("STS2_FRAME_POWER_SAVING") == "1";
        int fps = Engine.MaxFps;
        Vector2I screen = GetWindow().Size;
        const string rootPath = "res://scenes/backgrounds/underdocks/underdocks_background.tscn";
        var room = new Control { SceneFilePath = rootPath };
        static T Add<T>(Node parent, Node owner, T child) where T : Node
        {
            parent.AddChild(child);
            child.Owner = owner;
            return child;
        }
        var layer = Add(room, room, new TextureRect { SceneFilePath = "res://scenes/backgrounds/underdocks/layers/underdocks_bg_00_a.tscn" });
        var material = new ParticleProcessMaterial { ParticleFlagDisableZ = true };
        GpuParticles2D Stars(string name) => new() { Name = name, Amount = 101, ProcessMaterial = material, Interpolate = false, FixedFps = 0, SpeedScale = 0.5f, Lifetime = 5 };
        var stars = Add(layer, layer, Stars("stars"));
        var slow = Add(layer, layer, Stars("stars2"));
        slow.FixedFps = 15;
        var mist = Add(layer, layer, new CpuParticles2D { Name = "floorfog3", Amount = 5, Lifetime = 120 });
        var extra = Add(mist, layer, new CpuParticles2D { Name = "floorfog2", Amount = 6 });
        var light = Add(layer, layer, new CpuParticles2D { Name = "little_light_1", Amount = 1 });
        var extraLight = Add(layer, layer, new CpuParticles2D { Name = "little_light_2", Amount = 1 });
        var burst = Add(room, room, Stars("stars_burst"));
        burst.Explosiveness = 1;
        var shot = Add(room, room, Stars("stars_shot"));
        shot.OneShot = true;
        var collision = Add(room, room, Stars("stars_collision"));
        collision.ProcessMaterial = new ParticleProcessMaterial { CollisionMode = ParticleProcessMaterial.CollisionModeEnum.Rigid };
        var custom = Add(room, room, Stars("stars_shader"));
        custom.ProcessMaterial = new ShaderMaterial();
        var foreign = Add(layer, layer, new Control { SceneFilePath = "res://mods/other/background.tscn" });
        var external = Add(foreign, foreign, Stars("stars"));
        var addedLayer = Add(layer, layer, new Control { SceneFilePath = "res://scenes/backgrounds/hive/layers/mod_01.tscn" });
        var unknown = Add(addedLayer, addedLayer, Stars("stars"));
        var dynamic = Stars("stars_late");
        layer.AddChild(dynamic);
        var intent = Add(room, room, Stars("IntentParticle"));
        var effect = new Node2D { SceneFilePath = "res://scenes/vfx/vfx_fire_burst.tscn" };
        var pivot = Add(effect, effect, new Node2D { Name = "center_pivot" });
        var sparks = Add(pivot, effect, Stars("vfx_common_specks"));
        sparks.SceneFilePath = "res://scenes/vfx/common/vfx_common_specks.tscn";
        sparks.OneShot = true;
        sparks.Emitting = false;
        try
        {
            for (int pass = 0; pass < 2; pass++)
            {
                PowerSavingBackgrounds.Reduce(room);
                PowerSavingBackgrounds.ReduceSpecks(effect);
            }
            Require(stars.Amount == (saving ? 51 : 101) && stars.FixedFps == (saving ? 30 : 0) && stars.Interpolate == saving &&
                stars.Emitting && stars.Lifetime == 5 && stars.SpeedScale == 0.5 && stars.ProcessMaterial == material && slow.FixedFps == 15,
                "Ambient density or cadence compounded, accelerated, or mutated the shared material.");
            Require(mist.Visible && mist.Amount == (saving ? 2 : 5) && mist.Lifetime == 120 && extra.Visible != saving && extra.Emitting != saving &&
                light.Visible && extraLight.Visible != saving && extraLight.Emitting != saving, "Nested fog and light reduction lost a parent or left duplicate emitters running.");
            Require(mist.FixedFps == 0, "A stock engine without CPU interpolation must retain smooth motion.");
            foreach (var p in new[] { burst, shot, custom, collision, external, unknown, dynamic, intent })
                Require(p.Amount == 101 && p.FixedFps == 0 && !p.Interpolate && p.Visible, "Modified protected emitter: " + p.Name);
            Require(!sparks.Emitting && sparks.OneShot && sparks.Amount == (saving ? 51 : 101) && sparks.FixedFps == 0 && sparks.Lifetime == 5,
                "Fire burst was started early or resized again during pool reuse.");
            Require(Engine.MaxFps == fps && GetWindow().Size == screen, "Background reduction interfered with the player's frame or display settings.");
            GD.Print($"PASS: power saving backgrounds={saving}, high-refresh motion, nested fog, VFX reuse and non-stock isolation.");
        }
        finally
        {
            effect.Free();
            room.Free();
        }
    }
}
