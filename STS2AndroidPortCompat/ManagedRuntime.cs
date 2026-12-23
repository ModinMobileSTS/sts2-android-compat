namespace STS2Mobile;

internal static class ManagedRuntime
{
    // Android Mono and CoreCLR report the same .NET framework and CoreLib name.
    // Probe the loaded VM's own CoreLib, never OS, an optional native library
    // on disk, or MonoMod's cached (and potentially overridden) runtime kind.
    internal static readonly bool IsMono = typeof(object).Assembly.GetType("Mono.RuntimeStructs") != null
        || typeof(object).Assembly.GetType("Mono.Runtime") != null;
}
