using System;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// Variable-length quantity (VLQ) decoding used by S7CommPlus for ids and lengths: 7 bits per byte,
/// high bit = "more bytes follow", most significant group first.
/// </summary>
internal ref struct ByteReader
{
    private readonly ReadOnlySpan<byte> _data;
    public int Pos;

    public ByteReader(ReadOnlySpan<byte> data) { _data = data; Pos = 0; }

    public byte ReadByte() => _data[Pos++];

    public ushort ReadUInt16()
    {
        ushort v = (ushort)((_data[Pos] << 8) | _data[Pos + 1]);
        Pos += 2;
        return v;
    }

    /// <summary>Decode an unsigned VLQ value (up to 32-bit range as used for object ids).</summary>
    public uint ReadVlqUInt32()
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

    /// <summary>Decode an unsigned VLQ value (up to 64-bit range, e.g. return values).</summary>
    public ulong ReadVlqUInt64()
    {
        ulong v = 0;
        for (int i = 0; i < 10; i++)
        {
            byte b = _data[Pos++];
            v = (v << 7) | (ulong)(b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return v;
    }
}
