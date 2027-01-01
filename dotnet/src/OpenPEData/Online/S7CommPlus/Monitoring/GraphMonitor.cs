using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>One action of a GRAPH step: qualifier (N, S, R, D, L, …), operand and its value, optional time.</summary>
internal sealed record GraphActionStatus(string Qualifier, string Operand, string Value, string? Time);

/// <summary>Status of one GRAPH step in a sample.</summary>
internal sealed record GraphStepStatus(int Number, string Name, bool Initial, bool? Active, long? TimeMs, long? UninterruptedMs,
    IReadOnlyList<GraphActionStatus> Actions, IReadOnlyList<ElementStatus> Interlock, IReadOnlyList<ElementStatus> Supervision,
    string Successors);

/// <summary>Status of one GRAPH transition in a sample, with its condition network evaluated.</summary>
internal sealed record GraphTransitionStatus(int Number, string Name, bool? Valid, bool? Fulfilled,
    IReadOnlyList<ElementStatus> Condition, string Target);

/// <summary>
/// Program status of a GRAPH function block (sequence view), without TIA:
/// <list type="bullet">
/// <item>the sequence structure (steps, transitions, simultaneous/alternative branches, jumps) comes from the
/// BodyDescription network <c>GRAPH_SEQUENCE</c>, the names from IntRefData (<c>#Step1</c>, <c>#Trans1</c>),</item>
/// <item>transition conditions, interlocks and supervisions are LAD/FBD networks (ProgrammingContext
/// <c>Transition</c> / <c>Interlock</c> / <c>Supervision</c>, FlgNet attribute RefId = the owner),
/// step actions are <c>GRAPH_ACTIONS</c> networks (Actions RefId = the step),</item>
/// <item>like TIA, one watch job with a single trigger at code point 0 (start of the FB) reads the step and
/// transition members of the instance (G7_StepPlus_V6 / G7_TransitionPlus_V6) and all operands of the
/// networks; the call condition (instance DB or call path) selects the instance.</item>
/// </list>
/// The member offsets inside the system UDTs are fixed: step X +34, T +0, U +4;
/// transition TV +14, TT +15.
/// </summary>
internal sealed class GraphMonitor
{
    private sealed record Action(string Qualifier, string? OperandRef, string? TimeRef, string? TimeText);
    private sealed record Step(int Number, string Name, bool Initial, int ByteOffset, List<Action> Actions,
        LadNetwork? Interlock, LadNetwork? Supervision);
    private sealed record Transition(int Number, string Name, int ByteOffset, LadNetwork? Condition);
    private readonly record struct Node(char Kind, int No);   // S step, T transition, B branch

    private const int StepX = 34, StepT = 0, StepU = 4, TransTv = 14, TransTt = 15;

    private readonly List<Step> _steps = new();
    private readonly List<Transition> _trans = new();
    private readonly Dictionary<Node, List<(Node To, bool Jump)>> _next = new();
    private readonly Dictionary<int, string> _branchType = new();
    private WatchJobLayout? _layout;

    public BlockSource Source { get; }

    /// <summary>Block reference for the watch job: GRAPH uses attribute 2529 as timestamp (2453 gives 0x…8103).</summary>
    public WatchBlockRef WatchRef => Source.WatchRef with { CodeTimestamp = Source.Timestamp2529 };

    public static bool IsGraph(BlockSource source) =>
        source.Networks.Any(n => (string?)n.Attribute("Lang") == "GRAPH_SEQUENCE");

