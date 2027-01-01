using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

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
    /// <summary>Array data block: type of the array, "Array[0..9] of Int". The interface holds a header and the array THIS.</summary>
    public string? ArrayOf { get; init; }
    /// <summary>A code block or data type has start values below array elements or named types, which a declaration cannot hold.</summary>
    public bool HasOtherValues { get; init; }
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

    /// <summary>Settings of a GRAPH block (attribute 2545, language GRAPH_PLUS).</summary>
    public Dictionary<string, string> GraphSettings { get; init; } = new();
    /// <summary>STL block without parameters: the registers of the caller are passed on (S7_Pass_Registers).</summary>
    public bool PassRegisters { get; init; }
    /// <summary>Maximum and warning time of the steps of a GRAPH block.</summary>
    public Dictionary<string, (string? max, string? warn)> StepTimes { get; init; } = new();

    public bool IsCode => Type is "OB" or "FB" or "FC";

    public bool IsGraph => Networks.Any(n => ExternalSourceWriter.NetLang(n) == "GRAPH");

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
        var settings = TryParse(Xml(2545)?.TrimStart('\uFEFF'));
        var intf = TryParse(attrs.FirstOrDefault(a => a.Id == 2544 && a.Suffix == "")?.Xml);
        var comments = BlockInterface.ParseComments(attrs.Where(a => a.Id == 2546 && a.Xml is not null).Select(a => a.Xml!).FirstOrDefault());

        var parsed = BlockInterface.Parse(intf, b.Type, comments, typeNameOf, valuesInDeclaration: b.Type != "DB");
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
            InstanceOf = parsed.InstanceOf,
            ArrayOf = parsed.ArrayOf,
            HasOtherValues = b.Type != "DB" && parsed.OtherValues.Count > 0,
            FcReturnType = parsed.FcReturnType,
            Sections = parsed.Sections,
            DbValues = b.Type == "DB" ? parsed.OtherValues : new(),
            Networks = BlockNetworks.Parse(bodies),
            RefNames = ReferenceNames.Parse(intRef),
            ParamSections = FlgNetRenderer.ParseParamSections(intRef),
            IntRefRoot = intRef,
            NetworkTitles = ParseNetworkTexts(Join(2585)),
            NetworkComments = ParseNetworkTexts(Join(2584)),
            GraphSettings = Settings(settings, "GRAPH_PLUS"),
            PassRegisters = settings?.Descendants("Attribut").Any(a => (string?)a.Attribute("Key") == "ImplicitRegisterPassing"
                && string.Equals((string?)a.Attribute("Value"), "True", StringComparison.OrdinalIgnoreCase)) == true,
            StepTimes = BlockInterface.StepTimes(intf),
        };
    }

    // ------------------------------------------------------------------ parsing helpers

    /// <summary>Settings of one language in the compiler settings of the block.</summary>
    private static Dictionary<string, string> Settings(XElement? root, string language) =>
        root?.Elements("Language").FirstOrDefault(l => (string?)l.Attribute("Key") == language)?.Elements("Attribut")
            .Where(a => a.Attribute("Key") is not null).DistinctBy(a => (string?)a.Attribute("Key"))
            .ToDictionary(a => (string)a.Attribute("Key")!, a => System.Xml.XmlConvert.DecodeName((string?)a.Attribute("Value")) ?? "") ?? new();

    internal static XElement? TryParse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try { return XDocument.Parse(xml).Root; } catch { return null; }
    }

    internal static Dictionary<string, string> DictEntries(XElement c)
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
    internal static Dictionary<string, string> Texts(Protocol.PValue? v)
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
}
