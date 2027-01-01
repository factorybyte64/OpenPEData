using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// Renders an STL (AWL) network read from the CPU. The BodyDescription of an STL network is a list of
/// <c>&lt;Statement&gt;</c> elements, each holding an optional <c>&lt;Label&gt;</c> (operand + ':'),
/// the instruction <c>&lt;Token DispName="A"/&gt;</c>, and its operand as <c>&lt;OpdAccess RefId/&gt;</c>
/// (name from IntRefData) or <c>&lt;UserToken DispName/&gt;</c>; <c>NumBLs</c> keeps the blanks. The parameters of a call
/// follow as <c>&lt;CallInfo&gt;</c> with one <c>&lt;ParaExpression FPNum/&gt;</c> per parameter of the called block.
/// </summary>
internal static class StlRenderer
{
    /// <summary>The statements in the columns of the block editor (label, instruction, operand), one entry per statement in
    /// the order of the network; the parameters of a call follow in lines of their own.</summary>
    public static List<string> EditorLines(XElement network, Dictionary<string, string> refNames, XElement? intRef)
    {
        if (network.Elements().FirstOrDefault(e => e.Name.LocalName == "Statements") is not { } statements) return [];
        return [.. Statements(statements, refNames, intRef).Select(s =>
        {
            var m = System.Text.RegularExpressions.Regex.Match(s.text, @"^\s*(?:([A-Za-z_][A-Za-z0-9_]*):(?!=))?\s*(.*?);?$");
            string body = m.Groups[2].Value;
            var parts = body.StartsWith("//", StringComparison.Ordinal) ? null : body.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            string line = (m.Groups[1].Success ? m.Groups[1].Value + ":" : "").PadRight(6) + (parts is { Length: 2 } ? parts[0].PadRight(6) + parts[1] : body);
            return string.Join("\n", s.call.Prepend(line.TrimEnd()));
        })];
    }

    /// <param name="intRef">Root of IntRefData: parameter names and templates of calls.</param>
    public static IEnumerable<string> Render(XElement statements, Dictionary<string, string> refNames, XElement? intRef = null)
    {
        foreach (var (text, call) in Statements(statements, refNames, intRef))
        {
            yield return text;
            foreach (string line in call) yield return line;
        }
    }

    /// <summary>Text of each statement; the parameter list of a call as lines of its own, in the layout of a TIA source.</summary>
    public static IEnumerable<(string text, List<string> call)> Statements(XElement statements, Dictionary<string, string> refNames, XElement? intRef)
    {
        foreach (var st in statements.Elements().Where(e => e.Name.LocalName == "Statement"))
        {
            var sb = new StringBuilder();
            foreach (var e in st.Elements().Where(e => e.Name.LocalName is not ("CallInfo" or "LC"))) Emit(sb, e, refNames, st);
            string line = sb.ToString().TrimEnd();
            var call = Call(st, refNames, intRef);
            bool open = call.Count > 0 && call[^1].EndsWith(");", StringComparison.Ordinal);   // the list ends the statement
            bool hasInstruction = st.Elements().Any(e => e.Name.LocalName == "Token" && e.Attribute("DispName") is not null);
            if (hasInstruction && !open && !line.EndsWith(';')) line += ";";
            if (st.Elements().FirstOrDefault(e => e.Name.LocalName == "LC") is { } comment) line += "//" + (string?)comment.Attribute("DispName");
            yield return (line, call);
        }
    }

