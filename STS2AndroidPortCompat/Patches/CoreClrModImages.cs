using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;

namespace STS2Mobile.Patches;

// Only the image passed to CoreCLR changes. Keep the game's scanner, load
// context, dependency order, manifest/PCK paths and the MOD's Location intact.
internal sealed class CoreClrModImages
{
    private static CoreClrModImages _active;
    private readonly string _root;
    private readonly string _cache;
    private readonly ConcurrentDictionary<string, string> _origins = new(StringComparer.Ordinal);
    private readonly Lazy<bool> _locationOverride;

    private CoreClrModImages(string mods, string cache)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mods));
        _cache = Path.GetFullPath(cache);
        _locationOverride = new Lazy<bool>(RegisterLocationOverride);
    }

    internal static void Install(Harmony harmony, string mods, string cache)
    {
        _active = new CoreClrModImages(mods, cache);
        PatchHelper.PatchCritical(harmony, typeof(AssemblyLoadContext), nameof(AssemblyLoadContext.LoadFromAssemblyPath),
            prefix: PatchHelper.Method(typeof(CoreClrModImages), nameof(LoadPrefix)));
    }

    // The full compatibility pack also targets .NET 9. Only claim the .NET 11
    // location callback when a MOD actually needs an adapted image.
    private bool RegisterLocationOverride()
    {
        var register = typeof(AssemblyLoadContext).GetMethod("SetAssemblyLocationOverride", BindingFlags.Public | BindingFlags.Static);
        if (register == null) return false;
        try
        {
            register.CreateDelegate<Action<Func<Assembly, string, string>>>()((_, path) =>
                _origins.TryGetValue(path, out var original) ? original : path);
            return true;
        }
        catch (InvalidOperationException error)
        {
            PatchHelper.Log($"[Mods] CoreCLR location override unavailable: {error.Message}");
            return false;
        }
    }

    private static void LoadPrefix(ref string __0) => __0 = Resolve(__0);

    internal static string Resolve(string path)
    {
        var root = _active._root;
        if (path == null || !path.StartsWith(root, StringComparison.Ordinal) || path.Length <= root.Length
            || path[root.Length] != Path.DirectorySeparatorChar || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return path;
        try
        {
            return _active.Prepare(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            // Leave error reporting and the decision to continue to the original loader.
            PatchHelper.Log($"[Mods] CoreCLR image not adapted: {path}: {error.Message}");
            return path;
        }
    }

    private string Prepare(string path)
    {
        if (Path.GetFullPath(path) != path || !File.Exists(path)) return path;
        for (var part = path; ; part = Path.GetDirectoryName(part))
        {
            if (IsLink(part)) return path;
            if (part == _root) break;
        }

        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        int offset = MachineOffset(input);
        if (offset < 0 || !_locationOverride.Value) return path;

        Directory.CreateDirectory(_cache);
        if (IsLink(_cache)) return path;
        // A stable slot per absolute source path separates profiles and identical
        // filenames in different MODs without accumulating every update forever.
        var slot = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        var image = Path.Combine(_cache, slot + ".dll");
        if (File.Exists(image) && IsLink(image)) return path;
        if (!Matches(input, image, offset))
        {
            var temp = Path.Combine(_cache, Path.GetRandomFileName());
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output)
                {
                    input.Position = 0;
                    input.CopyTo(output);
                    output.Position = offset;
                    output.Write(Arm64);
                }
                File.Move(temp, image, overwrite: true);
            }
            finally { File.Delete(temp); }
            PatchHelper.Log($"[Mods] Cached CoreCLR ARM64 IL image: {path}");
        }
        _origins[image] = path;
        return image;
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool Empty(DirectoryEntry entry) => entry.RelativeVirtualAddress == 0 && entry.Size == 0;

    private static int MachineOffset(Stream input)
    {
        using var pe = new PEReader(input, PEStreamOptions.LeaveOpen);
        var headers = pe.PEHeaders;
        var opt = headers.PEHeader;
        var cli = headers.CorHeader;
        if (headers.CoffHeader.Machine != Machine.Amd64 || !headers.IsDll || opt?.Magic != PEMagic.PE32Plus
            || opt.AddressOfEntryPoint != 0 || !Empty(opt.CertificateTableDirectory) || !Empty(opt.ImportTableDirectory)
            || !Empty(opt.ExportTableDirectory) || !Empty(opt.ThreadLocalStorageTableDirectory)
            || cli == null || cli.Flags != CorFlags.ILOnly || cli.EntryPointTokenOrRelativeVirtualAddress != 0
            || !Empty(cli.StrongNameSignatureDirectory) || !Empty(cli.ManagedNativeHeaderDirectory)
            || !Empty(cli.CodeManagerTableDirectory) || !Empty(cli.VtableFixupsDirectory)
            || !Empty(cli.ExportAddressTableJumpsDirectory) || !pe.HasMetadata) return -1;
        var metadata = pe.GetMetadataReader(MetadataReaderOptions.None);
        if (!metadata.IsAssembly || !metadata.GetAssemblyDefinition().PublicKey.IsNil) return -1;
        return headers.CoffHeaderStartOffset;
    }

    private static ReadOnlySpan<byte> Arm64 => [0x64, 0xaa];

    private static bool Matches(FileStream source, string path, int offset)
    {
        if (!File.Exists(path)) return false;
        using var cached = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (cached.Length != source.Length) return false;
        source.Position = 0;
        // Compare every byte except the COFF Machine word, including when the
        // source was replaced with another DLL of the same length and mtime.
        if (!EqualBytes(source, cached, offset)) return false;
        Span<byte> machine = stackalloc byte[2];
        cached.ReadExactly(machine);
        if (!machine.SequenceEqual(Arm64)) return false;
        source.Position += 2;
        return EqualBytes(source, cached, source.Length - source.Position);
    }

    private static bool EqualBytes(Stream source, Stream cached, long count)
    {
        Span<byte> left = stackalloc byte[4096];
        Span<byte> right = stackalloc byte[4096];
        while (count > 0)
        {
            int size = (int)Math.Min(count, left.Length);
            source.ReadExactly(left[..size]);
            cached.ReadExactly(right[..size]);
            if (!left[..size].SequenceEqual(right[..size])) return false;
            count -= size;
        }
        return true;
    }
}
