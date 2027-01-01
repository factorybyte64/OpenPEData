using System.Buffers.Binary;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>Reads the attributes of the objects of the hardware configuration.</summary>
internal static class HardwareObject
{
    public static string Text(this PObject o, uint attribute) => o.Attributes.TryGetValue(attribute, out var v) ? v.Scalar switch
    {
        string s => s,
        byte[] b => Encoding.UTF8.GetString(b).TrimEnd('\0'),
        _ => "",
    } : "";

    public static long? Number(this PObject o, uint attribute) =>
        o.Attributes.TryGetValue(attribute, out var v) ? ToNumber(v) : null;

    public static byte[] Bytes(this PObject o, uint attribute) =>
        o.Attributes.TryGetValue(attribute, out var v) && v.Scalar is byte[] b ? b : [];

    public static long? Member(this PObject o, uint attribute, uint member) =>
        o.Attributes.TryGetValue(attribute, out var v) && v.Members is { } m && m.TryGetValue(member, out var x) ? ToNumber(x) : null;

    public static byte[] MemberBytes(this PObject o, uint attribute, uint member) =>
        o.Attributes.TryGetValue(attribute, out var v) && v.Members is { } m && m.TryGetValue(member, out var x) && x.Scalar is byte[] b ? b : [];

    /// <summary>The elements of a sparse array of byte strings with their keys.</summary>
    public static IEnumerable<(uint Key, byte[] Data)> SparseBytes(this PObject o, uint attribute)
    {
        if (!o.Attributes.TryGetValue(attribute, out var v) || v.Items is null || v.SparseKeys is null) yield break;
        for (int i = 0; i < v.Items.Count; i++)
            if (v.Items[i] is byte[] b) yield return (v.SparseKeys[i], b);
    }

    /// <summary>The parameter records with their numbers; the CPU counts them from 1 because a sparse array has no key 0.</summary>
    public static IEnumerable<(int Number, byte[] Data)> Records(this PObject o) => o.SparseBytes(HardwareIds.Records).Select(r => ((int)r.Key - 1, r.Data));

    /// <summary>The comment, in the first language that has one.</summary>
    public static string Comment(this PObject o) =>
        o.Attributes.TryGetValue(HardwareIds.Comment, out var v) && v.Items is { } items ? items.OfType<string>().FirstOrDefault(s => s.Length > 0) ?? "" : "";

    static long? ToNumber(PValue v) => v.Scalar switch
    {
        bool b => b ? 1 : 0,
        null or string or byte[] or float or double => null,
        ulong u => unchecked((long)u),
        IConvertible c => c.ToInt64(null),
        _ => null,
    };

    /// <summary>
    /// The engineering properties of an object. The CPU holds them as text (<c>2;#id="value"#id="value"</c>) or in binary
    /// form (32-bit version and count, then 64-bit id, 32-bit length and text for each property).
    /// </summary>
    public static Dictionary<ulong, string> Properties(byte[] data)
    {
        var result = new Dictionary<ulong, string>();
        if (data.Length > 2 && data[0] == (byte)'2' && data[1] == (byte)';')
        {
            string text = Encoding.UTF8.GetString(data);
            int i = 2;
            while (i < text.Length && text[i] == '#')
            {
                int eq = text.IndexOf("=\"", i, StringComparison.Ordinal);
                if (eq < 0 || !ulong.TryParse(text.AsSpan(i + 1, eq - i - 1), out ulong id)) break;
                int end = eq + 2;
                do end = text.IndexOf('"', end + (end > eq + 2 ? 1 : 0));
                while (end >= 0 && end + 1 < text.Length && text[end + 1] != '#');
                if (end < 0) break;
                result[id & 0x00FFFFFFFFFFFFFF | (id >> 56 != 0 ? Extended : 0)] = text[(eq + 2)..end];
                i = end + 1;
            }
            return result;
        }
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 1) return result;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        for (int p = 8; count > 0 && p + 12 <= data.Length; count--)
        {
            ulong id = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(p));
            int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p + 8));
            if (length < 0 || p + 12 + length > data.Length) break;
            result[id & 0x00FFFFFFFFFFFFFF | (id >> 56 != 0 ? Extended : 0)] = Encoding.UTF8.GetString(data, p + 12, length);
            p += 12 + length;
        }
        return result;
    }

    /// <summary>Marks the properties of the object type; their numbers overlap with those of the parameters.</summary>
    public const ulong Extended = 1UL << 56;

    /// <summary>Order number and configured firmware of the identification block.</summary>
    public static (string OrderNumber, string Firmware) Identification(this PObject o)
    {
        // block type 0x0020, length, version 1.0, vendor id, order number (20), serial number (16), hardware version, V x.y.z
        var b = o.Bytes(HardwareIds.Identification);
        if (b.Length < 50) return ("", "");
        string order = Encoding.ASCII.GetString(b, 8, 20).Trim(' ', '\0');
        // some modules carry the version digits as characters
        int[] version = [.. b[47..50].Select(x => x is >= 0x30 and <= 0x39 ? x - 0x30 : x == 0x20 ? 0 : x)];
        // V0.0 is a version as well; without the letter the CPU does not hold one
        string firmware = b[46] is > 0x20 and < 0x7F
            ? $"{(char)b[46]}{version[0]}.{version[1]}{(version[2] > 0 ? "." + version[2] : "")}" : "";
        return (order, firmware);
    }

    /// <summary>
    /// The system constants of a module with their hardware identifiers, e.g. Local~AI_1. Property 27 holds them in Base64:
    /// 32-bit count, then type id (64-bit), and name and value as text with a length byte.
    /// </summary>
    public static IEnumerable<(string Name, string Value)> SystemConstants(Dictionary<ulong, string> properties)
    {
        byte[] b;
        try { b = Convert.FromBase64String(properties.GetValueOrDefault(27UL) ?? ""); }
        catch (FormatException) { yield break; }
        for (int p = 4; p + 9 < b.Length;)
        {
            p += 8;
            string name = Take(), value = Take();
            if (name.Length > 0) yield return (name, value);

            string Take()
            {
                int n = p < b.Length ? Math.Min(b[p], b.Length - p - 1) : 0;
                string s = n > 0 ? Encoding.UTF8.GetString(b, p + 1, n) : "";
                p += 1 + n;
                return s;
            }
        }
    }
}
