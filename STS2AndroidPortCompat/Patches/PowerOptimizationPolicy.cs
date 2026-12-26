using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

internal static class PowerOptimizationPolicy
{
    // The game's module identity is immutable. Don't allocate assembly names and MVIDs per frame.
    private static readonly bool Compatible = PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly);

    internal static bool Enabled => EnabledForBuild(Compatible);
    internal static bool StockOnly => StockForBuild(Compatible);

    internal static bool EnabledForBuild(bool compatible) => ShaderCompatibilityPatches.PowerSavingEnabled && compatible;

    // MOD initialization may finish after patch installation. Check at the point of use.
    internal static bool StockForBuild(bool compatible) => EnabledForBuild(compatible) && !ModManager.IsRunningModded();
}
