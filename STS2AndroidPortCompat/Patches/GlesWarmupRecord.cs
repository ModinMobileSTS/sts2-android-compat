using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace STS2Mobile.Patches;

// The merged res:// directory has no ownership boundary. Only a positive
// non-main pack answer can exclude a path; unknowns remain mandatory.
internal readonly struct GlesWarmupScope(Func<string, int> owner)
{
    internal bool External(string path) => owner?.Invoke(path) == 2;

    // Bind both the receipt and learning to the actual required paths in
    // addition to the driver, payload and ordered MOD context. A temporarily
    // shadowed stock input must be covered again once its override disappears.
    internal string Select(SortedSet<string> paths)
    {
        if (owner == null) return "merged";
        paths.RemoveWhere(External);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string path in paths)
        {
            hash.AppendData(MemoryMarshal.AsBytes(path.AsSpan()));
            hash.AppendData("\0\0"u8); // SafePath disallows embedded NULs.
        }
        return "main-pack-v1:" + Convert.ToHexString(hash.GetHashAndReset());
    }
}

// A receipt for the binaries actually warmed, not a claim that the driver has linked them in this process.
internal static class GlesWarmupRecord
{
    private const string Marker = ".gles-warmup";
    private const int MaxFiles = 1024;
    private const int MaxRecordBytes = 1024 * 1024;
    private const int MaxCacheBytes = 256 * 1024 * 1024;
    private const int MaxBinaryBytes = 16 * 1024 * 1024;
    private const int DigestSize = SHA256.HashSizeInBytes;