    private static List<string> Call(XElement st, Dictionary<string, string> refNames, XElement? intRef)
    {
        var lines = new List<string>();
        if (st.Elements().FirstOrDefault(e => e.Name.LocalName == "CallInfo") is not { } info) return lines;
        var callee = intRef?.Elements().FirstOrDefault(e => e.Name.LocalName == "Ident" && (string?)e.Attribute("RefId") == (string?)info.Attribute("RefId"));
        var names = callee?.Descendants().Where(e => e.Name.LocalName == "Parameter").Select(e => (string?)e.Attribute("Name") ?? "").ToList() ?? new();
        var inline = info.Elements().Where(e => e.Name.LocalName == "TemplateParameter" && (string?)e.Attribute("Type") is "Type" or "Operation")
            .Select(e => ((string?)e.Attribute("Name"), (string?)e.Attribute("Value"))).ToList();
        var uids = st.DescendantsAndSelf().Select(e => (string?)e.Attribute("UId")).Where(u => u is not null).ToHashSet();
        string? net = (string?)st.Ancestors().FirstOrDefault(e => e.Name.LocalName == "Network")?.Attribute("RefID");
        var used = callee?.Descendants().Where(e => e.Name.LocalName == "InstructionUsage" && e.Elements().Any(l => l.Name.LocalName == "Location"
                && (string?)l.Attribute("NetId") == net && uids.Contains((string?)l.Attribute("UId"))))
            .Elements().Where(e => e.Name.LocalName == "TemplateValue" && (string?)e.Attribute("TemplateType") is "type" or "operation")
            .Select(e => ((string?)e.Attribute("Name"), (string?)e.Attribute("Value"))) ?? [];
        var templates = inline.Concat(used).DistinctBy(t => t.Item1).Select(t => $"{t.Item1} := '{t.Item2}'").ToList();
        if (templates.Count > 0) lines.Add("      {" + string.Join(", ", templates) + "}");
        var args = new List<string>();
        foreach (var p in info.Elements().Where(e => e.Name.LocalName == "ParaExpression" && e.HasElements))
        {
            int no = (int?)p.Attribute("FPNum") ?? 0;
            string name = (string?)p.Attribute("DispName") ?? (no >= 1 && no <= names.Count ? names[no - 1] : $"/*?FPNum {no}*/");
            if (name is "TIMER" or "COUNTER" or "db") name = "\"" + name + "\"";   // named like an STL keyword
            var value = new StringBuilder();
            foreach (var v in p.Elements())
            {
                if (value.Length > 0) value.Append(' ');
                Emit(value, v, refNames, st, layout: false);
            }
            args.Add(name.PadRight(28) + ":= " + value);
        }
        for (int i = 0; i < args.Count; i++) lines.Add((i == 0 ? "      (  " : "         ") + args[i] + (i < args.Count - 1 ? " , " : ""));
        if (args.Count > 0) lines.Add("      );");
        return lines;
    }

    private static void Emit(StringBuilder sb, XElement e, Dictionary<string, string> refNames, XElement statement, bool layout = true)
    {
        // NumBLs is the editor layout. A V2.x CPU does not serve it (seen on 1511-1 PN V2.5, real and PLCSIM): then
        // tokens are separated by one blank, except the label colon (never blanks, not on V4.x either) and , [ ].
        int blanks = !layout ? 0 : (int?)e.Attribute("NumBLs")
                     ?? (sb.Length > 0 && (string?)e.Attribute("Kw") is not (":" or "," or "[" or "]") && e.Name.LocalName != "Label" ? 1 : 0);
        switch (e.Name.LocalName)
        {
            case "Label":
                foreach (var c in e.Elements()) Emit(sb, c, refNames, statement);
                return;
            case "Token":
                sb.Append(' ', blanks).Append((string?)e.Attribute("DispName") ?? (string?)e.Attribute("Kw"));
                return;
            case "OpdAccess":
            {
                string rid = (string?)e.Attribute("RefId") ?? "";
                // a built-in instruction has no reference, only its name
                string name = refNames.TryGetValue(rid, out var n) ? n : (string?)e.Attribute("DispName") ?? $"<Ref {rid}>";
                sb.Append(' ', blanks).Append(name);
                return;
            }
            case "UserToken":
                sb.Append(' ', blanks).Append((string?)e.Attribute("DispName"));
                return;
            case "LineComment" or "Comment":
                sb.Append(' ', blanks).Append("// ").Append(e.Value);
                return;
            default:
                sb.Append(' ', blanks).Append("/*?").Append(e.Name.LocalName).Append("*/");
                return;
        }
    }
}
