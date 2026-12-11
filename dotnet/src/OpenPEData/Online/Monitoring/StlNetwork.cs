using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.Monitoring;

/// <summary>
/// STL (AWL) network prepared for monitoring. The code point model and the evaluation are derived from
/// the TIA debug information:
/// <list type="bullet">
/// <item>a point after every store (<c>=</c>, <c>S</c>, <c>R</c>, <c>T</c>) to a non-temp operand, after an
/// arithmetic instruction (<c>+</c>, <c>-I</c> …) and after a compare (<c>&gt;I</c> …),</item>
/// <item>a conditional jump has a point before it (shared with a compare directly in front of it, and with the
/// previous point when only registers were used since then) and one on its fall-through path; the label it
/// jumps to adds a join point,</item>
/// <item>an unconditional jump over dead code to a label at the end adds nothing (the next network starts
/// at the same code point),</item>
/// <item>like LAD, the last point is the start of the next network.</item>
/// </list>
/// Like TIA's STL status (RLO and value per line), the evaluation simulates the network from the operand
/// values recorded at its start: RLO with first check, accumulators 1/2, jumps.
/// </summary>
internal sealed class StlNetwork
{
    public sealed record Line(string Op, string? OperandRef, string? JumpLabel, string? Label, string Text)
    {
        /// <summary>UId of the statement (the compiler's break points refer to it).</summary>
        public string Uid { get; init; } = "";
    }

    private static readonly HashSet<string> Stores = new() { "=", "S", "R", "T" };
    private static readonly HashSet<string> Arith = new()
        { "+", "-I", "+I", "*I", "/I", "-D", "+D", "*D", "/D", "MOD", "-R", "+R", "*R", "/R" };
    private static readonly HashSet<string> Compare = new()
        { "==I", "<>I", ">I", "<I", ">=I", "<=I", "==D", "<>D", ">D", "<D", ">=D", "<=D", "==R", "<>R", ">R", "<R", ">=R", "<=R" };
    private static readonly HashSet<string> CondJumps = new()
        { "JC", "JCN", "JCB", "JNB", "JBI", "JNBI", "JZ", "JN", "JP", "JM", "JMZ", "JPZ", "JO", "JOS", "JUO" };

    private readonly IReadOnlyDictionary<string, BlockOperand> _ops;
    private readonly Func<string, bool> _isTemp;
    private readonly Func<string, bool> _isFcParameter;

    public int Number { get; }
    public List<Line> Lines { get; } = new();

    public StlNetwork(int number, XElement network, IReadOnlyDictionary<string, BlockOperand> ops, Func<string, bool>? isTemp = null,
        Func<string, bool>? isFcParameter = null)
    {
        _isFcParameter = isFcParameter ?? (_ => false);
        Number = number;
        _ops = ops;
        _isTemp = isTemp ?? (_ => false);
        foreach (var st in network.Descendants().Where(e => e.Name.LocalName == "Statement"))
        {
            string op = (string?)st.Elements().FirstOrDefault(e => e.Name.LocalName == "Token")?.Attribute("DispName") ?? "";
            string? label = (string?)st.Elements().FirstOrDefault(e => e.Name.LocalName == "Label")
                ?.Elements().FirstOrDefault(e => e.Name.LocalName == "OpdAccess")?.Attribute("RefId");
            string? opd = (string?)st.Elements().FirstOrDefault(e => e.Name.LocalName == "OpdAccess")?.Attribute("RefId");
            string? constText = (string?)st.Elements().FirstOrDefault(e => e.Name.LocalName == "UserToken")?.Attribute("DispName");
            bool jump = op == "JU" || CondJumps.Contains(op);
            string Name(string? r) => r is not null && ops.TryGetValue(r, out var o) ? o.Constant ?? o.Name : r ?? "";
            string text = $"{(label is null ? "" : LabelName(label) + ": ")}{op} {(jump ? LabelName(opd) : opd is null ? constText ?? "" : Name(opd))}".Trim();
            Lines.Add(new Line(op, jump ? null : opd, jump ? opd : null, label, text) { Uid = (string?)st.Attribute("UId") ?? "" });
        }
    }

