using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// Renders a block read from the CPU as SCL source text: header, interface (VAR sections, from the
/// InterfaceDescription XML) and the code (from the BodyDescription token tree). The token tree of an
/// SCL network keeps every keyword, operator, blank and comment as its own element, so the source
/// can be reproduced token by token in document order. Unknown tokens are emitted as <c>/*?Tag*/</c>
/// so gaps in the mapping are visible instead of silently dropped.
/// </summary>
internal static class SclRenderer
{
    // ---------------------------------------------------------------- block

    /// <param name="type">OB, FB, FC, DB or UDT.</param>
    /// <param name="interfaceXml">Decompressed InterfaceDescription (attribute 2544), or null.</param>
    /// <param name="commentsXml">Decompressed LineComments (attribute 2546), or null.</param>
    /// <param name="bodyXmls">Decompressed BodyDescription parts (attribute 2533), in order.</param>
    /// <param name="typeNameOf">Resolves a RID (e.g. a UDT 0x89FDxxxx) to a type name, or null.</param>
    /// <param name="intRefDataXml">Decompressed IntRefData (attribute 2583): names of referenced objects.</param>
    public static string RenderBlock(string type, int number, string name, string? interfaceXml,
        string? commentsXml, IEnumerable<string> bodyXmls, Func<uint, string?>? typeNameOf = null,
        string? intRefDataXml = null, string? networkTitlesXml = null)
    {
        var refNames = ParseRefNames(intRefDataXml);
        var titles = ParseNetworkTitles(networkTitlesXml);
        XElement? intRefRoot = null;
        try { if (!string.IsNullOrWhiteSpace(intRefDataXml)) intRefRoot = XDocument.Parse(intRefDataXml).Root; } catch { }
        var paramSections = FlgNetRenderer.ParseParamSections(intRefRoot);
        var sb = new StringBuilder();
        string kw = type switch
        {
            "OB" => "ORGANIZATION_BLOCK",
            "FB" => "FUNCTION_BLOCK",
            "FC" => "FUNCTION",
            "DB" => "DATA_BLOCK",
            "UDT" => "TYPE",
            _ => type,
        };
        string? fcReturn = null;
        XElement? intfRoot = interfaceXml is null ? null : XDocument.Parse(interfaceXml).Root;
        var comments = ParseComments(commentsXml);

        if (type == "FC" && intfRoot is not null)
            fcReturn = FindSections(intfRoot).FirstOrDefault(s => s.kind == "Return").members?.FirstOrDefault() is { } rm
                ? TypeName(rm, ParseHex((string?)rm.Attribute("RID")), typeNameOf) : "Void";

        sb.Append(kw).Append(" \"").Append(name).Append('"');
        if (fcReturn is not null) sb.Append(" : ").Append(fcReturn);
        sb.AppendLine();
        sb.AppendLine($"// {type}{number}, read from the CPU");

        // Instance DB: the interface is the FB's (Part Kind="Values" wrapping the FB's BlockSource).
        string? instanceOf = type == "DB" && intfRoot?.Elements("Part").FirstOrDefault() is { } p0 &&
                             (string?)p0.Attribute("Kind") == "Values"
            ? p0.Descendants("Part").Select(x => (string?)x.Attribute("Block")).FirstOrDefault(b => b is not null)
            : null;
        if (instanceOf is not null)
        {
            sb.Append('"').Append(instanceOf).AppendLine("\"   // instance DB");
            sb.AppendLine();
            sb.AppendLine("BEGIN");
        }
        else if (intfRoot is not null)
        {
            var values = ParseValues(intfRoot);
            if (type is "DB" or "UDT")
                RenderDbInterface(sb, intfRoot, values, comments, typeNameOf, type == "UDT");
            else
                RenderCodeInterface(sb, intfRoot, values, comments, typeNameOf);
        }

        if (type is not ("DB" or "UDT"))
        {
            sb.AppendLine();
            sb.AppendLine("BEGIN");
            var networks = bodyXmls.SelectMany(ParseNetworks).ToList();
            if (networks.Any(nw => ((string?)nw.Attribute("Lang") ?? "").StartsWith("GRAPH", StringComparison.Ordinal)))
            {
                foreach (string line in GraphRenderer.Render(networks, refNames, paramSections))
                    sb.Append("    ").AppendLine(line);
            }
            else
            {
                int n = 0;
                foreach (var net in networks)
                {
                    n++;
                    foreach (string line in RenderNetwork(net, n, titles, refNames, paramSections))
                        sb.Append("    ").AppendLine(line);
                }
            }
        }
        sb.AppendLine(type switch
        {
            "OB" => "END_ORGANIZATION_BLOCK",
            "FB" => "END_FUNCTION_BLOCK",
            "FC" => "END_FUNCTION",
            "DB" => "END_DATA_BLOCK",
            "UDT" => "END_TYPE",
            _ => "END",
        });
        return sb.ToString();
    }

