using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// Renders a GRAPH (sequential function chart) FB read from the CPU in the textual S7-GRAPH style
/// (INITIAL_STEP / STEP / TRANSITION … FROM … TO … CONDITION). The CPU stores a GRAPH block as networks:
/// <list type="bullet">
/// <item>GRAPH_SEQUENCE: steps and transitions (RefId) and their connections (StepRef/TransitionRef No,
///   LinkType Jump);</item>
/// <item>GRAPH_ACTIONS (one per step, Actions RefId = step): Action/Operator Operation (N, S, R, D, L, …)
///   with the operand as OpdAccess RefId (plus tokens, e.g. a time for D/L);</item>
/// <item>LAD networks with ProgrammingContext Supervision / Interlock (FlgNet RefId = step) and Transition
///   (FlgNet RefId = transition), ending in SvCoil / IlCoil / TrCoil;</item>
/// <item>PreOperation / PostOperation: permanent LAD/FBD networks before/after the sequence.</item>
/// </list>
/// </summary>
internal static class GraphRenderer
{
    public static IEnumerable<string> Render(List<XElement> networks, Dictionary<string, string> refNames,
        Dictionary<string, Dictionary<string, string>> paramSections)
    {
        string Ctx(XElement n) => (string?)n.Attribute("ProgrammingContext") ?? "";
        string Lang(XElement n) => (string?)n.Attribute("Lang") ?? "";
        XElement? Flg(XElement n) => n.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
        string Name(string? rid) => rid is not null && refNames.TryGetValue(rid, out var n) ? n.TrimStart('#') : $"<Ref {rid}>";
        string Operand(string? rid) => rid is not null && refNames.TryGetValue(rid, out var n) ? n : $"<Ref {rid}>";

        // conditions keyed by (context, RefId of step/transition)
        var conditions = new Dictionary<(string, string), string>();
        foreach (var n in networks)
            if (Ctx(n) is "Supervision" or "Interlock" or "Transition" && Flg(n) is { } f &&
                (string?)f.Attribute("RefId") is { } rid)
                conditions[(Ctx(n), rid)] = FlgNetRenderer.Condition(f, refNames, paramSections) ?? "TRUE";

        var actions = new Dictionary<string, List<string>>();
        foreach (var n in networks.Where(n => Lang(n) == "GRAPH_ACTIONS"))
        {
            var acts = n.Elements().FirstOrDefault(e => e.Name.LocalName == "Actions");
            if ((string?)acts?.Attribute("RefId") is not { } stepRid) continue;
            var list = new List<string>();
            foreach (var a in acts!.Elements().Where(e => e.Name.LocalName == "Action"))
            {
                string op = (string?)a.Elements().FirstOrDefault(e => e.Name.LocalName == "Operator")?.Attribute("Operation") ?? "";
                if (op.Length == 0) continue;
                // operand text in token order: OpdAccess (name), Token (e.g. ','), Blank (spaces)
                var text = new System.Text.StringBuilder();
                foreach (var c in a.Elements().Where(e => e.Name.LocalName != "Operator"))
                {
                    switch (c.Name.LocalName)
                    {
                        case "OpdAccess": text.Append(Operand((string?)c.Attribute("RefId"))); break;
                        case "Blank": text.Append(' ', (int?)c.Attribute("Num") ?? 1); break;
                        default:
                            if ((string?)c.Attribute("Text") is { } t) text.Append(t);
                            else if ((string?)c.Attribute("DispName") is { } dn) text.Append(dn);
                            break;
                    }
                }
                string evt = (string?)a.Attribute("Event") is { Length: > 0 } e1 ? $"{e1} " : "";
                string il = (string?)a.Attribute("Interlock") == "true" ? " // with interlock" : "";
                list.Add($"{evt}{op,-3} {text.ToString().Trim()};{il}");
            }
            actions[stepRid] = list;
        }

        // Permanent pre-operations
        int pre = 0;
        foreach (var n in networks.Where(n => Ctx(n) == "PreOperation"))
            foreach (var line in Permanent(n, "pre-operation", ++pre, refNames, paramSections)) yield return line;

        var seq = networks.FirstOrDefault(n => Lang(n) == "GRAPH_SEQUENCE")?
            .Descendants().FirstOrDefault(e => e.Name.LocalName == "Sequence");
        if (seq is null) { yield return "// GRAPH sequence missing"; yield break; }
        var steps = seq.Descendants().Where(e => e.Name.LocalName == "Step").ToList();
        var trans = seq.Descendants().Where(e => e.Name.LocalName == "Transition").ToList();
        var conns = seq.Descendants().Where(e => e.Name.LocalName == "Connection").ToList();
        string StepName(int no) => no >= 1 && no <= steps.Count ? Name((string?)steps[no - 1].Attribute("RefId")) : $"Step{no}";
        var branchType = seq.Descendants().Where(e => e.Name.LocalName == "Branch")
            .ToDictionary(b => (int?)b.Attribute("No") ?? 0, b => (string?)b.Attribute("Type") ?? "");

        // Steps before / after a node, looking through branch nodes (simultaneous and alternative).
        IEnumerable<(string name, bool jump)> Walk(string kind, int no, bool forward, HashSet<(string, int)> seen)
        {
            if (!seen.Add((kind, no))) yield break;
            foreach (var c in conns)
            {
                var (a, b) = forward ? (First(c), Last(c)) : (Last(c), First(c));
                if (a.kind != kind || a.no != no) continue;
                if (b.kind == "StepRef")
                    yield return (StepName(b.no), (string?)Last(c).el?.Attribute("LinkType") == "Jump");
                else if (b.kind == "BranchRef")
                    foreach (var x in Walk("BranchRef", b.no, forward, seen)) yield return x;
            }
        }

        yield return "// GRAPH sequence";
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            string rid = (string?)s.Attribute("RefId") ?? "";
            bool init = (string?)s.Attribute("Init") == "true";
            yield return $"{(init ? "INITIAL_STEP" : "STEP")} {Name(rid)} (*#{i + 1}*):";
            foreach (var a in actions.TryGetValue(rid, out var l) ? l : new List<string>()) yield return "    " + a;
            if (conditions.TryGetValue(("Interlock", rid), out var ilc) && ilc != "TRUE") yield return $"    INTERLOCK := {ilc};";
            if (conditions.TryGetValue(("Supervision", rid), out var svc) && svc != "TRUE") yield return $"    SUPERVISION := {svc};";
            yield return "END_STEP";
            yield return "";
        }
        for (int i = 0; i < trans.Count; i++)
        {
            int no = i + 1;
            string rid = (string?)trans[i].Attribute("RefId") ?? "";
            var from = Walk("TransitionRef", no, false, new()).Select(x => x.name).Distinct().ToList();
            var to = Walk("TransitionRef", no, true, new()).Select(x => x.name + (x.jump ? " (jump)" : "")).Distinct().ToList();
            yield return $"TRANSITION {Name(rid)} (*#{no}*)";
            yield return $"    FROM {(from.Count > 0 ? string.Join(", ", from) : "?")}";
            yield return $"    TO {(to.Count > 0 ? string.Join(", ", to) : "?")}";
            yield return $"CONDITION := {(conditions.TryGetValue(("Transition", rid), out var tc) ? tc : "TRUE")};";
            yield return "END_TRANSITION";
            yield return "";
        }
        if (branchType.Count > 0)
            yield return "// branches: " + string.Join(", ", branchType.Select(b => $"#{b.Key} {b.Value}")) +
                         " (simultaneous: TO/FROM lists several steps; alternative: several transitions share a step)";

