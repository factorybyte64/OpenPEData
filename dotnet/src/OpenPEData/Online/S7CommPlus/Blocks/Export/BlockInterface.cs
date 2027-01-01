using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>One interface member (or struct member) of a block, read from the CPU's InterfaceDescription.</summary>
internal sealed class ExportMember
{
    public required string Name { get; init; }
    /// <summary>Type in TIA source notation, user types quoted: <c>Int</c>, <c>Array[0..7] of "MyUdt"</c>; "Struct" for an anonymous struct.</summary>
    public required string Type { get; init; }
    public List<ExportMember> Children { get; } = new();
    public string? StartValue { get; set; }
    public Dictionary<string, string> Comments { get; } = new();
    public bool Retain { get; init; }
    /// <summary>Member the compiler adds to a GRAPH block for its own use; TIA does not show or export it.</summary>
    public bool Internal { get; init; }
    /// <summary>Member GRAPH predefines (parameters, steps, transitions): TIA supplies its comment and start value.</summary>
    public bool Predefined { get; init; }
    /// <summary>MFlags of the member (15 without the attribute): bit 0 accessible from HMI and OPC UA, bit 1 visible, bit 6 read-only from outside, bit 9 setpoint.</summary>
    public int Flags { get; init; } = 15;
    /// <summary>The attributes that differ from the default, with the names of SimaticML. Without access a member is neither visible nor writable.</summary>
    public IEnumerable<(string name, bool value)> Attributes
    {
        get
        {
            bool accessible = (Flags & 1) != 0;
            if (!accessible) yield return ("ExternalAccessible", false);
            if (!accessible || (Flags & 2) == 0) yield return ("ExternalVisible", false);
            if (!accessible || (Flags & 64) != 0) yield return ("ExternalWritable", false);
            if ((Flags & 512) != 0) yield return ("SetPoint", true);
        }
    }
    /// <summary>System library type (DTL, TON_TIME, …): instruction name and version major.minor.</summary>
    public string? LibInstruction { get; init; }
    public string? LibVersion { get; init; }
    /// <summary>Array start values in element order (TIA writes them as an initialiser list), or null.</summary>
    public List<string>? ArrayValues { get; set; }
    /// <summary>
    /// Classic-source initialiser TIA's generator writes for a PLC-data-type member of a code block interface,
    /// e.g. <c>((), (), (), [1, 2, 3, 4])</c>: one entry per type member, the array defaults of the type in brackets,
    /// "()" for every other member. Null when the type has no array defaults (then TIA writes no initialiser).
    /// </summary>
    public string? TypeDefaults { get; set; }
    /// <summary>An anonymous struct or an array of one: the members are in <see cref="Children"/>.</summary>
    public bool IsStruct => Type == "Struct" || Type.EndsWith(" of Struct", StringComparison.Ordinal);
}

/// <summary>
/// One start value of a data block, written after the declaration (classic source: in BEGIN; SD: after the last
/// END_VAR). <paramref name="Path"/> holds the member names with an optional index suffix ("arr", "[1]");
/// <paramref name="Deep"/> marks a value inside an array element or a PLC data type, which TIA's SD export indents one
/// level deeper.
/// </summary>
internal sealed record DbValue(List<(string name, string index)> Path, string Value, bool Deep);

/// <summary>One interface section (Input, Output, InOut, Static, Temp, Constant, Return).</summary>
internal sealed record ExportSection(string Kind, List<ExportMember> Members);

/// <summary>
/// The interface of a block as the CPU serves it (InterfaceDescription, attribute 2544): sections, members and start
/// values. The readable source and the export formats both read it here.
/// </summary>
internal sealed class BlockInterface
{
    /// <summary>Instance DB: name of the FB (or system FB type) it is an instance of.</summary>
    public string? InstanceOf { get; private init; }
    /// <summary>Return type of an FC, "Void" without one; null for other blocks.</summary>
    public string? FcReturnType { get; private init; }
    public List<ExportSection> Sections { get; private init; } = new();
    /// <summary>Type of an array data block, "Array[0..9] of Int".</summary>
    public string? ArrayOf { get; private init; }
    /// <summary>
    /// Start values that <see cref="Sections"/> does not show, in the CPU's order: values inside a member of a PLC data
    /// type or a multi-instance, and all values when the declaration was read without values.
    /// </summary>
    public List<DbValue> OtherValues { get; private init; } = new();

