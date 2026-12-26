using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;

namespace STS2Mobile.Patches;

// The stock floor-collision shader declares 23 vertex samplers. The audited
// scenes in 0.114.0 and 0.115.0 are byte-identical and use at most three.
internal static class FloorParticlePatches
{
    private const string ShaderPath = "res://shaders/vfx/particles_floor_collision.gdshader";
    private const string ShaderHash = "9BD1B55514094A98DD56DA4FA391057B3173E12856CF4C96CF9FC7EB863EC272";
    private const string Treasure = "res://scenes/rooms/treasure_room.tscn";
    private const string Vfx = "res://scenes/vfx/vfx_";
    private const string Sand = Vfx + "sandy_impact.tscn";

    private sealed record Emitter(NodePath Name, string Material, int Shape, bool Scale, bool Alpha)
    {
        // One material per approved subresource, never a node or a live particle system.
        internal ShaderMaterial Copy;
        internal ulong SourceId, RootId, ParticleId;
    }

    private static bool _approvedBuild;
    private static NCombatRoom _room;
    private static StringName[] _uniforms;
    private static MethodInfo[] _guarded;
    private static readonly Dictionary<string, Emitter[]> Scenes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Emitter> Materials = new(StringComparer.Ordinal);
    private static Harmony _harmony;
    private static Shader _source;
    private static Shader _variant;

    // Construct native names only after NGame is ready.
    private static class Names
    {
        internal static readonly NodePath[] Rock = ["smoke", "spark", "rock"],
            Slime = ["Flash", "clumps", "droplets"], Dust = ["ash_dust", "impact_puffs", "floating_puffs", "rock"];
        internal static readonly StringName Slots = "use_tex_param", Shape = "emission_shape",
            Initial = "has_initial_ramp", Emission = "use_emission_curve", Limiter = "use_limiter_curve",
            UseColor = "use_color_ramp", UseAlpha = "use_alpha_curve",
            Color = "color_ramp", Alpha = "alpha_curve", Scale = "scale_curve";
    }

    internal static void Apply(Harmony harmony)
    {
        _approvedBuild = PerformanceGameBuild.Series(typeof(NGame).Assembly) is 114 or 115;
        if (!_approvedBuild) return;
        _harmony = harmony;
        PatchHelper.Patch(harmony, typeof(NGame), nameof(NGame._Ready),
            postfix: PatchHelper.Method(typeof(FloorParticlePatches), nameof(Install)));
    }

    private static void Install()
    {
        if (Scenes.Count != 0 || OS.GetName() != "Android" || RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility")
            return;

        // GoldExplosion is a direct child of the room, not an NVfxParticleSystem.
        // A foreign owner on either Ready must not disable the other family.
        if (Hook(typeof(NTreasureRoom)))
            Register(Treasure, "028d44730855c5e54bcb22165dd8b952d402db7ca4b61935221a9ad074444e71",
                ("GoldExplosion", "y6pmb", 1));
        if (Hook(typeof(NVfxParticleSystem)))
        {
            Register(Vfx + "blood_wall.tscn", "3d09bacf0c2438f3399c0a04c44e36886c8c3ea868f270919a85cd92d4e9cf5e",
                ("blood_splash_bottom2", "hro6w", 1));
            Register(Vfx + "coin_explosion_jumbo.tscn", "dbbb69a5e8191a5b676fc22b24ffc239ee8b10bd59fd71b4d5130b17281f44e7",
                ("Coins", "jkwgt", 0));
            Register(Vfx + "coin_explosion_regular.tscn", "807937b2dfa18809414487dd835afae0b647878dcbe10fcad77a179009de9721",
                ("Coins", "jkwgt", 0));
            Register(Vfx + "coin_explosion_small.tscn", "d0131974f8f2e2c8192b56f77ed847427429b30c809b886bd6be8419e8736572",
                ("Coins", "jkwgt", 0));
            Register(Vfx + "rock_shatter.tscn", "87ff3991b33153c0c0ab96d0b99ce0aa06fae3a18d4c4d599228e592b22d2241",
                ("rock", "jkwgt", 6));
            Register(Sand, "06eff195a22ce8ab9111c6eea4e3266874681c6b307f4a69da69df1894d56a23",
                ("rock", "8gx5o", 6));
            Register(Vfx + "slime_impact.tscn", "ca25228d2b2b2dc80cf8f272d6fa9a478747d1e1cc20ba5dff10942b9871455f",
                ("clumps", "vjqlv", 0), ("droplets", "hdht3", 6));
        }
        PatchHelper.Log($"GLES floor particles: verified {Scenes.Count} scenes, {Materials.Count} emitters.");
    }

    private static bool Hook(Type root)
    {
        var ready = AccessTools.DeclaredMethod(root, nameof(Node._Ready), Type.EmptyTypes);
        if (ready?.ReturnType != typeof(void) || Harmony.GetPatchInfo(ready)?.Owners.Count > 0) return false;
        try
        {
            _harmony.Patch(ready, prefix: new HarmonyMethod(typeof(FloorParticlePatches), nameof(BeforeEmission)));
            return true;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"GLES floor particles unavailable for {root.Name}: {error.Message}");
            return false;
        }
    }

