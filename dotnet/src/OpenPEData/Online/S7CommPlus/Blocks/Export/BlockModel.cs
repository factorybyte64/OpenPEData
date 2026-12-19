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
    public bool IsStruct => Type == "Struct";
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
/// A block as the exporters see it: header, interface and networks, all taken from the attributes the CPU serves
/// (2544 interface, 2546 line comments, 2533 bodies, 2583 IntRefData, 2584/2585 network comments and titles,
/// 2449 IdentES, 4287/4288 title and comment, 2523 language, 2524 know-how protection).
/// </summary>
internal sealed class BlockModel
{
    public required string Type { get; init; }      // OB, FB, FC, DB, UDT
    public required int Number { get; init; }
    public required string Name { get; init; }
    /// <summary>Attribute 2523: STL 1, LAD 2, FBD 3, SCL 4, DB 5, F_FBD 33, F-DB 34, GRAPH 310 (0 unknown).</summary>
    public int Language { get; init; }
    public Dictionary<string, string> Title { get; init; } = new();
    public Dictionary<string, string> Comment { get; init; } = new();
    public string Version { get; init; } = "0.1";
    /// <summary>IdentES HeaderData Name (the block header "Name", e.g. FUSI on an F-FB instance DB), null when unset.</summary>
    public string? HeaderName { get; init; }
    public bool Optimized { get; init; } = true;
    /// <summary>IdentES AutoNumber: false when the block number was set by hand (SD writes S7_BlockNumber then).</summary>
    public bool AutoNumber { get; init; } = true;
    public bool KnowHowProtected { get; init; }
    /// <summary>Attribute 3606 of a DB: retentivity of the data block as a whole (TIA "Retain" / S7_StandardRetain);
    /// false = classic source keyword NON_RETAIN. Null when the CPU does not serve it.</summary>
    public bool? StandardRetain { get; init; }
    /// <summary>Instance DB: name of the FB (or system FB type) it is an instance of.</summary>
    public string? InstanceOf { get; init; }
    public string? FcReturnType { get; init; }
    public List<ExportSection> Sections { get; init; } = new();
    /// <summary>Data block start values (block-level Values part), in the CPU's order.</summary>
    public List<DbValue> DbValues { get; init; } = new();
    public List<XElement> Networks { get; init; } = new();
    public Dictionary<string, string> RefNames { get; init; } = new();
    public Dictionary<string, Dictionary<string, string>> ParamSections { get; init; } = new();
    public XElement? IntRefRoot { get; init; }
    public Dictionary<string, Dictionary<string, string>> NetworkTitles { get; init; } = new();
    public Dictionary<string, Dictionary<string, string>> NetworkComments { get; init; } = new();

    public bool IsCode => Type is "OB" or "FB" or "FC";

    /// <summary>Block of the safety program (F_FBD code block 33, F-DB 34).</summary>
    public bool Safety => Language is 33 or 34;

    public string LanguageName => Language switch
    {
        1 => "STL", 2 => "LAD", 3 => "FBD", 4 => "SCL", 33 => "FBD", 310 => "GRAPH", _ => "",
    };

    // ------------------------------------------------------------------ build