    /// <summary>One network as text lines: SCL token tree, LAD/FBD as SCL, STL statements.</summary>
    internal static IEnumerable<string> RenderNetwork(XElement net, int n, Dictionary<string, string> titles,
        Dictionary<string, string> refNames, Dictionary<string, Dictionary<string, string>> paramSections)
    {
        string lang = (string?)net.Attribute("Lang") ?? "?";
        string title = (string?)net.Attribute("RefID") is { } rid && titles.TryGetValue(rid, out var t) ? ": " + t : "";
        var root = net.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootStatements");
        if (root is not null)
        {
            if (n > 1 || title.Length > 0) yield return $"// ---- Network {n}{title} ({lang})";
            foreach (string line in RenderStatements(root).Trim('\n', '\r').Split('\n'))
                yield return line.TrimEnd('\r');
            yield break;
        }
        var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
        if (flg is not null)
        {
            yield return $"// ---- Network {n}{title} ({lang}, shown as SCL)";
            foreach (string line in FlgNetRenderer.Render(flg, refNames, paramSections)) yield return line;
            yield break;
        }
        var stl = net.Elements().FirstOrDefault(e => e.Name.LocalName == "Statements");
        if (stl is not null)
        {
            yield return $"// ---- Network {n}{title} ({lang})";
            foreach (string line in StlRenderer.Render(stl, refNames)) yield return line;
            yield break;
        }
        yield return $"// ---- Network {n}{title} ({lang}): empty";
    }

