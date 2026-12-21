using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenPEData.Online.S7Comm.Protocol;

/// <summary>Formats the bytes of an address as S7-300/400 values.</summary>
internal static class S7Values
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Format(S7Address a, ReadOnlySpan<byte> b)
    {
        if (a.IsBit) return (b[0] & 1) != 0 ? "TRUE" : "FALSE";
        string hex = "16#" + Convert.ToHexString(b);
        switch (a.Format)
        {
            case "":
                return a.Area == S7Area.Timer ? S5Time(b) : hex;
            case "BYTE" or "WORD" or "DWORD" or "HEX" or "COUNTER":
            case not null when a.Format.StartsWith("BYTES[", StringComparison.Ordinal):
                return hex;
            case "BOOL" when b.Length == 1:
                return b[0] != 0 ? "TRUE" : "FALSE";
            case "CHAR" when b.Length == 1:
                return "'" + Encoding.Latin1.GetString(b) + "'";
            case "INT" when b.Length == 2:
                return BinaryPrimitives.ReadInt16BigEndian(b).ToString(Inv);
            case "INT" when b.Length == 1:
                return ((sbyte)b[0]).ToString(Inv);
            case "UINT" or "DEC" when b.Length <= 4:
                return Unsigned(b).ToString(Inv);
            case "DINT" when b.Length == 4:
                return BinaryPrimitives.ReadInt32BigEndian(b).ToString(Inv);
            case "REAL" when b.Length == 4:
                return BinaryPrimitives.ReadSingleBigEndian(b).ToString("R", Inv);
            case "S5TIME" when b.Length == 2:
                return S5Time(b);
            case "TIME" when b.Length == 4:
                return Time(BinaryPrimitives.ReadInt32BigEndian(b));
            case "DATE" when b.Length == 2:
                return "D#" + new DateTime(1990, 1, 1).AddDays(BinaryPrimitives.ReadUInt16BigEndian(b)).ToString("yyyy-MM-dd", Inv);
            case "TOD" or "TIME_OF_DAY" when b.Length == 4:
                return "TOD#" + TimeSpan.FromMilliseconds(BinaryPrimitives.ReadUInt32BigEndian(b) % 86_400_000).ToString(@"hh\:mm\:ss\.fff", Inv);
            case "DT" or "DATE_AND_TIME" when b.Length == 8:
                return S7Bcd.DateAndTime(b) is { } dt ? "DT#" + dt.ToString("yyyy-MM-dd-HH:mm:ss.fff", Inv) : hex;
            default:
                if (a.Format.StartsWith("STRING", StringComparison.Ordinal) && b.Length >= 2)
                {
                    int n = Math.Min(b[1], Math.Min(b[0], b.Length - 2));
                    return "'" + Encoding.Latin1.GetString(b.Slice(2, n)).Replace("'", "$'", StringComparison.Ordinal) + "'";
                }
                throw new FormatException($"format {a.Format} does not fit {b.Length} bytes");
        }
    }

    static long Unsigned(ReadOnlySpan<byte> b)
    {
        long v = 0;
        foreach (var x in b) v = v << 8 | x;
        return v;
    }

    /// <summary>S5TIME: time base in bits 12-13 (10 ms, 100 ms, 1 s, 10 s) and three BCD digits.</summary>
    public static string S5Time(ReadOnlySpan<byte> b)
    {
        int w = b[0] << 8 | b[1];
        int value = ((w >> 8) & 0x0F) * 100 + ((w >> 4) & 0x0F) * 10 + (w & 0x0F);
        long ms = value * ((w >> 12 & 3) switch { 0 => 10L, 1 => 100L, 2 => 1000L, _ => 10000L });
        return "S5T#" + Duration(ms);
    }

    static string Time(int ms) => "T#" + (ms < 0 ? "-" + Duration(-(long)ms) : Duration(ms));

    static string Duration(long ms)
    {
        if (ms == 0) return "0MS";
        var s = new StringBuilder();
        void Part(long v, string unit)
        {
            if (v > 0) s.Append(v.ToString(Inv)).Append(unit);
        }
        Part(ms / 86_400_000, "D");
        Part(ms / 3_600_000 % 24, "H");
        Part(ms / 60_000 % 60, "M");
        Part(ms / 1000 % 60, "S");
        Part(ms % 1000, "MS");
        return s.ToString();
    }
}