    public static BlockModel From(BlockSource src, Func<uint, string?>? typeNameOf = null)
    {
        var b = src.Block;
        var attrs = src.Attributes;
        string? Xml(uint id) => attrs.FirstOrDefault(a => a.Id == id && a.Xml is not null)?.Xml;
        string? Join(uint id) =>
            attrs.Where(a => a.Id == id && a.Xml is not null).Select(a => a.Xml!).DefaultIfEmpty(null).Aggregate((x, y) => x + y);

        var ident = TryParse(Xml(2449));
        string version = (string?)ident?.Element("HeaderData")?.Attribute("Version") ?? "0.1";
        bool optimized = !string.Equals((string?)ident?.Element("OnlySymbolicAccess"), "False", StringComparison.OrdinalIgnoreCase);
        int lang = attrs.FirstOrDefault(a => a.Id == 2523)?.Value.Scalar is { } l ? Convert.ToInt32(l, CultureInfo.InvariantCulture) : 0;

        var intRef = TryParse(Xml(2583));
        var intf = TryParse(attrs.FirstOrDefault(a => a.Id == 2544 && a.Suffix == "")?.Xml);
        var comments = ParseComments(attrs.Where(a => a.Id == 2546 && a.Xml is not null).Select(a => a.Xml!).FirstOrDefault());

        string? instanceOf = null, fcReturn = null;
        var sections = new List<ExportSection>();
        var dbValues = new List<DbValue>();
        if (intf is not null)
        {
            var part0 = intf.Elements("Part").FirstOrDefault();
            if (b.Type == "DB" && (string?)part0?.Attribute("Kind") == "Values")
            {
                // instance DB or DB of a PLC data type: the type travels as the sub part, the DB's own start values
                // are the Values payload of this part
                var typePart = part0!.Element("SubParts")?.Elements("Part").FirstOrDefault(x => x.Attribute("Block") is not null);
                instanceOf = (string?)typePart?.Attribute("Block");
                if (typePart is not null) dbValues = ResolveValues(Vs(part0.Element("Payload")), typePart);
            }
            else
            {
                var own = OwnValues(part0);
                var values = new Dictionary<string, string>();
                if (b.Type == "DB" && part0 is not null) dbValues = ResolveValues(own, part0);
                else foreach (var (p, v) in own) values.TryAdd(p, v);
                var ctx = new Ctx(values, comments, typeNameOf, part0);
                if (b.Type is "DB" or "UDT")
                {
                    var root = part0?.Element("Payload")?.Element("Root");
                    var ms = root?.Elements("Member").Select(m => ctx.Member(m, part0!, "")).ToList() ?? new();
                    sections.Add(new ExportSection(b.Type == "UDT" ? "Struct" : "Static", ms));
                }
                else
                {
                    foreach (var (kind, members, owner) in FindSections(intf))
                    {
                        var ms = members.Select(m => ctx.Member(m, owner, "")).ToList();
                        if (kind == "Return")
                        {
                            fcReturn = ms.FirstOrDefault()?.Type ?? "Void";
                            continue;
                        }
                        sections.Add(new ExportSection(kind, ms));
                    }
                    if (b.Type == "FC") fcReturn ??= "Void";
                }
            }
        }

        var bodies = attrs.Where(a => a.Id == 2533 && a.Xml is not null && a.Xml.Contains("<Network"))
                          .OrderBy(a => uint.Parse(a.Suffix.TrimStart('_'), CultureInfo.InvariantCulture)).Select(a => a.Xml!);
        return new BlockModel
        {
            Type = b.Type,
            Number = b.Number,
            Name = b.Name,
            Language = lang,
            Title = Texts(attrs.FirstOrDefault(a => a.Id == 4287)?.Value),
            Comment = Texts(attrs.FirstOrDefault(a => a.Id == 4288)?.Value),
            Version = version,
            HeaderName = (string?)ident?.Element("HeaderData")?.Attribute("Name"),
            Optimized = optimized,
            AutoNumber = !string.Equals((string?)ident?.Element("AutoNumber"), "False", StringComparison.OrdinalIgnoreCase),
            KnowHowProtected = src.IsKnowHowProtected,
            StandardRetain = attrs.FirstOrDefault(a => a.Id == 3606)?.Value.Scalar is bool sr ? sr : null,
            InstanceOf = instanceOf,
            FcReturnType = fcReturn,
            Sections = sections,
            DbValues = dbValues,
            Networks = bodies.SelectMany(SclRenderer.ParseNetworks).ToList(),
            RefNames = ParseRefNames(intRef),
            ParamSections = FlgNetRenderer.ParseParamSections(intRef),
            IntRefRoot = intRef,
            NetworkTitles = ParseNetworkTexts(Join(2585)),
            NetworkComments = ParseNetworkTexts(Join(2584)),
        };
    }

