using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Blocks.Export;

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
    /// <param name="bodyXmls">Decompressed BodyDescription parts (attribute 2533), in any order.</param>
    /// <param name="typeNameOf">Resolves a RID (e.g. a UDT 0x89FDxxxx) to a type name, or null.</param>
    /// <param name="intRefDataXml">Decompressed IntRefData (attribute 2583): names of referenced objects.</param>
    public static string RenderBlock(string type, int number, string name, string? interfaceXml,
        string? commentsXml, IEnumerable<string> bodyXmls, Func<uint, string?>? typeNameOf = null,
        string? intRefDataXml = null, string? networkTitlesXml = null)
    {
        var refNames = ReferenceNames.Parse(Export.BlockModel.TryParse(intRefDataXml));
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
        XElement? intfRoot = interfaceXml is null ? null : XDocument.Parse(interfaceXml).Root;
        var intf = BlockInterface.Parse(intfRoot, type, BlockInterface.ParseComments(commentsXml), typeNameOf, valuesInDeclaration: true);

        sb.Append(kw).Append(" \"").Append(name).Append('"');
        if (intf.FcReturnType is { } fcReturn) sb.Append(" : ").Append(fcReturn);
        sb.AppendLine();
        sb.AppendLine($"// {type}{number}, read from the CPU");

        if (intf.InstanceOf is { } instanceOf)
        {
            sb.Append('"').Append(instanceOf).AppendLine("\"   // instance DB");
            sb.AppendLine();
            sb.AppendLine("BEGIN");
        }
        else if (intfRoot is not null)
            RenderInterface(sb, intf, type);

        if (type is not ("DB" or "UDT"))
        {
            sb.AppendLine();
            sb.AppendLine("BEGIN");
            var networks = BlockNetworks.Parse(bodyXmls);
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
                    foreach (string line in RenderNetwork(net, n, titles, refNames, paramSections, intRefRoot))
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
        Dictionary<string, string> refNames, Dictionary<string, Dictionary<string, string>> paramSections, XElement? intRef = null)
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
            foreach (string line in StlRenderer.Render(stl, refNames, intRef)) yield return line;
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
    public static string RenderStatements(XElement rootStatements) => RenderStatements(rootStatements, null);

    /// <summary>The text; <paramref name="starts"/> receives the position at which each statement begins.</summary>
    private static string RenderStatements(XElement rootStatements, Dictionary<XElement, int>? starts)
    {
        var sb = new StringBuilder();
        foreach (var c in rootStatements.Elements()) Emit(sb, c, starts);
        return sb.ToString();
    }

    /// <summary>The lines of an SCL network as the block editor shows them, and the line of each of the statements.</summary>
    public static (List<string> Lines, List<int> StatementLines) EditorLines(XElement rootStatements, IEnumerable<XElement> statements)
    {
        var starts = new Dictionary<XElement, int>();
        string text = RenderStatements(rootStatements, starts);
        int LineOf(XElement statement)
        {
            if (!starts.TryGetValue(statement, out int at)) return -1;
            while (at < text.Length - 1 && char.IsWhiteSpace(text[at])) at++;   // blanks before the statement belong to it
            return text.AsSpan(0, at).Count('\n');
        }
        var at = statements.Select(LineOf).ToList();
        var lines = text.Replace("\r", "").Replace("\t", "    ").Split('\n').Select(l => l.TrimEnd()).ToList();
        int first = lines.FindIndex(l => l.Length > 0);
        if (first < 0) return ([], []);
        lines = lines[first..(lines.FindLastIndex(l => l.Length > 0) + 1)];
        // the first line can come without the indentation all the others have
        static int Indent(string line) => line.Length - line.TrimStart().Length;
        var others = lines.Skip(1).Where(l => l.Length > 0).ToList();
        if (others.Count > 0 && Indent(lines[0]) == 0 && others.Min(Indent) is > 0 and var shift && Indent(others[^1]) == shift
            && (others[^1].TrimStart().StartsWith("END_", StringComparison.Ordinal) || at.Contains(first + lines.Count - 1)))
            for (int i = 1; i < lines.Count; i++) lines[i] = lines[i].Length > 0 ? lines[i][shift..] : "";
        return (lines, [.. at.Select(l => l < 0 ? -1 : l - first)]);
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

    private static void Emit(StringBuilder sb, XElement e, Dictionary<XElement, int>? starts)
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
                foreach (var c in e.Elements()) Emit(sb, c, starts);
                sb.Append("*)");
                return;
            case "BCL":
                sb.Append((string?)e.Attribute("TE"));
                return;
            case "BCE":
                return;
            case "Statement":
                starts?.TryAdd(e, sb.Length);
                if (e.Attribute("TE") is { } te) sb.Append(te.Value);
                foreach (var c in e.Elements()) Emit(sb, c, starts);
                return;
            case "SymPa":
                // Formal parameter: ODN holds the written name (empty for V="0", implicit parameter);
                // the following ':=' / '=>' is its own token.
                sb.Append((string?)e.Attribute("ODN"));
                return;
            case "SymVaP":
                // symbol with an access modifier: <SymVaP ODN><AdMod SI="MoP"/></SymVaP> = "Tag":P (peripheral)
                sb.Append((string?)e.Attribute("ODN"));
                foreach (var c in e.Elements()) Emit(sb, c, starts);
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
            foreach (var c in e.Elements()) Emit(sb, c, starts);
            return;
        }
        if (Tokens.TryGetValue(tag, out var tok)) { sb.Append(tok); return; }
        if (e.Attribute("TE") is { } text && !e.HasElements) { sb.Append(text.Value); return; }
        if (tag.StartsWith("Kw", StringComparison.Ordinal) && !e.HasElements) { sb.Append(tag[2..]); return; }
        if (tag.StartsWith("Sym", StringComparison.Ordinal) && e.Attribute("ODN") is { } odn) { sb.Append(odn.Value); return; }
        // Unknown: keep it visible, still descend into children.
        sb.Append("/*?").Append(tag).Append("*/");
        foreach (var c in e.Elements()) Emit(sb, c, starts);
    }

    // ---------------------------------------------------------------- graphic networks (LAD/FBD)

    // ---------------------------------------------------------------- interface

    private static void RenderInterface(StringBuilder sb, BlockInterface intf, string type)
    {
        foreach (var (kind, members) in intf.Sections)
        {
            if (members.Count == 0 && type is not ("DB" or "UDT")) continue;
            string header = kind switch
            {
                "Input" => "VAR_INPUT",
                "Output" => "VAR_OUTPUT",
                "InOut" => "VAR_IN_OUT",
                "Static" => "VAR",
                "Temp" => "VAR_TEMP",
                "Constant" => "VAR CONSTANT",
                "Struct" => "STRUCT",
                _ => "VAR // " + kind,
            };
            sb.AppendLine("   " + header);
            foreach (var m in members)
            {
                RenderMember(sb, m, 2);
                // values inside a PLC data type or a multi-instance; a data block lists them after the declaration
                if (type != "DB")
                    foreach (var v in intf.OtherValues.Where(v => v.Path[0].name == m.Name))
                        sb.Append("      // start value: ").Append(PathText(v)).Append(" := ").AppendLine(v.Value);
            }
            sb.AppendLine(kind == "Struct" ? "   END_STRUCT;" : "   END_VAR");
        }
        if (type != "DB") return;
        sb.AppendLine();
        sb.AppendLine("BEGIN");
        foreach (var v in intf.OtherValues) sb.Append("   ").Append(PathText(v)).Append(" := ").Append(v.Value).AppendLine(";");
    }

    private static string PathText(DbValue v) => string.Join(".", v.Path.Select(c => (c.name.StartsWith("/*", StringComparison.Ordinal) ? c.name : Quote(c.name)) + c.index));

    private static void RenderMember(StringBuilder sb, ExportMember m, int depth)
    {
        string ind = new(' ', depth * 3);
        string comment = string.Join(" | ", m.Comments.Values).Replace('\n', ' ').Replace("\r", "");
        sb.Append(ind).Append(Quote(m.Name)).Append(" : ").Append(m.Type);
        if (m.StartValue is { } v) sb.Append(" := ").Append(v);
        else if (m.ArrayValues is { } list) sb.Append(" := [").Append(string.Join(", ", list)).Append(']');
        if (!m.IsStruct) sb.Append(';');
        if (comment.Length > 0) sb.Append("   // ").Append(comment);
        sb.AppendLine();
        if (!m.IsStruct) return;
        foreach (var c in m.Children) RenderMember(sb, c, depth + 1);
        sb.Append(ind).AppendLine("END_STRUCT;");
    }

    /// <summary>Softdatatype number → SCL type name (0x02000000 + n in type RIDs).</summary>
    public static string SoftType(int n) => n switch
    {
        0 => "Void", 1 => "Bool", 2 => "Byte", 3 => "Char", 4 => "Word", 5 => "Int", 6 => "DWord", 7 => "DInt",
        8 => "Real", 9 => "Date", 10 => "Time_Of_Day", 11 => "Time", 12 => "S5Time",
        14 => "Date_And_Time", 19 => "String", 20 => "Pointer", 22 => "Any",
        23 => "Block_FB", 24 => "Block_FC", 25 => "Block_DB", 28 => "Counter", 29 => "Timer",
        48 => "LReal", 49 => "ULInt", 50 => "LInt", 51 => "LWord", 52 => "USInt", 53 => "UInt",
        54 => "UDInt", 55 => "SInt", 61 => "WChar", 62 => "WString", 63 => "Variant",
        64 => "LTime", 65 => "LTime_Of_Day", 66 => "LDT", 67 => "DTL",
        30 => "IEC_COUNTER", 31 => "IEC_TIMER", 40 => "Bool", 96 => "Remote", 97 => "ErrorStruct",
        128 => "AOM_IDENT", 129 => "EVENT_ANY", 130 => "EVENT_ATT", 134 => "EVENT_HWINT",
        144 => "HW_ANY", 145 => "HW_IOSYSTEM", 146 => "HW_DPMASTER", 147 => "HW_DEVICE", 148 => "HW_DPSLAVE", 149 => "HW_IO",
        150 => "HW_MODULE", 151 => "HW_SUBMODULE", 152 => "HW_HSC", 153 => "HW_PWM", 154 => "HW_PTO", 155 => "HW_INTERFACE",
        156 => "HW_IEPORT", 160 => "OB_ANY", 161 => "OB_DELAY", 162 => "OB_TOD", 163 => "OB_CYCLIC", 164 => "OB_ATT",
        168 => "CONN_ANY", 169 => "CONN_PRG", 170 => "CONN_OUC", 171 => "CONN_R_ID", 173 => "PORT", 174 => "RTM", 175 => "PIP",
        192 => "OB_PCYCLE", 193 => "OB_HWINT", 195 => "OB_DIAG", 196 => "OB_TIMEERROR", 197 => "OB_STARTUP",
        208 => "DB_ANY", 209 => "DB_WWW", 210 => "DB_DYN",
        _ => $"/*softdatatype {n}*/",
    };

    private static string Quote(string name) =>
        name.All(ch => char.IsLetterOrDigit(ch) || ch == '_') && !char.IsDigit(name[0]) ? name : "\"" + name + "\"";
}
