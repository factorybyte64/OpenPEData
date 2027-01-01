using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The fields of PROFINET blocks (IEC 61158), out of the resource <c>network-blocks.txt</c>. Lines:
/// <list type="bullet">
/// <item><c>B</c> type of the block (hexadecimal) and version</item>
/// <item><c>G</c> group of the settings of the block, "PROFINET details" without it</item>
/// <item><c>K</c> the content (hexadecimal) of a block that no setting changes</item>
/// <item><c>N</c> offset from which on the block consists of other blocks, or <c>text</c> for the end of its last text</item>
/// <item><c>S</c> offset and length (or <c>*</c> for the rest) of values that are shown with the settings of the interface or port</item>
/// <item><c>F</c> offset, kind (<c>u8</c>, <c>u16</c>, <c>u32</c> with <c>.bit</c> or <c>*factor</c>, <c>uuid</c>, <c>text</c> with a length byte), unit or <c>-</c>, name, with <c>@</c> the identifier, and texts of the values</item>
/// </list>
/// Bytes that no line names have to be zero, else the block counts as partly decoded.
/// </summary>
internal static class NetworkBlocks
{
    const string Group = "PROFINET details";

    sealed record Field(int Offset, int Size, int Bit, double Factor, string Unit, string Name, string Id, Dictionary<uint, string> Texts);

    sealed class Layout
    {
        public int Nested = -1;
        public byte[]? Fixed;
        public string Group = NetworkBlocks.Group;
        public List<(int Offset, int Length)> Shown { get; } = [];
        public List<Field> Fields { get; } = [];
    }

    const int Uuid = 16, TextSize = -1, AfterText = -2;

    static readonly Lazy<Dictionary<(ushort Type, string Version), Layout>> Layouts = new(Load);

    /// <summary>True for the times of a module that works in step with the send clock, the only block of a module without a port.</summary>
    public static bool IsIsochronous(byte[] data) => data is [0x02, 0x04, var high, var low, 1, ..] && (high << 8 | low) is > 2 and var length && length <= data.Length - 4; // record 202 of the motor starters also begins with 0204

    /// <summary>Decodes the blocks of a record: Raw when none of them is known, Decoded when each byte of them is.</summary>
    public static HardwareRecordState Decode(byte[] data, List<HardwareParameter> parameters)
    {
        var result = new List<HardwareParameter>();
        bool complete = true, known = false;
        Blocks(data, result, ref complete, ref known);
        if (!known) return HardwareRecordState.Raw;
        parameters.AddRange(result);
        return complete ? HardwareRecordState.Decoded : HardwareRecordState.Partly;
    }

