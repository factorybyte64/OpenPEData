using System;
using System.Buffers.Binary;
using System.IO;

namespace OpenPEData.Online.Protocol;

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

    /// <summary>Signed VLQ, 32-bit (matches the reference encodeInt32Vlq).</summary>
    public void WriteVlqI32(int value)
    {
        Span<byte> b = stackalloc byte[5];
        long absV = value == int.MinValue ? 2147483648L : Math.Abs((long)value);
        b[0] = (byte)(value & 0x7F);
        int length = 1;
        for (int i = 1; i < 5; i++)
        {
            if (absV >= 0x40) { length++; absV >>= 7; value >>= 7; b[i] = (byte)((value & 0x7F) + 0x80); }
            else break;
        }
        for (int i = length - 1; i >= 0; i--) _ms.WriteByte(b[i]);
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

    /// <summary>Signed VLQ, 64-bit (matches the reference EncodeInt64Vlq).</summary>
    public void WriteVlqI64(long value)
    {
        Span<byte> b = stackalloc byte[9];
        ulong absV = value == long.MinValue ? 9223372036854775808UL : (ulong)Math.Abs(value);
        bool special = absV > 0x007FFFFFFFFFFFFFUL;
        b[0] = special ? (byte)(value & 0xFF) : (byte)(value & 0x7F);
        int length = 1;
        for (int i = 1; i < 9; i++)
        {
            if (absV < 0x40) break;
            length++;
            if (i == 1 && special) { absV >>= 8; value >>= 8; }
            else { absV >>= 7; value >>= 7; }
            b[i] = (byte)((value & 0x7F) + 0x80);
        }
        for (int i = length - 1; i >= 0; i--) _ms.WriteByte(b[i]);
    }

    public byte[] ToArray() => _ms.ToArray();
    public int Length => (int)_ms.Length;
}