    private string LabelName(string? refId) => refId is not null && _ops.TryGetValue(refId, out var o) ? o.Name : "L" + refId;

    private bool Global(string? r) => r is not null && _ops.TryGetValue(r, out var o) && !o.Name.StartsWith('#');

    public int PredictedCodePoints => Walk(null);

    /// <summary>
    /// Where TIA records each operand, like LAD: an operand a
    /// line reads at the last point before the line, an operand it writes at the point after its store.
    /// <c>Index</c> counts the network's points from its start (0).
    /// </summary>
    public List<(string RefId, int Line, int Index, bool Write)> Placements()
    {
        var list = new List<(string, int, int, bool)>();
        Walk(list);
        return list;
    }

    /// <summary>
    /// Point index of the segment each line lies in (a conditional jump: the point before the jump). The compiler
    /// lists one break point per segment, on its first line that generates code.
    /// </summary>
    public List<(Line Line, int Index)> LinePoints()
    {
        var list = new List<(Line, int)>();
        Walk(null, list);
        return list;
    }

    private bool Memory(string? r) => r is not null && _ops.TryGetValue(r, out var o) && o.Constant is null && !_isTemp(r) && !_isFcParameter(r);

    private int Walk(List<(string, int, int, bool)>? placements, List<(Line, int)>? lines = null)
    {
        int n = 0;
        var condTargets = Lines.Where(l => l.JumpLabel is not null && l.Op != "JU").Select(l => l.JumpLabel).ToHashSet();
        var juTargets = Lines.Where(l => l.Op == "JU").Select(l => l.JumpLabel).ToHashSet();
        // a store to an FC parameter is a store only when the network works with memory operands
        bool readsMemory = Lines.Any(l => !Stores.Contains(l.Op) && Memory(l.OperandRef));
        bool dead = false, liveJoin = false;
        bool memSincePoint = true;   // a memory operand was loaded since the last point
        for (int i = 0; i < Lines.Count; i++)
        {
            var l = Lines[i];
            if (l.Label is not null)
            {
                // join point: target of a conditional jump, or of a JU when the code in front of the label is live
                //; a JU over dead code adds nothing
                bool join = condTargets.Contains(l.Label) || !dead && juTargets.Contains(l.Label);
                if (!dead && juTargets.Contains(l.Label)) liveJoin = true;
                dead = false;
                if (join) { n++; memSincePoint = false; }
            }
            if (dead) continue;
            string? next = i + 1 < Lines.Count ? Lines[i + 1].Op : null;
            bool operand = l.OperandRef is not null && _ops.TryGetValue(l.OperandRef, out var o) && o.Constant is null;
            if (Stores.Contains(l.Op))
            {
                lines?.Add((l, n));
                if (l.OperandRef is null || _isTemp(l.OperandRef)) continue;
                if (_isFcParameter(l.OperandRef) && !readsMemory) continue;
                n++;
                memSincePoint = false;
                if (operand) placements?.Add((l.OperandRef, i, n, true));
                continue;
            }
            if (CondJumps.Contains(l.Op))
            {
                // the point before the jump is the previous point when only registers were used since then
                //; then the fall-through point
                if (memSincePoint) n++;
                lines?.Add((l, n));
                n++;
                memSincePoint = false;
                continue;
            }
            lines?.Add((l, n));
            if (operand) placements?.Add((l.OperandRef!, i, n, false));
            if (Memory(l.OperandRef)) memSincePoint = true;
            if (Arith.Contains(l.Op)) { n++; memSincePoint = false; }
            else if (Compare.Contains(l.Op))
            {
                // no point of its own in front of a conditional jump, nor in front of "= global" (the point
                // after the compare and the store is the one after the store, where the operand is recorded)
                bool storesGlobal = next == "=" && Global(Lines[i + 1].OperandRef);
                if (next is null || !CondJumps.Contains(next) && !storesGlobal) { n++; memSincePoint = false; }
            }
            else if (l.Op == "JU") dead = true;
        }
        // Seen once: a network with a JU to a live label has two more points behind the label before the
        // next network / block end (break point on a statement the compiler adds). What they belong to is not known;
        // no operand is recorded there.
        if (liveJoin) n += 2;
        return n;
    }

