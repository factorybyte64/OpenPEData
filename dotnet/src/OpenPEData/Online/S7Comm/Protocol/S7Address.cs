using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7Comm.Protocol;

/// <summary>Memory areas of Read Var (area codes of the protocol).</summary>
internal enum S7Area : byte
{
    Peripheral = 0x80,
    Inputs = 0x81,
    Outputs = 0x82,
    Flags = 0x83,
    DataBlock = 0x84,
    InstanceDataBlock = 0x85,
    Counter = 0x1C,
    Timer = 0x1D,
}

/// <summary>An absolute address in the classic syntax, German or international: <c>DB1.DBX0.1</c>, <c>DB1.DBW4</c>,
/// <c>DI2.DIB0</c>, <c>MW10</c>, <c>M1.0</c>, <c>EW2</c>/<c>IW2</c>, <c>AB0</c>/<c>QB0</c>, <c>PEW256</c>/<c>PIW256</c>,
/// <c>T5</c>, <c>Z3</c>/<c>C3</c>, optionally followed by <c>:TYPE</c> for the formatting (INT, DINT, REAL, S5TIME, TIME,
/// DATE, TOD, DT, CHAR, STRING[n] …).</summary>
internal sealed record S7Address(string Text, S7Area Area, int DbNumber, int Byte, int Bit, int Size, string Format)
{
    /// <summary>Size in bytes of the area to read (bits: 1, timer/counter: 2).</summary>
    public bool IsBit => Bit >= 0;

    static readonly Regex Pattern = new(
        @"^(?:(?<db>DB|DI)(?<n>\d+)\.(?:DB|DI)(?<s>[XBWD])|(?<a>PE|PI|PA|PQ|E|I|A|Q|M))(?<s2>[XBWD]?)(?<byte>\d+)(?:\.(?<bit>[0-7]))?$|^(?<tc>T|Z|C)(?<tn>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static S7Address Parse(string text)
    {
        var t = text.Trim();
        var format = "";
        int colon = t.IndexOf(':');
        if (colon > 0)
        {
            format = t[(colon + 1)..].Trim().ToUpperInvariant();
            t = t[..colon].Trim();
        }
        var m = Pattern.Match(t.Replace(" ", "", StringComparison.Ordinal));
        if (!m.Success) throw new FormatException("not an S7 address: " + text);
        if (m.Groups["tc"].Success)
        {
            var timer = m.Groups["tc"].Value.Equals("T", StringComparison.OrdinalIgnoreCase);
            return new S7Address(text, timer ? S7Area.Timer : S7Area.Counter, 0, Int(m.Groups["tn"].Value), -1, 2,
                format.Length > 0 ? format : timer ? "S5TIME" : "COUNTER");
        }
        S7Area area;
        int db = 0;
        string size;
        if (m.Groups["db"].Success)
        {
            area = m.Groups["db"].Value.Equals("DB", StringComparison.OrdinalIgnoreCase) ? S7Area.DataBlock : S7Area.InstanceDataBlock;
            db = Int(m.Groups["n"].Value);
            size = m.Groups["s"].Value.ToUpperInvariant();
            if (m.Groups["s2"].Value.Length > 0) throw new FormatException("not an S7 address: " + text);
        }
        else
        {
            area = m.Groups["a"].Value.ToUpperInvariant() switch
            {
                "E" or "I" => S7Area.Inputs,
                "A" or "Q" => S7Area.Outputs,
                "M" => S7Area.Flags,
                _ => S7Area.Peripheral,
            };
            size = m.Groups["s2"].Value.ToUpperInvariant();
            if (size.Length == 0) size = m.Groups["bit"].Success ? "X" : "";
            if (area == S7Area.Peripheral && size is "X" or "") throw new FormatException("peripheral addresses need B, W or D: " + text);
            if (size.Length == 0) throw new FormatException("not an S7 address: " + text);
        }
        int byteNo = Int(m.Groups["byte"].Value);
        bool bit = size == "X";
        if (bit != m.Groups["bit"].Success) throw new FormatException("bit address needs byte.bit: " + text);
        int bytes = size switch { "X" or "B" => 1, "W" => 2, _ => 4 };
        if (format.StartsWith("STRING", StringComparison.Ordinal))
        {
            if (size != "B") throw new FormatException("STRING needs a byte address, e.g. DB1.DBB10:STRING[20]: " + text);
            var max = Regex.Match(format, @"^STRING\[(\d+)\]$");
            bytes = 2 + (max.Success ? Math.Clamp(Int(max.Groups[1].Value), 1, 254) : 254);
        }
        else if (Regex.Match(format, @"^BYTES\[(\d+)\]$") is { Success: true } raw)
        {
            if (size != "B") throw new FormatException("BYTES[n] needs a byte address, e.g. DB1.DBB0:BYTES[100]: " + text);
            bytes = Math.Clamp(Int(raw.Groups[1].Value), 1, 65534);
        }
        else if (format == "DT")
        {
            if (size != "B") throw new FormatException("DT needs a byte address, e.g. DB1.DBB10:DT: " + text);
            bytes = 8;
        }
        return new S7Address(text, area, db, byteNo, bit ? Int(m.Groups["bit"].Value) : -1, bytes, format);
    }

    static int Int(string s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The 12-byte item specification of Read Var for <paramref name="offset"/> bytes into the address and
    /// <paramref name="count"/> bytes.</summary>
    public byte[] Item(int offset, int count)
    {
        bool tc = Area is S7Area.Timer or S7Area.Counter;
        byte transport = IsBit ? (byte)0x01 : tc ? (byte)Area : (byte)0x02;
        int length = IsBit ? 1 : tc ? 1 : count;
        int address = tc ? Byte : IsBit ? Byte * 8 + Bit : (Byte + offset) * 8;
        return
        [
            0x12, 0x0A, 0x10, transport,
            (byte)(length >> 8), (byte)length,
            (byte)(DbNumber >> 8), (byte)DbNumber,
            (byte)Area,
            (byte)(address >> 16), (byte)(address >> 8), (byte)address,
        ];
    }
}