    static void Blocks(byte[] data, List<HardwareParameter> parameters, ref bool complete, ref bool known)
    {
        int p = 0;
        while (p + 6 <= data.Length)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p + 2));
            if (length < 2 || p + 4 + length > data.Length) break;
            var key = (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p)), $"{data[p + 4]}.{data[p + 5]}");
            if (Layouts.Value.TryGetValue(key, out var layout))
            {
                known = true;
                Block(layout, data[(p + 6)..(p + 4 + length)], parameters, ref complete, ref known);
            }
            else if (ConnectionRecords.Decode(key.Item1, data[(p + 6)..(p + 4 + length)], parameters) is { } all)
            {
                known = true;
                complete &= all;
            }
            else complete = false;
            p += 4 + length;
        }
        if (data.AsSpan(p).ContainsAnyExcept((byte)0)) complete = false;
    }

    static void Block(Layout layout, byte[] c, List<HardwareParameter> parameters, ref bool complete, ref bool known)
    {
        byte[] rest = [.. c]; // what no line of the layout explains
        if (layout.Fixed is { } constant && c.AsSpan().SequenceEqual(constant)) return;
        foreach (var (offset, length) in layout.Shown)
            if (offset < c.Length) rest.AsSpan(offset, Math.Min(length, c.Length - offset)).Clear();
        foreach (var f in layout.Fields)
        {
            int size = f.Size == TextSize ? f.Offset < c.Length ? 1 + c[f.Offset] : 1 : f.Size;
            if (f.Offset + size > c.Length)
            {
                complete = false;
                continue;
            }
            var bytes = c.AsSpan(f.Offset, size);
            string value;
            if (f.Size == Uuid) value = new Guid(bytes, bigEndian: true).ToString();
            else if (f.Size == TextSize) value = Encoding.ASCII.GetString(bytes[1..]);
            else
            {
                uint number = Number(bytes);
                if (f.Bit >= 0)
                {
                    Write(rest.AsSpan(f.Offset, size), Number(rest.AsSpan(f.Offset, size)) & ~(1u << f.Bit));
                    number = number >> f.Bit & 1;
                }
                if (f.Texts.Count > 0 && !f.Texts.ContainsKey(number)) complete = false;
                value = f.Texts.GetValueOrDefault(number) ?? (number * f.Factor).ToString("0.######", CultureInfo.InvariantCulture);
            }
            if (f.Bit < 0) rest.AsSpan(f.Offset, size).Clear();
            parameters.Add(f.Id.Length > 0 ? new(layout.Group, f.Name, value, f.Unit, f.Id, value) : new(layout.Group, f.Name, value, f.Unit));
        }
        int nested = layout.Nested == AfterText ? layout.Fields.Where(f => f.Size == TextSize && f.Offset < c.Length).Select(f => f.Offset + 1 + c[f.Offset]).LastOrDefault(-1) : layout.Nested;
        if (nested >= 0 && nested < c.Length)
        {
            rest.AsSpan(nested).Clear();
            Blocks(c[nested..], parameters, ref complete, ref known);
        }
        if (rest.AsSpan().ContainsAnyExcept((byte)0)) complete = false;
    }

    static uint Number(ReadOnlySpan<byte> b) => b.Length switch { 1 => b[0], 2 => BinaryPrimitives.ReadUInt16BigEndian(b), _ => BinaryPrimitives.ReadUInt32BigEndian(b) };

    static void Write(Span<byte> b, uint value)
    {
        for (int i = b.Length - 1; i >= 0; i--, value >>= 8) b[i] = (byte)value;
    }

    static Dictionary<(ushort, string), Layout> Load()
    {
        var result = new Dictionary<(ushort, string), Layout>();
        using var stream = typeof(NetworkBlocks).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.network-blocks.txt")!;
        using var reader = new StreamReader(stream);
        Layout layout = new();
        while (reader.ReadLine() is { } line)
        {
            string[] w = line.Split(' ', 5);
            switch (w[0])
            {
                case "B": result[(Convert.ToUInt16(w[1], 16), w[2])] = layout = new Layout(); break;
                case "G": layout.Group = line[2..]; break;
                case "K": layout.Fixed = Convert.FromHexString(w[1]); break;
                case "N": layout.Nested = w[1] == "text" ? AfterText : Int(w[1]); break;
                case "S": layout.Shown.Add((Int(w[1]), w[2] == "*" ? int.MaxValue : Int(w[2]))); break;
                case "F":
                    string[] kind = w[2].Split('.', '*'), text = w[4].Split('|');
                    layout.Fields.Add(new Field(Int(w[1]), kind[0] switch { "u8" => 1, "u16" => 2, "u32" => 4, "uuid" => Uuid, _ => TextSize },
                        w[2].Contains('*') || kind.Length < 2 ? -1 : Int(kind[1]),
                        w[2].Split('*') is [_, var factor] ? double.Parse(factor, CultureInfo.InvariantCulture) : 1, w[3] == "-" ? "" : w[3], text[0].Split('@')[0], text[0].Split('@') is [_, var id] ? id : "",
                        text.Skip(1).Select(t => t.Split('=')).ToDictionary(t => uint.Parse(t[0], CultureInfo.InvariantCulture), t => t[1])));
                    break;
            }
        }
        return result;

        static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    }
}