    internal static bool Matches(string root, string fingerprint)
    {
        try
        {
            if (!ValidContext(root, fingerprint))
                return false;
            string path = Path.Combine(root, Marker);
            if (!File.Exists(path) || !IsRegular(path, directory: false))
                return false;

            using var file = File.OpenRead(path);
            long length = file.Length;
            if (length <= 4 + 2 * DigestSize || length > MaxRecordBytes)
                return false;
            byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
            file.ReadExactly(bytes);
            int end = bytes.Length - DigestSize;
            if (file.ReadByte() != -1 || !bytes.AsSpan(0, 4).SequenceEqual("GWR1"u8)
                || !bytes.AsSpan(4, DigestSize).SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)))
                || !bytes.AsSpan(end).SequenceEqual(SHA256.HashData(bytes.AsSpan(0, end))))
                return false;

            using var record = new MemoryStream(bytes, 0, end, writable: false);
            record.Position = 4 + DigestSize;
            using var reader = new BinaryReader(record);
            using var snapshot = new Snapshot();
            Span<byte> name = stackalloc byte[byte.MaxValue];
            while (record.Position < end)
            {
                Span<byte> relative = name[..reader.ReadByte()];
                record.ReadExactly(relative);
                if (!snapshot.Visit(root, Encoding.ASCII.GetString(relative), reader, null))
                    return false;
            }
            return snapshot.Complete;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool Publish(string root, string fingerprint, IEnumerable<string> files)
    {
        try
        {
            if (files == null || !ValidContext(root, fingerprint))
                return false;
            using var record = new MemoryStream();
            using var writer = new BinaryWriter(record);
            writer.Write("GWR1"u8);
            writer.Write(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            using var snapshot = new Snapshot();
            foreach (string relative in files)
            {
                if (!snapshot.Visit(root, relative, null, writer))
                    return false;
            }
            if (!snapshot.Complete)
                return false;

            ReadOnlySpan<byte> body = record.GetBuffer().AsSpan(0, (int)record.Length);
            string temporary = Path.Combine(root, Path.GetRandomFileName());
            var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (file)
                {
                    file.Write(body);
                    file.Write(SHA256.HashData(body));
                    file.Flush(flushToDisk: true);
                }
                File.Move(temporary, Path.Combine(root, Marker), overwrite: true);
                return true;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool ValidContext(string root, string fingerprint) =>
        Path.IsPathFullyQualified(root) && !string.IsNullOrWhiteSpace(fingerprint) && fingerprint.Length <= 4096
        && Directory.Exists(root) && IsRegular(Path.TrimEndingDirectorySeparator(root), directory: true);

    private static bool IsRegular(string path, bool directory) =>
        (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory))
            == (directory ? FileAttributes.Directory : 0);

    private static bool LowerHex(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
            if (!char.IsAsciiHexDigitLower(c))
                return false;
        return true;
    }

    private sealed class Snapshot : IDisposable
    {
        private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
        private readonly Dictionary<ulong, byte[]> _binaries = new();
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private int _remaining = MaxCacheBytes;
        private bool _particles, _canvas;

        internal bool Complete => _particles && _canvas;
        public void Dispose() => _hash.Dispose();

        // Only accept Godot's exact name/base_sha256/version_sha1.cache shape, even from a checksummed record.
        internal bool Visit(string root, string relative, BinaryReader expected, BinaryWriter output)
        {
            if (relative == null || relative.Length > byte.MaxValue || _paths.Count >= MaxFiles || !_paths.Add(relative))
                return false;
            int slash = relative.IndexOf('/');
            if (slash < 0 || relative.Length != slash + 1 + 64 + 1 + 40 + 6 || relative[slash + 65] != '/'
                || !relative.EndsWith(".cache", StringComparison.Ordinal)
                || !LowerHex(relative.AsSpan(slash + 1, 64)) || !LowerHex(relative.AsSpan(slash + 66, 40)))
                return false;
            string bucket = relative[..slash];
            switch (bucket)
            {
                case "ParticlesShaderGLES3": _particles = true; break;
                case "CanvasShaderGLES3": _canvas = true; break;
                case "ParticlesCopyShaderGLES3": break;
                default: return false;
            }
            string path = Path.Combine(root, relative);
            if (!IsRegular(Path.Combine(root, bucket), directory: true)
                || !IsRegular(Path.GetDirectoryName(path), directory: true) || !IsRegular(path, directory: false))
                return false;

            using var file = File.OpenRead(path);
            long size = file.Length;
            if (size > _remaining)
                return false;
            _remaining -= (int)size;
            using var cache = new BinaryReader(file);
            if (cache.ReadUInt32() != 0x43534C47 || cache.ReadUInt32() != 3) // little-endian GLSC v3
                return false;
            int variants = cache.ReadInt32();
            if (variants is < 1 or > 64)
                return false;
            if (output != null)
            {
                output.Write((byte)relative.Length);
                output.Write(relative.AsSpan());
                output.Write(variants);
            }
            else if (expected.ReadInt32() != variants)
                return false;

            for (int i = 0; i < variants; i++)
            {
                if (!ReadVariant(cache, size))
                    return false;
                if (output != null)
                {
                    output.Write(_binaries.Count);
                    foreach (var (mask, digest) in _binaries)
                    {
                        output.Write(mask);
                        output.Write(digest);
                    }
                    if (output.BaseStream.Position > MaxRecordBytes - DigestSize)
                        return false;
                }
                else if (!ContainsRecordedBinaries(expected))
                    return false;
            }
            return file.Position == size && file.ReadByte() == -1;
        }

        // Godot rewrites a whole cache in hash iteration order when it learns a new specialization.
        // Require every original (file, variant, mask, format, payload), but allow additional masks.
        private bool ContainsRecordedBinaries(BinaryReader expected)
        {
            int count = expected.ReadInt32();
            if (count < 1 || count > _binaries.Count)
                return false;
            Span<byte> digest = stackalloc byte[DigestSize];
            for (int i = 0; i < count; i++)
            {
                if (!_binaries.Remove(expected.ReadUInt64(), out byte[] actual))
                    return false;
                expected.BaseStream.ReadExactly(digest);
                if (!digest.SequenceEqual(actual))
                    return false;
            }
            return true;
        }

        private bool ReadVariant(BinaryReader cache, long fileSize)
        {
            int count = cache.ReadInt32();
            if (count is < 1 or > 1024)
                return false;
            _binaries.Clear();
            Span<byte> buffer = stackalloc byte[16384];
            for (int i = 0; i < count; i++)
            {
                ulong mask = cache.ReadUInt64();
                int length = cache.ReadInt32();
                if (length is < 1 or > MaxBinaryBytes || length + 4 > fileSize - cache.BaseStream.Position
                    || _binaries.ContainsKey(mask))
                    return false;
                cache.BaseStream.ReadExactly(buffer[..4]);
                if (!buffer[..4].ContainsAnyExcept((byte)0))
                    return false;
                _hash.AppendData(buffer[..4]); // binary format
                bool nonzero = false;
                while (length > 0)
                {
                    Span<byte> chunk = buffer[..Math.Min(length, buffer.Length)];
                    cache.BaseStream.ReadExactly(chunk);
                    nonzero = nonzero || chunk.ContainsAnyExcept((byte)0);
                    _hash.AppendData(chunk);
                    length -= chunk.Length;
                }
                if (!nonzero)
                    return false;
                _binaries.Add(mask, _hash.GetHashAndReset());
            }
            return true;
        }
    }
}
