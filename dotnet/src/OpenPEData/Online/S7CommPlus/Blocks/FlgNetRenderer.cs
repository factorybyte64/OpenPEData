using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// Renders a graphic network (LAD/FBD, <c>FlgNet</c>: Parts + Wires, the same model as the Openness
/// export) as equivalent SCL statements. Power flow is followed through the wires: contacts and
/// logic boxes become Boolean expressions, coils and boxes become statements
/// (<c>q := a AND NOT b;</c>, <c>IF cond THEN q := TRUE; END_IF;</c>, <c>#delay.TON(IN := …, PT := T#2S);</c>).
/// Operand names come from IntRefData (attribute 2583), keyed by the parts' RefId.
/// </summary>
internal sealed class FlgNetRenderer
{
    private readonly XNamespace _ns;
    private readonly Dictionary<string, XElement> _parts = new();          // UId -> part element
    private readonly List<XElement> _partOrder = new();
    private readonly List<List<XElement>> _wires = new();                   // endpoints per wire
    private readonly Dictionary<string, string> _refNames;                   // RefId -> name
    private readonly Dictionary<string, Dictionary<string, string>> _paramSections; // RefId -> pin -> section
    private readonly Dictionary<(string uid, string pin), Expr> _memo = new();
    private readonly HashSet<(string, string)> _busy = new();

    private sealed record Expr(string Text, int Prec)   // Prec: 1 OR/XOR, 2 AND, 3 atom/NOT/compare
    {
        public static readonly Expr True = new("TRUE", 3);
        public static readonly Expr Open = new("", 3);
        public bool IsTrue => Text == "TRUE";
        public bool IsOpen => Text.Length == 0;
    }

    private FlgNetRenderer(XElement flg, Dictionary<string, string> refNames,
        Dictionary<string, Dictionary<string, string>> paramSections)
    {
        _ns = flg.Name.Namespace;
        _refNames = refNames;
        _paramSections = paramSections;
        foreach (var p in flg.Element(_ns + "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
            if ((string?)p.Attribute("UId") is { } uid)
            {
                _parts[uid] = p;
                _partOrder.Add(p);
            }
        foreach (var w in flg.Element(_ns + "Wires")?.Elements(_ns + "Wire") ?? Enumerable.Empty<XElement>())
            _wires.Add(w.Elements().ToList());
    }

    public static IEnumerable<string> Render(XElement flg, Dictionary<string, string> refNames,
        Dictionary<string, Dictionary<string, string>> paramSections)
        => new FlgNetRenderer(flg, refNames, paramSections).Statements();

    /// <summary>
    /// Condition of a GRAPH network (transition, interlock, supervision): the expression feeding the
    /// TrCoil / IlCoil / SvCoil; null when the network has no such coil.
    /// </summary>
    public static string? Condition(XElement flg, Dictionary<string, string> refNames,
        Dictionary<string, Dictionary<string, string>> paramSections)
    {
        var r = new FlgNetRenderer(flg, refNames, paramSections);
        var coil = r._partOrder.FirstOrDefault(p => r.Gate(p) is "TrCoil" or "IlCoil" or "SvCoil");
        if (coil is null) return null;
        var e = r.In((string?)coil.Attribute("UId") ?? "", "in");
        return e.IsOpen ? "TRUE" : e.Text;
    }

    /// <summary>Call parameter directions from IntRefData (BlockInterfaceInfo/Parameter Section), keyed by Ident RefId.</summary>
    public static Dictionary<string, Dictionary<string, string>> ParseParamSections(XElement? intRefRoot)
    {
        var d = new Dictionary<string, Dictionary<string, string>>();
        if (intRefRoot is null) return d;
        foreach (var id in intRefRoot.Elements().Where(e => e.Name.LocalName == "Ident"))
        {
            var ps = id.Descendants().Where(e => e.Name.LocalName == "Parameter").ToList();
            if (ps.Count == 0 || (string?)id.Attribute("RefId") is not { } r) continue;
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in ps)
                if ((string?)p.Attribute("Name") is { } n) m[n] = (string?)p.Attribute("Section") ?? "Input";
            d[r] = m;
        }
        return d;
    }

    // ------------------------------------------------------------------ helpers

    private string Gate(XElement p) => p.Name.LocalName switch
    {
        "Part" => (string?)p.Attribute("Gate") ?? "?",
        var other => other,      // CRef (block call), LRef (library instruction with instance), ORef …
    };

    private bool IsNegated(XElement p, string pin) =>
        p.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == pin);

