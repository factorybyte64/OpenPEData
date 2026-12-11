using System;
using System.Buffers.Binary;

namespace OpenPEData.Online.Protocol;

/// <summary>Sequential reader for S7CommPlus wire data (big-endian fixed ints, VLQ, floats).</summary>
internal sealed class S7Reader
{
    private readonly byte[] _data;
    public int Pos;

    public S7Reader(byte[] data, int pos = 0) { _data = data; Pos = pos; }

    public int Remaining => _data.Length - Pos;
    public byte PeekByte() => _data[Pos];
    public byte ReadByte() => _data[Pos++];

    /// <summary>Raw bytes [start, end) of the underlying buffer (used to echo values verbatim).</summary>
    public byte[] Slice(int start, int end)
    {
        var b = new byte[end - start];
        Array.Copy(_data, start, b, 0, end - start);
        return b;
    }

    public byte[] ReadBytes(int n)
    {
        var b = new byte[n];
        Array.Copy(_data, Pos, b, 0, n);
        Pos += n;
        return b;
    }

    public ushort ReadUInt16LE() { ushort v = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Pos)); Pos += 2; return v; }
    public uint ReadUInt32LE() { uint v = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Pos)); Pos += 4; return v; }
    public int ReadInt32LE() { int v = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Pos)); Pos += 4; return v; }
    public ushort ReadUInt16() { ushort v = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(Pos)); Pos += 2; return v; }
    public short ReadInt16() { short v = BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(Pos)); Pos += 2; return v; }
    public uint ReadUInt32() { uint v = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(Pos)); Pos += 4; return v; }
    public ulong ReadUInt64() { ulong v = BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(Pos)); Pos += 8; return v; }
    public float ReadFloat() { float v = BinaryPrimitives.ReadSingleBigEndian(_data.AsSpan(Pos)); Pos += 4; return v; }
    public double ReadDouble() { double v = BinaryPrimitives.ReadDoubleBigEndian(_data.AsSpan(Pos)); Pos += 8; return v; }

    /// <summary>Unsigned VLQ (7 bits/byte, high bit = continue), up to 32-bit.</summary>
    public uint ReadVlqU32()
    {
        uint v = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = _data[Pos++];
            v = (v << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return v;
    }

    /// <summary>Unsigned VLQ up to 64-bit.</summary>
    public ulong ReadVlqU64()
    {
        // At most 9 bytes: 8 groups of 7 bits, the 9th byte carries a full 8 bits.
        ulong v = 0;
        for (int i = 1; i <= 9; i++)
        {
            byte b = _data[Pos++];
            if (i == 9) { v = (v << 8) | b; break; }
            v = (v << 7) | (ulong)(b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return v;
    }

    /// <summary>Signed VLQ (zig-zag-less, sign extended from the first group's 0x40 bit), 32-bit.</summary>
    public int ReadVlqI32()
    {
        int val = 0;
        for (int counter = 1; counter <= 5; counter++)
        {
            byte octet = _data[Pos++];
            if (counter == 1 && (octet & 0x40) != 0) { octet &= 0xBF; val = -64; }
            else val <<= 7;
            int cont = octet & 0x80;
            val += octet & 0x7F;
            if (cont == 0) break;
        }
        return val;
    }

    /// <summary>Signed VLQ, 64-bit.</summary>
    public long ReadVlqI64()
    {
        long val = 0;
        for (int counter = 1; counter <= 9; counter++)
        {
            byte octet = _data[Pos++];
            if (counter == 9) { val = (val << 8) | octet; break; } // 9th byte: full 8 bits
            if (counter == 1 && (octet & 0x40) != 0) { octet &= 0xBF; val = -64; }
            else val <<= 7;
            int cont = octet & 0x80;
            val += octet & 0x7F;
            if (cont == 0) break;
        }
        return val;
    }
}
