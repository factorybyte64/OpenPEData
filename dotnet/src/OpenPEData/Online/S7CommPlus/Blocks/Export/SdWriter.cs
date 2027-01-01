using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>
/// Writes a block as a SIMATIC SD document (.s7dcl, plus .s7res for multilingual texts), the textual format of
/// TIA V20+ ("Export as documents") that covers SCL, LAD and FBD. LAD/FBD networks are serialised from the
/// FlgNet graph the CPU serves (attribute 2533) by <see cref="SdFlgNet"/>. Layout follows TIA V21's export
/// byte for byte where it was compared: UTF-8 with BOM, CRLF, 4-space indentation.
/// </summary>
internal sealed class SdWriter
{
    private readonly BlockModel _b;
    private readonly StringBuilder _w = new();
    private readonly List<(string id, Dictionary<string, string> texts)> _mlc = new();

    private SdWriter(BlockModel b) => _b = b;

    /// <summary>Document text and resources text (null when the block has no multilingual texts).</summary>
    public static (string document, string? resources) Write(BlockModel b)
    {
        var sw = new SdWriter(b);
        sw.Document();
        return (sw._w.ToString(), sw.Resources());
    }

    private string Mlc(Dictionary<string, string> texts)
    {
        string id = "MLC_" + (_mlc.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // languages in LCID order (de-DE 1031 before en-US 1033), as TIA writes them
        _mlc.Add((id, texts.OrderBy(kv => Lcid(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)));
        return id;
    }

    private static int Lcid(string culture)
    {
        try { return System.Globalization.CultureInfo.GetCultureInfo(culture).LCID; } catch { return int.MaxValue; }
    }

    private void Line(int depth, string text) => _w.Append(' ', depth * 4).Append(text).Append("\r\n");

    private void Attributes(int depth, List<(string key, string value)> attrs)
    {
        if (attrs.Count == 0) return;
        Line(depth, "{");
        for (int i = 0; i < attrs.Count; i++)
            Line(depth + 1, $"{attrs[i].key} := \"{attrs[i].value}\"" + (i < attrs.Count - 1 ? ";" : ""));
        Line(depth, "}");
    }

    private void Document()
    {
        var b = _b;
        var attrs = new List<(string, string)>();
        string? titleId = b.Title.Count > 0 ? Mlc(b.Title) : null;
        if (b.Comment.Count > 0) attrs.Add(("S7_BlockComment", Mlc(b.Comment)));
        if (!b.AutoNumber && b.Type != "UDT") attrs.Add(("S7_BlockNumber", b.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (titleId is not null) attrs.Add(("S7_BlockTitle", titleId));
        if (b.IsCode && b.LanguageName == "SCL") attrs.Add(("S7_EditorMode", "SCL"));
        if (b.Type != "UDT") attrs.Add(("S7_Optimized", b.Optimized ? "TRUE" : "FALSE"));
        if (b.IsCode && b.LanguageName is { Length: > 0 } pl && pl != "SCL") attrs.Add(("S7_PreferredLanguage", pl));
        // TIA writes "TRUE" on an F code block and "True" on an F-DB
        if (b.Safety) attrs.Add(("S7_Safety", b.IsCode ? "TRUE" : "True"));
        if (b.Type == "DB" && b.StandardRetain is bool sr) attrs.Add(("S7_StandardRetain", sr ? "TRUE" : "FALSE"));
        if (b.HeaderName is { Length: > 0 } hn) attrs.Add(("S7_UserDefinedId", hn));
        if (b.Type != "UDT") attrs.Add(("S7_Version", b.Version));
        if (b.Type != "UDT") Attributes(0, attrs);

        switch (b.Type)
        {
            case "UDT":
                Line(0, "TYPE");
                // a PLC data type carries its attributes inside TYPE, a single one on one line
                if (attrs.Count == 1) Line(1, $"{{ {attrs[0].Item1} := \"{attrs[0].Item2}\" }}");
                else Attributes(1, attrs);
                Line(1, SdName.Ident(b.Name) + " : STRUCT");
                foreach (var m in b.Sections.SelectMany(s => s.Members)) Member(2, m);
                Line(1, "END_STRUCT;");
                Line(0, "END_TYPE");
                return;
            case "DB":
                if (b.InstanceOf is not null)
                {
                    Line(0, $"DATA_BLOCK {SdName.Ident(b.Name)} : {SdName.Ident(b.InstanceOf)}");
                    foreach (var v in b.DbValues) Line(1, DbValue(v));
                    Line(0, "END_DATA_BLOCK");
                    return;
                }
                if (b.ArrayOf is not null)
                {
                    Line(0, $"DATA_BLOCK {SdName.Ident(b.Name)} : {SdName.Type(b.ArrayOf)}");
                    foreach (var v in b.DbValues) Line(1, $"{ExternalSourceWriter.ArrayElement(v)} := {v.Value};");
                    _w.Append("\r\n");
                    Line(0, "END_DATA_BLOCK");
                    return;
                }
                Line(0, "DATA_BLOCK " + SdName.Ident(b.Name));
                var all = b.Sections.SelectMany(s => s.Members).ToList();
                var groups = new List<(string hdr, List<ExportMember> ms)>();
                if (!b.Optimized) groups.Add((b.StandardRetain == true ? "VAR RETAIN" : "VAR", all));
                else
                {
                    groups.AddRange(b.Sections.SelectMany(s => ExternalSourceWriter.SplitRetain(b, s)).Select(g => (g.header.TrimEnd(), g.members)));
                }
                bool first = true;
                foreach (var (hdr, ms) in groups.Where(g => g.ms.Count > 0))
                {
                    if (!first) _w.Append("\r\n");
                    first = false;
                    Line(1, hdr);
                    foreach (var m in ms) Member(2, m);
                    Line(1, "END_VAR");
                }
                if (b.DbValues.Count > 0)
                {
                    // start values follow the declaration; inside an array or a PLC data type one level deeper
                    _w.Append("\r\n");
                    foreach (var v in b.DbValues) Line(v.Deep ? 2 : 1, DbValue(v));
                    _w.Append("\r\n");
                }
                Line(0, "END_DATA_BLOCK");
                return;
        }

        string kw = ExternalSourceWriter.Keyword(b.Type);
        Line(0, $"{kw} \"{b.Name}\"" + (b.Type == "FC" ? " : " + SdName.Type(b.FcReturnType ?? "Void") : ""));
        bool anySection = false;
        foreach (var s in b.Sections)
        {
            if (s.Members.Count == 0) continue;
            if (b.Type == "OB" && s.Kind == "Input") continue;
            // standard-access FB: retentivity of Input/Output/Static is set per instance DB (TIA V21 export)
            bool dbSpecific = b.Type == "FB" && !b.Optimized && s.Kind is "Input" or "Output" or "Static";
            anySection = true;
            foreach (var (hdr, ms) in ExternalSourceWriter.SplitRetain(b, s))
            {
                Line(1, hdr.TrimEnd() + (dbSpecific ? " DB_SPECIFIC" : ""));
                foreach (var m in ms) Member(2, m);
                Line(1, "END_VAR");
            }
        }
        if (b.KnowHowProtected)
        {
            _w.Append("\r\n");
            Line(1, "// know-how protected: the CPU serves the network bodies encrypted; they are not decrypted");
        }
        else if (b.Networks.Count > 0)
        {
            if (anySection) _w.Append("\r\n");   // no blank line when the block declares nothing (OB without temps)
            foreach (var net in b.Networks) Network(net);
        }
        Line(0, "END_" + kw);
    }

    private void Member(int depth, ExportMember m)
    {
        var own = m.Attributes.ToDictionary(a => a.name, a => a.value);
        var attributes = new List<(string, string)>();
        if (own.ContainsKey("ExternalWritable")) attributes.Add(("S7_Access", "ReadOnly := External"));
        if (m.Comments.Count > 0) attributes.Add(("S7_MLC", Mlc(m.Comments)));
        if (own.ContainsKey("SetPoint")) attributes.Add(("S7_Setpoint", "True"));
        if (own.ContainsKey("ExternalVisible")) attributes.Add(("S7_Visibility", (own.ContainsKey("ExternalAccessible") ? "Hidden" : "Unlisted") + " := External"));
        if (attributes.Count == 1) Line(depth, $"{{ {attributes[0].Item1} := \"{attributes[0].Item2}\" }}");
        else Attributes(depth, attributes);
        if (m.IsStruct)
        {
            Line(depth, SdName.Ident(m.Name) + " : " + m.Type[..^"Struct".Length] + "STRUCT");
            foreach (var c in m.Children) Member(depth + 1, c);
            Line(depth, "END_STRUCT;");
            return;
        }
        if (m.ArrayValues is { } av)
        {
            Line(depth, SdName.Ident(m.Name) + " : " + SdName.Type(m.Type) + " := [");
            for (int i = 0; i < av.Count; i++) Line(depth + 1, av[i] + (i < av.Count - 1 ? "," : ""));
            Line(depth, "];");
            return;
        }
        Line(depth, SdName.Ident(m.Name) + " : " + SdName.Type(m.Type) + (m.StartValue is { } v ? " := " + v : "") + ";");
    }

    private static string DbValue(DbValue v) =>
        string.Join(".", v.Path.Select((c, i) => (i == 0 && c.index.Length > 0 ? SdName.Plain(c.name) : SdName.Ident(c.name)) + c.index)) + " := " + v.Value + ";";

    private void Network(XElement net)
    {
        string lang = ExternalSourceWriter.NetLang(net);
        var attrs = new List<(string, string)> { ("S7_Language", lang) };
        if ((string?)net.Attribute("RefID") is { } rid)
        {
            string? tid = _b.NetworkTitles.TryGetValue(rid, out var nt) ? Mlc(nt) : null;
            if (_b.NetworkComments.TryGetValue(rid, out var nc)) attrs.Add(("S7_NetworkComment", Mlc(nc)));
            if (tid is not null) attrs.Add(("S7_NetworkTitle", tid));
        }
        if (attrs.Count == 1) Line(1, $"{{ S7_Language := \"{lang}\" }}");
        else Attributes(1, attrs);
        Line(1, "NETWORK");
        if (lang == "SCL")
        {
            var root = net.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootStatements");
            string text = root is null ? "" : SclRenderer.RenderStatements(root).Replace("\r", "");
            foreach (var line in text.Split('\n')) Line(line.Length == 0 ? 0 : 2, line);
        }
        else if (net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet") is { } flg)
        {
            foreach (var line in SdFlgNet.Render(flg, lang == "FBD", _b)) Line(2, line);
        }
        else if (lang == "LAD") { Line(2, "RUNG wire#powerrail"); Line(2, "END_RUNG"); }   // empty LAD network
        else Line(2, $"// network language {lang} is not written as SD");
        Line(1, "END_NETWORK");
    }

    private string? Resources()
    {
        if (_mlc.Count == 0) return null;
        var r = new StringBuilder("MultiLingualTexts:\r\n");
        foreach (var (id, texts) in _mlc)
        {
            r.Append("  - id: ").Append(id).Append("\r\n");
            foreach (var kv in texts)
                r.Append("    ").Append(kv.Key).Append(": ").Append(Yaml(kv.Value)).Append("\r\n");
        }
        return r.ToString();
    }

    /// <summary>
    /// YAML scalar as TIA's .s7res writer emits it: plain when that is unambiguous, a literal block (|-) for
    /// multi-line text, single quotes otherwise.
    /// </summary>
    public static string Yaml(string text)
    {
        string t = text.Replace("\r\n", "\n");
        if (t.Contains('\n') && !t.EndsWith('\n') && t.Split('\n').All(l => l.Length == 0 || l[0] != ' '))
            return "|-" + string.Concat(t.Split('\n').Select(l => "\r\n      " + l)).Replace("\r\n      \r\n", "\r\n\r\n");
        bool plain = t.Length > 0 && t[0] != ' ' && t[^1] != ' ' && !t.Contains('\n')
            && "-?:,[]{}#&*!|>'\"%@`".IndexOf(t[0]) < 0
            && !t.Contains(": ") && !t.Contains(" #") && !t.EndsWith(':')
            && !System.Text.RegularExpressions.Regex.IsMatch(t, @"^(?i:true|false|null|yes|no|on|off|~|[-+]?(\d[\d_]*)?\.?\d+([eE][-+]?\d+)?|0x[0-9a-f]+|0o[0-7]+)$");
        return plain ? t : "'" + t.Replace("'", "''") + "'";
    }
}

/// <summary>Identifier and type spelling in SIMATIC SD.</summary>
internal static class SdName
{
    /// <summary>Names TIA V21 quotes in SD although they are plain identifiers.</summary>
    public static readonly HashSet<string> Reserved = SdReserved.Names;

    public static string Ident(string name) =>
        Reserved.Contains(name) ? "\"" + name + "\"" : Plain(name);

    /// <summary>First name of a path in front of an index: a reserved name stays without quotes there (m[1,2], but s[1]."w"[1]).</summary>
    public static string Plain(string name) =>
        name.Length > 0 && !char.IsDigit(name[0]) && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_') ? name : "\"" + name + "\"";

    /// <summary>Type: user types "X" become _.X (SD namespace of the PLC's own types).</summary>
    public static string Type(string t) =>
        System.Text.RegularExpressions.Regex.Replace(t, "\"([^\"]+)\"", m => "_." + Ident(m.Groups[1].Value));

    /// <summary>
    /// Operand in SD: #local.member / "Global".member with every member component SD-quoted when needed
    /// (#"a", "MyDb"."i"). Constants and absolute addresses are returned unchanged.
    /// </summary>
    public static string Operand(string name)
    {
        if (name.Length == 0) return name;
        int start;
        string head;
        if (name[0] == '#')
        {
            int end = NextSep(name, 1);
            head = "#" + Ident(name[1..end].Trim('"'));
            start = end;
        }
        else if (name[0] == '"')
        {
            int close = name.IndexOf('"', 1);
            if (close < 0) return name;
            head = name[..(close + 1)];
            start = close + 1;
        }
        else return name;
        var sb = new StringBuilder(head);
        while (start < name.Length)
        {
            char c = name[start];
            if (c == '.')
            {
                int end = NextSep(name, start + 1);
                string comp = name[(start + 1)..end];
                sb.Append('.').Append(comp.StartsWith('"') ? comp : char.IsDigit(comp.FirstOrDefault()) ? comp : Ident(comp));
                start = end;
            }
            else { sb.Append(name[start..]); break; }
        }
        return sb.ToString();
    }

    /// <summary>
    /// TIA writes the head of a rung (RUNG #a) and a multi-instance call (#m()) without the reserved-name quotes it uses
    /// for the same local in parameters (#"a"); undo the quoting of the leading local name.
    /// </summary>
    public static string Unreserve(string operand) =>
        System.Text.RegularExpressions.Regex.Replace(operand, "^(NOT )?#\"([A-Za-z_][A-Za-z0-9_]*)\"", "$1#$2");

    private static int NextSep(string s, int i)
    {
        if (i < s.Length && s[i] == '"')
        {
            int close = s.IndexOf('"', i + 1);
            return close < 0 ? s.Length : close + 1;
        }
        while (i < s.Length && s[i] != '.' && s[i] != '[' && s[i] != ':') i++;
        return i;
    }
}
