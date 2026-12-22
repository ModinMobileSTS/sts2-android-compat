using System;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;

namespace STS2Mobile.Patches;

// The stock floor-collision particle shader exceeds the GLES vertex sampler
// limit even though both materials in this scene have only the scale curve on.
internal static class FloorParticlePatches
{
    private const string ScenePath = "res://scenes/vfx/vfx_slime_impact.tscn";
    private const string ShaderPath = "res://shaders/vfx/particles_floor_collision.gdshader";
    private const string SceneHash = "ca25228d2b2b2dc80cf8f272d6fa9a478747d1e1cc20ba5dff10942b9871455f";
    private const string ShaderHash = "9bd1b55514094a98dd56da4fa391057b3173e12856cf4c96cf9fc7eb863ec272";
    private static Harmony _harmony;
    private static Shader _source;
    private static Shader _variant;
    private static bool _installed;
    private static bool _reported;

    internal static void Apply(Harmony harmony)
    {
        // Earlier PCKs do not contain the floor-collision shader.
        if (PerformanceGameBuild.Series(typeof(NGame).Assembly) < 114) return;
        _harmony = harmony;
        PatchHelper.Patch(harmony, typeof(NGame), nameof(NGame._Ready),
            postfix: PatchHelper.Method(typeof(FloorParticlePatches), nameof(Install)));
    }

    private static void Install()
    {
        if (_installed || OS.GetName() != "Android" || RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility"
            || !FileAccess.FileExists(ScenePath) || FileAccess.GetSha256(ScenePath) != SceneHash)
            return;
        try
        {
            var ready = AccessTools.DeclaredMethod(typeof(NVfxParticleSystem), nameof(NVfxParticleSystem._Ready), Type.EmptyTypes);
            if (ready?.ReturnType != typeof(void) || Harmony.GetPatchInfo(ready)?.Owners.Count > 0) return;
            PatchHelper.PatchCritical(_harmony, typeof(NVfxParticleSystem), nameof(NVfxParticleSystem._Ready),
                flags: BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                prefix: PatchHelper.Method(typeof(FloorParticlePatches), nameof(BeforeEmission)));
            _installed = true;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"GLES floor particles unavailable: {error.Message}");
        }
    }

    private static Shader Resolve(Shader source)
    {
        if (source == null || source.ResourcePath != ShaderPath)
            return null;
        if (_source == source)
            return _variant;
        string code = source.Code;
        if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code))) != ShaderHash)
            return null;
        // These nine uniforms each have one read, guarded by its own disabled
        // use_tex_param slot. Keep the expressions type-correct without counting
        // the unreachable samplers against the driver's link-time limit.
        var builder = new StringBuilder(code.Length);
        const string declaration = "uniform sampler2D ";
        foreach (var line in code.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(declaration, StringComparison.Ordinal))
            {
                var name = line[declaration.Length..];
                name = name[..name.IndexOfAny(' ', ';')];
                if (name is "angular_velocity_texture" or "linear_accel_texture" or "radial_accel_texture"
                    or "tangent_accel_texture" or "damping_texture" or "angle_texture" or "hue_rot_curve"
                    or "animation_speed_curve" or "animation_offset_curve")
                {
                    builder.Append("#define ").Append(name).AppendLine(" scale_curve");
                    continue;
                }
            }
            builder.Append(line).AppendLine();
        }
        _variant ??= new Shader { Code = builder.ToString() };
        _source = source;
        source.Changed += Invalidate;
        return _variant;
    }

    private static void Invalidate()
    {
        _source.Changed -= Invalidate;
        _source = null;
    }

    private static ShaderMaterial Specialize(ShaderMaterial material)
    {
        if (material == null || material.GetScript().VariantType != Variant.Type.Nil)
            return null;
        using var flags = material.GetShaderParameter("use_tex_param");
        if (flags.VariantType != Variant.Type.Array)
            return null;
        using var slots = flags.AsGodotArray();
        if (slots.Count != 18)
            return null;
        for (int i = 0; i < 18; i++)
        {
            using var slot = slots[i];
            if (slot.VariantType != Variant.Type.Bool || slot.AsBool() != (i == 8))
                return null;
        }
        var variant = Resolve(material.Shader);
        if (variant == null)
            return null;
        var copy = (ShaderMaterial)material.Duplicate();
        copy.Shader = variant;
        return copy;
    }

    private static void BeforeEmission(NVfxParticleSystem __instance)
    {
        if (__instance.SceneFilePath != ScenePath)
            return;
        int changed = 0;
        for (int i = 0; i < __instance.GetChildCount(); i++)
        {
            if (__instance.GetChild(i) is not GpuParticles2D emitter || emitter.GetScript().VariantType != Variant.Type.Nil
                || emitter.ProcessMaterial is not ShaderMaterial original || Specialize(original) is not { } copy)
                continue;
            emitter.ProcessMaterial = copy;
            changed++;
        }
        if (!_reported)
        {
            PatchHelper.Log($"GLES floor particles: specialized {changed} emitters before emission.");
            _reported = true;
        }
    }

    // Use exactly the same checked program as the emitter. Never submit the
    // original out-of-budget shader to a driver just to populate a cache.
    internal static Shader WarmupShader(ShaderMaterial material)
    {
        if (material.Shader?.ResourcePath != ShaderPath) return material.Shader;
        if (!_installed) return null;
        using var copy = Specialize(material);
        return copy?.Shader;
    }
}