        int post = 0;
        foreach (var n in networks.Where(n => Ctx(n) == "PostOperation"))
            foreach (var line in Permanent(n, "post-operation", ++post, refNames, paramSections)) yield return line;
    }

    private static IEnumerable<string> Permanent(XElement n, string what, int no, Dictionary<string, string> refNames,
        Dictionary<string, Dictionary<string, string>> paramSections)
    {
        if (!n.HasElements) yield break;
        foreach (var line in SclRenderer.RenderNetwork(n, no, new Dictionary<string, string>(), refNames, paramSections))
            yield return line.StartsWith("// ---- Network") ? $"// ---- Permanent {what} {no}" + line[(line.IndexOf('(') - 1)..] : line;
        yield return "";
    }

    // Connection = (NodeFrom, NodeTo); in the CPU XML both are direct children (StepRef/TransitionRef No).
    private static (string kind, int no, XElement? el) First(XElement c) => Node(c.Elements().FirstOrDefault());
    private static (string kind, int no, XElement? el) Last(XElement c) => Node(c.Elements().LastOrDefault());
    private static (string kind, int no, XElement? el) Node(XElement? e) =>
        e is null ? ("", 0, null) : (e.Name.LocalName, (int?)e.Attribute("No") ?? (int?)e.Attribute("Number") ?? 0, e);
}
