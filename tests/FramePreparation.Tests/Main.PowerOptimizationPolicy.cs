using System;
using System.Linq;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using Mono.Cecil;
using STS2Mobile.Android;
using STS2Mobile.Patches;

public partial class Main
{
    private static void CheckPowerOptimizationPolicy()
    {
        // The fixture NGame is not a recognized game assembly. Never authorize it globally.
        Require(!PowerOptimizationPolicy.Enabled && !PowerOptimizationPolicy.StockOnly,
            "Power optimizations admitted an unknown game build");

        var setting = AndroidSettingsBridge.PowerSaving;
        bool modded = ModManager.Modded;
        try
        {
            // STS2_FRAME_POWER_SAVING is unset, 0 or 1 in separate processes. Neither a
            // later settings change nor a late MOD load may change the startup switch.
            AndroidSettingsBridge.PowerSaving = !ExpectPowerSaving;
            ModManager.Modded = false;
            Require(PowerOptimizationPolicy.EnabledForBuild(true) == ExpectPowerSaving &&
                PowerOptimizationPolicy.StockForBuild(true) == ExpectPowerSaving,
                "Compatible game did not honor the startup power setting");
            ModManager.Modded = true;
            Require(!PowerOptimizationPolicy.StockForBuild(true) &&
                PowerOptimizationPolicy.EnabledForBuild(true) == ExpectPowerSaving,
                "A MOD must disable only stock-only optimizations");
            ModManager.Modded = false;
            Require(PowerOptimizationPolicy.StockForBuild(true) == ExpectPowerSaving,
                "Stock-only optimizations retained stale MOD state");
        }
        finally
        {
            ModManager.Modded = modded;
            AndroidSettingsBridge.PowerSaving = setting;
        }

        // Include legacy targets in the same read-only reference set as CheckOriginalContracts.
        var references = Environment.GetEnvironmentVariable("STS2_FRAME_REFERENCE_DLLS");
        if (string.IsNullOrWhiteSpace(references)) return;
        foreach (string path in references.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            using var module = ModuleDefinition.ReadModule(path);
            Require(module.GetType(typeof(NGame).FullName) != null &&
                module.GetType(typeof(ModManager).FullName)?.Methods.Any(method =>
                    method.Name == nameof(ModManager.IsRunningModded) && method.IsPublic && method.IsStatic &&
                    !method.HasParameters && method.ReturnType.MetadataType == MetadataType.Boolean) == true,
                $"Unsupported power optimization policy API: {path}");
        }
    }
}
