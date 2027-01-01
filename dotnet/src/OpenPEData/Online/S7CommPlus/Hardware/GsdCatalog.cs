using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Device descriptions of a folder: GSDML files for IO devices, GSD files for DP slaves. The CPU holds only the bytes of
/// the parameters of these devices; the descriptions give the names, the positions and the value texts.
/// </summary>
internal sealed class GsdCatalog
{
    public static readonly GsdCatalog Empty = new([]);

    readonly List<(string Name, Func<byte[]> Read)> _files;
    readonly Dictionary<string, GsdDevice?> _ioDevices = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<int, List<GsdSlave>>? _slaves;

    GsdCatalog(List<(string Name, Func<byte[]> Read)> files) => _files = files;

    public bool IsEmpty => _files.Count == 0;

    /// <summary>The descriptions of a folder and its subfolders; also a single file.</summary>
    public static GsdCatalog Load(string path) => new([.. (File.Exists(path) ? [path] : Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
        .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".xml" or ".gsd" or ".gse" or ".gsg")).Select(f => (f, (Func<byte[]>)(() => File.ReadAllBytes(f))))]);

    /// <summary>The descriptions of a project: file name and content.</summary>
    public static GsdCatalog Of(IEnumerable<(string Name, Func<byte[]> Read)> files) => new([.. files]);

    /// <summary>The description of an IO device: the file the project used, else the newest file of the device.</summary>
    public GsdDevice? Find(string fileName, int vendorId, int deviceId)
    {
        string key = $"{fileName}|{vendorId}|{deviceId}";
        if (_ioDevices.TryGetValue(key, out var device)) return device;
        var xml = _files.Where(f => Path.GetExtension(f.Name).Equals(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var f in xml.Where(f => Path.GetFileName(f.Name).Equals(fileName, StringComparison.OrdinalIgnoreCase))
            .Concat(xml.OrderByDescending(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase)))
            if (GsdDevice.TryLoad(f.Read) is { } d && d.VendorId == vendorId && d.DeviceId == deviceId) return _ioDevices[key] = d;
        return _ioDevices[key] = null;
    }

    /// <summary>The descriptions of a DP slave by its ident number, English texts first.</summary>
    public GsdSlave? FindSlave(int ident)
    {
        if (_slaves is null)
        {
            _slaves = [];
            foreach (var f in _files.Where(f => !Path.GetExtension(f.Name).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetExtension(f.Name).ToLowerInvariant() switch { ".gse" => 0, ".gsd" => 1, _ => 2 }).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                if (GsdSlave.TryLoad(f.Read) is { } s)
                {
                    if (!_slaves.TryGetValue(s.Ident, out var list)) _slaves[s.Ident] = list = [];
                    list.Add(s);
                }
        }
        return _slaves.TryGetValue(ident, out var found) ? found[0] : null;
    }
}

/// <summary>An IO device description (GSDML).</summary>
internal sealed class GsdDevice
{
    readonly Dictionary<string, string> _texts = [];
    readonly Dictionary<string, Dictionary<string, string>> _values = [];
    readonly Dictionary<uint, XElement> _modules = [];
    readonly Dictionary<uint, List<XElement>> _submodules = [];

    public int VendorId { get; private init; }

    public int DeviceId { get; private init; }

    public static GsdDevice? TryLoad(Func<byte[]> file)
    {
        try { return Parse(XDocument.Load(new MemoryStream(file()))); }
        catch (Exception e) when (e is System.Xml.XmlException or IOException or UnauthorizedAccessException or FormatException or OverflowException) { return null; }
    }

    public static GsdDevice? Parse(XDocument xml)
    {
        if (Elements(xml, "DeviceIdentity").FirstOrDefault() is not { } identity) return null;
        var d = new GsdDevice { VendorId = (int)Number((string?)identity.Attribute("VendorID")), DeviceId = (int)Number((string?)identity.Attribute("DeviceID")) };
        foreach (var t in Elements(xml, "PrimaryLanguage").Elements().Where(e => e.Name.LocalName == "Text"))
            if ((string?)t.Attribute("TextId") is { } id) d._texts[id] = (string?)t.Attribute("Value") ?? "";
        foreach (var v in Elements(xml, "ValueItem"))
            if ((string?)v.Attribute("ID") is { } id)
                d._values[id] = v.Descendants().Where(a => a.Name.LocalName == "Assign").GroupBy(a => (string?)a.Attribute("Content") ?? "")
                    .ToDictionary(g => g.Key, g => d.TextOf(g.First()));
        foreach (var m in Elements(xml, "DeviceAccessPointItem").Concat(Elements(xml, "ModuleItem")))
            if ((string?)m.Attribute("ModuleIdentNumber") is { } ident) d._modules.TryAdd((uint)Number(ident), m);
        foreach (var s in Elements(xml, "VirtualSubmoduleItem").Concat(Elements(xml, "SubmoduleItem")).Concat(Elements(xml, "InterfaceSubmoduleItem")).Concat(Elements(xml, "PortSubmoduleItem")))
            if ((string?)s.Attribute("SubmoduleIdentNumber") is { } ident)
            {
                if (!d._submodules.TryGetValue((uint)Number(ident), out var list)) d._submodules[(uint)Number(ident)] = list = [];
                list.Add(s);
            }
        return d;
    }

    static IEnumerable<XElement> Elements(XDocument xml, string name) => xml.Descendants().Where(e => e.Name.LocalName == name);

    string TextOf(XElement e) => (string?)e.Attribute("TextId") is { } id ? _texts.GetValueOrDefault(id) ?? id : "";

    static long Number(string? s) => string.IsNullOrWhiteSpace(s) ? 0
        : s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(s, 16) : long.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Decodes a parameter record of a submodule.</summary>
    public HardwareRecordState Decode(uint module, uint? submodule, int index, byte[] data, List<HardwareParameter> parameters)
    {
        // a submodule belongs to its module; pluggable submodules stand in a list of their own
        var candidates = _submodules.GetValueOrDefault(submodule ?? 0) ?? [];
        var owner = _modules.GetValueOrDefault(module);
        var item = (candidates.FirstOrDefault(c => c.Ancestors().Contains(owner)) ?? candidates.FirstOrDefault(c => c.Name.LocalName == "SubmoduleItem") ?? owner)?
            .Descendants().FirstOrDefault(e => e.Name.LocalName == "ParameterRecordDataItem" && Number((string?)e.Attribute("Index")) == index);
        if (item is null) return HardwareRecordState.Raw;

        string group = item.Elements().FirstOrDefault(e => e.Name.LocalName == "Name") is { } n && TextOf(n) is { Length: > 0 } text ? text : $"Record {index}";
        bool complete = true;
        foreach (var r in item.Elements().Where(e => e.Name.LocalName == "Ref"))
        {
            string type = (string?)r.Attribute("DataType") ?? "";
            int at = (int)Number((string?)r.Attribute("ByteOffset"));
            if (Value(type, data, at, r) is not { } v)
            {
                complete = false;
                continue;
            }
            if ((string?)r.Attribute("Visible") == "false") continue;
            string raw = v.ToString(CultureInfo.InvariantCulture)!;
            string shown = (string?)r.Attribute("ValueItemTarget") is { } target && _values.TryGetValue(target, out var map) && map.TryGetValue(raw, out var meaning) ? meaning : raw;
            parameters.Add(new HardwareParameter(group, TextOf(r) is { Length: > 0 } name ? name : $"Byte {at}", shown, RawValue: raw));
        }
        return complete ? HardwareRecordState.Decoded : HardwareRecordState.Partly;
    }

    static IConvertible? Value(string type, byte[] data, int at, XElement r)
    {
        var b = at <= data.Length ? data.AsSpan(at) : default;
        int length = (int)Number((string?)r.Attribute("Length")), bit = (int)Number((string?)r.Attribute("BitOffset"));
        int bits = type == "Bit" ? 1 : r.Attribute("BitLength") is { } l ? (int)Number((string?)l) : 1;
        switch (type)
        {
            case "Bit" or "BitArea" when b.Length >= 1:
                // bit offsets above 7 continue in the following (lower significant) bytes of the area
                return bit < 8 && bit + bits <= 8 ? (b[0] >> bit) & ((1 << bits) - 1) : null;
            case "Boolean" when b.Length >= 1: return b[0] != 0 ? 1 : 0;
            case "Unsigned8" when b.Length >= 1: return (int)b[0];
            case "Integer8" when b.Length >= 1: return (int)(sbyte)b[0];
            case "Unsigned16" when b.Length >= 2: return (int)BinaryPrimitives.ReadUInt16BigEndian(b);
            case "Integer16" when b.Length >= 2: return (int)BinaryPrimitives.ReadInt16BigEndian(b);
            case "Unsigned32" when b.Length >= 4: return (long)BinaryPrimitives.ReadUInt32BigEndian(b);
            case "Integer32" when b.Length >= 4: return BinaryPrimitives.ReadInt32BigEndian(b);
            case "Unsigned64" when b.Length >= 8: return BinaryPrimitives.ReadUInt64BigEndian(b);
            case "Integer64" when b.Length >= 8: return BinaryPrimitives.ReadInt64BigEndian(b);
            case "Float32" when b.Length >= 4: return BinaryPrimitives.ReadSingleBigEndian(b);
            case "Float64" when b.Length >= 8: return BinaryPrimitives.ReadDoubleBigEndian(b);
            case "VisibleString" when length > 0 && b.Length >= length: return Encoding.Latin1.GetString(b[..length]).TrimEnd('\0', ' ');
            case "OctetString" when length > 0 && b.Length >= length: return Convert.ToHexString(b[..length]);
            default: return null;
        }
    }
}

/// <summary>A DP slave description (GSD).</summary>
internal sealed class GsdSlave
{
    sealed record Field(string Name, int Bit, int Bits, bool Signed, int Texts);

    sealed class Block
    {
        public int Length;
        public readonly List<(int Offset, int Reference)> References = [];
    }

    readonly Dictionary<int, Field> _fields = [];
    readonly Dictionary<int, Dictionary<long, string>> _texts = [];
    readonly Block _device = new();
    readonly Dictionary<string, Block> _modules = [];

    public int Ident { get; private set; }

    public static GsdSlave? TryLoad(Func<byte[]> file)
    {
        try { return Parse(Encoding.Latin1.GetString(file())); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or OverflowException) { return null; }
    }

    public static GsdSlave? Parse(string text)
    {
        var d = new GsdSlave();
        Block block = d._device;
        Dictionary<long, string>? texts = null;
        int field = -1;
        // a backslash continues a line, a semicolon starts a comment outside of quotation marks
        foreach (string raw in text.Replace("\r", "").Replace("\\\n", " ").Split('\n'))
        {
            string line = WithoutComment(raw).Trim();
            int eq = line.IndexOf('=');
            string key = (eq < 0 ? line : line[..eq]).Trim(), value = eq < 0 ? "" : line[(eq + 1)..].Trim();
            int index = 0;
            if (key.IndexOf('(') is > 0 and var open && key.IndexOf(')') is var close && close > open)
            {
                index = (int)Number(key[(open + 1)..close]);
                key = key[..open].Trim();
            }
            switch (key.ToLowerInvariant())
            {
                case "ident_number": d.Ident = (int)Number(value); break;
                case "prmtext": d._texts[(int)Number(value)] = texts = []; break;
                case "endprmtext": texts = null; break;
                case "text" when texts is not null: texts[index] = value.Trim('"'); break;
                case "extuserprmdata":
                    field = (int)Number(value.Split(' ', '\t', '"')[0]);
                    d._fields[field] = new Field(Quoted(value), 0, 8, false, -1);
                    break;
                case "endextuserprmdata": field = -1; break;
                case "prm_text_ref" when field >= 0: d._fields[field] = d._fields[field] with { Texts = (int)Number(value) }; break;
                case "module":
                    d._modules[Quoted(value).Trim()] = block = new Block();
                    break;
                case "endmodule": block = d._device; break;
                case "ext_module_prm_data_len" or "max_user_prm_data_len" or "user_prm_data_len": block.Length = (int)Number(value); break;
                case "ext_user_prm_data_ref": block.References.Add((index, (int)Number(value))); break;
                default:
                    if (field >= 0 && eq < 0 && Type(line) is { } t) d._fields[field] = d._fields[field] with { Bit = t.Bit, Bits = t.Bits, Signed = t.Signed };
                    break;
            }
        }
        return d.Ident != 0 ? d : null;

        static string WithoutComment(string s)
        {
            bool quoted = false;
            for (int i = 0; i < s.Length; i++)
                if (s[i] == '"') quoted = !quoted;
                else if (s[i] == ';' && !quoted) return s[..i];
            return s;
        }

        static string Quoted(string s) => s.IndexOf('"') is >= 0 and var a && s.IndexOf('"', a + 1) is var b && b > a ? s[(a + 1)..b] : "";
    }

    /// <summary>Type of a parameter: Unsigned8, Unsigned16, Signed8 ..., Bit(n), BitArea(first-last).</summary>
    static (int Bit, int Bits, bool Signed)? Type(string line)
    {
        string s = line.ToLowerInvariant();
        if (s.StartsWith("bitarea(", StringComparison.Ordinal) && s.IndexOf(')') is > 0 and var e)
        {
            var range = s[8..e].Split('-');
            int first = (int)Number(range[0]), last = (int)Number(range[^1]);
            return (first, last - first + 1, false);
        }
        if (s.StartsWith("bit(", StringComparison.Ordinal) && s.IndexOf(')') is > 0 and var c) return ((int)Number(s[4..c]), 1, false);
        foreach (int n in new[] { 32, 16, 8 })
            if (s.StartsWith($"unsigned{n}", StringComparison.Ordinal)) return (0, n, false);
            else if (s.StartsWith($"signed{n}", StringComparison.Ordinal)) return (0, n, true);
        return null;
    }

    static long Number(string s)
    {
        s = s.Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(s, 16)
            : long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v) ? v : 0;
    }

    /// <summary>
    /// Decodes the user parameters of the slave: those of the device, followed by those of the modules in the order of
    /// their slots. Returns the parameters of the device and of each module; null when the length does not fit.
    /// </summary>
    public (List<HardwareParameter> Device, List<List<HardwareParameter>> Modules)? Decode(byte[] user, IReadOnlyList<string> modules)
    {
        var blocks = new List<Block>();
        foreach (string m in modules)
        {
            if (!_modules.TryGetValue(m.Trim(), out var b)) return null;
            blocks.Add(b);
        }
        int own = user.Length - blocks.Sum(b => b.Length);
        if (own < 0 || (_device.References.Count > 0 && own < _device.References.Max(r => r.Offset) + 1)) return null;
        var device = Fields(_device, user.AsSpan(0, own));
        var result = new List<List<HardwareParameter>>();
        int p = own;
        foreach (var b in blocks)
        {
            result.Add(Fields(b, user.AsSpan(p, b.Length)));
            p += b.Length;
        }
        return (device, result);
    }

    List<HardwareParameter> Fields(Block block, ReadOnlySpan<byte> data)
    {
        var result = new List<HardwareParameter>();
        foreach (var (offset, reference) in block.References)
        {
            if (!_fields.TryGetValue(reference, out var f) || offset + (f.Bits + 7) / 8 > data.Length) continue;
            long v = 0;
            for (int i = 0; i < (f.Bits + 7) / 8; i++) v = v << 8 | data[offset + i];
            if (f.Bits < 8) v = v >> f.Bit & ((1L << f.Bits) - 1);
            else if (f.Signed && (v >> (f.Bits - 1) & 1) != 0) v -= 1L << f.Bits;
            string raw = v.ToString(CultureInfo.InvariantCulture);
            result.Add(new HardwareParameter("Device-specific parameters", f.Name,
                f.Texts >= 0 && _texts.TryGetValue(f.Texts, out var map) && map.TryGetValue(v, out var text) ? text : raw, RawValue: raw));
        }
        return result;
    }
}
