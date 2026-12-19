// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using System.Numerics;
using System.Runtime.InteropServices;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.BitOperations;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Compatibility;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Utils;

internal static class BigIntegerCompressor
{
    /// <summary>
    /// This shrinks the big integer (deals with overflows), so that the integer fits in the BitOperation2 function
    /// </summary>
    /// <param name="integerBuffer">Big integer bytes</param>
    /// <param name="length">New length of the big integer</param>
    /// <returns>True if compression is still needed</returns>
    public static bool Compress(Span<byte> integerBuffer, out int length)
    {
        length = integerBuffer.Length;
        if (length > BigIntOperations.FinalizeSourceSize)
        {
            var overflowInt = BigIntegerCompatibility.FromUnsignedLittleEndian(
                integerBuffer[BigIntOperations.FinalizeSourceSize..]);
            var compressedProduct = BigIntegerCompatibility.FromUnsignedLittleEndian(
                integerBuffer[..BigIntOperations.FinalizeSourceSize]);

            var product = overflowInt * 0x2F + compressedProduct;
            length = BigIntegerCompatibility.WriteLittleEndian(product, integerBuffer, isUnsigned: true);
        }

        return length > BigIntOperations.FinalizeSourceSize;
    }

    /// <summary>
    /// Ends the big integer compression (adds 0x2F to the first uint)
    /// </summary>
    /// <param name="integerBuffer">Big integer buffer</param>
    /// <exception cref="ArgumentException">Thrown when <see cref="integerBuffer"/> length is smaller or equal to <see cref="BigIntOperations.FinalizeSourceSize"/></exception>
    public static void FinalCompress(Span<byte> integerBuffer)
    {
        if (integerBuffer.Length <= BigIntOperations.FinalizeSourceSize)
        {
            throw new ArgumentException(
                $"This BigInteger does not need any compression (it is already smaller than or equal to {BigIntOperations.FinalizeSourceSize})",
                nameof(integerBuffer));
        }
        
        var productDwords = MemoryMarshal.Cast<byte, uint>(integerBuffer);
        productDwords[0] += 0x2F;
    }
}