    /// <param name="root">Root of the interface XML; null gives an empty interface.</param>
    /// <param name="type">OB, FB, FC, DB or UDT.</param>
    /// <param name="valuesInDeclaration">False leaves the start values out of the members (classic source and SD of a
    /// data block write them after the declaration).</param>
    public static BlockInterface Parse(XElement? root, string type, Dictionary<string, Dictionary<string, string>> comments,
        Func<uint, string?>? typeNameOf, bool valuesInDeclaration)
    {
        if (root?.Elements("Part").FirstOrDefault() is not { } block) return new();
        if (type == "DB" && (string?)block.Attribute("Kind") == "Values")
        {
            // instance DB or DB of a PLC data type: the type travels as the sub part, the DB's own start values
            // are the Values payload of this part
            var typePart = block.Element("SubParts")?.Elements("Part").FirstOrDefault(x => x.Attribute("Block") is not null);
            return new()
            {
                InstanceOf = (string?)typePart?.Attribute("Block"),
                OtherValues = typePart is null ? new() : ResolveValues(Vs(block.Element("Payload")), typePart),
            };
        }

        var own = OwnValues(block);
        var reader = new MemberReader(valuesInDeclaration ? own : new(), comments, typeNameOf, block);
        var sections = new List<ExportSection>();
        string? fcReturn = null;
        if (type is "DB" or "UDT")
        {
            var members = block.Element("Payload")?.Element("Root")?.Elements("Member").Select(m => reader.Member(m, block, "")).ToList() ?? new();
            sections.Add(new ExportSection(type == "UDT" ? "Struct" : "Static", members));
        }
        else
        {
            foreach (var (kind, members, owner) in FindSections(block))
            {
                var ms = members.Select(m => reader.Member(m, owner, "")).ToList();
                if (kind == "Return") fcReturn = ms.FirstOrDefault()?.Type;
                else sections.Add(new ExportSection(kind, ms));
            }
        }
        var other = ResolveValues(own.Where(v => !reader.Shown.Contains(v.p)).ToList(), block);
        // an array data block: a header the compiler fills, and the array THIS
        string? arrayOf = type == "DB" && sections[0].Members is [{ Type: "ArrayDBHeader" }, { Name: "THIS" } array] ? array.Type : null;
        return new()
        {
            ArrayOf = arrayOf,
            FcReturnType = type == "FC" ? fcReturn ?? "Void" : null,
            Sections = sections,
            OtherValues = arrayOf is null ? other : other.Where(v => v.Path[0].name == "THIS").ToList(),
        };
    }

    /// <summary>Bit of MFlags on members the compiler adds.</summary>
    private const int InternalMember = 0x1000;
    /// <summary>Bit of MFlags on members GRAPH predefines.</summary>
    private const int PredefinedMember = 0x04;

    /// <summary>
    /// Maximum and warning time of the steps of a GRAPH block by step name. They are start values of the step members; the
    /// step type is a library type (G7_StepPlus_V6) the CPU names without its members, T_MAX has the id 70, T_WARN 71.
    /// </summary>
    public static Dictionary<string, (string? max, string? warn)> StepTimes(XElement? root)
    {
        var d = new Dictionary<string, (string?, string?)>();
        if (root?.Elements("Part").FirstOrDefault() is not { } block) return d;
        var values = OwnValues(block).DistinctBy(v => v.p).ToDictionary(v => v.p, v => v.v);
        foreach (var m in FindSections(block).Where(s => s.kind == "Static").SelectMany(s => s.members))
            if ((string?)m.Attribute("Type") == "G7_StepPlus_V6" && (string?)m.Attribute("ID") is { } id && (string?)m.Attribute("Name") is { } name)
                d[name] = (values.GetValueOrDefault(id + ":70"), values.GetValueOrDefault(id + ":71"));
        return d;
    }

