using System.Globalization;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The layout of the parameter records of the modules, out of the resource <c>module-parameters.txt</c>. Lines:
/// <list type="bullet">
/// <item><c>M</c> article numbers with firmware version (6ES7 .../V2.1), separated by commas</item>
/// <item><c>R</c> record number (a negative one for a property of the module), length in bytes, <c>+</c> when every bit in use is known, else <c>-</c></item>
/// <item><c>K</c> the bytes of the record in hexadecimal: bits without a field have to be as in here, else the record is not complete</item>
/// <item><c>C</c> group (Input, Output or Channel), first channel, number of repetitions, distance in bits, optional step: the
/// following fields repeat; a step of 8 means that TIA Portal has the setting once for 8 channels, the record holds it in each of them</item>
/// <item><c>F</c> attribute name (with <c>@variant</c> when this module needs other texts), first bit (<c>163,99</c>: bit 163 comes before the ones from bit 99 on), number of bits, kind, optional <c>?attribute=value,value!value</c>: only valid with
/// the first values, not with the ones behind the exclamation mark, not known for any other. <c>?A/B=1/10,4/*</c> takes two attributes
/// together, a star stands for every value of the second one that is not listed. An attribute can have several lines with different conditions</item>
/// </list>
/// Bits count from the highest bit of byte 0. Kinds: <c>b</c> True when set, <c>n</c> True when not set, <c>z</c> True when not zero, <c>u</c> unsigned,
/// <c>w</c> whole number of the unsigned one times the factor, <c>s</c> signed, <c>f</c> floating point (these with <c>*factor</c> and <c>+offset</c>), <c>a</c> analog value in the measuring or
/// output range of the channel, <c>d</c> two floating point numbers: True when the first one is the lower one, <c>r</c> revolutions of an absolute encoder out of its steps and the first and last bit of its position, <c>q</c> the factor divided by the number, <c>i</c> IP address, <c>t</c> text,
/// <c>p</c> checksum of a password: True when there is one, the bytes are never given out, <c>c</c> character sequence: a bit for each character that is checked, then the five characters, or a list <c>raw=value;raw=value;*=any other</c>; the value <c>-</c> stands for a setting
/// that the module does not use, it is not shown.
/// </summary>
internal static class ParameterLayouts
{
    internal const string ModeId = "OperatingMode";

    const int AddressText = 237;

    static readonly HashSet<string> AddressAttributes = ["name", "id", "type", "logAddrOut", "outLng", "logAddrIn", "inLng"];

