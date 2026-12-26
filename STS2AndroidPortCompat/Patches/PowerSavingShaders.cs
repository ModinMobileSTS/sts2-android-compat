using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string PowerPrefix = MobileShaders + "power_";
    private static readonly ConditionalWeakTable<Shader, PowerIdentity> PowerIdentities = new();
    private static readonly Dictionary<string, Shader> PowerShaders = new(StringComparer.Ordinal);

    // Never pin a room shader. Shader emits Changed for edits to its code and
    // to included resources. A new instance at the same path is a new input.
    private sealed class PowerIdentity
    {
        private bool _checked;
        private string _name;

        internal PowerIdentity(Shader shader) => shader.Changed += Invalidate;
        private void Invalidate() => _checked = false;

        internal string Resolve(Shader shader)
        {
            if (!_checked)
            {
                _name = Match(shader.Code);
                _checked = true;
            }
            return _name;
        }
    }

    private static string Digest(string code) => ShaderCodeHash.Compute(code.Contains('\r') ? code.ReplaceLineEndings("\n") : code);

    private static string Match(string code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        string name = PowerShaderCatalog.Lookup(Digest(code));
        if (name == null) return null;

        // Shader.Code retains literal includes. Only resolve paths from an
        // audited body, never from arbitrary shader text or a learned record.
        const string include = "#include \"";
        int start = 0;
        while ((start = code.IndexOf(include, start, StringComparison.Ordinal)) >= 0)
        {
            start += include.Length;
            int end = code.IndexOf('"', start);
            string path = code[start..end];
            if (!PowerSavingBackgrounds.IsStock(path) || !ResourceLoader.Exists(path) || ResourceLoader.Load<ShaderInclude>(path) is not { } input ||
                Scripted(input) || !PowerShaderCatalog.KnownInclude(path, Digest(input.Code))) return null;
            start = end + 1;
        }
        return name;
    }

    private static bool StockResource(string path)
    {
        if (path.StartsWith(MobileShaders, StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\') ||
            !(path.StartsWith("res://shaders/", StringComparison.Ordinal) || path.StartsWith("res://materials/", StringComparison.Ordinal) ||
              path.StartsWith("res://scenes/", StringComparison.Ordinal) || path.StartsWith("res://images/", StringComparison.Ordinal))) return false;
        int part = path.IndexOf("::", StringComparison.Ordinal);
        return PowerSavingBackgrounds.IsStock(part < 0 ? path : path[..part]);
    }

    internal static string PowerVariant(ShaderMaterial source)
    {
        if (!PowerSavingEnabled || source is not { Shader: { } shader, NextPass: null } || Scripted(source) || Scripted(shader)) return null;
        string path = shader.ResourcePath;
        string material = source.ResourcePath;
        if (path.Length == 0 && material.Length == 0 || path.Length != 0 && !StockResource(path) ||
            material.Length != 0 && !StockResource(material)) return null;
        return PowerIdentities.GetValue(shader, static s => new PowerIdentity(s)).Resolve(shader);
    }

    private static Shader LoadPowerShader(string name)
    {
        if (PowerShaders.TryGetValue(name, out var shader) && GodotObject.IsInstanceValid(shader)) return shader;
        string path = PowerPrefix + name + ".gdshader";
        if (!ResourceLoader.Exists(path) || ResourceLoader.Load<Shader>(path) is not { } loaded || Scripted(loaded) ||
            loaded.GetMode() != Shader.Mode.CanvasItem) return null;
        PowerShaders[name] = loaded;
        PatchHelper.Log($"Power saving shader: {name}");
        return loaded;
    }

    // Native GLES private scans deliberately don't claim resource paths. A
    // matching program here authorizes precompilation, not a live replacement.
    internal static Shader PowerWarmupShader(Shader shader)
    {
        if (!PowerSavingEnabled || shader.GetMode() != Shader.Mode.CanvasItem || Scripted(shader)) return null;
        string path = shader.ResourcePath;
        if (path.Length != 0 && !StockResource(path)) return null;
        string name = Match(shader.Code);
        return name == null ? null : LoadPowerShader(name);
    }

    private static bool TryPowerMaterial(ShaderMaterial source, string name, out ShaderMaterial copy)
    {
        copy = null;
        return PowerVariant(source) == name && CopyPowerMaterial(source, name, out copy);
    }

    private static bool CopyPowerMaterial(ShaderMaterial source, string name, out ShaderMaterial copy)
    {
        copy = null;
        if (name == null || LoadPowerShader(name) is not { } shader) return false;
        // Retain the actual textures, animated parameters and custom curves.
        copy = (ShaderMaterial)source.Duplicate();
        copy.Shader = shader;
        return true;
    }
}