    // ------------------------------------------------------------------ members

    private sealed class MemberReader(List<(string p, string v)> values, Dictionary<string, Dictionary<string, string>> comments,
        Func<uint, string?>? typeNameOf, XElement blockPart)
    {
        private readonly Dictionary<string, string> _values = values.DistinctBy(v => v.p).ToDictionary(v => v.p, v => v.v);
        private readonly Dictionary<string, List<(string index, string path)>> _elements = values.DistinctBy(v => v.p)
            .Where(v => v.p.EndsWith(']')).Select(v => (v.p, at: v.p.LastIndexOf('[')))
            .GroupBy(v => v.p[..v.at], v => (v.p[(v.at + 1)..^1], v.p)).ToDictionary(g => g.Key, g => g.ToList());

        /// <summary>Paths of the values that a member shows.</summary>
        public HashSet<string> Shown { get; } = new();

        public ExportMember Member(XElement m, XElement ownerPart, string parentPath)
        {
            string name = (string?)m.Attribute("Name") ?? "?";
            string id = (string?)m.Attribute("ID") ?? "";
            string path = parentPath.Length == 0 ? id : parentPath + ":" + id;
            uint rid = ParseHex((string?)m.Attribute("RID"));
            bool retain = (string?)m.Attribute("Remanence") == "Retain";
            int flags = (int?)m.Attribute("MFlags") ?? 15;
            string? declared = (string?)m.Attribute("Type");
            if ((declared is null || declared.EndsWith(" of Struct", StringComparison.Ordinal)) && (int?)m.Attribute("SubPartIndex") is int si
                && SubPart(ownerPart, si) is { } sub && (string?)sub.Attribute("Kind") == "Structure")
            {
                // anonymous struct (RID 0x91/0x92 in DBs and FCs, 0x93 in FB statics): members in a Structure sub part
                var st = new ExportMember { Name = name, Type = declared ?? "Struct", Retain = retain, Flags = flags };
                Fill(st, path);
                foreach (var im in sub.Element("Payload")?.Element("Member")?.Elements("Member") ?? Enumerable.Empty<XElement>())
                    st.Children.Add(Member(im, sub, path));
                return st;
            }
            string type = TypeName(m, rid);
            string? lib = null, libVer = null;
            if ((int?)m.Attribute("SubPartIndex") is int sp && (rid & 0xFF000000) == 0x02000000)
            {
                // system type (DTL, IEC_TIMER …): the External reference names the library element "guid:NAME:1.0.3"
                var ext = blockPart.Element("ExternalReferences")?.Elements("External")
                    .FirstOrDefault(e => (int?)e.Attribute("SubPartIndex") == sp);
                var le = ((string?)ext?.Attribute("LibElement"))?.Split(':');
                if (le is { Length: 3 })
                {
                    lib = ArrayType.Match(type) is { Success: true } array ? array.Groups["type"].Value : type;
                    var v = le[2].Split('.');
                    libVer = v.Length >= 2 ? v[0] + "." + v[1] : le[2];
                }
            }
            bool intern = (flags & InternalMember) != 0;
            var em = new ExportMember { Name = name, Type = type, Retain = retain, Internal = intern, Predefined = m.Attribute("MFlags") is not null && (flags & PredefinedMember) != 0, Flags = flags, LibInstruction = lib, LibVersion = libVer };
            if (m.Attribute("Type") is not null && (string?)m.Attribute("Type") is { } tq && tq.StartsWith('"')
                && (int?)m.Attribute("SubPartIndex") is int tsi && SubPart(ownerPart, tsi) is { } tsrc
                && (string?)tsrc.Attribute("Kind") == "DataTypeSource")
                em.TypeDefaults = TypeDefaultTuple(tsrc);
            Fill(em, path);
            return em;
        }

        private void Fill(ExportMember em, string path)
        {
            if (_values.TryGetValue(path, out var v))
            {
                em.StartValue = v;
                Shown.Add(path);
            }
            else if (_elements.TryGetValue(path, out var elements)
                     && ArrayValues(em.Type, elements.Select(e => (e.index, _values[e.path])).ToList()) is { } list)
            {
                em.ArrayValues = list;
                Shown.UnionWith(elements.Select(e => e.path));
            }
            if (comments.TryGetValue(path, out var c)) foreach (var kv in c) em.Comments[kv.Key] = kv.Value;
        }

        private string TypeName(XElement m, uint rid)
        {
            if ((string?)m.Attribute("Type") is { Length: > 0 } t) return t;
            if ((rid & 0xFF000000) == 0x02000000)
            {
                int kind = (int)((rid >> 16) & 0xFF);
                string soft = SclRenderer.SoftType((int)(rid & 0xFFFF));
                return kind switch
                {
                    0 => soft,
                    0x20 => "REF_TO " + soft,
                    _ => $"/*RID 0x{rid:X8}*/",
                };
            }
            if (typeNameOf?.Invoke(rid) is { } n) return "\"" + n + "\"";
            return $"/*RID 0x{rid:X8}*/";
        }
    }

