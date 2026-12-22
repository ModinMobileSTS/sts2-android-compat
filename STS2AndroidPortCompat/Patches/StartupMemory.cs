using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using Godot.NativeInterop;

namespace STS2Mobile.Patches;

internal static class StartupMemory
{
    private const int MadvPageOut = 21; // Linux 5.4+. Never discard anonymous data.
    private const int Purge = -101; // bionic M_PURGE (API 28+), not a persistent allocator policy.
    private const int Chunk = 1024 * 1024;

    [DllImport("libc", EntryPoint = "mallopt")]
    private static extern int MallOpt(int option, int value);

    [DllImport("libc", EntryPoint = "madvise", SetLastError = true)]
    private static extern int Advise(nuint address, nuint length, int advice);

    internal static void ReleaseAllocatorSlack()
    {
        if (OS.GetName() != "Android") return;
        using var trace = FrameTrace.Measure("memory.purge");
        try { MallOpt(Purge, 0); }
        catch (EntryPointNotFoundException) { } // API 24–26 have no mallopt.
    }

    internal static async Task TrimAsync()
    {
        if (OS.GetName() != "Android") return;
        ReleaseAllocatorSlack();

        var tree = (SceneTree)Engine.GetMainLoop();
        long advised = 0;
        ulong slice = Time.GetTicksUsec();
        foreach (var source in CachedFontBuffers())
        {
            // Both APIs return a PackedByteArray. Keep the COW reference alive,
            // never a raw pointer, across frames. GetData() would copy to byte[].
            using var value = source.Call(FontFile.MethodName.GetData);
            for (int offset = 0; ; )
            {
                int bytes = TrimChunk(in value, offset);
                if (bytes < 0)
                {
                    PatchHelper.Log($"Font pageout unavailable: errno={-bytes}.");
                    return;
                }
                if (bytes == 0) break;
                advised += bytes;
                offset += bytes;
                if (Time.GetTicksUsec() - slice >= 2500)
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    slice = Time.GetTicksUsec();
                }
                if (bytes < Chunk) break;
            }
        }
        if (advised > 0) PatchHelper.Log($"Font pageout requested: {advised} bytes (kernel hint, not freed bytes).");
    }

    private static IEnumerable<Resource> CachedFontBuffers()
    {
        // Android-reimported PCKs have large outlines and live raster atlases;
        // PC imports also keep CPU copies of precomputed distance fields.
        HashSet<ulong> seen = null;
        foreach (string path in new[] { "res://fonts/zhs/NotoSansMonoCJKsc-Regular.otf",
            "res://fonts/zhs/SourceHanSerifSC-Bold.otf", "res://fonts/zhs/SourceHanSerifSC-Medium.otf" })
        {
            if (ResourceLoader.GetCachedRef(path) is not FontFile font) continue;
            yield return font;
            if (!font.MultichannelSignedDistanceField) continue;
            seen ??= new HashSet<ulong>();
            int caches = font.GetCacheCount();
            for (int cache = 0; cache < caches; cache++)
            {
                foreach (var size in font.GetSizeCacheList(cache))
                {
                    int count = font.GetTextureCount(cache, size);
                    for (int index = 0; index < count; index++)
                    {
                        var image = font.GetTextureImage(cache, size, index);
                        if (image != null && image.GetWidth() == 512 && image.GetHeight() == 512
                            && image.GetFormat() == Image.Format.Rgba8 && !image.HasMipmaps() && seen.Add(image.GetInstanceId()))
                            yield return image;
                    }
                }
            }
        }
    }

    internal static unsafe int TrimChunk(in Variant value, int offset)
    {
        using var native = value.CopyNativeVariant();
        using var data = NativeFuncs.godotsharp_variant_as_packed_byte_array(in native);
        if (data.Size < Chunk) return 0;
        nuint mask = (nuint)System.Environment.SystemPageSize - 1;
        nuint address = (nuint)data.Buffer;
        nuint first = ((address + mask) & ~mask) + (nuint)offset;
        nuint end = (address + (nuint)data.Size) & ~mask;
        if (first >= end) return 0;
        nuint length = Math.Min(end - first, (nuint)Chunk);
        return Advise(first, length, MadvPageOut) == 0 ? (int)length : -Marshal.GetLastPInvokeError();
    }
}