    private static void Register(string scene, string hash, params (string Name, string Id, int Shape)[] specs)
    {
        if (!FileAccess.FileExists(scene) || FileAccess.GetSha256(scene) != hash) return;
        var emitters = new Emitter[specs.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            var (name, id, shape) = specs[i];
            var emitter = new Emitter(name, scene + "::ShaderMaterial_" + id, shape, scene != Treasure, scene != Sand);
            emitters[i] = emitter;
            Materials.Add(emitter.Material, emitter);
        }
        Scenes.Add(scene, emitters);
    }

    private static bool Scripted(GodotObject obj)
    {
        using var script = obj.GetScript();
        return script.VariantType != Variant.Type.Nil;
    }

    private static bool Flag(ShaderMaterial material, StringName name, bool expected = false)
    {
        using var value = material.GetShaderParameter(name);
        // Unset bool uniforms in this shader default to false.
        return value.VariantType == Variant.Type.Nil ? !expected : value.VariantType == Variant.Type.Bool && value.AsBool() == expected;
    }

    private static bool HasTexture(ShaderMaterial material, StringName name)
    {
        using var value = material.GetShaderParameter(name);
        return value.VariantType == Variant.Type.Object && value.AsGodotObject() is Texture2D;
    }

    private static Shader Resolve(ShaderMaterial material, Shader source, Emitter emitter)
    {
        if (Scripted(material) || Scripted(source)) return null;
        using var shape = material.GetShaderParameter(Names.Shape);
        if (shape.VariantType != Variant.Type.Int || shape.AsInt64() != emitter.Shape
            || !Flag(material, Names.Initial) || !Flag(material, Names.Emission) || !Flag(material, Names.Limiter)
            || !Flag(material, Names.UseColor, true) || !Flag(material, Names.UseAlpha, emitter.Alpha)
            || !HasTexture(material, Names.Color) || (emitter.Alpha && !HasTexture(material, Names.Alpha))
            || (emitter.Scale && !HasTexture(material, Names.Scale))) return null;
        using var flags = material.GetShaderParameter(Names.Slots);
        if (flags.VariantType != Variant.Type.Array) return null;
        using var slots = flags.AsGodotArray();
        if (slots.Count != 18) return null;
        for (int i = 0; i < 18; i++)
        {
            using var slot = slots[i];
            if (slot.VariantType != Variant.Type.Bool || slot.AsBool() != (emitter.Scale && i == 8)) return null;
        }

        if (_source == source && _variant != null) return _variant;
        string code = source.Code;
        if (ShaderCodeHash.Compute(code) != ShaderHash) return null;
        if (_variant == null)
        {
            _variant = new Shader { Code = Reduce(code) };
            RenderingServer.ShaderSetPathHint(_variant.GetRid(), ShaderPath + "::gles_floor");
            _variant.Changed += InvalidateVariant;
        }
        if (_source != null) _source.Changed -= Invalidate;
        _source = source;
        source.Changed += Invalidate;
        return _variant;
    }

