using System.Buffers.Binary;
using System.Globalization;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>Writes a value read from the CPU as text in the notation of the block editors.</summary>
internal static class ValueFormatter
{
    public static string Format(PValue v, int softdatatype)
    {
        var ci = CultureInfo.InvariantCulture;
        // DTL: packed struct with a 12-byte big-endian blob (year u16, month, day, weekday, h, m, s, ns u32)
        if (softdatatype is 67 && v.Members is { Count: 1 } dm && dm.Values.First().Scalar is byte[] { Length: >= 12 } dtl)
            return $"DTL#{(dtl[0] << 8) | dtl[1]:D4}-{dtl[2]:D2}-{dtl[3]:D2}-{dtl[5]:D2}:{dtl[6]:D2}:{dtl[7]:D2}." +
                   $"{BinaryPrimitives.ReadUInt32BigEndian(dtl.AsSpan(8)):D9}";
        if (softdatatype is 19 && v.Items is { Count: >= 2 } it)        // String: max, len, chars
        {
            int len = Convert.ToInt32(it[1], ci);
            return "'" + new string(it.Skip(2).Take(len).Select(x => (char)Convert.ToByte(x, ci)).ToArray()) + "'";
        }
        if (softdatatype is 62 && v.Items is { Count: >= 2 } wt)        // WString
        {
            int len = Convert.ToInt32(wt[1], ci);
            return "WSTRING#'" + new string(wt.Skip(2).Take(len).Select(x => (char)Convert.ToUInt16(x, ci)).ToArray()) + "'";
        }
        return v.Scalar switch
        {
            bool b => b ? "TRUE" : "FALSE",
            float f => f.ToString("R", ci),
            double d => d.ToString("R", ci),
            string s => "'" + s + "'",
            IFormattable fm => fm.ToString(null, ci),
            _ => v.ToString() ?? "",
        };
    }
}
