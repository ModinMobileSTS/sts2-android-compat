using Godot;
using MegaCrit.Sts2.Core.Modding;
using STS2Mobile.Android;
using STS2Mobile.Patches;

public partial class Main
{
    private static void CheckPowerShaderWarmupCpu()
    {
        bool modded = ModManager.Modded;
        try
        {
            ModManager.Modded = false;
            Require(PowerShaderWarmupCpu.Eligible(115, "gl_compatibility") == (AndroidSettingsBridge.PowerSaving ?? true),
                "Combat shader warmup ignored the startup power setting.");
            Require(!PowerShaderWarmupCpu.Eligible(114, "gl_compatibility") && !PowerShaderWarmupCpu.Eligible(0, "gl_compatibility") &&
                !PowerShaderWarmupCpu.Eligible(115, "mobile"), "Combat shader warmup accepted an unknown build or another renderer.");
            ModManager.Modded = true;
            Require(!PowerShaderWarmupCpu.Eligible(115, "gl_compatibility"), "Combat shader warmup accepted a modded run.");
        }
        finally { ModManager.Modded = modded; }

        CheckAnchor(PowerShaderWarmupCpu.Card, PowerShaderWarmupCpu.Bar, "res://shaders/card_ripple.gdshader");
        CheckAnchor(PowerShaderWarmupCpu.Bar, PowerShaderWarmupCpu.Card, "res://scenes/combat/doom_bar.gdshader");

        static void CheckAnchor(string scene, string other, string path)
        {
            using var shader = new Shader { Code = "shader_type canvas_item; uniform float unexpected;" };
            Require(!PowerShaderWarmupCpu.KnownShader(scene, shader), "Combat warmup accepted unrelated shader code.");
            if (!HasPowerPack || !FileAccess.FileExists(path) || !FileAccess.FileExists(scene)) return;
            string host = FileAccess.GetSha256(scene);
            if (host is not ("381dbf1764374be0fa2f9b65c445783100352155167d5062620d123efcdc5659" or
                "e40a04b24a15ff3d8ca3c80bc3df6fe2a1087828ee1dd516905599b0db3d2848")) return;
            shader.Code = FileAccess.GetFileAsString(path);
            Require(PowerShaderWarmupCpu.KnownShader(scene, shader) && !PowerShaderWarmupCpu.KnownShader(other, shader),
                "Combat warmup failed to distinguish the native drawing hosts: " + scene);
            shader.Code += "\nuniform vec4 changed_layout;\n";
            Require(!PowerShaderWarmupCpu.KnownShader(scene, shader), "Combat warmup accepted an altered uniform layout: " + scene);
        }
    }
}