    private static string Reduce(string code)
    {
        // For this exact source, point-texture emission requires shape 4/5;
        // the other discarded reads require a disabled slot or scalar switch.
        // Orbit's unguarded 3D sample is reachable only with its slot enabled.
        // Alias dead references so even a non-optimizing linker sees 3 samplers.
        var builder = new StringBuilder(code.Length);
        const string declaration = "uniform sampler2D ";
        foreach (var line in code.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(declaration, StringComparison.Ordinal))
            {
                var name = line[declaration.Length..];
                name = name[..name.IndexOfAny(' ', ';')];
                if (name is not ("color_ramp" or "alpha_curve" or "scale_curve"))
                {
                    builder.Append("#define ").Append(name).AppendLine(" scale_curve");
                    continue;
                }
            }
            builder.Append(line).AppendLine();
        }
        return builder.ToString();
    }

    private static void InvalidateVariant()
    {
        _variant.Changed -= InvalidateVariant;
        _variant = null;
    }

    private static void Invalidate()
    {
        _source.Changed -= Invalidate;
        _source = null;
    }

    private static MethodInfo[] GuardedMethods()
    {
        var methods = new List<MethodInfo>();
        const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var method in typeof(NVfxParticleSystem).GetMethods(declared | BindingFlags.Instance))
            if (method.Name is "_Ready" or "TryPlayParticles" or "AfterExpired") methods.Add(method);
        var commands = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Commands.VfxCmd");
        if (commands == null) return Array.Empty<MethodInfo>();
        foreach (var method in commands.GetMethods(declared | BindingFlags.Static))
            if (method.Name.StartsWith("Play", StringComparison.Ordinal)) methods.Add(method);
        return methods.ToArray();
    }

    private static bool CanRetain(Node root, NodePath[] children)
    {
        if (!PowerOptimizationPolicy.StockForBuild(_approvedBuild) || root.GetChildCount(true) != children.Length ||
            NCombatRoom.Instance is not { } room || !GodotObject.IsInstanceValid(room) ||
            !room.IsAncestorOf(root) || room.IsQueuedForDeletion()) return false;
        _guarded ??= GuardedMethods();
        if (_guarded.Length == 0) return false;
        foreach (var method in _guarded)
            if (Harmony.GetPatchInfo(method) is { } patches)
                foreach (var owner in patches.Owners)
                    if (owner != _harmony.Id) return false;
        for (int i = 0; i < children.Length; ++i)
        {
            if (root.GetNodeOrNull<GpuParticles2D>(children[i]) is not { } particle || particle.Owner != root ||
                particle.GetIndex(true) != i || particle.GetChildCount(true) != 0 || Scripted(particle)) return false;
        }
        if (_room != room)
        {
            ReleaseCopies();
            _room = room;
            room.TreeExiting += ReleaseCopies;
        }
        return true;
    }

    private static void ReleaseCopies()
    {
        if (GodotObject.IsInstanceValid(_room)) _room.TreeExiting -= ReleaseCopies;
        _room = null;
        foreach (var spec in Materials.Values) spec.Copy = null;
    }

    // ShaderMaterial.SetShaderParameter doesn't emit Changed. Compare every uniform
    // of the reduced program, including both arrays and the exact texture objects.
    private static bool Matches(ShaderMaterial source, ShaderMaterial copy, Shader variant)
    {
        if (!GodotObject.IsInstanceValid(copy) || copy.Shader != variant || copy.GetReferenceCount() != 1 ||
            copy.ResourcePath.Length != 0 || copy.ResourceLocalToScene || Scripted(copy)) return false;
        if (_uniforms == null)
        {
            using var uniforms = variant.GetShaderUniformList();
            if (uniforms.Count != 77) return false; // 97 original uniforms minus 20 discarded samplers.
            _uniforms = new StringName[uniforms.Count];
            using var key = Variant.From("name");
            for (int i = 0; i < uniforms.Count; i++)
            {
                using var entry = uniforms[i];
                using var info = entry.AsGodotDictionary();
                using var name = info[key];
                _uniforms[i] = name.AsStringName();
            }
        }
        foreach (var name in _uniforms)
        {
            using var a = source.GetShaderParameter(name);
            using var b = copy.GetShaderParameter(name);
            if (a.VariantType != b.VariantType) return false;
            if (a.VariantType == Variant.Type.Array)
            {
                using var left = a.AsGodotArray();
                using var right = b.AsGodotArray();
                if (!left.RecursiveEqual(right)) return false;
                continue;
            }
            bool same = a.VariantType switch
            {
                Variant.Type.Nil => true,
                Variant.Type.Bool => a.AsBool() == b.AsBool(),
                Variant.Type.Int => a.AsInt64() == b.AsInt64(),
                Variant.Type.Float => a.AsDouble() == b.AsDouble(),
                Variant.Type.Vector2 => a.AsVector2() == b.AsVector2(),
                Variant.Type.Vector3 => a.AsVector3() == b.AsVector3(),
                Variant.Type.Vector4 => a.AsVector4() == b.AsVector4(),
                Variant.Type.Color => a.AsColor() == b.AsColor(),
                Variant.Type.Object => a.AsGodotObject() == b.AsGodotObject(),
                _ => false
            };
            if (!same) return false;
        }
        return true;
    }

    private static void BeforeEmission(Node __instance)
    {
        string scene = __instance.SceneFilePath;
        if (!Scenes.TryGetValue(scene, out var emitters)
            || __instance.GetType() != (scene == Treasure ? typeof(NTreasureRoom) : typeof(NVfxParticleSystem))) return;
        bool retain = scene switch
        {
            Vfx + "rock_shatter.tscn" => CanRetain(__instance, Names.Rock),
            Vfx + "slime_impact.tscn" => CanRetain(__instance, Names.Slime),
            Sand => CanRetain(__instance, Names.Dust),
            _ => false
        };
        foreach (var spec in emitters)
        {
            var node = __instance.GetNodeOrNull<GpuParticles2D>(spec.Name);
            if (node == null || node.Owner != __instance || node.SceneFilePath.Length != 0 || Scripted(node)
                || !node.OneShot || node.Emitting || node.ProcessMaterial is not ShaderMaterial original
                || original.ResourcePath != spec.Material || original.Shader is not { ResourcePath: ShaderPath } source
                || Resolve(original, source, spec) is not { } variant) continue;
            // A detach, QueueFree or Finished signal alone never ends ownership.
            // Overlapping hits use the original allocation path, without eviction.
            bool available = retain && !original.ResourceLocalToScene && (spec.Copy == null ||
                (!GodotObject.IsInstanceIdValid(spec.RootId) && !GodotObject.IsInstanceIdValid(spec.ParticleId)));
            ShaderMaterial copy;
            if (available && spec.SourceId == original.GetInstanceId() && Matches(original, spec.Copy, variant))
                copy = spec.Copy;
            else
            {
                copy = (ShaderMaterial)original.Duplicate();
                copy.Shader = variant;
            }
            if (available)
            {
                spec.Copy = copy;
                spec.SourceId = original.GetInstanceId();
                spec.RootId = __instance.GetInstanceId();
                spec.ParticleId = node.GetInstanceId();
            }
            node.ProcessMaterial = copy;
        }
    }

    // The private material scan retains the exact scene::subresource path.
    // Never submit the original over-budget shader or duplicate a material just
    // to warm its program. A rejected scene/hook is excluded from both paths.
    internal static Shader WarmupShader(ShaderMaterial material)
    {
        var source = material.Shader;
        if (source?.ResourcePath != ShaderPath) return source;
        return Materials.TryGetValue(material.ResourcePath, out var emitter) ? Resolve(material, source, emitter) : null;
    }
}
