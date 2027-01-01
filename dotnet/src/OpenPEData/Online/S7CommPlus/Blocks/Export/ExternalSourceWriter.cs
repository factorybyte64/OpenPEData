using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>
/// Writes a block as a TIA external source file, the format of TIA's "Generate source from blocks"
/// (.scl for SCL/OB/FB/FC, .db for data blocks, .udt for PLC data types, .awl for STL): UTF-8 with BOM, CRLF.
/// TIA itself only generates sources for SCL and STL blocks; LAD/FBD blocks have no external source format and are
/// written as SIMATIC SD documents instead (<see cref="SdWriter"/>), GRAPH blocks as SimaticML (<see cref="SimaticMlWriter"/>).
/// The layout follows TIA V21's generator byte for byte where it was compared.
/// </summary>
internal static class ExternalSourceWriter
{
    /// <summary>File extension for the block, or null when TIA has no external source for it (LAD/FBD/GRAPH).</summary>
    public static string? Extension(BlockModel b) => b.Type switch
    {
        "DB" => ".db",
        "UDT" => ".udt",
        _ when b.KnowHowProtected => null,
        _ when HasOnly(b, "SCL") => ".scl",
        _ when HasOnly(b, "STL") => ".awl",
        _ => null,
    };

    private static bool HasOnly(BlockModel b, string lang) =>
        b.Networks.Count > 0 && b.Networks.All(n => NetLang(n) == lang);

    internal static string NetLang(XElement net) => ((string?)net.Attribute("Lang") ?? "") switch
    {
        // TIA writes F_LAD/F_FBD networks of the safety program as LAD/FBD in SD
        "LAD_CLASSIC" or "LAD_IEC" or "LAD" or "F_LAD" => "LAD",
        "FBD_CLASSIC" or "FBD_IEC" or "FBD" or "F_FBD" => "FBD",
        var x when x.StartsWith("GRAPH", StringComparison.Ordinal) => "GRAPH",
        var x => x,
    };