    private string RefName(string? refId) =>
        refId is not null && _refNames.TryGetValue(refId, out var n) ? n : refId is null ? "" : $"<Ref {refId}>";

    /// <summary>Is pin an output of the part (drives the wire)?</summary>
    private bool IsOutputPin(XElement part, string pin)
    {
        string g = Gate(part);
        if (g is "CRef" && (string?)part.Attribute("RefId") is { } r && _paramSections.TryGetValue(r, out var secs) &&
            secs.TryGetValue(pin, out var sec))
            return sec is "Output" or "Return";
        if (pin is "out" or "eno" or "ENO" or "Ret_Val" or "RET_VAL" or "Q" or "QU" or "QD" or "ET" or "CV")
            return true;
        if (pin.StartsWith("out", StringComparison.Ordinal) && pin.Length > 3 && char.IsDigit(pin[3])) return true;
        return pin is "DONE" or "BUSY" or "ERROR" or "STATUS";
    }

    private static string ConKind(XElement c) => c.Name.LocalName;

    /// <summary>The endpoint driving a wire: power rail, an output pin, or (else) an operand.</summary>
    private XElement? SourceOf(List<XElement> wire)
    {
        var rail = wire.FirstOrDefault(c => ConKind(c) == "Powerrail");
        if (rail is not null) return rail;
        foreach (var c in wire)
            if (ConKind(c) == "PCon" && _parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var p) &&
                IsOutputPin(p, (string?)c.Attribute("PinName") ?? ""))
                return c;
        return wire.FirstOrDefault(c => ConKind(c) is "OCon" or "IdentCon" or "NameCon");
    }

    private IEnumerable<(List<XElement> wire, XElement con)> WiresAt(string uid, string pin) =>
        from w in _wires
        from c in w
        where ConKind(c) == "PCon" && (string?)c.Attribute("UId") == uid && (string?)c.Attribute("PinName") == pin
        select (w, c);

    private IEnumerable<string> PinsOf(string uid) =>
        _wires.SelectMany(w => w).Where(c => ConKind(c) == "PCon" && (string?)c.Attribute("UId") == uid)
              .Select(c => (string?)c.Attribute("PinName") ?? "").Distinct();

    /// <summary>Operand name of an OCon/IdentCon endpoint (empty = not connected).</summary>
    private string OperandOf(XElement con)
    {
        string uid = (string?)con.Attribute("UId") ?? "";
        if (!_parts.TryGetValue(uid, out var oref)) return "";
        return RefName((string?)oref.Attribute("RefId"));
    }

    /// <summary>Value at an input pin.</summary>
    private Expr In(string uid, string pin)
    {
        var at = WiresAt(uid, pin).FirstOrDefault();
        if (at.wire is null) return Expr.Open;
        var src = SourceOf(at.wire);
        Expr e = src is null || src == at.con ? Expr.Open : ConKind(src) switch
        {
            "Powerrail" => Expr.True,
            "PCon" => Out((string?)src.Attribute("UId") ?? "", (string?)src.Attribute("PinName") ?? ""),
            _ => Atom(OperandOf(src)),
        };
        if (_parts.TryGetValue(uid, out var part) && IsNegated(part, pin) && !e.IsOpen) e = Not(e);
        return e;
    }

    /// <summary>Operand written by an output pin (first OCon on its wire), or null.</summary>
    private string? TargetOf(string uid, string pin)
    {
        foreach (var (w, _) in WiresAt(uid, pin))
            foreach (var c in w)
                if (ConKind(c) is "OCon" or "IdentCon" && OperandOf(c) is { Length: > 0 } op) return op;
        return null;
    }

    private static Expr Atom(string s) => s.Length == 0 ? Expr.Open : new Expr(s, 3);
    private static string Wrap(Expr e, int prec) => e.Prec < prec ? "(" + e.Text + ")" : e.Text;
    private static Expr Not(Expr e) => new("NOT " + Wrap(e, 3), 3);
    private static Expr And(Expr a, Expr b)
    {
        if (a.IsTrue || a.IsOpen) return b;
        if (b.IsTrue || b.IsOpen) return a;
        return new Expr(Wrap(a, 2) + " AND " + Wrap(b, 2), 2);
    }
    private static Expr Join(string op, int prec, IEnumerable<Expr> xs)
    {
        var l = xs.Where(x => !x.IsOpen).ToList();
        if (l.Count == 0) return Expr.Open;
        if (l.Count == 1) return l[0];
        int inner = op == "OR" ? 1 : 2;   // operands of OR need no parentheses for AND terms
        return new Expr(string.Join($" {op} ", l.Select(x => Wrap(x, op == "XOR" ? 2 : inner))), prec);
    }

    private IEnumerable<string> NumberedInputs(string uid) =>
        PinsOf(uid).Where(p => p.StartsWith("in", StringComparison.Ordinal) && p.Length > 2 && char.IsDigit(p[2]))
                   .OrderBy(p => int.Parse(p[2..]));

    private static readonly Dictionary<string, string> Compare = new()
    {
        ["Eq"] = "=", ["Ne"] = "<>", ["Gt"] = ">", ["Ge"] = ">=", ["Lt"] = "<", ["Le"] = "<=",
    };

    private static readonly Dictionary<string, string> Arith = new()
    {
        ["Add"] = "+", ["Sub"] = "-", ["Mul"] = "*", ["Div"] = "/", ["Mod"] = "MOD",
        ["And"] = "AND", ["Or"] = "OR", ["Xor"] = "XOR",
    };

    /// <summary>Value at an output pin.</summary>
    private Expr Out(string uid, string pin)
    {
        if (!_parts.TryGetValue(uid, out var p)) return Expr.Open;
        if (_memo.TryGetValue((uid, pin), out var m)) return m;
        if (!_busy.Add((uid, pin))) return Atom($"/*feedback loop {uid}.{pin}*/");
        string g = Gate(p);
        Expr flow = In(uid, PinsOf(uid).Contains("pre") ? "pre" : "in");
        Expr r = g switch
        {
            "Contact" => And(flow, Lit(p, "operand")),
            "PContact" => And(flow, Atom($"P_TRIG({Operand(uid, "operand")}, {Operand(uid, "bit")})")),
            "NContact" => And(flow, Atom($"N_TRIG({Operand(uid, "operand")}, {Operand(uid, "bit")})")),
            "PBox" => Atom($"P_TRIG({Operand(uid, "in")}, {Operand(uid, "bit")})"),
            "NBox" => Atom($"N_TRIG({Operand(uid, "in")}, {Operand(uid, "bit")})"),
            "Coil" or "SCoil" or "RCoil" or "SetCoil" or "ResetCoil" => flow,
            "NotContact" or "Not" => Not(flow),
            "O" => Join("OR", 1, NumberedInputs(uid).Select(i => In(uid, i))),
            "A" => Join("AND", 2, NumberedInputs(uid).Select(i => In(uid, i))),
            "X" => Join("XOR", 1, NumberedInputs(uid).Select(i => In(uid, i))),
            _ when Compare.TryGetValue(g, out var op) =>
                And(PinsOf(uid).Contains("pre") ? flow : Expr.True,
                    new Expr($"{Wrap(In(uid, "in1"), 3)} {op} {Wrap(In(uid, "in2"), 3)}", 3)),
            _ when pin is "eno" or "ENO" => EnoSwitch.FollowsEn(p) ? In(uid, "en") : And(In(uid, "en"), Atom(EnoName(uid))),
            _ => Atom(OutRef(p) + "." + pin),
        };
        if (IsNegated(p, pin)) r = Not(r);
        _busy.Remove((uid, pin));
        _memo[(uid, pin)] = r;
        return r;
    }

    /// <summary>Name for the ENO of a box that sets it itself; the call shows it as <c>ENO => eno_30</c>.</summary>
    private static string EnoName(string uid) => "eno_" + uid;

    /// <summary>The ENO of the box drives other logic.</summary>
    private bool EnoRead(string uid, string pin) =>
        WiresAt(uid, pin).Any(x => x.wire.Any(c => c != x.con && ConKind(c) == "PCon"));

    private string Operand(string uid, string pin)
    {
        var e = In(uid, pin);
        return e.IsOpen ? "?" : e.Text;
    }

    private Expr Lit(XElement p, string pin)
    {
        string uid = (string?)p.Attribute("UId") ?? "";
        var e = In(uid, pin);   // negation of the operand pin is applied in In()
        return e;
    }

    /// <summary>Name of a box for calls and output references.</summary>
    private string BoxRef(XElement p)
    {
        string g = Gate(p);
        var inst = p.Element(_ns + "Instance");
        string? instName = inst is null ? null : RefName((string?)inst.Attribute("RefId"));
        if (g == "CRef")
        {
            string block = RefName((string?)p.Element(_ns + "CodeBlock")?.Attribute("RefId"));
            return instName is { Length: > 0 } ? Q(instName) : Q(block);
        }
        if (g == "LRef")
        {
            string instr = RefName((string?)p.Attribute("RefId"));
            return instName is { Length: > 0 } ? $"{instName}.{instr}" : instr;
        }
        return g switch
        {
            "Move" => "MOVE",
            "Normalize" => "NORM_X",
            "Scale" => "SCALE_X",
            _ => g.ToUpperInvariant(),
        };
    }

    /// <summary>Prefix for reading a box output from elsewhere: the instance (#delay, "FB_DB") if any.</summary>
    private string OutRef(XElement p)
    {
        var inst = p.Element(_ns + "Instance");
        if (inst is not null && RefName((string?)inst.Attribute("RefId")) is { Length: > 0 } n) return Q(n);
        return BoxRef(p) + "_" + (string?)p.Attribute("UId");
    }

    private static string Q(string name) => name.StartsWith('"') || name.StartsWith('#') ? name : "\"" + name + "\"";

    private string Templates(XElement p)
    {
        var t = p.Elements(_ns + "TemplateValue").Where(x => (string?)x.Attribute("Type") == "Type")
                 .Select(x => x.Value).ToList();
        return t.Count > 0 ? "_" + string.Join("_", t) : "";
    }

    // ------------------------------------------------------------------ statements

    /// <summary>The parts in stored order, except that a box comes before the parts that read one of its outputs.</summary>
    private List<XElement> InFlowOrder()
    {
        var order = new List<XElement>();
        var seen = new HashSet<string>();
        void Visit(XElement part)
        {
            string uid = (string?)part.Attribute("UId") ?? "";
            if (!seen.Add(uid)) return;
            foreach (var pin in PinsOf(uid).Where(pin => !IsOutputPin(part, pin)).ToList())
                foreach (var (wire, _) in WiresAt(uid, pin))
                    if (SourceOf(wire) is { } src && ConKind(src) == "PCon" && _parts.TryGetValue((string?)src.Attribute("UId") ?? "", out var from))
                        Visit(from);
            order.Add(part);
        }
        foreach (var p in _partOrder) Visit(p);
        return order;
    }

    private IEnumerable<string> Statements()
    {
        bool any = false;
        foreach (var p in InFlowOrder())
        {
            string g = Gate(p);
            string uid = (string?)p.Attribute("UId") ?? "";
            if (g is "ORef" or "IRef" or "Access" or "NameCon") continue;
            if (g is "Contact" or "PContact" or "NContact" or "PBox" or "NBox" or "O" or "A" or "X" or "NotContact" or "Not" || Compare.ContainsKey(g))
            {
                // pure expression parts: only emitted where they are consumed, except a dangling result
                continue;
            }
            any = true;
            if (g is "Coil" or "SCoil" or "RCoil" or "SetCoil" or "ResetCoil")
            {
                string op = Operand(uid, "operand");
                Expr c = In(uid, "in");
                if (c.IsOpen) c = Expr.True;
                switch (g)
                {
                    case "Coil":
                        yield return $"{op} := {c.Text};";
                        break;
                    default:
                        string val = g is "SCoil" or "SetCoil" ? "TRUE" : "FALSE";
                        yield return c.IsTrue ? $"{op} := {val};" : $"IF {c.Text} THEN {op} := {val}; END_IF;";
                        break;
                }
                continue;
            }

            // Box (instruction, block call, library instruction): parameters from the wired pins.
            Expr en = PinsOf(uid).Contains("en") ? In(uid, "en") : Expr.True;
            var args = new List<string>();
            var open = new List<string>();
            var enoArgs = new List<string>();
            string? fnTarget = null;     // instruction boxes: 'out' becomes the function value
            bool isInstruction = g is not ("CRef" or "LRef");
            foreach (var pin in PinsOf(uid))
            {
                if (pin is "en") continue;
                if (pin is "eno" or "ENO")
                {
                    if (TargetOf(uid, pin) is { } enoTarget) enoArgs.Add($"ENO => {enoTarget}");
                    if (!EnoSwitch.FollowsEn(p) && EnoRead(uid, pin)) enoArgs.Add($"ENO => {EnoName(uid)}");
                    continue;
                }
                if (IsOutputPin(p, pin))
                {
                    if (TargetOf(uid, pin) is not { } t) continue;
                    if (fnTarget is null && ((isInstruction && pin is "out" or "out1") || pin is "Ret_Val" or "RET_VAL"))
                        fnTarget = t;
                    else args.Add($"{pin} => {t}");
                }
                else
                {
                    var v = In(uid, pin);
                    if (v.IsOpen) open.Add(pin);
                    else args.Add($"{pin} := {v.Text}");
                }
            }
            string name = BoxRef(p);
            string stmt;
            if (g is "Move" && enoArgs.Count == 0 && fnTarget is not null && args.Count == 1 && args[0].StartsWith("in :=", StringComparison.Ordinal))
                stmt = $"{fnTarget} := {args[0][5..].Trim()};";                       // MOVE: plain assignment
            else if (enoArgs.Count == 0 && fnTarget is not null && Arith.TryGetValue(g, out var aop) && open.Count == 0 &&
                     args.All(a => a.StartsWith("in", StringComparison.Ordinal) && a.Contains(":=")))
                stmt = $"{fnTarget} := {string.Join($" {aop} ", args.Select(a => a[(a.IndexOf(":=", StringComparison.Ordinal) + 2)..].Trim()))};";
            else if (fnTarget is not null)
                stmt = $"{fnTarget} := {name}({string.Join(", ", args.Concat(enoArgs))});";          // e.g. #y := NORM_X(...)
            else
                stmt = $"{name}({string.Join(", ", args.Concat(enoArgs))});";
            string types = isInstruction && g is not "Move" ? Templates(p) : "";
            string note = (types.Length > 0 ? $"   // types: {types.TrimStart('_').Replace('_', ',')}" : "") +
                          (open.Count > 0 ? $"{(types.Length > 0 ? ";" : "   //")} not connected: {string.Join(", ", open)}" : "");
            yield return (en.IsTrue || en.IsOpen ? stmt : $"IF {en.Text} THEN {stmt} END_IF;") + note;
        }
        if (!any) yield return "// empty network";
    }
}
