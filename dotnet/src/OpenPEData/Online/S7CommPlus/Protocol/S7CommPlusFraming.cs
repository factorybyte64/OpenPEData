using System;
using System.IO;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// S7CommPlus PDU framing: <c>72 | version(1) | datalen(2) | data | trailer(72 ver 00 00)</c>.
/// </summary>
internal static class S7CommPlusFraming
{
    public const byte ProtocolId = 0x72;

    public static byte[] Frame(byte version, ReadOnlySpan<byte> data)
    {
        var buf = new byte[4 + data.Length + 4];
        buf[0] = ProtocolId;
        buf[1] = version;
        buf[2] = (byte)(data.Length >> 8);
        buf[3] = (byte)data.Length;
        data.CopyTo(buf.AsSpan(4));
        int t = 4 + data.Length;
        buf[t] = ProtocolId; buf[t + 1] = version; buf[t + 2] = 0; buf[t + 3] = 0;
        return buf;
    }

    /// <summary>
    /// Extract the data part of the first PDU in <paramref name="block"/> (a reassembled transport
    /// block). Returns the data slice and the PDU version; skips the trailer.
    /// </summary>
    public static (byte version, byte[] data) Parse(ReadOnlySpan<byte> block)
    {
        if (block.Length < 4 || block[0] != ProtocolId)
            throw new IOException("S7CommPlus: bad protocol id");
        byte version = block[1];
        int len = (block[2] << 8) | block[3];
        if (block.Length < 4 + len)
            throw new IOException($"S7CommPlus: short PDU (have {block.Length}, need {4 + len})");
        return (version, block.Slice(4, len).ToArray());
    }
}
