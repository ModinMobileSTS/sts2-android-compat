using System;
using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace STS2Mobile.Patches;

internal static class ShaderCodeHash
{
    internal static string Compute(string code)
    {
        // A MOD can change the code without changing the resource path.
        byte[] utf8 = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(code));
        try
        {
            int length = Encoding.UTF8.GetBytes(code.AsSpan(), utf8);
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(utf8.AsSpan(0, length), digest);
            return Convert.ToHexString(digest);
        }
        finally { ArrayPool<byte>.Shared.Return(utf8); }
    }
}
