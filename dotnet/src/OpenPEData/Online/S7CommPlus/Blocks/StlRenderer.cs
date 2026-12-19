using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// Renders an STL (AWL) network read from the CPU. The BodyDescription of an STL network is a list of
/// <c>&lt;Statement&gt;</c> elements, each holding an optional <c>&lt;Label&gt;</c> (operand + ':'),
/// the instruction <c>&lt;Token DispName="A"/&gt;</c>, and its operand as <c>&lt;OpdAccess RefId/&gt;</c>
/// (name from IntRefData) or <c>&lt;UserToken DispName/&gt;</c>; <c>NumBLs</c> keeps the blanks.
/// </summary>
internal static class StlRenderer
{
    public static IEnumerable<string> Render(XElement statements, Dictionary<string, string> refNames)
    {
        foreach (var st in statements.Elements().Where(e => e.Name.LocalName == "Statement"))
        {
            var sb = new StringBuilder();
            foreach (var e in st.Elements()) Emit(sb, e, refNames, st);
            string line = sb.ToString().TrimEnd();
            bool hasInstruction = st.Elements().Any(e => e.Name.LocalName == "Token" && e.Attribute("DispName") is not null);
            yield return hasInstruction && !line.EndsWith(';') ? line + ";" : line;
        }
    }

    private static void Emit(StringBuilder sb, XElement e, Dictionary<string, string> refNames, XElement statement)
    {
        // NumBLs is the editor layout. A V2.x CPU does not serve it (seen on 1511-1 PN V2.5, real and PLCSIM): then
        // tokens are separated by one blank, except the label colon, which never has blanks (not on V4.x either).
        int blanks = (int?)e.Attribute("NumBLs")
                     ?? (sb.Length > 0 && (string?)e.Attribute("Kw") != ":" && e.Name.LocalName != "Label" ? 1 : 0);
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
                string name = refNames.TryGetValue(rid, out var n) ? n : $"<Ref {rid}>";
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