    /// <summary>Operands read by the network (recorded at its start).</summary>
    public IEnumerable<string> ReadOperands() =>
        Lines.Where(l => l.OperandRef is not null && !Stores.Contains(l.Op)).Select(l => l.OperandRef!)
             .Concat(Lines.Where(l => l.Op is "S" or "R" && l.OperandRef is not null).Select(l => l.OperandRef!)).Distinct();

    /// <summary>Operands written by the network (recorded after it).</summary>
    public IEnumerable<string> WrittenOperands() =>
        Lines.Where(l => Stores.Contains(l.Op) && l.OperandRef is not null).Select(l => l.OperandRef!).Distinct();

    /// <summary>
    /// Simulate the network like TIA's STL status: per line the RLO and the value (operand or accumulator 1).
    /// Lines on a path that was not taken are reported with RLO null.
    /// </summary>
    public List<ElementStatus> Evaluate(Func<string, OperandValue?> before, Func<string, OperandValue?> after)
    {
        var res = Lines.Select(l => new ElementStatus(l.Text, l.Op, l.Text, null, null, Array.Empty<(string, string, string)>())).ToList();
        var mem = new Dictionary<string, long?>();
        // an array element may be another element than the one read later: its written value is unknown
        void Put(string r, long? v) => mem[r] = _ops.TryGetValue(r, out var po) && po.Address is null && (po.IsElement || po.HasVariableIndex) ? null : v;
        long? Val(string? r)
        {
            if (r is null) return null;
            if (mem.TryGetValue(r, out var m)) return m;
            if (!_ops.TryGetValue(r, out var o)) return null;
            if (o.Constant is { } c)
                return long.TryParse(c.Replace("_", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out long cv) ? cv
                     : c.Equals("TRUE", StringComparison.OrdinalIgnoreCase) ? 1 : c.Equals("FALSE", StringComparison.OrdinalIgnoreCase) ? 0 : null;
            var v = before(r);
            if (v is null || !v.IsValid) return null;
            return o.IsBool ? (v.AsBool == true ? 1 : 0) : v.AsSigned;
        }
        bool? rlo = null; bool first = true;       // first check: the next bit operation starts a new chain
        bool orPending = false, aborted = false;
        long? a1 = null, a2 = null;
        int pc = 0, steps = 0;
        var labelAt = Lines.Select((l, i) => (l, i)).Where(x => x.l.Label is not null).ToDictionary(x => x.l.Label!, x => x.i);
        while (pc < Lines.Count && steps++ < 1000)
        {
            var l = Lines[pc];
            string? valueText = null;
            int next = pc + 1;
            bool? b = l.OperandRef is not null && Val(l.OperandRef) is { } bv ? bv != 0 : null;
            switch (l.Op)
            {
                case "A" or "AN":
                {
                    bool? x = l.Op == "AN" ? !b : b;
                    rlo = first ? x : orPending ? Or(rlo, x) : And(rlo, x);
                    first = false; orPending = false;
                    valueText = b is null ? "?" : b.Value ? "1" : "0";
                    break;
                }
                case "O" or "ON":
                {
                    bool? x = l.Op == "ON" ? !b : b;
                    rlo = first ? x : Or(rlo, x);
                    first = false;
                    valueText = b is null ? "?" : b.Value ? "1" : "0";
                    break;
                }
                case "X" or "XN":
                {
                    bool? x = l.Op == "XN" ? !b : b;
                    rlo = first ? x : rlo is null || x is null ? null : rlo != x;
                    first = false;
                    valueText = b is null ? "?" : b.Value ? "1" : "0";
                    break;
                }
                case "=":
                    if (l.OperandRef is not null) Put(l.OperandRef, rlo is null ? null : rlo.Value ? 1 : 0);
                    first = true; valueText = rlo is null ? "?" : rlo.Value ? "1" : "0";
                    break;
                case "S" or "R":
                    // unknown RLO: the operand may or may not have been set / reset, so its value is unknown from here on
                    if (l.OperandRef is not null && rlo != false) Put(l.OperandRef, rlo == true ? (l.Op == "S" ? 1 : 0) : null);
                    first = true; valueText = Val(l.OperandRef) is { } sv ? sv.ToString(CultureInfo.InvariantCulture) : "?";
                    break;
                case "L":
                    a2 = a1; a1 = Val(l.OperandRef); valueText = a1?.ToString(CultureInfo.InvariantCulture) ?? "?";
                    break;
                case "T":
                    if (l.OperandRef is not null) Put(l.OperandRef, a1);
                    valueText = a1?.ToString(CultureInfo.InvariantCulture) ?? "?";
                    break;
                case "+":
                    a1 = a1 + Val(l.OperandRef); valueText = a1?.ToString(CultureInfo.InvariantCulture) ?? "?";
                    break;
                case "+I" or "+D": a1 = a2 + a1; valueText = a1?.ToString(CultureInfo.InvariantCulture); break;
                case "-I" or "-D": a1 = a2 - a1; valueText = a1?.ToString(CultureInfo.InvariantCulture); break;
                case "*I" or "*D": a1 = a2 * a1; valueText = a1?.ToString(CultureInfo.InvariantCulture); break;
                case "/I" or "/D": a1 = a1 is 0 or null ? null : a2 / a1; valueText = a1?.ToString(CultureInfo.InvariantCulture); break;
                case var c when Compare.Contains(c):
                {
                    string k = c[..^1];
                    rlo = a1 is null || a2 is null ? null : k switch
                    {
                        "==" => a2 == a1, "<>" => a2 != a1, ">" => a2 > a1, "<" => a2 < a1, ">=" => a2 >= a1, "<=" => a2 <= a1, _ => null,
                    };
                    first = false;
                    break;
                }
                case "JU":
                    if (l.JumpLabel is not null && labelAt.TryGetValue(l.JumpLabel, out int ju)) next = ju;
                    break;
                case "JC" or "JCN":
                {
                    bool take = l.Op == "JC" ? rlo == true : rlo == false;
                    first = true;
                    if (rlo is null) { res[pc] = res[pc] with { PowerOut = null }; pc = Lines.Count; aborted = true; continue; }
                    if (take && l.JumpLabel is not null && labelAt.TryGetValue(l.JumpLabel, out int jt)) next = jt;
                    break;
                }
            }
            res[pc] = res[pc] with
            {
                PowerOut = rlo,
                Operands = valueText is null ? Array.Empty<(string, string, string)>()
                    : new[] { ("", Arith.Contains(l.Op) || l.OperandRef is null || !_ops.TryGetValue(l.OperandRef, out var on)
                                   ? "ACCU1" : on.Constant ?? on.Name, valueText) },
            };
            pc = next;
        }
        Written = mem;
        Complete = !aborted && pc >= Lines.Count;
        return res;
    }

    /// <summary>After <see cref="Evaluate"/>: the values the simulated path wrote (null = unknown). Operands written
    /// only on a path that was not taken are absent.</summary>
    public IReadOnlyDictionary<string, long?> Written { get; private set; } = new Dictionary<string, long?>();

    /// <summary>After <see cref="Evaluate"/>: the whole path was simulated (no jump on an unknown RLO, no step limit).</summary>
    public bool Complete { get; private set; }

    private static bool? Or(bool? a, bool? b) => a == true || b == true ? true : a is null || b is null ? null : false;
    private static bool? And(bool? a, bool? b) => a == false || b == false ? false : a is null || b is null ? null : true;
}
