using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Commands
{
    public static class VfxCmd
    {
        public static void PlayVfx(Node container, Node effect) => container.AddChild(effect);
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Rooms
{
    public partial class NTreasureRoom : Control
    {
        public Material GoldAtReady;
        public override void _Ready() => GoldAtReady = GetChild<GpuParticles2D>(0).ProcessMaterial;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Vfx.Utilities
{
    public partial class NVfxParticleSystem : Node2D
    {
        public Material ProcessAtReady;
        public override void _Ready() => ProcessAtReady = (GetNodeOrNull<GpuParticles2D>("rock") ?? GetChild<GpuParticles2D>(0)).ProcessMaterial;
    }
}

public partial class Main
{
    // Optional last test: mount just the local pack index. Never instantiate
    // commercial scenes/scripts. Rebuild their process parameters from data,
    // with native texture stand-ins as in the private renderer scan.
    private async Task CheckFloorParticles(Harmony harmony, NGame game)
    {
        string pack = System.Environment.GetEnvironmentVariable("STS2_FRAME_FLOOR_PCK");
        if (string.IsNullOrEmpty(pack)) return;
        Require(ProjectSettings.LoadResourcePack(pack, false), $"Cannot mount floor shader reference: {pack}");
        const string shaderPath = "res://shaders/vfx/particles_floor_collision.gdshader";
        var scan = ResourceLoader.Load<Shader>(shaderPath, "", ResourceLoader.CacheMode.IgnoreDeep);
        var live = ResourceLoader.Load<Shader>(shaderPath);
        Require(scan != null && live != null && scan != live, "Expected separate private and live floor shader resources.");
        // The test assembly is deliberately not a supported game MVID.
        AccessTools.Field(typeof(FloorParticlePatches), "_harmony").SetValue(null, harmony);
        AccessTools.Field(typeof(FloorParticlePatches), "_approvedBuild").SetValue(null, true);
        AccessTools.Method(typeof(FloorParticlePatches), "Install").Invoke(null, null);
        Shader shared = null;
        int count = 0;
        foreach (string effect in new[] { "treasure_room", "blood_wall", "coin_explosion_jumbo", "coin_explosion_regular",
                     "coin_explosion_small", "rock_shatter", "sandy_impact", "slime_impact" })
        {
            bool treasure = effect == "treasure_room";
            string scene = treasure ? "res://scenes/rooms/treasure_room.tscn" : $"res://scenes/vfx/vfx_{effect}.tscn";
            string[] sections = FileAccess.GetFileAsString(scene).Split("\n\n");
            foreach (string block in sections.Where(b => b.Contains("shader = ExtResource(\"floor_collision_shader\")")))
            {
                string id = block.Split('"')[3];
                string node = sections.Single(b => b.Contains($"process_material = SubResource(\"{id}\")")).Split('"')[1];
                using var material = FloorMaterial(scan, scene + "::" + id, block);
                var warm = FloorParticlePatches.WarmupShader(material);
                Require(warm != null && warm != scan && warm.ResourcePath.Length == 0 && warm.GetMode() == Shader.Mode.Particles,
                    $"Expected an unregistered particle program for {scene}/{node}.");
                shared ??= warm;
                Require(shared == warm, $"Private shader scans must converge on one program: {scene}/{node}");
                material.Shader = live;
                Node root = treasure ? new NTreasureRoom() : new NVfxParticleSystem();
                root.SceneFilePath = scene;
                var emitter = new GpuParticles2D { Name = node, ProcessMaterial = material, Emitting = false, OneShot = true };
                var rider = new GpuParticles2D { Name = "Other", ProcessMaterial = material, Emitting = false, OneShot = true };
                root.AddChild(emitter);
                root.AddChild(rider);
                emitter.Owner = rider.Owner = root;
                game.AddChild(root);
                var copy = (ShaderMaterial)emitter.ProcessMaterial;
                var atReady = root is NTreasureRoom room ? room.GoldAtReady : ((NVfxParticleSystem)root).ProcessAtReady;
                Require(copy == atReady && copy != material && copy.Shader == shared && material.Shader == live
                    && rider.ProcessMaterial == material && !emitter.Emitting, $"Wrong pre-emission replacement or shared mutation: {node}");
                foreach (string key in new[] { "floor_rect", "color_ramp", "alpha_curve", "scale_curve", "use_tex_param" })
                {
                    using var expected = material.GetShaderParameter(key);
                    using var actual = copy.GetShaderParameter(key);
                    Require(expected.VariantType == actual.VariantType && (expected.VariantType == Variant.Type.Object
                        ? expected.AsGodotObject() == actual.AsGodotObject() : GD.VarToStr(expected) == GD.VarToStr(actual)),
                        $"Floor particle copy lost {key} on {node}");
                }
                rider.Free();
                if (treasure)
                {
                    CheckFloorSamplers(shared);
                    emitter.Restart();
                    await Frame();
                    await Frame();
                    Require(emitter.Emitting && emitter.ProcessMaterial == copy, "Treasure must still emit with the warmed shader.");
                    CheckRejectedFloorMaterials(material);
                }
                root.Free();
                if (effect == "rock_shatter") CheckFloorCopies(game, scene, material);
                count++;
            }
        }
        Require(count == 9, $"Expected nine original floor emitters, found {count}.");
        GD.Print("PASS: nine original floor emitters, one three-sampler program, isolated pre-emission copies and unsupported material exclusions.");
    }

    private static void CheckFloorCopies(NGame game, string scene, ShaderMaterial original)
    {
        var room = NCombatRoom.Instance = new NCombatRoom();
        game.AddChild(room);
        NVfxParticleSystem Play()
        {
            var root = new NVfxParticleSystem { SceneFilePath = scene };
            foreach (string name in new[] { "smoke", "spark", "rock" })
            {
                var particle = new GpuParticles2D { Name = name, Emitting = false, OneShot = true };
                if (name == "rock") particle.ProcessMaterial = original;
                root.AddChild(particle);
                particle.Owner = root;
            }
            MegaCrit.Sts2.Core.Commands.VfxCmd.PlayVfx(room, root);
            return root;
        }
        ShaderMaterial Hit()
        {
            var root = Play();
            var material = (ShaderMaterial)root.ProcessAtReady;
            root.Free();
            return material;
        }
        try
        {
            var first = Play();
            var initial = (ShaderMaterial)first.ProcessAtReady;
            Require(initial != original && Hit() != initial, "Concurrent floor impacts shared a process material.");
            room.RemoveChild(first);
            Require(Hit() != initial, "Detaching an impact must not release its material.");
            first.Free();
            var next = Hit();
            Require((next == initial) == ExpectPowerSaving, "Completed floor material reuse did not follow power saving.");
            next.SetShaderParameter("color_value", Colors.Magenta);
            var restored = Hit();
            using var tint = restored.GetShaderParameter("color_value");
            Require(restored != next && tint.AsColor() != Colors.Magenta, "A prior hit leaked its tint.");
            using var texture = new CurveTexture { Curve = new Curve() };
            original.SetShaderParameter("scale_curve", texture);
            var changed = Hit();
            using var actual = changed.GetShaderParameter("scale_curve");
            Require(changed != restored && actual.AsGodotObject() == texture, "A changed curve was silently ignored.");
            MegaCrit.Sts2.Core.Modding.ModManager.Modded = true;
            try { Require(Hit() != changed, "A modded game must not lease a floor material."); }
            finally { MegaCrit.Sts2.Core.Modding.ModManager.Modded = false; }
            var foreign = new Harmony("frame-tests.foreign-floor-factory");
            var factory = AccessTools.DeclaredMethod(typeof(MegaCrit.Sts2.Core.Commands.VfxCmd), "PlayVfx");
            foreign.Patch(factory, prefix: new HarmonyMethod(typeof(Main), nameof(ForeignReady)));
            try { Require(Hit() != changed, "A foreign VFX factory must opt out."); }
            finally { foreign.Unpatch(factory, HarmonyPatchType.All, foreign.Id); }
            room.Free();
            room = NCombatRoom.Instance = new NCombatRoom();
            game.AddChild(room);
            Require(Hit() != changed, "Floor impact copies crossed a room boundary.");
        }
        finally { room.Free(); NCombatRoom.Instance = null; }
    }

    private static ShaderMaterial FloorMaterial(Shader shader, string path, string block)
    {
        var material = new ShaderMaterial { Shader = shader };
        material.TakeOverPath(path);
        const string prefix = "shader_parameter/";
        foreach (string line in block.Split('\n'))
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string[] pair = line[prefix.Length..].Split(" = ", 2);
            if (pair[1].StartsWith("SubResource(", StringComparison.Ordinal))
            {
                Texture2D texture = pair[0] == "color_ramp" ? new GradientTexture1D { Gradient = new Gradient() }
                    : new CurveTexture { Curve = new Curve() };
                material.SetShaderParameter(pair[0], texture);
            }
            else
            {
                using var value = GD.StrToVar(pair[1]);
                material.SetShaderParameter(pair[0], value);
            }
        }
        return material;
    }

    private static void CheckFloorSamplers(Shader shader)
    {
        var textures = new HashSet<string>();
        using var uniforms = shader.GetShaderUniformList();
        foreach (var entry in uniforms)
        {
            using var uniform = entry.AsGodotDictionary();
            if (uniform["type"].AsInt32() == (int)Variant.Type.Object) textures.Add(uniform["name"].AsString());
        }
        Require(textures.SetEquals(new[] { "color_ramp", "alpha_curve", "scale_curve" }),
            "Renderer must expose only the three original display samplers.");
    }

    private static void CheckRejectedFloorMaterials(ShaderMaterial material)
    {
        using var custom = (ShaderMaterial)material.Duplicate();
        custom.TakeOverPath("res://mods/custom.tscn::ShaderMaterial_y6pmb");
        Require(FloorParticlePatches.WarmupShader(custom) == null, "An identical MOD material must not be specialized.");
        foreach (string key in new[] { "use_limiter_curve", "has_initial_ramp", "use_emission_curve" })
        {
            material.SetShaderParameter(key, true);
            Require(FloorParticlePatches.WarmupShader(material) == null, $"Unsupported sampler was enabled: {key}");
            material.SetShaderParameter(key, false);
        }
        material.SetShaderParameter("emission_shape", 5);
        Require(FloorParticlePatches.WarmupShader(material) == null, "Directed points need their original emission textures.");
        material.SetShaderParameter("emission_shape", 1);
        using var original = material.GetShaderParameter("use_tex_param");
        using var flags = original.AsGodotArray();
        foreach (int index in new[] { 8, 12, 17 })
        {
            flags[index] = true;
            material.SetShaderParameter("use_tex_param", flags);
            Require(FloorParticlePatches.WarmupShader(material) == null, $"Gold must not accept slot {index}.");
            flags[index] = false;
        }
        flags[17] = 0;
        material.SetShaderParameter("use_tex_param", flags);
        Require(FloorParticlePatches.WarmupShader(material) == null, "Integer zero is not an audited bool slot.");
        flags[17] = false;
        material.SetShaderParameter("use_tex_param", flags);
        Require(FloorParticlePatches.WarmupShader(material) != null, "An eligible material must recover after restoring its flags.");
        var privateShader = ResourceLoader.Load<Shader>(material.Shader.ResourcePath, "", ResourceLoader.CacheMode.IgnoreDeep);
        material.Shader = privateShader;
        Require(FloorParticlePatches.WarmupShader(material) != null, "A reloaded original source must pass validation.");
        privateShader.Code += "\n";
        Require(FloorParticlePatches.WarmupShader(material) == null, "Editing code in place must invalidate its prior approval.");
    }
}