    private static readonly Regex ArrayType = new(@"^Array\[(?<dims>[^\]]+)\] of (?<type>.+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Dimension = new(@"^\s*(-?\d+)\s*\.\.\s*(-?\d+)\s*$", RegexOptions.CultureInvariant);

    /// <summary>Most elements an initialiser list repeats the default of the data type for.</summary>
    private const int MaxFilled = 1000;

    /// <summary>
    /// Start values of an array as an initialiser list. The CPU names only the elements that have a start value, a list
    /// counts from the first element: the ones left out in between get the default of the data type. Null when the
    /// position of an element or that default is not known.
    /// </summary>
    internal static List<string>? ArrayValues(string type, List<(string index, string value)> elements)
    {
        var m = ArrayType.Match(type);
        if (!m.Success) return null;
        var dims = new List<(long low, long count)>();
        foreach (string dim in m.Groups["dims"].Value.Split(','))
        {
            var d = Dimension.Match(dim);
            if (!d.Success || !long.TryParse(d.Groups[1].Value, out long low) || !long.TryParse(d.Groups[2].Value, out long high) || high < low) return null;
            dims.Add((low, high - low + 1));
        }
        var at = new SortedDictionary<long, string>();
        foreach (var (index, value) in elements)
        {
            string[] parts = index.Split(',');
            if (parts.Length != dims.Count) return null;
            long position = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!long.TryParse(parts[i], NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out long n)
                    || n < dims[i].low || n - dims[i].low >= dims[i].count) return null;
                position = position * dims[i].count + (n - dims[i].low);
            }
            at[position] = value;
        }
        if (at.Count == 0) return null;
        long length = at.Keys.Last() + 1;
        string? fill = null;
        if (length > at.Count && (length - at.Count > MaxFilled || (fill = DefaultOf(m.Groups["type"].Value)) is null)) return null;
        var list = new List<string>();
        for (long i = 0; i < length; i++) list.Add(at.TryGetValue(i, out var v) ? v : fill!);
        return list;
    }

    private static string? DefaultOf(string type) => type.ToUpperInvariant().Split('[')[0] switch
    {
        "BOOL" => "FALSE",
        "SINT" or "INT" or "DINT" or "LINT" or "USINT" or "UINT" or "UDINT" or "ULINT" => "0",
        "BYTE" or "WORD" or "DWORD" or "LWORD" => "16#0",
        "REAL" or "LREAL" => "0.0",
        "TIME" => "T#0ms",
        "LTIME" => "LT#0ns",
        "S5TIME" => "S5T#0ms",
        "DATE" => "D#1990-01-01",
        "TIME_OF_DAY" or "TOD" => "TOD#00:00:00",
        "STRING" => "''",
        "WSTRING" => "WSTRING#''",
        _ => null,
    };

    // ------------------------------------------------------------------ parts

    /// <summary>Interface sections; members in the section's sub part or inline (Return, Constant of an FC).</summary>
    private static IEnumerable<(string kind, List<XElement> members, XElement owner)> FindSections(XElement block)
    {
        foreach (var m in block.Element("Payload")?.Element("Root")?.Elements("Member") ?? Enumerable.Empty<XElement>())
        {
            var part = (int?)m.Attribute("SubPartIndex") is int i ? block.Element("SubParts")?.Elements("Part").ElementAtOrDefault(i) : null;
            if (part is not null && !part.HasAttributes && !part.HasElements) part = null;   // empty placeholder
            var members = part?.Element("Payload")?.Element("Member")?.Elements("Member").ToList() ?? new();
            if (members.Count == 0) members = m.Elements("Member").ToList();
            yield return ((string?)m.Attribute("Name") ?? "", members, part ?? block);
        }
    }

    /// <summary>Sub part <paramref name="index"/> of the nearest enclosing part that has sub parts (struct and type
    /// references index the SubParts of their DB/type/block source, also from inside a nested Structure part).</summary>
    private static XElement? SubPart(XElement owner, int index) =>
        owner.AncestorsAndSelf("Part")
             .Select(pp => pp.Element("SubParts")?.Elements("Part").ElementAtOrDefault(index))
             .FirstOrDefault(x => x is not null);

    private static string? TypeDefaultTuple(XElement typeSource)
    {
        var vals = OwnValues(typeSource);
        bool any = false;
        var items = RootMembers(typeSource).Select(m =>
        {
            string id = (string?)m.Attribute("ID") ?? "";
            var el = vals.Where(v => v.p.StartsWith(id + "[", StringComparison.Ordinal) && v.p.IndexOf(':') < 0).Select(v => v.v).ToList();
            if (el.Count == 0) return "()";
            any = true;
            return "[" + string.Join(", ", el) + "]";
        }).ToList();
        return any ? "(" + string.Join(", ", items) + ")" : null;
    }

    /// <summary>V elements (path, value) below a Payload, in document order; a value of a named value data type by its name.</summary>
    private static List<(string p, string v)> Vs(XElement? payload) =>
        payload?.Descendants().Where(e => e.Name.LocalName == "V")
               .Select(v => ((string?)v.Attribute("p"),
                   (string?)v.Attribute("CK") == "NamedValue" && (string?)v.Attribute("Display") is { Length: > 0 } named ? named : (string?)v.Attribute("v")))
               .Where(t => t.Item1 is not null && t.Item2 is not null)
               .Select(t => (t.Item1!, t.Item2!)).ToList() ?? new();

    /// <summary>
    /// Start values that belong to the part itself: its direct Values sub part. Nested type sources (a used PLC data
    /// type) carry their own Values parts with the type's defaults; those are not the block's values.
    /// </summary>
    private static List<(string p, string v)> OwnValues(XElement? part) =>
        Vs(part?.Element("SubParts")?.Elements("Part").FirstOrDefault(x => (string?)x.Attribute("Kind") == "Values")?.Element("Payload"));

    private static List<XElement> RootMembers(XElement part) =>
        (part.Element("Payload")?.Element("Root") ?? part.Element("Payload")?.Element("Member"))?.Elements("Member").ToList() ?? new();

    /// <summary>Members of a part with the part that holds them. The root members of a block with sections are the
    /// sections; member IDs are unique over all of them (51, 52, …), so a value path starts at the member itself.</summary>
    private static List<(XElement member, XElement owner)> MembersOf(XElement part) =>
        (string?)part.Attribute("Kind") == "BlockSource"
            && FindSections(part).ToList() is var sections && sections.Any(s => s.kind is "Input" or "Output" or "InOut" or "Static")
            ? sections.SelectMany(s => s.members.Select(m => (m, s.owner))).ToList()
            : RootMembers(part).Select(m => (m, part)).ToList();

    /// <summary>Maps value paths ("61[1]", "63:52:51", "64:51") to member names through the type tree of <paramref name="typePart"/>.</summary>
    private static List<DbValue> ResolveValues(List<(string p, string v)> values, XElement typePart)
    {
        var l = new List<DbValue>();
        foreach (var (p, v) in values)
        {
            var members = MembersOf(typePart);
            var path = new List<(string, string)>();
            bool deep = false, intoType = false, ok = true;
            string type = "";
            foreach (string comp in p.Split(':'))
            {
                int br = comp.IndexOf('[');
                string id = br < 0 ? comp : comp[..br], idx = br < 0 ? "" : comp[br..];
                var (m, owner) = members.FirstOrDefault(x => (string?)x.member.Attribute("ID") == id);
                if (m is null)
                {
                    // a system data type: the CPU names it without its members
                    if (path.Count > 0 && idx.Length == 0 && SystemMember(type, id) is { } member) { path.Add((member, "")); deep = true; }
                    else ok = false;
                    break;
                }
                if (intoType || idx.Length > 0) deep = true;
                path.Add(((string?)m.Attribute("Name") ?? "?", idx));
                intoType = false;
                members = new();
                type = (string?)m.Attribute("Type") ?? "";
                if ((int?)m.Attribute("SubPartIndex") is int si && SubPart(owner, si) is { } sub)
                {
                    intoType = (string?)sub.Attribute("Kind") == "DataTypeSource";
                    members = MembersOf(sub);
                }
            }
            l.Add(new DbValue(ok ? path : new() { ("/*?" + p + "*/", "") }, v, deep));
        }
        return InOrder(l, 0);
    }

    /// <summary>Member of an IEC timer or counter that can have a start value of its own, by the id in its type.</summary>
    private static string? SystemMember(string type, string id) =>
        (ArrayType.Match(type) is { Success: true } array ? array.Groups["type"].Value : type) switch
        {
            var name when id == "52" && Timer.IsMatch(name) => "PT",
            var name when id == "57" && Counter.IsMatch(name) => "PV",
            var name when id == "58" && Counter.IsMatch(name) => "CV",
            _ => null,
        };

    private static readonly Regex Timer = new("^(IEC_L?TIMER|(TP|TON|TOF|TONR)_L?TIME)$", RegexOptions.CultureInvariant);
    private static readonly Regex Counter = new("^(IEC_[USDL]*COUNTER|(CTU|CTD|CTUD)_U?[SDL]?INT)$", RegexOptions.CultureInvariant);

    /// <summary>Values of the elements of an array in the order of their index; the CPU keeps the order they were set in.</summary>
    private static List<DbValue> InOrder(List<DbValue> values, int level)
    {
        if (values.Count < 2) return values;
        var sorted = new List<DbValue>();
        foreach (var member in values.GroupBy(v => v.Path.Count > level ? v.Path[level].name : ""))
            foreach (var element in member.GroupBy(v => v.Path.Count > level ? v.Path[level].index : "").OrderBy(g => Position(g.Key), Comparer<long[]>.Create(Compare)))
                sorted.AddRange(element.Any(v => v.Path.Count > level + 1) ? InOrder(element.ToList(), level + 1) : element);
        return sorted;

        static long[] Position(string index) =>
            index.Length == 0 ? [] : index[1..^1].Split(',').Select(n => long.TryParse(n, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out long v) ? v : 0).ToArray();
        static int Compare(long[] a, long[] b)
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
                if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return a.Length.CompareTo(b.Length);
        }
    }

    private static uint ParseHex(string? s) =>
        s is { Length: > 2 } && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        uint.TryParse(s[2..], NumberStyles.HexNumber, null, out uint v) ? v : 0;

    internal static Dictionary<string, Dictionary<string, string>> ParseComments(string? xml)
    {
        var d = new Dictionary<string, Dictionary<string, string>>();
        var root = BlockModel.TryParse(xml);
        if (root is null) return d;
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Comment"))
        {
            if ((string?)c.Attribute("Path") is not { } path) continue;
            var t = BlockModel.DictEntries(c);
            if (t.Count > 0) d.TryAdd(path, t);
        }
        return d;
    }
}