    private sealed class Ctx(Dictionary<string, string> values, Dictionary<string, Dictionary<string, string>> comments,
        Func<uint, string?>? typeNameOf, XElement? blockPart)
    {
        public ExportMember Member(XElement m, XElement ownerPart, string parentPath)
        {
            string name = (string?)m.Attribute("Name") ?? "?";
            string id = (string?)m.Attribute("ID") ?? "";
            string path = parentPath.Length == 0 ? id : parentPath + ":" + id;
            uint rid = ParseHex((string?)m.Attribute("RID"));
            bool retain = (string?)m.Attribute("Remanence") == "Retain";
            if (m.Attribute("Type") is null && (int?)m.Attribute("SubPartIndex") is int si
                && SubPart(ownerPart, si) is { } sub && (string?)sub.Attribute("Kind") == "Structure")
            {
                // anonymous struct (RID 0x91/0x92 in DBs and FCs, 0x93 in FB statics): members in a Structure sub part
                var st = new ExportMember { Name = name, Type = "Struct", Retain = retain };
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
                var ext = blockPart?.Element("ExternalReferences")?.Elements("External")
                    .FirstOrDefault(e => (int?)e.Attribute("SubPartIndex") == sp);
                var le = ((string?)ext?.Attribute("LibElement"))?.Split(':');
                if (le is { Length: 3 })
                {
                    lib = type;
                    var v = le[2].Split('.');
                    libVer = v.Length >= 2 ? v[0] + "." + v[1] : le[2];
                }
            }
            var em = new ExportMember { Name = name, Type = type, Retain = retain, LibInstruction = lib, LibVersion = libVer };
            if (m.Attribute("Type") is not null && (string?)m.Attribute("Type") is { } tq && tq.StartsWith('"')
                && (int?)m.Attribute("SubPartIndex") is int tsi && SubPart(ownerPart, tsi) is { } tsrc
                && (string?)tsrc.Attribute("Kind") == "DataTypeSource")
                em.TypeDefaults = TypeDefaultTuple(tsrc);
            Fill(em, path);
            return em;
        }

        private void Fill(ExportMember em, string path)
        {
            if (values.TryGetValue(path, out var v)) em.StartValue = v;
            else
            {
                var elems = values.Where(kv => kv.Key.StartsWith(path + "[", StringComparison.Ordinal) && kv.Key.IndexOf(':', path.Length) < 0)
                                  .Select(kv => kv.Value).ToList();
                if (elems.Count > 0) em.ArrayValues = elems;
            }
            if (comments.TryGetValue(path, out var c)) foreach (var kv in c) em.Comments[kv.Key] = kv.Value;
        }

        private string TypeName(XElement m, uint rid)
        {
            if ((string?)m.Attribute("Type") is { Length: > 0 } t) return t;
            if ((rid & 0xFF000000) == 0x02000000)
            {
                int kind = (int)((rid >> 16) & 0xFF);
                string soft = SoftType((int)(rid & 0xFFFF));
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

    public static string SoftType(int n) => n == 0 ? "Void" : SclRenderer.SoftType(n);

    // ------------------------------------------------------------------ parsing helpers

    internal static XElement? TryParse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try { return XDocument.Parse(xml).Root; } catch { return null; }
    }

    private static uint ParseHex(string? s) =>
        s is { Length: > 2 } && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        uint.TryParse(s[2..], NumberStyles.HexNumber, null, out uint v) ? v : 0;

    /// <summary>Interface sections; members in the section's sub part or inline (Return, Constant of an FC).</summary>
    private static IEnumerable<(string kind, List<XElement> members, XElement owner)> FindSections(XElement root)
    {
        var blockPart = root.Elements("Part").FirstOrDefault();
        var rootPayload = blockPart?.Element("Payload")?.Element("Root");
        var subParts = blockPart?.Element("SubParts")?.Elements("Part").ToList() ?? new();
        if (rootPayload is null || blockPart is null) yield break;
        foreach (var m in rootPayload.Elements("Member"))
        {
            string kind = (string?)m.Attribute("Name") ?? "";
            XElement? part = (int?)m.Attribute("SubPartIndex") is int i && i < subParts.Count ? subParts[i] : null;
            if (part is not null && !part.HasAttributes && !part.HasElements) part = null;
            var members = part?.Element("Payload")?.Element("Member")?.Elements("Member").ToList() ?? new();
            if (members.Count == 0) members = m.Elements("Member").ToList();
            yield return (kind, members, part ?? blockPart);
        }
    }

    /// <summary>Sub part <paramref name="index"/> of the nearest enclosing part that has sub parts (struct and type
    /// references index the SubParts of their DB/type/block source, also from inside a nested Structure part).</summary>
    internal static XElement? SubPart(XElement owner, int index) =>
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

    /// <summary>V elements (path, value) below a Payload, in document order.</summary>
    private static List<(string p, string v)> Vs(XElement? payload) =>
        payload?.Descendants().Where(e => e.Name.LocalName == "V")
               .Select(v => ((string?)v.Attribute("p"), (string?)v.Attribute("v")))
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

    /// <summary>Maps value paths ("61[1]", "63:52:51", "64:51") to member names through the type tree of <paramref name="typePart"/>.</summary>
    private static List<DbValue> ResolveValues(List<(string p, string v)> values, XElement typePart)
    {
        var l = new List<DbValue>();
        foreach (var (p, v) in values)
        {
            XElement owner = typePart;
            var members = RootMembers(typePart);
            var memberOwner = new Dictionary<XElement, XElement>();
            if ((string?)typePart.Attribute("Kind") == "BlockSource")
            {
                // FB instance: the root members are the interface sections; member IDs are unique over all
                // sections (51, 52, … across Input/Output/Static), so a value path starts at the member itself
                var flat = new List<XElement>();
                foreach (var sec in members)
                    if (SubPart(typePart, (int?)sec.Attribute("SubPartIndex") ?? -1) is { } sp)
                        foreach (var x in RootMembers(sp)) { flat.Add(x); memberOwner[x] = sp; }
                members = flat;
            }
            var path = new List<(string, string)>();
            bool deep = false, intoType = false, ok = true;
            foreach (string comp in p.Split(':'))
            {
                int br = comp.IndexOf('[');
                string id = br < 0 ? comp : comp[..br], idx = br < 0 ? "" : comp[br..];
                var m = members.FirstOrDefault(x => (string?)x.Attribute("ID") == id);
                if (m is null) { ok = false; break; }
                if (memberOwner.TryGetValue(m, out var mo)) owner = mo;
                if (intoType || idx.Length > 0) deep = true;
                path.Add(((string?)m.Attribute("Name") ?? "?", idx));
                intoType = false;
                if ((int?)m.Attribute("SubPartIndex") is int si && SubPart(owner, si) is { } sub)
                {
                    intoType = (string?)sub.Attribute("Kind") == "DataTypeSource";
                    owner = sub;
                    members = RootMembers(sub);
                }
                else members = new();
            }
            l.Add(new DbValue(ok ? path : new() { ("/*?" + p + "*/", "") }, v, deep));
        }
        return l;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseComments(string? xml)
    {
        var d = new Dictionary<string, Dictionary<string, string>>();
        var root = TryParse(xml);
        if (root is null) return d;
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Comment"))
        {
            if ((string?)c.Attribute("Path") is not { } path) continue;
            var t = DictEntries(c);
            if (t.Count > 0) d.TryAdd(path, t);
        }
        return d;
    }

    private static Dictionary<string, string> DictEntries(XElement c)
    {
        var t = new Dictionary<string, string>();
        foreach (var e in c.Elements().Where(e => e.Name.LocalName == "DictEntry"))
            if (e.Value.Length > 0) t[(string?)e.Attribute("Language") ?? ""] = e.Value;
        return t;
    }

    /// <summary>Network titles (2585) / comments (2584): &lt;Comment RefID="n"&gt;&lt;DictEntry Language&gt;…</summary>
    private static Dictionary<string, Dictionary<string, string>> ParseNetworkTexts(string? xml)
    {
        var d = new Dictionary<string, Dictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(xml)) return d;
        try
        {
            int decl;
            while (xml.StartsWith("<?xml", StringComparison.Ordinal) && (decl = xml.IndexOf("?>", StringComparison.Ordinal)) > 0)
                xml = xml[(decl + 2)..];
            xml = Regex.Replace(xml, @"<\?xml[^>]*\?>", "");
            var r = XElement.Parse("<R>" + xml + "</R>");
            foreach (var c in r.Descendants().Where(e => e.Name.LocalName == "Comment"))
                if ((string?)c.Attribute("RefID") is { } id && DictEntries(c) is { Count: > 0 } t) d[id] = t;
        }
        catch { /* best effort */ }
        return d;
    }

    /// <summary>Multilingual WString attribute (4287 title, 4288 comment): sparse array keyed by language id.</summary>
    private static Dictionary<string, string> Texts(Protocol.PValue? v)
    {
        var d = new Dictionary<string, string>();
        if (v?.Items is not { } items) return d;
        for (int i = 0; i < items.Count; i++)
            if (items[i] is string s && s.Length > 0)
                d[Culture(v.SparseKeys is { } k ? k[i] : 0)] = s;
        return d;
    }

    /// <summary>
    /// Language key of the multilingual block texts. Observed: 1034 for en-US;
    /// the key is the LCID + 1 (0x409 + 1). Unknown keys stay numeric.
    /// </summary>
    internal static string Culture(uint key)
    {
        if (key == 0) return "";
        try { return CultureInfo.GetCultureInfo((int)key - 1).Name; } catch { return key.ToString(CultureInfo.InvariantCulture); }
    }

    private static Dictionary<string, string> ParseRefNames(XElement? root)
    {
        var d = new Dictionary<string, string>();
        if (root is null) return d;
        foreach (var id in root.Elements().Where(e => e.Name.LocalName == "Ident"))
            if ((string?)id.Attribute("RefId") is { } r && (string?)id.Attribute("Name") is { } nm)
            {
                string name = System.Xml.XmlConvert.DecodeName(nm);
                if ((string?)id.Attribute("Scope") == "Global" && !name.Contains('"') && !name.StartsWith('%'))
                    name = "\"" + name + "\"";
                d.TryAdd(r, name);
            }
        return d;
    }
}