    public GraphMonitor(BlockSource source)
    {
        Source = source;
        var idents = new Dictionary<string, (string Name, int Offset)>();
        foreach (var id in source.IntRefData?.Elements().Where(e => e.Name.LocalName == "Ident") ?? Enumerable.Empty<XElement>())
        {
            var acc = id.Descendants().FirstOrDefault(e => e.Name.LocalName == "InterfaceAccess");
            if ((string?)id.Attribute("RefId") is { } r && acc is not null && int.TryParse((string?)acc.Attribute("AbsOffset"), out int bits))
                idents[r] = (System.Xml.XmlConvert.DecodeName((string?)id.Attribute("Name") ?? "").TrimStart('#'), bits / 8);
        }
        LadNetwork? Net(string context, string owner, int no)
        {
            var n = source.Networks.FirstOrDefault(x => (string?)x.Attribute("ProgrammingContext") == context &&
                (string?)x.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet")?.Attribute("RefId") == owner);
            if (n is null) return null;
            var lad = new LadNetwork(no, n, source.Operands);
            return lad.ReadOperands().Any() ? lad : null;   // an empty interlock/supervision is just the coil
        }
        var seq = source.Networks.First(n => (string?)n.Attribute("Lang") == "GRAPH_SEQUENCE");
        foreach (var s in seq.Descendants().Where(e => e.Name.LocalName == "Step" && e.Attribute("UId") is not null))
        {
            int no = (int)s.Attribute("UId")! % 100000;
            string refId = (string?)s.Attribute("RefId") ?? "";
            var (name, off) = idents.TryGetValue(refId, out var i) ? i : ($"Step{no}", -1);
            _steps.Add(new Step(no, name, (string?)s.Attribute("Init") == "true", off, Actions(refId),
                Net("Interlock", refId, no), Net("Supervision", refId, no)));
        }
        foreach (var t in seq.Descendants().Where(e => e.Name.LocalName == "Transition" && e.Attribute("UId") is not null))
        {
            int no = (int)t.Attribute("UId")! % 100000;
            string refId = (string?)t.Attribute("RefId") ?? "";
            var (name, off) = idents.TryGetValue(refId, out var i) ? i : ($"Trans{no}", -1);
            var cond = source.Networks.FirstOrDefault(n => (string?)n.Attribute("ProgrammingContext") == "Transition" &&
                (string?)n.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet")?.Attribute("RefId") == refId);
            _trans.Add(new Transition(no, name, off, cond is null ? null : new LadNetwork(no, cond, source.Operands)));
        }
        foreach (var b in seq.Descendants().Where(e => e.Name.LocalName == "Branch"))
            if (int.TryParse((string?)b.Attribute("No"), out int bn)) _branchType[bn] = (string?)b.Attribute("Type") ?? "";
        foreach (var c in seq.Descendants().Where(e => e.Name.LocalName == "Connection"))
        {
            var ends = c.Elements().ToList();
            if (ends.Count != 2) continue;
            static Node N(XElement e) => new(e.Name.LocalName[0], int.TryParse((string?)e.Attribute("No"), out int n) ? n : 0);
            var from = N(ends[0]);
            if (!_next.TryGetValue(from, out var list)) _next[from] = list = new();
            list.Add((N(ends[1]), (string?)ends[1].Attribute("LinkType") == "Jump"));
        }
        _steps.Sort((a, b) => a.Number.CompareTo(b.Number));
        _trans.Sort((a, b) => a.Number.CompareTo(b.Number));
    }

    /// <summary>Step actions from the GRAPH_ACTIONS network of the step (Operator, OpdAccess, optional time).</summary>
    private List<Action> Actions(string stepRef)
    {
        var res = new List<Action>();
        var net = Source.Networks.FirstOrDefault(n => (string?)n.Attribute("Lang") == "GRAPH_ACTIONS" &&
            (string?)n.Elements().FirstOrDefault(e => e.Name.LocalName == "Actions")?.Attribute("RefId") == stepRef);
        foreach (var a in net?.Descendants().Where(e => e.Name.LocalName == "Action") ?? Enumerable.Empty<XElement>())
        {
            string q = (string?)a.Elements().FirstOrDefault(e => e.Name.LocalName == "Operator")?.Attribute("Operation") ?? "";
            var opds = a.Elements().Where(e => e.Name.LocalName == "OpdAccess").Select(e => (string?)e.Attribute("RefId")).ToList();
            if (q == "" && opds.Count == 0) continue;
            string? time = opds.Count > 1 ? opds[1] : null;
            string? timeText = time is not null && Source.Operands.TryGetValue(time, out var to) ? to.Constant ?? to.Name : null;
            res.Add(new Action(q, opds.FirstOrDefault(), time, timeText));
        }
        return res;
    }

    /// <summary>The steps reached from a node, following simultaneous / alternative branches.</summary>
    private string Successors(Node from)
    {
        var res = new List<string>();
        var seen = new HashSet<Node>();
        void Walk(Node n, bool viaJump)
        {
            if (!seen.Add(n) || !_next.TryGetValue(n, out var outs)) return;
            foreach (var (to, jump) in outs)
                switch (to.Kind)
                {
                    case 'S': res.Add($"S{to.No}{(jump || viaJump ? " (jump)" : "")}"); break;
                    case 'T': res.Add($"T{to.No}"); break;
                    case 'B': Walk(to, jump); break;
                }
        }
        Walk(from, false);
        return res.Count == 0 ? "?" : string.Join(from.Kind == 'S' && res.Count > 1 ? " | " : ", ", res.Distinct());
    }

    /// <summary>
    /// Where the single trigger at code point 0 can show another value than TIA.
    /// TIA records the operands of a transition condition, an interlock or a supervision at the code point of
    /// that network inside the FB; the compiled FB runs the permanent pre-instructions, then all supervisions,
    /// all interlocks, all step actions and then all transitions. A value read at the start of the FB therefore
    /// differs from TIA's only when the FB itself writes the operand before the condition is evaluated:
    /// a permanent pre-instruction (any condition) or a step action (transition conditions).
    /// One entry per affected operand; empty when the display is equivalent to TIA's.
    /// </summary>
    public IReadOnlyList<string> PositionNotes()
    {
        var notes = new List<string>();
        string? Key(string r) => Source.Operands.TryGetValue(r, out var o) ? o.Address?.Key ?? "ref:" + r : null;
        string Name(string r) => Source.Operands.TryGetValue(r, out var o) ? o.Name : r;
        // writers: permanent pre-instructions (LAD/FBD) and step actions
        var pre = new Dictionary<string, string>();
        foreach (var n in Source.Networks.Where(n => (string?)n.Attribute("ProgrammingContext") == "PreOperation"))
        {
            if (n.Elements().Any(e => e.Name.LocalName == "FlgNet"))
                foreach (var r in new LadNetwork(0, n, Source.Operands).WrittenOperands())
                    if (Key(r) is { } k) pre[k] = "a permanent pre-instruction";
            else if (n.HasElements)
                notes.Add("permanent pre-instructions are not LAD/FBD: operands they write cannot be checked");
        }
        var actions = new Dictionary<string, string>();
        foreach (var s in _steps)
            foreach (var a in s.Actions)
                if (a.OperandRef is { } r && Key(r) is { } k) actions[k] = $"an action of S{s.Number}";
        void Check(LadNetwork? net, string owner, bool afterActions)
        {
            foreach (var r in net?.ReadOperands() ?? Enumerable.Empty<string>())
            {
                if (Key(r) is not { } k) continue;
                string? writer = pre.TryGetValue(k, out var w) ? w : afterActions && actions.TryGetValue(k, out var a) ? a : null;
                if (writer is not null)
                    notes.Add($"{Name(r)} in the {owner} is written by {writer} in the same cycle: TIA shows the value at the condition, this display the value at the start of the FB");
            }
        }
        foreach (var s in _steps)
        {
            Check(s.Supervision, $"supervision of S{s.Number}", false);
            Check(s.Interlock, $"interlock of S{s.Number}", false);
        }
        foreach (var t in _trans) Check(t.Condition, $"condition of T{t.Number}", true);
        return notes.Distinct().ToList();
    }

    /// <summary>Network RefID (= compile unit id of the debug information) → kind of the network.</summary>
    public IReadOnlyDictionary<int, string> NetworkKinds() =>
        Source.Networks.Where(n => n.Attribute("RefID") is not null)
              .ToDictionary(n => (int)n.Attribute("RefID")!, n => (string?)n.Attribute("ProgrammingContext") ?? "");

    private IEnumerable<LadNetwork> AllNetworks() =>
        _trans.Select(t => t.Condition).Concat(_steps.Select(s => s.Interlock)).Concat(_steps.Select(s => s.Supervision))
              .Where(n => n is not null)!;

    /// <summary>The watch job: one trigger at code point 0, the step/transition members and the network and action operands.</summary>
    /// <param name="instanceDb">Instance DB number and its attribute 7733 timestamp (job header, see WatchJobBuilder.HeaderDb).</param>
    public WatchJobLayout BuildJob((int Number, ulong Timestamp)? instanceDb = null)
    {
        var b = new WatchJobBuilder { HeaderDb = instanceDb };
        int t = b.AddTrigger(0);
        foreach (var s in _steps.Where(s => s.ByteOffset >= 0))
        {
            b.AddOperand(t, OperandAddress.Instance((s.ByteOffset + StepX) * 8)!, OperandSize.Bool, ("X", s.Number));
            b.AddOperand(t, OperandAddress.Instance((s.ByteOffset + StepT) * 8)!, OperandSize.OfBytes(4), ("T", s.Number));
            b.AddOperand(t, OperandAddress.Instance((s.ByteOffset + StepU) * 8)!, OperandSize.OfBytes(4), ("U", s.Number));
        }
        foreach (var tr in _trans.Where(x => x.ByteOffset >= 0))
        {
            b.AddOperand(t, OperandAddress.Instance((tr.ByteOffset + TransTv) * 8)!, OperandSize.Bool, ("TV", tr.Number));
            b.AddOperand(t, OperandAddress.Instance((tr.ByteOffset + TransTt) * 8)!, OperandSize.Bool, ("TT", tr.Number));
        }
        var refs = AllNetworks().SelectMany(n => n.ReadOperands())
            .Concat(_steps.SelectMany(s => s.Actions).Select(a => a.OperandRef).OfType<string>()).Distinct();
        foreach (var r in refs)
            if (Source.Operands.TryGetValue(r, out var o) && o.Address is not null)
                b.AddOperand(t, o.Address, o.Size, ("OP", r));
        return _layout = b.Build();
    }

    /// <summary>The steps and transitions; without a sample their structure only, every state unknown.</summary>
    public (List<GraphStepStatus> Steps, List<GraphTransitionStatus> Transitions) Evaluate(WatchSample? sample)
    {
        if (sample is not null && _layout is null) throw new InvalidOperationException("BuildJob first");
        var vals = new Dictionary<(string, object), OperandValue>();
        foreach (var v in sample?.Operands ?? [])
            if (v.Slot.Tag is ValueTuple<string, int> k) vals[(k.Item1, k.Item2)] = v;
            else if (v.Slot.Tag is ValueTuple<string, string> r) vals[(r.Item1, r.Item2)] = v;
        OperandValue? Get(string kind, object key) => vals.TryGetValue((kind, key), out var v) ? v : null;
        List<ElementStatus> Eval(LadNetwork? n, params string[] skip) =>
            n?.Evaluate(r => Get("OP", r), r => Get("OP", r)).Where(e => !skip.Contains(e.Kind)).ToList() ?? new();
        string OpName(string? r) => r is not null && Source.Operands.TryGetValue(r, out var o) ? o.Constant ?? o.Name : "?";
        string OpValue(string? r) => r is not null && Source.Operands.TryGetValue(r, out var o) && Get("OP", r) is { } v
            ? LadNetwork.Format(o, v) : "-";
        var steps = _steps.Select(s => new GraphStepStatus(s.Number, s.Name, s.Initial,
            Get("X", s.Number)?.AsBool, Get("T", s.Number)?.AsSigned, Get("U", s.Number)?.AsSigned,
            s.Actions.Select(a => new GraphActionStatus(a.Qualifier, OpName(a.OperandRef), OpValue(a.OperandRef), a.TimeText)).ToList(),
            Eval(s.Interlock, "IlCoil"), Eval(s.Supervision, "SvCoil"), Successors(new Node('S', s.Number)))).ToList();
        var trans = _trans.Select(tr => new GraphTransitionStatus(tr.Number, tr.Name, Get("TV", tr.Number)?.AsBool,
            Get("TT", tr.Number)?.AsBool, Eval(tr.Condition, "TrCoil"), Successors(new Node('T', tr.Number)))).ToList();
        return (steps, trans);
    }

    public static string Render((List<GraphStepStatus> Steps, List<GraphTransitionStatus> Transitions) st,
        IEnumerable<string>? positionNotes = null)
    {
        var sb = new StringBuilder();
        foreach (var note in positionNotes ?? Enumerable.Empty<string>()) sb.AppendLine("NOTE: " + note);
        var active = st.Steps.Where(s => s.Active == true).Select(s => $"S{s.Number} {s.Name}").ToList();
        sb.AppendLine($"Active step(s): {(active.Count == 0 ? "none" : string.Join(", ", active))}");
        foreach (var s in st.Steps)
        {
            string a = s.Active is null ? "?" : s.Active.Value ? "ACTIVE" : "-";
            sb.AppendLine($"  S{s.Number,-3} {s.Name,-16} {a,-7} T={s.TimeMs}MS U={s.UninterruptedMs}MS  -> {s.Successors}" +
                          (s.Initial ? "  (initial step)" : ""));
            foreach (var act in s.Actions)
                sb.AppendLine($"        action {act.Qualifier,-3} {act.Operand}{(act.Time is null ? "" : ", " + act.Time)} = {act.Value}");
            Elements(sb, "interlock", s.Interlock);
            Elements(sb, "supervision", s.Supervision);
        }
        foreach (var t in st.Transitions)
        {
            string f = t.Fulfilled is null ? "?" : t.Fulfilled.Value ? "fulfilled" : "-";
            string v = t.Valid is null ? "?" : t.Valid.Value ? "valid" : "-";
            sb.AppendLine($"  T{t.Number,-3} {t.Name,-16} {v,-6} {f,-9} -> {t.Target}");
            Elements(sb, "", t.Condition);
        }
        return sb.ToString();

        static void Elements(StringBuilder sb, string label, IReadOnlyList<ElementStatus> els)
        {
            foreach (var e in els)
                sb.AppendLine($"        {(label.Length > 0 ? label + ": " : "")}{e.Text,-14} in={B(e.PowerIn)} out={B(e.PowerOut)}  " +
                              string.Join("  ", e.Operands.Select(o => $"{o.Name} = {o.Value}")));
        }
        static string B(bool? b) => b is null ? "?" : b.Value ? "1" : "0";
    }
}
