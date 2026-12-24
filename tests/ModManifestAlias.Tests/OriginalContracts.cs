#if ORIGINAL
using System;
using System.Reflection;
using System.Text.Json.Serialization;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using STS2Mobile;
using STS2Mobile.Patches;

// -p:CompatReferenceDir=... : check the supplied original game, without
// invoking its startup, touching a MOD directory or calling native Godot.
internal static class OriginalContracts
{
    private static void Main()
    {
        foreach (var (field, key) in new[] { ("hasDll", "has_dll"), ("hasPck", "has_pck") })
            if (typeof(ModManifest).GetField(field)?.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name != key)
                throw new InvalidOperationException($"Unexpected manifest declaration for {key}");

        var harmony = new Harmony("tests.original-loader");
        foreach (var name in new[] { "TryLoadMod", "LoadExtraDlls", "LoadExtraPcks" })
        {
            var method = PatchHelper.Method(typeof(ModManager), name);
            if (name != "TryLoadMod")
            {
                bool declared = typeof(ModManifest).GetField(name == "LoadExtraDlls" ? "extraDlls" : "extraPcks") != null;
                if (declared != (method != null)) throw new InvalidOperationException($"Unrecognized {name} contract");
                if (!declared) continue;
            }
            // Exercise the real emitter as well as the transpiler's checks on
            // the probe/initializer shape. Do not run the game or any mods.
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(ModLoadEvidence), nameof(ModLoadEvidence.Transpile)));
        }
        Console.WriteLine($"PASS: manifest declarations and original loader IL {typeof(ModManager).Module.ModuleVersionId}");
    }
}
#endif