    public static string Write(BlockModel b)
    {
        var w = new StringBuilder();
        string kw = Keyword(b.Type);
        w.Append(kw).Append(" \"").Append(b.Name).Append('"');
        if (b.Type == "FC") w.Append(" : ").Append(b.FcReturnType ?? "Void");
        w.Append("\r\n");
        if (First(b.Title) is { } title) w.Append("TITLE = ").Append(title).Append("\r\n");
        if (b.Type != "UDT")
            w.Append("{ S7_Optimized_Access := '").Append(b.Optimized ? "TRUE" : "FALSE").Append('\'')
                .Append(b.PassRegisters ? " ; S7_Pass_Registers := 'TRUE'" : "").Append(" }\r\n");
        if (b.HeaderName is { Length: > 0 } hn) w.Append("NAME : ").Append(hn).Append("\r\n");
        w.Append("VERSION : ").Append(b.Version).Append("\r\n");
        if (b.Type == "DB" && b.StandardRetain == false)
            w.Append("NON_RETAIN\r\n");
        if (First(b.Comment) is { } comment)
            foreach (var line in comment.Replace("\r", "").Split('\n')) w.Append("//").Append(line).Append("\r\n");

        switch (b.Type)
        {
            case "UDT":
                w.Append("   STRUCT\r\n");
                foreach (var m in b.Sections.SelectMany(s => s.Members)) Member(w, m, 2);
                w.Append("   END_STRUCT;\r\n\r\nEND_TYPE\r\n\r\n");
                return w.ToString();
            case "DB":
                if (b.InstanceOf is not null)
                {
                    w.Append('"').Append(b.InstanceOf).Append("\"\r\n\r\nBEGIN\r\n");
                    DbValues(w, b);
                    w.Append("\r\nEND_DATA_BLOCK\r\n\r\n");
                    return w.ToString();
                }
                if (b.ArrayOf is not null)
                {
                    w.Append(SourceType(b.ArrayOf)).Append(";\r\nBEGIN\r\n");
                    foreach (var v in b.DbValues) w.Append("    ").Append(ArrayElement(v)).Append(" := ").Append(WithoutRoot(v.Value)).Append(";\r\n");
                    w.Append("END_DATA_BLOCK\r\n\r\n");
                    return w.ToString();
                }
                if (!b.Optimized)
                {
                    w.Append("   STRUCT \r\n");
                    foreach (var m in b.Sections.SelectMany(s => s.Members)) Member(w, m, 2);
                    w.Append("   END_STRUCT;\r\n");
                }
                else
                {
                    foreach (var (hdr, ms) in b.Sections.SelectMany(s => SplitRetain(b, s)))
                    {
                        w.Append("   ").Append(hdr).Append("\r\n");
                        foreach (var m in ms) Member(w, m, 2);
                        w.Append("   END_VAR\r\n");
                    }
                }
                w.Append("\r\n\r\nBEGIN\r\n");
                DbValues(w, b);
                w.Append("\r\nEND_DATA_BLOCK\r\n\r\n");
                return w.ToString();
        }

        bool firstSection = true;
        foreach (var s in b.Sections)
        {
            if (s.Members.Count == 0) continue;
            if (b.Type == "OB" && s.Kind == "Input") continue;   // the OB start information is implicit
            bool blank = true;
            foreach (var (hdr, ms) in SplitRetain(b, s))
            {
                if (!firstSection && blank) w.Append("\r\n");
                firstSection = false;
                blank = false;   // VAR RETAIN follows its VAR section directly
                w.Append("   ").Append(hdr).Append("\r\n");
                foreach (var m in ms) Member(w, m, 2, typeDefaults: b.Type == "FB" && s.Kind is "Input" or "Output" or "Static");
                w.Append("   END_VAR\r\n");
            }
        }
        // TIA: one blank line between the header and BEGIN when the block declares nothing (an OB without temps),
        // two after the last END_VAR
        w.Append(firstSection ? "\r\nBEGIN\r\n" : "\r\n\r\nBEGIN\r\n");
        foreach (var net in b.Networks)
        {
            string lang = NetLang(net);
            IEnumerable<string> lines;
            if (lang == "STL")
            {
                // .awl layout: NETWORK / TITLE = per network, statements indented by six blanks, one blank between
                // instruction and operand, a label written in front of the indent ("M001:      NOP 0;")
                string? rid = (string?)net.Attribute("RefID");
                string ntitle = rid is not null && b.NetworkTitles.TryGetValue(rid, out var nt) ? First(nt) ?? "" : "";
                w.Append("NETWORK\r\nTITLE = ").Append(ntitle).Append("\r\n");
                if (rid is not null && b.NetworkComments.TryGetValue(rid, out var nc) && First(nc) is { } ncs)
                    foreach (var cl in ncs.Replace("\r", "").Split('\n')) w.Append("//").Append(cl).Append("\r\n");
                if (net.Elements().FirstOrDefault(e => e.Name.LocalName == "Statements") is { } stl)
                    foreach (var (text, call) in StlRenderer.Statements(stl, b.RefNames, b.IntRefRoot))
                    {
                        w.Append(AwlLine(text)).Append("\r\n");
                        foreach (string line in call) w.Append(line).Append("\r\n");
                    }
                continue;
            }
            if (lang == "SCL")
            {
                var root = net.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootStatements");
                string text = root is null ? "" : SclRenderer.RenderStatements(root).Replace("\r", "");
                lines = text.Length == 0 ? [] : text.Split('\n');
            }
            else if (net.Elements().FirstOrDefault(e => e.Name.LocalName == "Statements") is { } stl)
                lines = StlRenderer.Render(stl, b.RefNames, b.IntRefRoot);
            else lines = new[] { $"// network language {lang} has no external source form" };
            foreach (var line in lines) w.Append('\t').Append(line).Append("\r\n");
        }
        w.Append("END_").Append(kw).Append("\r\n\r\n");
        return w.ToString();
    }

    private static string AwlLine(string line)
    {
        var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*(?:([A-Za-z_][A-Za-z0-9_]*):(?!=))?\s*(.*)$");
        string body = m.Groups[2].Value;
        if (!body.StartsWith("//", StringComparison.Ordinal))
            body = System.Text.RegularExpressions.Regex.Replace(body, @"^(\S+)\s+", "$1 ");
        if (body.Length == 0 && !m.Groups[1].Success) return "";
        return (m.Groups[1].Success ? m.Groups[1].Value + ":" : "") + "      " + body;
    }

    /// <summary>
    /// Interface section with its retentive members split off: an optimized FB writes retain statics as a separate
    /// VAR RETAIN section right after VAR (standard-access FBs set retentivity per instance DB).
    /// </summary>
    internal static IEnumerable<(string header, List<ExportMember> members)> SplitRetain(BlockModel b, ExportSection s)
    {
        bool split = b.Optimized && b.Type is "FB" or "DB" && s.Kind is "Input" or "Output" or "InOut" or "Static";
        for (int i = 0, end; i < s.Members.Count; i = end)
        {
            bool retain = split && s.Members[i].Retain;
            for (end = i + 1; end < s.Members.Count && (split && s.Members[end].Retain) == retain;) end++;
            yield return (retain ? SectionHeader(s.Kind).TrimEnd() + " RETAIN" : SectionHeader(s.Kind), s.Members.GetRange(i, end - i));
        }
    }