    /// <summary>Network titles (attribute 2585): &lt;Comment RefID="n"&gt;&lt;DictEntry …&gt;text&lt;/DictEntry&gt;&lt;/Comment&gt;…</summary>
    internal static Dictionary<string, string> ParseNetworkTitles(string? xml)
    {
        var d = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(xml)) return d;
        try
        {
            var r = XElement.Parse("<R>" + xml + "</R>");
            foreach (var c in r.Descendants().Where(e => e.Name.LocalName == "Comment"))
                if ((string?)c.Attribute("RefID") is { } id)
                {
                    string text = string.Join(" | ", c.Elements().Select(e => e.Value).Where(v => v.Length > 0));
                    if (text.Length > 0) d[id] = text;
                }
        }
        catch { /* best effort */ }
        return d;
    }

    internal static IEnumerable<XElement> ParseNetworks(string bodyXml)
    {
        // A body part may hold one or several <Network> roots (and an XML declaration).
        int decl = bodyXml.IndexOf("?>", StringComparison.Ordinal);
        if (bodyXml.StartsWith("<?xml", StringComparison.Ordinal) && decl > 0) bodyXml = bodyXml[(decl + 2)..];
        var wrapper = XElement.Parse("<R>" + bodyXml + "</R>");
        return wrapper.Elements().Where(e => e.Name.LocalName == "Network");
    }

    // ---------------------------------------------------------------- code (token tree)

    /// <summary>Render the token tree below RootStatements as SCL text.</summary>
    public static string RenderStatements(XElement rootStatements)
    {
        var sb = new StringBuilder();
        foreach (var c in rootStatements.Elements()) Emit(sb, c);
        return sb.ToString();
    }

    private static readonly Dictionary<string, string> Tokens = new()
    {
        ["OpAs"] = ":=", ["OpPl"] = "+", ["OpMi"] = "-", ["OpMu"] = "*", ["OpDi"] = "/", ["OpDiv"] = "/",
        ["OpMOD"] = "MOD", ["OpMod"] = "MOD", ["OpEx"] = "**", ["OpPow"] = "**",
        ["OpG"] = ">", ["OpL"] = "<", ["OpGE"] = ">=", ["OpLE"] = "<=", ["OpGe"] = ">=", ["OpLe"] = "<=",
        ["OpE"] = "=", ["OpEq"] = "=", ["OpNE"] = "<>", ["OpNe"] = "<>", ["OpUE"] = "<>",
        ["OpAND"] = "AND", ["OpAnd"] = "AND", ["OpAmp"] = "&", ["OpOR"] = "OR", ["OpOr"] = "OR",
        ["OpXOR"] = "XOR", ["OpXor"] = "XOR", ["OpNOT"] = "NOT", ["OpNot"] = "NOT",
        ["OpAsOut"] = "=>", ["OpPa"] = "=>", ["OpOut"] = "=>",
        ["BracO"] = "(", ["BracC"] = ")", ["IdxO"] = "[", ["IdxC"] = "]", ["Dot"] = ".",
        ["Comma"] = ",", ["Co"] = ",", ["Colon"] = ":", ["FiSt"] = ";", ["Range"] = "..",
        ["KwTHEN"] = "THEN", ["KwELSE"] = "ELSE", ["KwELSIF"] = "ELSIF", ["KwENDIF"] = "END_IF",
        ["KwDO"] = "DO", ["KwTO"] = "TO", ["KwBY"] = "BY", ["KwENDFOR"] = "END_FOR",
        ["KwENDWHILE"] = "END_WHILE", ["KwOF"] = "OF", ["KwENDCASE"] = "END_CASE",
        ["KwUNTIL"] = "UNTIL", ["KwENDREPEAT"] = "END_REPEAT", ["KwENDREGION"] = "END_REGION",
        ["KwENDC"] = "END_CASE", ["KwENDW"] = "END_WHILE", ["KwENDR"] = "END_REPEAT", ["KwEndRegion"] = "END_REGION",
        ["KwENDF"] = "END_FOR", ["OpRef"] = "REF", ["OpDeref"] = "^", ["BoxO"] = "[", ["BoxC"] = "]", ["LDots"] = "..", ["OpGE"] = ">=", ["OpLE"] = "<=",
    };

    // Elements that are pure structure: render their children only.
    private static readonly HashSet<string> Containers = new()
    {
        "Expression", "Fold", "FctCa", "Param", "Statements", "RootStatements", "CaseElem", "CaseRange", "CaseSRange", "InstCa",
    };

    private static void Emit(StringBuilder sb, XElement e)
    {
        string tag = e.Name.LocalName;
        switch (tag)
        {
            case "BL":
                sb.Append(' ', (int?)e.Attribute("NumBLs") ?? 1);
                return;
            case "NL":
                sb.Append('\n');
                return;
            case "LC":
                sb.Append("//").Append((string?)e.Attribute("TE"));
                return;
            case "BC":
                // block comment: <BC><Fold><BCL TE=line/>[<NL/>]…<BCE/></Fold></BC>
                sb.Append("(*").Append((string?)e.Attribute("TE"));
                foreach (var c in e.Elements()) Emit(sb, c);
                sb.Append("*)");
                return;
            case "BCL":
                sb.Append((string?)e.Attribute("TE"));
                return;
            case "BCE":
                return;
            case "Statement":
                if (e.Attribute("TE") is { } te) sb.Append(te.Value);
                foreach (var c in e.Elements()) Emit(sb, c);
                return;
            case "SymPa":
                // Formal parameter: ODN holds the written name (empty for V="0", implicit parameter);
                // the following ':=' / '=>' is its own token.
                sb.Append((string?)e.Attribute("ODN"));
                return;
            case "SymVaP":
                // symbol with an access modifier: <SymVaP ODN><AdMod SI="MoP"/></SymVaP> = "Tag":P (peripheral)
                sb.Append((string?)e.Attribute("ODN"));
                foreach (var c in e.Elements()) Emit(sb, c);
                return;
            case "AdMod":
                sb.Append((string?)e.Attribute("SI") switch { "MoP" => ":P", var si => "/*?AdMod " + si + "*/" });
                return;
            case "SymVa":
            case "Sub":
                sb.Append((string?)e.Attribute("ODN"));
                return;
            case "Const":
                sb.Append((string?)e.Attribute("TE"));
                return;
        }
        if (Containers.Contains(tag))
        {
            foreach (var c in e.Elements()) Emit(sb, c);
            return;
        }
        if (Tokens.TryGetValue(tag, out var tok)) { sb.Append(tok); return; }
        if (e.Attribute("TE") is { } text && !e.HasElements) { sb.Append(text.Value); return; }
        if (tag.StartsWith("Kw", StringComparison.Ordinal) && !e.HasElements) { sb.Append(tag[2..]); return; }
        if (tag.StartsWith("Sym", StringComparison.Ordinal) && e.Attribute("ODN") is { } odn) { sb.Append(odn.Value); return; }
        // Unknown: keep it visible, still descend into children.
        sb.Append("/*?").Append(tag).Append("*/");
        foreach (var c in e.Elements()) Emit(sb, c);
    }

    // ---------------------------------------------------------------- graphic networks (LAD/FBD)

    private static Dictionary<string, string> ParseRefNames(string? xml)
    {
        var d = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(xml)) return d;
        try
        {
            foreach (var id in XDocument.Parse(xml).Root!.Elements().Where(e => e.Name.LocalName == "Ident"))
                if ((string?)id.Attribute("RefId") is { } r && (string?)id.Attribute("Name") is { } nm)
                {
                    string name = System.Xml.XmlConvert.DecodeName(nm);
                    // plain global PLC tags are written quoted ("Tag"); DB accesses already carry quotes
                    if ((string?)id.Attribute("Scope") == "Global" && !name.Contains('"') && !name.StartsWith('%'))
                        name = "\"" + name + "\"";
                    d.TryAdd(r, name);
                }
        }
        catch { /* best effort */ }
        return d;
    }

    // ---------------------------------------------------------------- interface

    /// <summary>
    /// Interface sections (Input, Output, …, Return, Constant). Members live either in the section's
    /// sub part (Payload/Member/Member) or, when that part is an empty placeholder, inline below the
    /// section member of the root (seen for Return and Constant of an FC).
    /// </summary>
    private static IEnumerable<(string kind, List<XElement> members, XElement owner)> FindSections(XElement root)
    {
        var blockPart = root.Elements("Part").FirstOrDefault();
        var rootPayload = blockPart?.Element("Payload")?.Element("Root");
        var subParts = blockPart?.Element("SubParts")?.Elements("Part").ToList() ?? new();
        if (rootPayload is null || blockPart is null) yield break;
        foreach (var m in rootPayload.Elements("Member"))
        {
            string kind = (string?)m.Attribute("Name") ?? "";
            int? idx = (int?)m.Attribute("SubPartIndex");
            XElement? part = idx is int i && i < subParts.Count ? subParts[i] : null;
            if (part is not null && !part.HasAttributes && !part.HasElements) part = null; // empty placeholder
            var members = part?.Element("Payload")?.Element("Member")?.Elements("Member").ToList() ?? new();
            if (members.Count == 0) members = m.Elements("Member").ToList();
            yield return (kind, members, part ?? blockPart);
        }
    }

    private static void RenderCodeInterface(StringBuilder sb, XElement root, Dictionary<string, string> values,
        Dictionary<string, string> comments, Func<uint, string?>? typeNameOf)
    {
        foreach (var (kind, members, owner) in FindSections(root))
        {
            if (members.Count == 0 || kind == "Return") continue;
            string header = kind switch
            {
                "Input" => "VAR_INPUT",
                "Output" => "VAR_OUTPUT",
                "InOut" => "VAR_IN_OUT",
                "Static" => "VAR",
                "Temp" => "VAR_TEMP",
                "Constant" => "VAR CONSTANT",
                _ => "VAR // " + kind,
            };
            sb.AppendLine("   " + header);
            foreach (var m in members) RenderMember(sb, m, owner, "", 2, values, comments, typeNameOf);
            sb.AppendLine("   END_VAR");
        }
    }

    private static void RenderDbInterface(StringBuilder sb, XElement root, Dictionary<string, string> values,
        Dictionary<string, string> comments, Func<uint, string?>? typeNameOf, bool isType)
    {
        var blockPart = root.Elements("Part").FirstOrDefault();
        var members = blockPart?.Element("Payload")?.Element("Root")?.Elements("Member").ToList() ?? new();
        sb.AppendLine(isType ? "   STRUCT" : "   VAR");
        foreach (var m in members) RenderMember(sb, m, blockPart!, "", 2, values, comments, typeNameOf);
        sb.AppendLine(isType ? "   END_STRUCT;" : "   END_VAR");
        if (!isType)
        {
            sb.AppendLine();
            sb.AppendLine("BEGIN");
        }
    }

    private static void RenderMember(StringBuilder sb, XElement m, XElement ownerPart, string parentPath, int depth,
        Dictionary<string, string> values, Dictionary<string, string> comments, Func<uint, string?>? typeNameOf)
    {
        string name = (string?)m.Attribute("Name") ?? "?";
        string id = (string?)m.Attribute("ID") ?? "";
        string path = parentPath.Length == 0 ? id : parentPath + ":" + id;   // comment/value paths use ':' 
        string ind = new(' ', depth * 3);
        uint rid = ParseHex((string?)m.Attribute("RID"));
        string? comment = comments.TryGetValue(path, out var c) ? c : null;

        // Nested anonymous struct (RID 0x91…/0x92…, no Type): SubPartIndex points into the owner part's SubParts.
        if (m.Attribute("Type") is null && (rid >> 24) is 0x91 or 0x92 && (int?)m.Attribute("SubPartIndex") is int si)
        {
            // Sub parts are listed at the nearest enclosing part that has a SubParts list (for UDT/DB
            // the structure parts are flat under the block part, with indices relative to it).
            var sub = ownerPart.AncestorsAndSelf("Part")
                .Select(pp => pp.Element("SubParts")?.Elements("Part").ElementAtOrDefault(si))
                .FirstOrDefault(x => x is not null);
            sb.Append(ind).Append(Quote(name)).Append(" : Struct");
            if (comment is not null) sb.Append("   // ").Append(comment);
            sb.AppendLine();
            var inner = sub?.Element("Payload")?.Element("Member")?.Elements("Member") ?? Enumerable.Empty<XElement>();
            foreach (var im in inner) RenderMember(sb, im, sub!, path, depth + 1, values, comments, typeNameOf);
            sb.Append(ind).AppendLine("END_STRUCT;");
            return;
        }

        string type = TypeName(m, rid, typeNameOf);
        sb.Append(ind).Append(Quote(name)).Append(" : ").Append(type);
        if (values.TryGetValue(path, out var v)) sb.Append(" := ").Append(v);
        sb.Append(';');
        if (comment is not null) sb.Append("   // ").Append(comment);
        sb.AppendLine();
    }

    private static string TypeName(XElement m, uint rid, Func<uint, string?>? typeNameOf)
    {
        if ((string?)m.Attribute("Type") is { Length: > 0 } t) return t;
        if ((rid & 0xFF000000) == 0x02000000 && (rid & 0x00FF0000) == 0)
            return SoftType((int)(rid & 0xFFFF));
        if (typeNameOf?.Invoke(rid) is { } n) return "\"" + n + "\"";
        return $"/*RID 0x{rid:X8}*/";
    }

    /// <summary>Softdatatype number → SCL type name (0x02000000 + n in type RIDs).</summary>
    public static string SoftType(int n) => n switch
    {
        1 => "Bool", 2 => "Byte", 3 => "Char", 4 => "Word", 5 => "Int", 6 => "DWord", 7 => "DInt",
        8 => "Real", 9 => "Date", 10 => "Time_Of_Day", 11 => "Time", 12 => "S5Time",
        14 => "Date_And_Time", 19 => "String", 20 => "Pointer", 22 => "Any",
        23 => "Block_FB", 24 => "Block_FC", 25 => "Block_DB", 28 => "Counter", 29 => "Timer",
        48 => "LReal", 49 => "ULInt", 50 => "LInt", 51 => "LWord", 52 => "USInt", 53 => "UInt",
        54 => "UDInt", 55 => "SInt", 61 => "WChar", 62 => "WString", 63 => "Variant",
        64 => "LTime", 65 => "LTime_Of_Day", 66 => "LDT", 67 => "DTL",
        _ => $"/*softdatatype {n}*/",
    };

    private static string Quote(string name) =>
        name.All(ch => char.IsLetterOrDigit(ch) || ch == '_') && !char.IsDigit(name[0]) ? name : "\"" + name + "\"";

    private static uint ParseHex(string? s) =>
        s is { Length: > 2 } && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        uint.TryParse(s[2..], NumberStyles.HexNumber, null, out uint v) ? v : 0;

    private static Dictionary<string, string> ParseValues(XElement root)
    {
        var d = new Dictionary<string, string>();
        foreach (var v in root.Descendants().Where(e => e.Name.LocalName == "V"))
            if ((string?)v.Attribute("p") is { } p && (string?)v.Attribute("v") is { } val) d.TryAdd(p, val);
        return d;
    }

    private static Dictionary<string, string> ParseComments(string? xml)
    {
        var d = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(xml)) return d;
        XElement root;
        try { root = XDocument.Parse(xml).Root!; } catch { return d; }
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Comment"))
        {
            if ((string?)c.Attribute("Path") is not { } path) continue;
            var entries = c.Elements().Where(e => e.Name.LocalName == "DictEntry").Select(e => e.Value).Where(s => s.Length > 0);
            string text = string.Join(" | ", entries).Replace('\n', ' ').Replace("\r", "");
            if (text.Length > 0) d.TryAdd(path, text);
        }
        return d;
    }
}