    /// <summary>
    /// Whether the record is the description of the inputs and outputs of a module with time stamps: a text in XML that repeats position,
    /// addresses and lengths of the module, which are given out from their own place.
    /// </summary>
    public static bool IsAddressText(int number, byte[] data)
    {
        string text = number == AddressText ? System.Text.Encoding.Latin1.GetString(data).TrimEnd('\0', ' ') : "";
        int start = text.IndexOf("<freetels", StringComparison.Ordinal);
        if (!text.StartsWith("<?xml", StringComparison.Ordinal) || start < 0) return false;
        try
        {
            return System.Xml.Linq.XElement.Parse(text[start..]).Elements().ToList() is [{ HasElements: false } only] && only.Attributes().All(a => AddressAttributes.Contains(a.Name.LocalName));
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>Key of the entry <c>*=value</c> of a list: every number that is not in it.</summary>
    const ulong AnyOther = ulong.MaxValue;

    internal sealed record Field(string Id, int Bit, int Bits, char Kind, double Factor, double Offset, Dictionary<ulong, string>? Map, Condition? Condition)
    {
        /// <summary>A single bit elsewhere that comes before the first bit of the field; -1 when there is none.</summary>
        public int Lead { get; init; } = -1;
    }

    /// <summary>A field that TIA Portal only offers with certain values of another one.</summary>
    internal sealed record Condition(string Id, string[] With, string[] Without)
    {
        /// <summary>True or false for the values that are known to decide it, null for any other value.</summary>
        public bool? Holds(Func<string, string?> value)
        {
            var values = Id.Split('/').Select(value).TakeWhile(v => v is not null).ToList();
            int count = Id.Count(c => c == '/') + 1;
            for (int known = values.Count; known > 0; known--) // the most exact entry decides, "*" stands for any value of the settings that follow
                if (Listed(string.Join('/', values.Take(known).Concat(Enumerable.Repeat("*", count - known)))) is { } decided) return decided;
            return null;
        }

        bool? Listed(string value) => Without.Contains(value) ? false : With.Contains(value) || With.Contains("*") ? true : null;
    }

    internal sealed class Block
    {
        public string Group = "";
        public int First, Count = 1, Stride, Step = 1;
        public readonly List<Field> Fields = [];
    }

    internal sealed class Layout(bool complete, List<Block> blocks)
    {
        public bool Complete => complete;
        public List<Block> Blocks => blocks;

        /// <summary>Known content of the bits without a field; empty when it is not given.</summary>
        public byte[] Constant = [];

        /// <summary>Whether all bits without a field have the known content.</summary>
        public bool Explains(byte[] data)
        {
            if (Constant.Length == 0) return true;
            if (Constant.Length != data.Length) return false;
            byte[] rest = [.. data.Select((x, i) => (byte)(x ^ Constant[i]))];
            foreach (var block in Blocks)
                for (int c = 0; c < block.Count * block.Step; c++)
                    foreach (var f in block.Fields)
                    {
                        if (f.Lead >= 0 && f.Lead >> 3 < rest.Length) rest[f.Lead >> 3] &= (byte)~(0x80 >> (f.Lead & 7));
                        for (int i = f.Bit + c * (block.Stride / block.Step), end = i + f.Bits; i < end; i++)
                            if (i >= 0 && i >> 3 < rest.Length) rest[i >> 3] &= (byte)~(0x80 >> (i & 7));
                    }
            return rest.All(x => x == 0);
        }
    }

    static readonly Lazy<Dictionary<(string OrderNumber, int Record, int Length), Dictionary<string, Layout>>> All = new(Load);

    /// <summary>
    /// Decodes the records of a module together: whether a field applies may depend on a field of another record. For a firmware version
    /// without a layout of its own the layout of the other versions is used, but only when they all have the same one; the result then
    /// names the version it was taken from. A record is only complete when every field was read and every condition could be decided.
    /// </summary>
    /// <param name="parameters">Gets the values; what is in there already can decide conditions.</param>
    /// <param name="parts">The cut layouts when the records are the ones of a submodule with a part of the channels.</param>
    /// <param name="others">Values from elsewhere that can decide conditions as well.</param>
    public static List<(HardwareRecordState State, string LayoutVersion)> Decode(string orderNumber, string firmware, List<(int Number, byte[] Data)> records, List<HardwareParameter> parameters, IReadOnlyList<SplitModules.Part?>? parts = null, IReadOnlyList<HardwareParameter>? others = null) =>
        Decode(All.Value, orderNumber, firmware, records, parameters, parts, others);

    /// <summary>The layout for a record of a submodule that has only a part of the channels of the module; null for any other record.</summary>
    /// <param name="index">The number of the submodule, from 1.</param>
    /// <param name="outputs">Whether the submodule has outputs.</param>
    public static SplitModules.Part? FindPart(string orderNumber, string firmware, int number, int length, int index, bool outputs)
    {
        int record = number == 0 ? SplitModules.ModuleRecord : number; // record 0: the reference channel of an analog module
        var layouts = All.Value.Keys.Where(k => k.OrderNumber == orderNumber && k.Record == record).Select(k => k.Length).Distinct().Order().Select(l => (Length: l, Find(All.Value, orderNumber, firmware, record, l).Layout)).ToList();
        if (record == SplitModules.ModuleRecord && layouts is [{ Layout: { } only }] && SplitModules.WithoutChannelData(only, length, index, outputs) is { } bare) return bare;
        if (Find(All.Value, orderNumber, firmware, number, length).Layout is not null) return null;
        return layouts.Where(l => l.Length > length && l.Layout is not null).Select(l => SplitModules.Cut(l.Layout!, l.Length, orderNumber, number, length, index)).FirstOrDefault(p => p is not null);
    }

    /// <summary>The settings of a digital input module that make its first channels counters.</summary>
    public static IEnumerable<string> CountingSettings(string orderNumber, string firmware) =>
        All.Value.Keys.Where(k => k.OrderNumber == orderNumber && k.Record == SplitModules.ModuleRecord)
            .SelectMany(k => Find(All.Value, orderNumber, firmware, k.Record, k.Length).Layout?.Blocks ?? []).SelectMany(b => b.Fields).Select(f => f.Id)
            .Where(id => id is "CountingConfigurationOnChannel0andChannel1" or "CounterConfigurationOnChannel0ToChannel3Enabled").Distinct();

    internal static List<(HardwareRecordState State, string LayoutVersion)> Decode(Dictionary<(string OrderNumber, int Record, int Length), Dictionary<string, Layout>> layouts,
        string orderNumber, string firmware, List<(int Number, byte[] Data)> records, List<HardwareParameter> parameters, IReadOnlyList<SplitModules.Part?>? parts = null, IReadOnlyList<HardwareParameter>? others = null)
    {
        var known = new Dictionary<(string Group, string Id), string>();
        foreach (var p in parameters.Concat(others ?? []).Where(p => p.Id.Length > 0)) known[(p.Group, p.Id)] = p.RawValue;
        var found = records.Select((r, i) => i < parts?.Count && parts[i] is { } part ? (Layout: (Layout?)part.Layout, Version: "") : Find(layouts, orderNumber, firmware, r.Number, r.Data.Length)).ToList();
        var fields = new List<(int Record, string Group, Field Field, int Bit)>();
        for (int r = 0; r < records.Count; r++)
            foreach (var block in found[r].Layout?.Blocks ?? [])
                for (int c = 0; c < block.Count; c++)
                    foreach (var f in block.Fields)
                        fields.Add((r, block.Group.Length > 0 ? $"{block.Group} {block.First + c * block.Step}" : ModuleGroup, f, f.Bit + c * block.Stride));

        bool Applies(string group, Field f) => f.Condition is null || (f.Condition.Holds(id => known.GetValueOrDefault((group, id)) ?? known.GetValueOrDefault((ModuleGroup, id))) == true);
        var several = fields.GroupBy(f => (f.Group, f.Field.Id)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(); // of these the one with the right condition counts
        foreach (var (r, group, f, bit) in fields.OrderBy(f => f.Field.Kind == 'a' ? 2 : several.Contains((f.Group, f.Field.Id)) ? 1 : 0)) // an analog value needs the range
            if ((!several.Contains((group, f.Id)) || Applies(group, f)) && Raw(f, records[r].Data, bit, id => known.GetValueOrDefault((group, id))) is { } raw) known[(group, f.Id)] = raw;

        // a condition on a setting that itself does not apply is not met: a channel that is switched off has no range and nothing that depends on it
        bool? Holds(string group, Field f)
        {
            if (f.Condition is not { } condition) return true;
            if (condition.Holds(id => known.GetValueOrDefault((group, id)) ?? known.GetValueOrDefault((ModuleGroup, id))) is { } decided) return decided;
            var needed = fields.Where(x => x.Group == group && x.Field.Id == condition.Id && x.Field.Condition?.Id != condition.Id).ToList();
            return needed.Count > 0 && needed.All(x => x.Field != f && Holds(group, x.Field) == false) ? false : null;
        }

        bool[] complete = [.. found.Select(f => f.Layout?.Complete == true)];
        for (int r = 0; r < records.Count; r++) complete[r] &= found[r].Layout?.Explains(records[r].Data) == true;
        foreach (var (r, group, f, _) in fields)
        {
            bool? applies = Holds(group, f);
            string? value = known.GetValueOrDefault((group, f.Id));
            if (applies is null || applies == true && value is null) complete[r] = false;
            if (applies == true && value == "-" && f.Id == ModeId && !parameters.Any(p => p.Group == group && p.Name == ParameterTexts.Name(ModeId)))
                parameters.Add(new(group, ParameterTexts.Name(ModeId), "Technology object or manual operation", "", "", "") { LayoutVersion = found[r].Version }); // the record is the same for both
            if (applies != true || value is null or "-" || parameters.Any(p => p.Group == group && p.Id == ParameterTexts.Attribute(f.Id))) continue;
            if (f.Bits == 0 && found[r].Layout!.Explains(records[r].Data) == false)
            {
                // a value that the record does not hold itself is only known for the content the layout was made for
                if (!parameters.Any(p => p.Group == group && p.Name == ParameterTexts.Name(f.Id))) parameters.Add(new(group, ParameterTexts.Name(f.Id), PlainTextGaps.Mark, "", "", "") { LayoutVersion = found[r].Version });
                continue;
            }
            var parameter = ParameterTexts.Create(group, f.Id, value) with { LayoutVersion = found[r].Version };
            if (f.Id == ParameterTexts.MeasuringInput && value == "0" && known.ContainsKey((group, "SignalType"))) parameter = parameter with { Value = ParameterTexts.ZeroMark };
            parameters.Add(parameter);
        }
        return [.. found.Select((f, r) => (f.Layout is null ? HardwareRecordState.Raw : complete[r] ? HardwareRecordState.Decoded : HardwareRecordState.Partly, f.Version))];
    }

    const string ModuleGroup = "Module";

    static (Layout? Layout, string Version) Find(Dictionary<(string OrderNumber, int Record, int Length), Dictionary<string, Layout>> layouts, string orderNumber, string firmware, int number, int length)
    {
        if (!layouts.TryGetValue((orderNumber, number, length), out var versions)) return (null, "");
        if (versions.TryGetValue(Version(firmware), out var layout)) return (layout, "");
        return versions.Values.Distinct().Count() > 1 ? (null, "") : (versions.Last().Value, versions.Last().Key);
    }

    /// <summary>MD5 checksum of an empty password.</summary>
    static readonly byte[] NoPassword = Convert.FromHexString("D41D8CD98F00B204E9800998ECF8427E");

    /// <summary>The record with zeros in place of the checksums of passwords.</summary>
    public static byte[] WithoutPasswords(string orderNumber, string firmware, int number, byte[] data) => WithoutPasswords(All.Value, orderNumber, firmware, number, data);

    internal static byte[] WithoutPasswords(Dictionary<(string OrderNumber, int Record, int Length), Dictionary<string, Layout>> layouts, string orderNumber, string firmware, int number, byte[] data)
    {
        byte[] result = data;
        foreach (var block in Find(layouts, orderNumber, firmware, number, data.Length).Layout?.Blocks ?? [])
            foreach (var f in block.Fields.Where(f => f.Kind == 'p'))
                for (int c = 0; c < block.Count; c++)
                {
                    if (result == data) result = [.. data];
                    result.AsSpan((f.Bit + c * block.Stride) / 8, f.Bits / 8).Clear();
                }
        return result;
    }

    /// <summary>The value of a field as TIA Portal Openness gives it; null for a value outside of the known ones.</summary>
    static string? Raw(Field f, byte[] data, int bit, Func<string, string?> other)
    {
        if (bit < 0 || bit + f.Bits > data.Length * 8) return null;
        if (f.Kind is 't' or 'p' or 'i' or 'c')
        {
            var bytes = data.AsSpan(bit / 8, f.Bits / 8);
            if (f.Kind == 'i') return string.Join('.', bytes.ToArray());
            if (f.Kind == 'p') return bytes.IndexOfAnyExcept((byte)0) >= 0 && !bytes.SequenceEqual(NoPassword) ? "True" : "False";
            if (f.Kind == 'c') return CharacterSequence(bytes);
            int end = bytes.IndexOf((byte)0);
            return System.Text.Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
        }
        if (f.Lead >= data.Length * 8) return null;
        ulong v = f.Lead < 0 ? 0 : Bit(data, f.Lead);
        for (int i = bit; i < bit + f.Bits; i++) v = v << 1 | Bit(data, i);
        switch (f.Kind)
        {
            case 'b': return v != 0 ? "True" : "False";
            case 'n': return v == 0 ? "True" : "False";
            case 'd': return BitConverter.UInt32BitsToSingle((uint)(v >> 32)) < BitConverter.UInt32BitsToSingle((uint)v) ? "True" : "False";
            case 'z': return v != 0 ? "True" : "False";
            case 'q': return v == 0 ? null : ((float)(f.Factor / v)).ToString("0.#######", CultureInfo.InvariantCulture);
            case 'm': return f.Map!.GetValueOrDefault(v) ?? f.Map!.GetValueOrDefault(AnyOther);
            case 'r':
                int steps = (int)(v >> 16), first = (int)(v >> 8 & 0xFF), last = (int)(v & 0xFF);
                return steps == 0 || last < first || last > 31 ? null : (1L << (last - first + 1) >> (32 - System.Numerics.BitOperations.LeadingZeroCount((uint)steps - 1))).ToString(CultureInfo.InvariantCulture);
            case 'a':
                if (other("AdjustMeasuringRange") == "True") // the nominal range is the one between the two limits, in thousandths
                    return double.TryParse(other("HighLimit"), CultureInfo.InvariantCulture, out double high) && double.TryParse(other("LowLimit"), CultureInfo.InvariantCulture, out double low)
                        ? Math.Round(((high + low) / 2 + (short)v / ParameterTexts.FullScale * (high - low) / 2) / 1000, 3).ToString(CultureInfo.InvariantCulture) : null;
                // the module counts from the centre of a scaled range; without the scaling the record keeps a centre that is not used
                double center = 0;
                if (other("ScalableMeasuringRange") == "True" && !double.TryParse(other("MeasuringRangeCenter"), CultureInfo.InvariantCulture, out center)) return null;
                string? output = other("OperatingRangeOutput");
                return (output ?? other("OperatingRange")) is { } range && ParameterTexts.Scale(range, other("MeasuringRangeResolution") switch { "2" => 0.001, "1" => 0.01, _ => other("ScalableMeasuringRange") == "True" ? 0.01 : null },
                    other("MeasuringTemperatureCoefficient") == "18", output is not null) is var (factor, offset)
                    ? Math.Round((short)v * factor + offset + center, 3).ToString(CultureInfo.InvariantCulture) : null;
            default:
                double d = f.Kind switch
                {
                    'w' => Math.Floor(v * f.Factor) / f.Factor,
                    's' => (double)((long)(v << (64 - f.Bits)) >> (64 - f.Bits)),
                    'f' => BitConverter.UInt32BitsToSingle((uint)v),
                    _ => (double)v,
                };
                return f.Kind == 'f' ? ((float)(d * f.Factor + f.Offset)).ToString("0.#######", CultureInfo.InvariantCulture)
                    : (d * f.Factor + f.Offset).ToString("0.#########", CultureInfo.InvariantCulture);
        }
    }

    static uint Bit(byte[] data, int number) => (uint)(data[number >> 3] >> (7 - (number & 7)) & 1);

    /// <summary>Major and minor version: V2.1.3 becomes V2.1, no version V0.0.</summary>
    static string Version(string firmware) => firmware.Split('.') is [var major, var minor, ..] ? major + "." + minor : "V0.0";

    static Dictionary<(string, int, int), Dictionary<string, Layout>> Load()
    {
        using var stream = typeof(ParameterLayouts).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.module-parameters.txt")
            ?? throw new InvalidOperationException("The parameter layouts are missing.");
        using var reader = new StreamReader(stream);
        return Read(reader);
    }

    internal static Dictionary<(string OrderNumber, int Record, int Length), Dictionary<string, Layout>> Read(TextReader reader)
    {
        var result = new Dictionary<(string, int, int), Dictionary<string, Layout>>();
        string[] modules = [];
        Layout? layout = null;
        Block? block = null;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 2 || line[0] == '#') continue;
            string rest = line[2..];
            string[] p = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (line[0])
            {
                case 'M':
                    modules = rest.Split(',', StringSplitOptions.TrimEntries);
                    break;
                case 'R':
                    layout = new Layout(p[2] == "+", [block = new Block()]);
                    foreach (string m in modules)
                    {
                        int slash = m.LastIndexOf('/');
                        var key = (m[..slash], Int(p[0]), Int(p[1]));
                        if (!result.TryGetValue(key, out var versions)) result[key] = versions = new(StringComparer.Ordinal);
                        versions[m[(slash + 1)..]] = layout;
                    }
                    break;
                case 'K':
                    layout!.Constant = Convert.FromHexString(rest);
                    break;
                case 'C':
                    layout!.Blocks.Add(block = new Block { Group = p[0], First = Int(p[1]), Count = Int(p[2]), Stride = Int(p[3]), Step = p.Length > 4 ? Int(p[4]) : 1 });
                    break;
                case 'F':
                    block!.Fields.Add(ReadField(p));
                    break;
            }
        }
        return result;
    }

    /// <summary>The characters in hexadecimal notation, a hyphen for each one that is not checked.</summary>
    static string CharacterSequence(ReadOnlySpan<byte> bytes)
    {
        var characters = new string[bytes.Length - 1];
        for (int i = 0; i < characters.Length; i++) characters[i] = (bytes[0] >> i & 1) != 0 ? bytes[i + 1].ToString("X2", CultureInfo.InvariantCulture) : "-";
        return string.Join(' ', characters);
    }

    static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    static Field ReadField(string[] p)
    {
        string kind = p[3];
        int comma = p[1].IndexOf(','), lead = comma < 0 ? -1 : Int(p[1][..comma]), bit = Int(p[1][(comma + 1)..]);
        Condition? condition = null;
        if (p.Length > 4)
        {
            int eq = p[4].IndexOf('=');
            string[] values = p[4][(eq + 1)..].Split('!');
            condition = new Condition(p[4][1..eq], values[0].Split(','), values.Length > 1 ? values[1].Split(',') : []);
        }
        if (kind.Contains('='))
        {
            var map = kind.Split(';').Select(e => e.Split('=')).ToDictionary(e => e[0] == "*" ? AnyOther : ulong.Parse(e[0], CultureInfo.InvariantCulture), e => e[1]);
            return new Field(p[0], bit, Int(p[2]), 'm', 1, 0, map, condition) { Lead = lead };
        }
        double factor = 1, offset = 0;
        if (kind.IndexOf('*') is > 0 and var star)
        {
            string[] scale = kind[(star + 1)..].Split('+', 2);
            factor = double.Parse(scale[0], CultureInfo.InvariantCulture);
            if (scale.Length > 1) offset = double.Parse(scale[1], CultureInfo.InvariantCulture);
        }
        return new Field(p[0], bit, Int(p[2]), kind[0], factor, offset, null, condition) { Lead = lead };
    }
}
