using System;
using System.Buffers.Binary;
using System.IO;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>Sequential writer for S7CommPlus wire data (big-endian fixed ints, VLQ).</summary>
internal sealed class S7Writer
{
    private readonly MemoryStream _ms = new();

    public void WriteByte(byte b) => _ms.WriteByte(b);
    public void WriteBytes(ReadOnlySpan<byte> b) => _ms.Write(b);

    public void WriteUInt16(ushort v) { Span<byte> s = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(s, v); _ms.Write(s); }
    public void WriteUInt32(uint v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(s, v); _ms.Write(s); }
    public void WriteUInt64(ulong v) { Span<byte> s = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(s, v); _ms.Write(s); }
    public void WriteFloat(float v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteSingleBigEndian(s, v); _ms.Write(s); }
    public void WriteDouble(double v) { Span<byte> s = stackalloc byte[8]; BinaryPrimitives.WriteDoubleBigEndian(s, v); _ms.Write(s); }

    /// <summary>Unsigned VLQ, 32-bit.</summary>
    public void WriteVlqU32(uint value)
    {
        Span<byte> tmp = stackalloc byte[5];
        int i = 4, count = 0;
        tmp[i--] = (byte)(value & 0x7F);
        value >>= 7;
        while (value != 0) { tmp[i--] = (byte)((value & 0x7F) | 0x80); value >>= 7; }
        for (int j = i + 1; j <= 4; j++) { _ms.WriteByte(tmp[j]); count++; }
    }

    /// <summary>Unsigned VLQ, 64-bit: at most 9 bytes, the last of nine carries a full 8 bits.</summary>
    public void WriteVlqU64(ulong value)
    {
        Span<byte> tmp = stackalloc byte[9];
        int i = 8;
        if (value > 0x00FFFFFFFFFFFFFFUL)
        {
            tmp[i--] = (byte)(value & 0xFF);
            value >>= 8;
            for (int k = 0; k < 8; k++) { tmp[i--] = (byte)((value & 0x7F) | 0x80); value >>= 7; }
        }
        else
        {
            tmp[i--] = (byte)(value & 0x7F);
            value >>= 7;
            while (value != 0) { tmp[i--] = (byte)((value & 0x7F) | 0x80); value >>= 7; }
        }
        for (int j = i + 1; j <= 8; j++) _ms.WriteByte(tmp[j]);
    }

    /// <summary>Signed VLQ, 32-bit: at most 5 bytes.</summary>
    public void WriteVlqI32(int value) => WriteSignedVlq(value, 5);

    /// <summary>Signed VLQ, 64-bit: at most 9 bytes, the last of nine carries a full 8 bits.</summary>
    public void WriteVlqI64(long value) => WriteSignedVlq(value, 9);

    /// <summary>Most significant group first; bit 7 of a byte announces another byte, bit 6 of the first byte is the
    /// sign. The length follows the magnitude: n bytes hold a magnitude below 2^(7n-1).</summary>
    private void WriteSignedVlq(long value, int maxBytes)
    {
        ulong magnitude = value < 0 ? (ulong)(-(value + 1)) + 1 : (ulong)value;
        int n = 1;
        while (n < maxBytes && magnitude >> (7 * n - 1) != 0) n++;
        if (n == 9)
        {
            for (int group = 7; group >= 0; group--) _ms.WriteByte((byte)((value >> (8 + 7 * group)) & 0x7F | 0x80));
            _ms.WriteByte((byte)value);
            return;
        }
        for (int group = n - 1; group > 0; group--) _ms.WriteByte((byte)((value >> (7 * group)) & 0x7F | 0x80));
        _ms.WriteByte((byte)(value & 0x7F));
    }

    public byte[] ToArray() => _ms.ToArray();
    public int Length => (int)_ms.Length;
}
