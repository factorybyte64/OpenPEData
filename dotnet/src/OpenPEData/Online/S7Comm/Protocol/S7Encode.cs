using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7Comm.Protocol;

/// <summary>Turns a value as the STEP 7 editors write it into the bytes of an address; the inverse of
/// <see cref="S7Values.Format"/>. Throws <see cref="FormatException"/> when the value does not fit the address and type.</summary>
internal static class S7Encode
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static byte[] Value(S7Address a, string text)
    {
        var t = text.Trim();
        if (a.Area is S7Area.Timer or S7Area.Counter)
            throw new FormatException("timers and counters cannot be written");
        if (a.IsBit) return [Bool(t) ? (byte)1 : (byte)0];
        var b = new byte[a.Size];
        var format = a.Format;
        if (format.StartsWith("STRING", StringComparison.Ordinal))
        {
            var s = Quoted(t);
            int max = a.Size - 2;
            var bytes = Encoding.Latin1.GetBytes(s);
            if (bytes.Length > max) throw new FormatException($"the text is longer than {max} characters");
            b[0] = (byte)max;
            b[1] = (byte)bytes.Length;
            bytes.CopyTo(b, 2);
            return b;
        }
        if (format.StartsWith("BYTES[", StringComparison.Ordinal))
        {
            var hex = Hex(t) ?? throw new FormatException("BYTES[n] needs 16#… with " + a.Size + " bytes");
            if (hex.Length != a.Size) throw new FormatException($"BYTES[{a.Size}] needs {a.Size} bytes, the value has {hex.Length}");
            return hex;
        }
        switch (format)
        {
            case "" or "BYTE" or "WORD" or "DWORD" or "HEX" or "DEC" or "UINT":
                if (Hex(t) is { } h)
                {
                    if (h.Length > a.Size) throw new FormatException($"16#… has more than {a.Size} bytes");
                    h.CopyTo(b, a.Size - h.Length);
                    return b;
                }
                if (format is "" or "DEC" or "UINT" && ulong.TryParse(t, NumberStyles.None, Inv, out var u))
                {
                    if (a.Size < 8 && u >> (8 * a.Size) != 0) throw new FormatException($"{t} does not fit into {a.Size} bytes");
                    for (int i = a.Size - 1; i >= 0; i--, u >>= 8) b[i] = (byte)u;
                    return b;
                }
                if (format == "" && long.TryParse(t, NumberStyles.AllowLeadingSign, Inv, out var sv))
                {
                    long min = -(1L << (8 * a.Size - 1));
                    if (sv < min) throw new FormatException($"{t} does not fit into {a.Size} bytes");
                    for (int i = a.Size - 1; i >= 0; i--, sv >>= 8) b[i] = (byte)sv;
                    return b;
                }
                throw new FormatException("not a number or 16#… value: " + t);
            case "BOOL" when a.Size == 1:
                return [Bool(t) ? (byte)1 : (byte)0];
            case "CHAR" when a.Size == 1:
            {
                var s = Quoted(t);
                if (s.Length != 1) throw new FormatException("CHAR needs one character, e.g. 'A'");
                return Encoding.Latin1.GetBytes(s);
            }
            case "INT" when a.Size == 2:
                BinaryPrimitives.WriteInt16BigEndian(b, short.Parse(t, NumberStyles.AllowLeadingSign, Inv));
                return b;
            case "INT" when a.Size == 1:
                return [(byte)sbyte.Parse(t, NumberStyles.AllowLeadingSign, Inv)];
            case "DINT" when a.Size == 4:
                BinaryPrimitives.WriteInt32BigEndian(b, int.Parse(StripPrefix(t, "L#"), NumberStyles.AllowLeadingSign, Inv));
                return b;
            case "REAL" when a.Size == 4:
            {
                var f = float.Parse(t, NumberStyles.Float, Inv);
                if (float.IsInfinity(f) && !t.Contains("inf", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException(t + " is out of the range of REAL");
                BinaryPrimitives.WriteSingleBigEndian(b, f);
                return b;
            }
            case "S5TIME" when a.Size == 2:
                return S5Time(Duration(StripPrefix(StripPrefix(t, "S5T#"), "S5TIME#")));
            case "TIME" when a.Size == 4:
            {
                var body = StripPrefix(StripPrefix(t, "T#"), "TIME#");
                bool negative = body.StartsWith('-');
                long ms = Duration(negative ? body[1..] : body);
                if (negative) ms = -ms;
                if (ms is < int.MinValue or > int.MaxValue) throw new FormatException(t + " is out of the range of TIME");
                BinaryPrimitives.WriteInt32BigEndian(b, (int)ms);
                return b;
            }
            case "DATE" when a.Size == 2:
            {
                var d = DateTime.ParseExact(StripPrefix(StripPrefix(t, "D#"), "DATE#"), "yyyy-M-d", Inv);
                int days = (d - new DateTime(1990, 1, 1)).Days;
                if (days is < 0 or > 0xFFFF) throw new FormatException(t + " is out of the range of DATE (1990-01-01 to 2168-12-31)");
                BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)days);
                return b;
            }
            case "TOD" or "TIME_OF_DAY" when a.Size == 4:
            {
                var tod = TimeSpan.ParseExact(StripPrefix(StripPrefix(t, "TOD#"), "TIME_OF_DAY#"),
                    [@"h\:m\:s\.FFF", @"h\:m\:s", @"h\:m"], Inv);
                if (tod >= TimeSpan.FromDays(1)) throw new FormatException(t + " is not a time of day");
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)tod.TotalMilliseconds);
                return b;
            }
            case "DT" or "DATE_AND_TIME" when a.Size == 8:
            {
                var body = StripPrefix(StripPrefix(t, "DT#"), "DATE_AND_TIME#");
                var dt = DateTime.ParseExact(body, ["yyyy-M-d-H:m:s.FFF", "yyyy-M-d-H:m:s", "yyyy-M-d-H:m"], Inv, DateTimeStyles.None);
                return DateAndTime(dt);
            }
        }
        throw new FormatException($"format {format} does not fit {a.Size} bytes");
    }

    /// <summary>DATE_AND_TIME as BCD (years 1990 to 2089).</summary>
    public static byte[] DateAndTime(DateTime dt)
    {
        if (dt.Year is < 1990 or > 2089) throw new FormatException("DATE_AND_TIME covers the years 1990 to 2089");
        int ms = dt.Millisecond;
        return
        [
            S7Bcd.ToBcd(dt.Year % 100), S7Bcd.ToBcd(dt.Month), S7Bcd.ToBcd(dt.Day), S7Bcd.ToBcd(dt.Hour),
            S7Bcd.ToBcd(dt.Minute), S7Bcd.ToBcd(dt.Second), S7Bcd.ToBcd(ms / 10),
            (byte)((ms % 10) << 4 | ((int)dt.DayOfWeek + 1)),
        ];
    }

    static string StripPrefix(string t, string prefix) =>
        t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? t[prefix.Length..] : t;

    static bool Bool(string t) => t.ToUpperInvariant() switch
    {
        "TRUE" or "1" => true,
        "FALSE" or "0" => false,
        _ => throw new FormatException("a bit takes TRUE/FALSE or 1/0: " + t),
    };

    static string Quoted(string t)
    {
        if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'') t = t[1..^1];
        return t.Replace("$'", "'", StringComparison.Ordinal).Replace("$$", "$", StringComparison.Ordinal);
    }

    static byte[]? Hex(string t)
    {
        var m = Regex.Match(t, @"^(?:16#|W#16#|DW#16#|B#16#)([0-9A-Fa-f_]+)$");
        if (!m.Success) return null;
        var digits = m.Groups[1].Value.Replace("_", "", StringComparison.Ordinal);
        if (digits.Length % 2 == 1) digits = "0" + digits;
        return Convert.FromHexString(digits);
    }

    static readonly Regex DurationPart = new(@"(\d+(?:\.\d+)?)(MS|D|H|M|S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Duration as in T#1D2H3M4S5MS (parts in this order, each optional, underscores allowed) in ms.</summary>
    public static long Duration(string text)
    {
        var t = text.Replace("_", "", StringComparison.Ordinal);
        if (t.Length == 0) throw new FormatException("empty duration");
        long ms = 0;
        int at = 0;
        foreach (Match m in DurationPart.Matches(t))
        {
            if (m.Index != at) throw new FormatException("not a duration: " + text);
            at = m.Index + m.Length;
            var v = decimal.Parse(m.Groups[1].Value, Inv);
            ms += (long)(v * m.Groups[2].Value.ToUpperInvariant() switch
            {
                "D" => 86_400_000m,
                "H" => 3_600_000m,
                "M" => 60_000m,
                "S" => 1000m,
                _ => 1m,
            });
        }
        if (at != t.Length) throw new FormatException("not a duration: " + text);
        return ms;
    }

    /// <summary>S5TIME with the finest time base that holds the duration (three BCD digits, 10 ms to 2H46M30S); finer
    /// parts than the time base are cut off as STEP 7 does.</summary>
    public static byte[] S5Time(long ms)
    {
        if (ms < 0 || ms > 9_990_000) throw new FormatException("S5TIME covers 0 to 2H46M30S");
        long[] bases = [10, 100, 1000, 10000];
        for (int i = 0; i < 4; i++)
        {
            long v = ms / bases[i];
            if (v > 999) continue;
            int w = i << 12 | (int)(v / 100) << 8 | (int)(v / 10 % 10) << 4 | (int)(v % 10);
            return [(byte)(w >> 8), (byte)w];
        }
        throw new FormatException("S5TIME covers 0 to 2H46M30S");
    }
}