    /// <summary>Start values of a data block, as TIA writes them between BEGIN and END_DATA_BLOCK.</summary>
    private static void DbValues(StringBuilder w, BlockModel b)
    {
        foreach (var v in b.DbValues)
        {
            string path = string.Join(".", v.Path.Select(c => Ident(c.name) + c.index));
            // TIA's generator writes a DTL literal as its eight components (WEEKDAY computed, 1 = Sunday), then the literal; an array element only as the literal
            if (v.Path[^1].index.Length == 0 && DtlParts(v.Value) is { } parts)
                foreach (var (n, x) in parts) w.Append("   ").Append(path).Append('.').Append(n).Append(" := ").Append(x).Append(";\r\n");
            w.Append("   ").Append(path).Append(" := ").Append(WithoutRoot(v.Value)).Append(";\r\n");
        }
    }

    private static List<(string, long)>? DtlParts(string literal)
    {
        var m = System.Text.RegularExpressions.Regex.Match(literal,
            @"^DTL#(\d{4})-(\d{2})-(\d{2})-(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,9}))?$");
        if (!m.Success) return null;
        int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
        long ns = m.Groups[7].Success ? long.Parse(m.Groups[7].Value.PadRight(9, '0')) : 0;
        int wd = (int)new DateTime(y, mo, d).DayOfWeek + 1;
        return new()
        {
            ("YEAR", y), ("MONTH", mo), ("DAY", d), ("WEEKDAY", wd), ("HOUR", int.Parse(m.Groups[4].Value)),
            ("MINUTE", int.Parse(m.Groups[5].Value)), ("SECOND", int.Parse(m.Groups[6].Value)), ("NANOSECOND", ns),
        };
    }

    internal static string Keyword(string type) => type switch
    {
        "OB" => "ORGANIZATION_BLOCK",
        "FB" => "FUNCTION_BLOCK",
        "FC" => "FUNCTION",
        "DB" => "DATA_BLOCK",
        "UDT" => "TYPE",
        _ => type,
    };

    internal static string SectionHeader(string kind) => kind switch
    {
        "Input" => "VAR_INPUT ",
        "Output" => "VAR_OUTPUT ",
        "InOut" => "VAR_IN_OUT ",
        "Static" => "VAR ",
        "Temp" => "VAR_TEMP ",
        "Constant" => "VAR CONSTANT ",
        _ => "VAR ",
    };

    /// <summary>Text in the project's first language (en-US preferred), or null.</summary>
    internal static string? First(Dictionary<string, string> texts) =>
        texts.Count == 0 ? null : texts.TryGetValue("en-US", out var t) ? t : texts.Values.First();

    private static void Member(StringBuilder w, ExportMember m, int depth, bool typeDefaults = false)
    {
        string ind = new(' ', depth * 3);
        w.Append(ind).Append(Ident(m.Name));
        var attributes = m.Attributes.Select(a => $"{(a.name == "SetPoint" ? "S7_SetPoint" : a.name)} := '{a.value}'").ToList();
        if (m.LibInstruction is not null) attributes.InsertRange(0, [$"InstructionName := '{m.LibInstruction}'", $"LibVersion := '{m.LibVersion}'"]);
        if (attributes.Count > 0) w.Append(m.LibInstruction is null ? " { " : " {").AppendJoin("; ", attributes).Append('}');
        if (m.IsStruct)
        {
            w.Append(" : ").Append(m.Type);
            if (First(m.Comments) is { } sc) w.Append("   // ").Append(sc);
            w.Append("\r\n");
            foreach (var c in m.Children) Member(w, c, depth + 1);
            w.Append(ind).Append("END_STRUCT;\r\n");
            return;
        }
        w.Append(" : ").Append(SourceType(m.Type));
        if (m.StartValue is not null) w.Append(" := ").Append(WithoutRoot(m.StartValue));
        else if (m.ArrayValues is { } av) w.Append(" := [").Append(string.Join(", ", av.Select(WithoutRoot))).Append(']');
        else if (typeDefaults && m.TypeDefaults is { } td) w.Append(" := ").Append(td);
        w.Append(';');
        if (First(m.Comments) is { } c2) w.Append("   // ").Append(c2.Replace("\r", "").Replace('\n', ' '));
        w.Append("\r\n");
    }

    /// <summary>Named value data types and their values without the global namespace, which only the interface names: _.Color, _.Color#Red.</summary>
    private static string WithoutRoot(string text) =>
        text.StartsWith("_.", StringComparison.Ordinal) ? text[2..] : text;

    private static string SourceType(string type) => WithoutRoot(type).Replace(" of _.", " of ", StringComparison.Ordinal);

    /// <summary>Element of an array data block, THIS[2] or THIS[2].member.</summary>
    internal static string ArrayElement(DbValue v) =>
        string.Join(".", v.Path.Select((c, i) => (i == 0 ? c.name : Ident(c.name)) + c.index));

    /// <summary>Identifier as written in a source: quoted unless it is a plain identifier.</summary>
    internal static string Ident(string name) =>
        name.Length > 0 && !char.IsDigit(name[0]) && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_')
        && !SdReserved.SourceNames.Contains(name) ? name : "\"" + name + "\"";
}
