using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using HarmonyLib;
using Mono.Cecil;
using STS2Mobile.Patches;

internal static class ModImageTests
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static byte[] Image(TargetArchitecture machine)
    {
        using var module = ModuleDefinition.CreateModule("CardPack", new ModuleParameters
        {
            Kind = ModuleKind.Dll, Architecture = machine
        });
        using var stream = new MemoryStream();
        module.Write(stream);
        return stream.ToArray();
    }

    internal static void Run(Harmony harmony)
    {
        var root = Directory.CreateTempSubdirectory("coreclr-mod-images-");
        var context = new AssemblyLoadContext("mod-images", isCollectible: true);
        try
        {
            string mods = Path.Combine(root.FullName, "instances", "one", "mods");
            string dir = Directory.CreateDirectory(Path.Combine(mods, "workshop", "public-beta", "42")).FullName;
            string cache = Path.Combine(root.FullName, "cache");
            string main = Path.Combine(dir, "CardPack.dll");
            string dependency = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "shared")).FullName, "CardPack.dll");
            string other = Path.Combine(Directory.CreateDirectory(mods + "-other").FullName, "Other.dll");
            var desktop = Image(TargetArchitecture.AMD64);
            var any = Image(TargetArchitecture.I386);
            var headers = new PEHeaders(new MemoryStream(desktop));
            int machine = headers.CoffHeaderStartOffset;
            int cli = headers.CorHeaderStartOffset;
            int optional = machine + 20;
            var arm = (byte[])desktop.Clone();
            arm[machine + 1] = 0xaa;
            File.WriteAllBytes(other, desktop);
            File.WriteAllBytes(main, desktop);
            File.WriteAllBytes(dependency, desktop);
            CoreClrModImages.Install(harmony, mods, cache);
            Require(CoreClrModImages.Resolve(other) == other, "Escaped the selected MOD scope");
            var linked = File.CreateSymbolicLink(Path.Combine(dir, "Linked.dll"), other);
            var linkedDir = Directory.CreateSymbolicLink(Path.Combine(dir, "Linked"), Path.GetDirectoryName(other));
            var outside = Path.Combine(linkedDir.FullName, "Other.dll");
            Require(CoreClrModImages.Resolve(linked.FullName) == linked.FullName && CoreClrModImages.Resolve(outside) == outside,
                "Followed MOD symlink");
            string invalid = Path.Combine(dir, "Other.dll");
            void Reject(byte[] bytes)
            {
                File.WriteAllBytes(invalid, bytes);
                Require(CoreClrModImages.Resolve(invalid) == invalid && File.ReadAllBytes(invalid).SequenceEqual(bytes),
                    "Rewrote a nonportable or invalid image");
            }
            Reject(any);
            Reject(arm);
            Reject(desktop[..100]);
            // Native entry, certificate, mixed mode, strong name, ReadyToRun, no CLI, no metadata.
            foreach (int offset in new[] { optional + 16, optional + 144, cli + 16, cli + 32, cli + 64, optional + 224, cli + 8 })
            {
                var edited = (byte[])desktop.Clone();
                edited[offset] ^= 1;
                Reject(edited);
            }
            Require(!Directory.Exists(cache), "Prepared unrelated, disabled or ineligible MODs");

            // The host actually calls the patched loader. x64 must reject the redirected
            // ARM64 file, not silently succeed on the compatible original.
            try
            {
                var loaded = context.LoadFromAssemblyPath(main);
                Require(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && loaded.Location == main,
                    "Load bypassed the adapted image or lost the original MOD path");
            }
            catch (FileLoadException e) when (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            {
                Require(Path.GetDirectoryName(e.FileName) == cache, "The binder did not receive the cache path");
            }
            var slot = Directory.GetFiles(cache, "*.dll").Single();
            Require(File.ReadAllBytes(slot).SequenceEqual(arm) && File.ReadAllBytes(main).SequenceEqual(desktop),
                "Expected only a Machine word change in a private copy");
            var timestamp = DateTime.UtcNow.AddDays(-1);
            File.SetLastWriteTimeUtc(slot, timestamp);
            var before = File.GetLastWriteTimeUtc(slot);
            Require(CoreClrModImages.Resolve(main) == slot && File.GetLastWriteTimeUtc(slot) == before,
                "Rewrote an intact cache hit");
            var sibling = CoreClrModImages.Resolve(dependency);
            Require(sibling != slot && File.ReadAllBytes(sibling).SequenceEqual(arm), "Colliding nested DLLs");
            if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            {
                // Exercise the real Location callback with host-loadable bytes in the
                // dependency slot. The next request must reject this altered cache.
                File.WriteAllBytes(sibling, desktop);
                Require(context.LoadFromAssemblyPath(sibling).Location == dependency, "Sibling resource path lost");
                Require(CoreClrModImages.Resolve(dependency) == sibling && File.ReadAllBytes(sibling).SequenceEqual(arm),
                    "Trusted a corrupted machine word");
            }
            using var mapped = File.Open(slot, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var changed = (byte[])desktop.Clone();
            changed[^1] ^= 1;
            var stamp = File.GetLastWriteTimeUtc(main);
            File.WriteAllBytes(main, changed);
            File.SetLastWriteTimeUtc(main, stamp);
            var updated = CoreClrModImages.Resolve(main);
            var previous = new byte[arm.Length];
            mapped.ReadExactly(previous);
            Require(previous.SequenceEqual(arm), "Overwrote a mapped image in place");
            arm[^1] ^= 1;
            Require(File.ReadAllBytes(updated).SequenceEqual(arm) && File.ReadAllBytes(main).SequenceEqual(changed),
                "Missed same-size, same-time MOD replacement");
            File.WriteAllBytes(main, any);
            Require(CoreClrModImages.Resolve(main) == main, "Stale x64 cache used for AnyCPU update");
            File.Delete(main);
            Require(CoreClrModImages.Resolve(main) == main, "Removed MOD resurrected from cache");
            Console.WriteLine("PASS: CoreCLR MOD binding, original Location, eligibility, isolation and atomic refresh.");
        }
        finally
        {
            context.Unload();
            root.Delete(true);
        }
    }
}
