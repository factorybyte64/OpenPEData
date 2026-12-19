using System;
using System.Globalization;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// Encodes a text value as the typed S7CommPlus value of a variable's softdatatype, for
/// SetMultiVariables on a single element (DB.ValueActual + LID path). Literal forms as in TIA:
/// TRUE/FALSE, 123, -5, 16#FF, 1.5, T#2S/T#500MS (Time), 'x' (Char), 'text' (String), WSTRING#'text',
/// D#2026-11-30, TOD#12:13:14.123, DT#2026-11-30-12:13:14.123, DTL#2026-11-30-12:13:14.123456789,
/// LT#…NS / plain ns (LTime), LTOD#hh:mm:ss.nnnnnnnnn, LDT#yyyy-mm-dd-hh:mm:ss.nnnnnnnnn.
/// String, WString and DTL need the variable's current value (maximum length / interface timestamp).
/// </summary>
internal static class ValueEncoder
{
    /// <summary>True for types whose encoding needs the current value read from the CPU first.</summary>
    public static bool NeedsCurrentValue(int softdatatype) => softdatatype is 19 or 62 or 67;

    private static readonly System.Text.Encoding Cp1252 = GetCp1252();
    private static System.Text.Encoding GetCp1252()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(1252);
    }

    private static string Unquote(string t, params string[] prefixes)
    {
        foreach (var p in prefixes)
            if (t.StartsWith(p, StringComparison.OrdinalIgnoreCase)) { t = t[p.Length..]; break; }
        return t.Length >= 2 && t[0] == '\'' && t[^1] == '\'' ? t[1..^1] : t;
    }

    /// <summary>yyyy-mm-dd-hh:mm:ss[.fraction] → date/time parts and nanoseconds.</summary>
    private static (DateTime dt, uint ns) ParseDateTime(string t, params string[] prefixes)
    {
        foreach (var p in prefixes)
            if (t.StartsWith(p, StringComparison.OrdinalIgnoreCase)) { t = t[p.Length..]; break; }
        string frac = "";
        int dot = t.IndexOf('.');
        if (dot >= 0) { frac = t[(dot + 1)..]; t = t[..dot]; }
        var dt = DateTime.ParseExact(t, new[] { "yyyy-MM-dd-HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd" },
            CultureInfo.InvariantCulture, DateTimeStyles.None);
        uint ns = frac.Length == 0 ? 0 : uint.Parse(frac.PadRight(9, '0')[..9], CultureInfo.InvariantCulture);
        return (dt, ns);
    }

    /// <summary>hh:mm:ss[.fraction] → nanoseconds since midnight.</summary>
    private static ulong ParseTimeOfDayNs(string t, params string[] prefixes)
    {
        foreach (var p in prefixes)
            if (t.StartsWith(p, StringComparison.OrdinalIgnoreCase)) { t = t[p.Length..]; break; }
        string frac = "";
        int dot = t.IndexOf('.');
        if (dot >= 0) { frac = t[(dot + 1)..]; t = t[..dot]; }
        var parts = t.Split(':');
        ulong s = ulong.Parse(parts[0]) * 3600 + ulong.Parse(parts[1]) * 60 + (parts.Length > 2 ? ulong.Parse(parts[2]) : 0);
        ulong ns = frac.Length == 0 ? 0 : ulong.Parse(frac.PadRight(9, '0')[..9], CultureInfo.InvariantCulture);
        return s * 1_000_000_000UL + ns;
    }

    /// <summary>LT#1D_2H_3M_4S_5MS_6US_7NS or a plain number of nanoseconds.</summary>
    public static long ParseLTimeNs(string t)
    {
        string s = t.ToUpperInvariant();
        if (s.StartsWith("LT#")) s = s[3..]; else if (s.StartsWith("LTIME#")) s = s[6..];
        else return long.Parse(s, CultureInfo.InvariantCulture);
        bool neg = s.StartsWith('-'); if (neg) s = s[1..];
        long ns = 0;
        foreach (var part in s.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            int i = 0; while (i < part.Length && char.IsDigit(part[i])) i++;
            long v = long.Parse(part[..i], CultureInfo.InvariantCulture);
            ns = checked(ns + v * part[i..] switch
            {
                "D" => 86_400_000_000_000L, "H" => 3_600_000_000_000L, "M" => 60_000_000_000L, "S" => 1_000_000_000L,
                "MS" => 1_000_000L, "US" => 1_000L, "NS" => 1L, var u => throw new FormatException($"time unit {u}"),
            });
        }
        return neg ? -ns : ns;
    }

    public static Action<S7Writer> For(int softdatatype, string text, PValue? current = null)
    {
        var ci = CultureInfo.InvariantCulture;
        string t = text.Trim();
        long Int() => t.StartsWith("16#", StringComparison.OrdinalIgnoreCase)
            ? Convert.ToInt64(t[3..].Replace("_", ""), 16) : long.Parse(t, ci);
        void Head(S7Writer w, S7Datatype dt) { w.WriteByte(0); w.WriteByte((byte)dt); }
        switch (softdatatype)
        {
            case 1 or 40:
            {
                bool b = t.ToUpperInvariant() switch { "TRUE" or "1" => true, "FALSE" or "0" => false, _ => throw new FormatException($"Bool expected: {t}") };
                return w => { Head(w, S7Datatype.Bool); w.WriteByte(b ? (byte)1 : (byte)0); };
            }
            case 2: { byte v = checked((byte)Int()); return w => { Head(w, S7Datatype.Byte); w.WriteByte(v); }; }
            case 52: { byte v = checked((byte)Int()); return w => { Head(w, S7Datatype.USInt); w.WriteByte(v); }; }
            case 55: { sbyte v = checked((sbyte)Int()); return w => { Head(w, S7Datatype.SInt); w.WriteByte(unchecked((byte)v)); }; }
            case 3: { byte v = t.Length >= 3 && t[0] == '\'' ? (byte)t[1] : checked((byte)Int()); return w => { Head(w, S7Datatype.USInt); w.WriteByte(v); }; }
            case 4: { ushort v = checked((ushort)Int()); return w => { Head(w, S7Datatype.Word); w.WriteUInt16(v); }; }
            case 53: { ushort v = checked((ushort)Int()); return w => { Head(w, S7Datatype.UInt); w.WriteUInt16(v); }; }
            case 5: { short v = checked((short)Int()); return w => { Head(w, S7Datatype.Int); w.WriteUInt16(unchecked((ushort)v)); }; }
            case 6: { uint v = checked((uint)Int()); return w => { Head(w, S7Datatype.DWord); w.WriteUInt32(v); }; }
            case 54: { uint v = checked((uint)Int()); return w => { Head(w, S7Datatype.UDInt); w.WriteVlqU32(v); }; }
            case 7: { int v = checked((int)Int()); return w => { Head(w, S7Datatype.DInt); w.WriteVlqI32(v); }; }
            case 11:
            {
                int ms = ParseTimeMs(t);
                return w => { Head(w, S7Datatype.DInt); w.WriteVlqI32(ms); };
            }
            case 8: { float v = float.Parse(t, ci); return w => { Head(w, S7Datatype.Real); w.WriteFloat(v); }; }
            case 48: { double v = double.Parse(t, ci); return w => { Head(w, S7Datatype.LReal); w.WriteDouble(v); }; }
            case 49: { ulong v = ulong.Parse(t, ci); return w => { Head(w, S7Datatype.ULInt); w.WriteVlqU64(v); }; }
            case 51: { ulong v = t.StartsWith("16#") ? Convert.ToUInt64(t[3..], 16) : ulong.Parse(t, ci); return w => { Head(w, S7Datatype.LWord); w.WriteUInt64(v); }; }
            case 50: { long v = long.Parse(t, ci); return w => { Head(w, S7Datatype.LInt); w.WriteVlqI64(v); }; }
            case 61:
            {
                string c = Unquote(t, "WCHAR#");
                ushort v = c.Length == 1 ? c[0] : checked((ushort)Int());
                return w => { Head(w, S7Datatype.UInt); w.WriteUInt16(v); };
            }
            case 9:
            {
                var (dt, _) = ParseDateTime(t, "D#", "DATE#");
                ushort days = checked((ushort)(dt.Date - new DateTime(1990, 1, 1)).Days);
                return w => { Head(w, S7Datatype.UInt); w.WriteUInt16(days); };
            }
            case 10:
            {
                uint ms = checked((uint)(ParseTimeOfDayNs(t, "TOD#", "TIME_OF_DAY#") / 1_000_000UL));
                return w => { Head(w, S7Datatype.UDInt); w.WriteVlqU32(ms); };
            }
            case 64: { long ns = ParseLTimeNs(t); return w => { Head(w, S7Datatype.Timespan); w.WriteVlqI64(ns); }; }
            case 65:
            {
                ulong ns = ParseTimeOfDayNs(t, "LTOD#", "LTIME_OF_DAY#");
                return w => { Head(w, S7Datatype.ULInt); w.WriteVlqU64(ns); };
            }
            case 66:
            {
                var (dt, frac) = ParseDateTime(t, "LDT#");
                ulong ns = checked((ulong)(dt - DateTime.UnixEpoch).Ticks / 10_000_000UL * 1_000_000_000UL) + frac;
                return w => { Head(w, S7Datatype.Timestamp); w.WriteUInt64(ns); };
            }
            case 14:
            {
                // DATE_AND_TIME: 8 BCD bytes (year 90-99 = 19xx, 00-89 = 20xx; ms in 3 BCD digits)
                var (dt, frac) = ParseDateTime(t, "DT#", "DATE_AND_TIME#");
                int ms = (int)(frac / 1_000_000);
                static byte Bcd(int v) => (byte)(((v / 10) << 4) | (v % 10));
                var b = new byte[]
                {
                    Bcd(dt.Year % 100), Bcd(dt.Month), Bcd(dt.Day), Bcd(dt.Hour), Bcd(dt.Minute), Bcd(dt.Second),
                    Bcd(ms / 10), (byte)((ms % 10) << 4),
                };
                return w => { w.WriteByte(0x10); w.WriteByte((byte)S7Datatype.USInt); w.WriteVlqU32(8); w.WriteBytes(b); };
            }
            case 19:
            {
                // String: the complete array [max, len, chars…] of the declared maximum length
                if (current?.Items is not { Count: >= 2 } cur) throw new InvalidOperationException("String: current value needed for the maximum length");
                int max = Convert.ToInt32(cur[0]);
                byte[] chars = Cp1252.GetBytes(Unquote(t, "STRING#"));
                if (chars.Length > max) throw new FormatException($"String too long ({chars.Length} > {max})");
                var b = new byte[max + 2];
                b[0] = (byte)max; b[1] = (byte)chars.Length;
                chars.CopyTo(b, 2);
                return w => { w.WriteByte(0x10); w.WriteByte((byte)S7Datatype.USInt); w.WriteVlqU32((uint)b.Length); w.WriteBytes(b); };
            }
            case 62:
            {
                if (current?.Items is not { Count: >= 2 } cur) throw new InvalidOperationException("WString: current value needed for the maximum length");
                int max = Convert.ToInt32(cur[0]);
                string str = Unquote(t, "WSTRING#");
                if (str.Length > max) throw new FormatException($"WString too long ({str.Length} > {max})");
                return w =>
                {
                    w.WriteByte(0x10); w.WriteByte((byte)S7Datatype.UInt); w.WriteVlqU32((uint)(str.Length + 2));
                    w.WriteUInt16((ushort)max); w.WriteUInt16((ushort)str.Length);
                    foreach (char ch in str) w.WriteUInt16(ch);
                };
            }
            case 67:
            {
                // DTL: packed system struct 0x02000043 with a 12-byte big-endian blob; the interface
                // timestamp must be the one the CPU delivers when reading the value.
                if (current is not { StructId: 0x02000043 }) throw new InvalidOperationException("DTL: current value needed for the interface timestamp");
                var (dt, ns) = ParseDateTime(t, "DTL#");
                var b = new byte[12];
                b[0] = (byte)(dt.Year >> 8); b[1] = (byte)dt.Year; b[2] = (byte)dt.Month; b[3] = (byte)dt.Day;
                b[4] = 0;                                   // weekday: set by the CPU
                b[5] = (byte)dt.Hour; b[6] = (byte)dt.Minute; b[7] = (byte)dt.Second;
                b[8] = (byte)(ns >> 24); b[9] = (byte)(ns >> 16); b[10] = (byte)(ns >> 8); b[11] = (byte)ns;
                ulong ts = current.PackedTimestamp; uint tf = current.PackedTransportFlags;
                return w =>
                {
                    Head(w, S7Datatype.Struct); w.WriteUInt32(0x02000043);
                    w.WriteUInt64(ts); w.WriteVlqU32(tf); w.WriteVlqU32(12); w.WriteBytes(b);
                };
            }
            default:
                throw new NotSupportedException($"writing {DbReader.SoftdatatypeName(softdatatype)} is not supported yet");
        }
    }

    /// <summary>T#1S_500MS / T#2S / T#-20M_34S / plain milliseconds.</summary>
    public static int ParseTimeMs(string t)
    {
        string s = t.ToUpperInvariant();
        if (s.StartsWith("T#")) s = s[2..]; else if (s.StartsWith("TIME#")) s = s[5..];
        else return int.Parse(s, CultureInfo.InvariantCulture);
        bool neg = s.StartsWith('-'); if (neg) s = s[1..];
        long ms = 0;
        foreach (var part in s.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            int i = 0; while (i < part.Length && char.IsDigit(part[i])) i++;
            long v = long.Parse(part[..i], CultureInfo.InvariantCulture);
            ms += part[i..] switch { "D" => v * 86_400_000, "H" => v * 3_600_000, "M" => v * 60_000, "S" => v * 1000, "MS" => v, var u => throw new FormatException($"time unit {u}") };
        }
        return checked((int)(neg ? -ms : ms));
    }
}
