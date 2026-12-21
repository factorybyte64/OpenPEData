using System.Globalization;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Step7;

/// <summary>How the logic of a network is drawn.</summary>
public enum Step7DiagramKind
{
    /// <summary>Ladder logic: contacts in series and parallel on a power rail, coils at the end.</summary>
    Ladder,
    /// <summary>Function block diagram: boxes with inputs on the left and the output on the right.</summary>
    FunctionBlock,
}

/// <summary>Draws the logic of a network (Step7Network.Rungs) as a ladder diagram or a function block diagram.</summary>
public static partial class Step7Diagram
{
    private const double FontSize = 12;
    private const double CharWidth = 6.6;
    private const double Pitch = 22;
    private static readonly SceneFont Font = new("Consolas, Cascadia Mono, DejaVu Sans Mono, monospace", FontSize);
    private static readonly Stroke Pen = new(new SolidPaint(new ArgbColor(255, 0x20, 0x20, 0x20)), 1.2) { Cap = LineCap.Square };

    /// <summary>Drawn like <see cref="Pen"/>: a line at the left end of a ladder element, which carries the power that reaches
    /// the element, not the power behind it.</summary>
    private static readonly Stroke InPen = new(new SolidPaint(new ArgbColor(255, 0x20, 0x20, 0x20)), 1.2) { Cap = LineCap.Square };
    private static readonly Paint Ink = new SolidPaint(new ArgbColor(255, 0x20, 0x20, 0x20));
    private static readonly Paint Face = new SolidPaint(new ArgbColor(255, 0xF4, 0xF6, 0xF9));

    /// <summary>The drawing of the network with its program status, as the LAD and FBD editors show it: lines that
    /// carry a signal solid green, the others dashed blue; elements without status (not executed) stay plain.</summary>
    /// <param name="statusWords">The status word after the statement at each MC7 address of the block, from the program
    /// status (S7CommBlockStatus).</param>
    public static SceneDrawing? Draw(Step7Network network, Step7DiagramKind kind, IReadOnlyDictionary<int, int> statusWords)
    {
        ArgumentNullException.ThrowIfNull(statusWords);
        _status = new Status(statusWords);
        try
        {
            return Draw(network, kind);
        }
        finally
        {
            _status = null;
        }
    }

    /// <summary>The drawing of the network; null when the network has no logic to draw (Rungs is empty).</summary>
    public static SceneDrawing? Draw(Step7Network network, Step7DiagramKind kind)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (network.Rungs.Count == 0)
            return null;
        const double margin = 10;
        var nodes = new List<SceneNode>();
        double y = margin, width = 0;
        foreach (var rung in network.Rungs)
        {
            var part = kind == Step7DiagramKind.Ladder ? LadderRung(rung) : BlockRung(rung);
            part.Draw(nodes, margin, y + part.Above);
            if (kind == Step7DiagramKind.Ladder)
                nodes.Add(Line(margin, y, margin, y + part.Above + part.Below));
            y += part.Above + part.Below + 8;
            width = Math.Max(width, part.Width);
        }
        return new SceneDrawing(Math.Ceiling(width + 2 * margin), Math.Ceiling(y - 8 + margin), new SceneGroup { Children = nodes });
    }

    /// <summary>A part of the drawing: its width, its extent above and below its line (the line its signal leaves on),
    /// how it is drawn with its left end of the line at a point, and how far above the line its first input lies.</summary>
    private sealed record Part(double Width, double Above, double Below, Action<List<SceneNode>, double, double> Draw, double Entry = 0);

    private sealed record Row(string Name, Part? Child, string Text, bool Negated, bool? On = null);

    // ---------- program status ----------

    [ThreadStatic]
    private static Status? _status;
    private static readonly Stroke OnPen = new(new SolidPaint(new ArgbColor(255, 0x00, 0x99, 0x33)), 2.2) { Cap = LineCap.Square };
    private static readonly Stroke OffPen = new(new SolidPaint(new ArgbColor(255, 0x1F, 0x5F, 0xD0)), 1.2) { Dashes = [4, 3] };

    /// <summary>The program status of a block: the state of each element from the status words after its statements.</summary>
    private sealed class Status(IReadOnlyDictionary<int, int> words)
    {
        private readonly Dictionary<Step7LogicElement, bool?> _values = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Step7LogicElement, bool?> _flow = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Step7LogicElement, bool?> _power = new(ReferenceEqualityComparer.Instance);

        private bool? Bit(int address, int mask) => address >= 0 && words.TryGetValue(address, out var w) ? (w & mask) != 0 : null;

        /// <summary>Whether a statement of the rung has a status word: the rung ran in the cycle shown.</summary>
        public bool Ran(Step7Rung rung)
        {
            bool Known(Step7LogicElement? e) => e is not null
                && (words.ContainsKey(e.Address) || e.Inputs.Any(p => Known(p.Element)));
            return Known(rung.Logic) || rung.Coils.Any(c => words.ContainsKey(c.Address) || Known(c.Condition));
        }

        /// <summary>The result of logic operation after a statement.</summary>
        public bool? Rlo(int address) => Bit(address, 0x02);

        /// <summary>The signal state of the operand read by a statement (status bit STA).</summary>
        public bool? Signal(int address) => Bit(address, 0x04);

        private static bool? Not(bool? v) => v is { } b ? !b : null;

        private static bool? All(IEnumerable<bool?> values)
        {
            bool unknown = false;
            foreach (var v in values)
            {
                if (v == false) return false;
                unknown |= v is null;
            }
            return unknown ? null : true;
        }

        private static bool? Any(IEnumerable<bool?> values)
        {
            bool unknown = false;
            foreach (var v in values)
            {
                if (v == true) return true;
                unknown |= v is null;
            }
            return unknown ? null : false;
        }

        /// <summary>The result of an element on its own: a contact closed, a combination true, the output of a box.</summary>
        public bool? Value(Step7LogicElement e)
        {
            if (_values.TryGetValue(e, out var known)) return known;
            var inputs = e.Inputs.Where(p => p.Element is not null).Select(p => Value(p.Element!)).ToList();
            bool? v = e.Kind switch
            {
                Step7LogicKind.Operand => Signal(e.Address) is { } s ? s != e.IsNegated : null,
                Step7LogicKind.And => All(inputs),
                Step7LogicKind.Or => Any(inputs),
                Step7LogicKind.ExclusiveOr => inputs is [{ } a, { } b] ? a != b : null,
                _ => Rlo(e.Address),
            };
            if (e.Kind != Step7LogicKind.Operand && e.IsNegated) v = Not(v);
            return _values[e] = v;
        }

        /// <summary>The power behind an element of a ladder rung that gets the power given at its left end.</summary>
        public bool? Flow(Step7LogicElement e, bool? power)
        {
            _power[e] = power;
            bool? output;
            switch (e.Kind)
            {
                case Step7LogicKind.And:
                    var through = power;
                    foreach (var p in e.Inputs)
                        if (p.Element is { } inner) through = Flow(inner, through);
                    output = e.IsNegated ? Not(through) : through;
                    break;
                case Step7LogicKind.Or:
                    output = Any([.. e.Inputs.Where(p => p.Element is not null).Select(p => Flow(p.Element!, power))]);
                    if (e.IsNegated) output = Not(output);
                    break;
                case Step7LogicKind.Box:
                    foreach (var p in e.Inputs)
                        if (p.Element is { } inner) Flow(inner, power);
                    output = Value(e);
                    break;
                default:
                    output = All([power, Value(e)]);
                    break;
            }
            return _flow[e] = output;
        }

        /// <summary>The power behind an element of a ladder rung, or its result where no power was worked out.</summary>
        public bool? FlowOf(Step7LogicElement e) => _flow.TryGetValue(e, out var f) ? f : Value(e);

        /// <summary>The power that reaches an element of a ladder rung, or its result where no power was worked out.</summary>
        public bool? PowerOf(Step7LogicElement e) => _power.TryGetValue(e, out var p) ? p : FlowOf(e);
    }

    /// <summary>The part drawn in the colour of its status: its lines that are not drawn in a status colour yet.</summary>
    private static Part Painted(Part part, bool? on) => Painted(part, on, on);

    /// <summary>The part drawn in the colour of its status: the lines at its left end in the colour of the power that reaches
    /// it, the others in the colour of its result.</summary>
    private static Part Painted(Part part, bool? power, bool? on) => _status is null || (power is null && on is null) ? part : part with
    {
        Draw = (nodes, x, y) =>
        {
            int first = nodes.Count;
            part.Draw(nodes, x, y);
            for (int i = first; i < nodes.Count; i++)
                if (nodes[i] is ScenePath { Fill: null } path)
                {
                    var state = ReferenceEquals(path.Stroke, Pen) ? on : ReferenceEquals(path.Stroke, InPen) ? power : null;
                    if (state is { } s)
                        nodes[i] = path with { Stroke = s ? OnPen : OffPen };
                }
        },
    };

    /// <summary>A line in the colour of a status; plain without status.</summary>
    private static ScenePath Line(double x1, double y1, double x2, double y2, bool? on) => on is { } state && _status is not null
        ? Line(x1, y1, x2, y2) with { Stroke = state ? OnPen : OffPen }
        : Line(x1, y1, x2, y2);

    // ---------- ladder ----------

    private static Part LadderRung(Step7Rung rung)
    {
        bool? power = null;
        if (_status is { } status)
        {
            // the rail carries power only where the rung ran in the cycle shown
            bool? rail = status.Ran(rung) ? true : null;
            power = rung.Logic is null ? rail : status.Flow(rung.Logic, rail);
            foreach (var coil in rung.Coils)
                if (coil.Condition is { } condition) status.Flow(condition, power);
        }
        var parts = new List<Part> { rung.Logic is null ? Painted(Wire(24), power) : Ladder(rung.Logic) };
        if (rung.Coils.Count > 0)
            parts.Add(Painted(Parallel([.. Groups(rung.Coils).Select(g =>
            {
                if (g[0] is { Kind: "", Condition: { } box })
                    return Ladder(box);
                var reach = g[0].Condition is { } before ? _status?.FlowOf(before) : power;
                var coils = Painted(Parallel([.. g.Select(c => Painted(Symbol(c.Operand, c.Kind == "=" ? "" : c.Kind, round: true), _status?.Rlo(c.Address)))]), reach);
                return g[0].Condition is { } condition ? Series([Ladder(condition), coils]) : coils;
            })]), power));
        return Series(parts);
    }

    /// <summary>Coils that follow each other with the same condition.</summary>
    private static List<List<Step7Coil>> Groups(IReadOnlyList<Step7Coil> coils)
    {
        var groups = new List<List<Step7Coil>>();
        foreach (var coil in coils)
        {
            if (groups.Count > 0 && ReferenceEquals(groups[^1][0].Condition, coil.Condition))
                groups[^1].Add(coil);
            else
                groups.Add([coil]);
        }
        return groups;
    }

    private static Part Ladder(Step7LogicElement e)
    {
        if (e is { Kind: Step7LogicKind.Box, Name: "P" or "N" or "#" })
            return Series([Ladder(e.Inputs[0].Element!), Symbol(e.Operand, e.Name, round: true)]);
        var part = e.Kind switch
        {
            Step7LogicKind.Operand => Symbol(e.Operand, e.IsNegated ? "/" : "", round: false),
            Step7LogicKind.And => Series([.. e.Inputs.Select(p => Ladder(p.Element!))]),
            Step7LogicKind.Or => Branches([.. Alternatives(e)]),
            _ => Block(e, ladder: true),
        };
        return Painted(e.IsNegated && e.Kind != Step7LogicKind.Operand ? Series([part, Symbol("", "NOT", round: false)]) : part,
            _status?.PowerOf(e), _status?.FlowOf(e));
    }

    /// <summary>Parallel branches; with program status each branch is drawn up to the right line in the colour of its own
    /// result.</summary>
    private static Part Branches(IReadOnlyList<Step7LogicElement> alternatives)
    {
        var parts = alternatives.Select(Ladder).ToList();
        if (_status is null)
            return Parallel(parts);
        var width = parts.Max(p => p.Width);
        return Parallel([.. parts.Select((p, i) => p.Width < width
            ? Painted(Series([p, Wire(width - p.Width)]), _status.FlowOf(alternatives[i]))
            : p)]);
    }

    /// <summary>The branches of parallel branches: branches of a branch stand beside the others.</summary>
    private static IEnumerable<Step7LogicElement> Alternatives(Step7LogicElement e) =>
        e.Inputs.SelectMany(p => p.Element is { Kind: Step7LogicKind.Or, IsNegated: false } inner ? Alternatives(inner) : [p.Element!]);

    private static Part Wire(double width) => new(width, 11, 11, (nodes, x, y) => nodes.Add(Line(x, y, x + width, y)));

    /// <summary>A contact (two bars) or a coil (two arcs) with its operand above and a mark in it.</summary>
    private static Part Symbol(string operand, string mark, bool round)
    {
        var inner = Math.Max(14, TextWidth(mark) + 6);
        var width = Math.Max(60, Math.Max(TextWidth(operand) + 12, inner + 24));
        return new Part(width, 28, 12, (nodes, x, y) =>
        {
            double left = x + (width - inner) / 2, right = left + inner;
            nodes.Add(Line(x, y, left, y) with { Stroke = InPen });
            nodes.Add(Line(right, y, x + width, y));
            if (round)
            {
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {left + 4} {y - 9} Q {left - 3} {y} {left + 4} {y + 9}")) { Stroke = Pen });
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {right - 4} {y - 9} Q {right + 3} {y} {right - 4} {y + 9}")) { Stroke = Pen });
            }
            else
            {
                nodes.Add(Line(left, y - 9, left, y + 9));
                nodes.Add(Line(right, y - 9, right, y + 9));
            }
            if (mark == "/")
                nodes.Add(Line(left + 3, y + 8, right - 3, y - 8));
            else if (mark.Length > 0)
                nodes.Add(Label(mark, (left + right) / 2, y + 4, TextAnchor.Middle));
            if (operand.Length > 0)
                nodes.Add(Label(operand, x + width / 2, y - 15, TextAnchor.Middle));
        });
    }

    private static Part Series(IReadOnlyList<Part> parts) =>
        parts.Count == 1 ? parts[0] : new Part(parts.Sum(p => p.Width), parts.Max(p => p.Above), parts.Max(p => p.Below), (nodes, x, y) =>
        {
            foreach (var p in parts)
            {
                p.Draw(nodes, x, y);
                x += p.Width;
            }
        });

    private static Part Parallel(IReadOnlyList<Part> parts)
    {
        if (parts.Count == 1)
            return parts[0];
        const double pad = 8;
        var width = parts.Max(p => p.Width) + 2 * pad;
        var below = parts[0].Below + parts.Skip(1).Sum(p => p.Above + p.Below);
        return new Part(width, parts[0].Above, below, (nodes, x, y) =>
        {
            nodes.Add(Line(x, y, x + pad, y) with { Stroke = InPen });
            nodes.Add(Line(x + width - pad, y, x + width, y));
            double line = y, last = y;
            for (var i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                    line += parts[i - 1].Below + parts[i].Above;
                parts[i].Draw(nodes, x + pad, line);
                nodes.Add(Line(x + pad + parts[i].Width, line, x + width - pad, line));
                last = line;
            }
            nodes.Add(Line(x + pad, y, x + pad, last) with { Stroke = InPen });
            nodes.Add(Line(x + width - pad, y, x + width - pad, last));
        });
    }

    // ---------- function block diagram ----------

    /// <summary>An AND of one input that is inverted stands for the inverted input.</summary>
    private static Step7LogicElement Plain(Step7LogicElement e) =>
        e is { Kind: Step7LogicKind.And, Inputs.Count: 1 } && e.Inputs[0].Element is { } only
            ? Plain(new Step7LogicElement
            {
                Kind = only.Kind, Name = only.Name, Operand = only.Operand, IsNegated = only.IsNegated != e.IsNegated, Inputs = only.Inputs, Outputs = only.Outputs,
                Address = only.Address,
            })
            : e;

    /// <summary>Stands for the line the branches of a rung hang at.</summary>
    private static readonly Step7LogicElement Tap = new() { Kind = Step7LogicKind.Operand };

    private static Part BlockRung(Step7Rung rung)
    {
        // branches: the logic of the rung is drawn once, each branch hangs at the line behind it
        if (rung.Coils.Any(c => c.Condition is not null))
        {
            var chains = Groups(rung.Coils).Select(g => BlockRung(new Step7Rung
            {
                Logic = g[0].Condition is { } condition ? rung.Logic is null ? condition : Fed(condition, Tap) : rung.Logic is null ? null : Tap,
                Coils = [.. g.Where(c => c.Kind.Length > 0).Select(c => new Step7Coil { Kind = c.Kind, Operand = c.Operand })],
            })).ToList();
            // each chain hangs at its first input; the first one at the line the logic of the rung ends on
            var lines = new double[chains.Count];
            var bottom = chains[0].Below - chains[0].Entry;
            for (var i = 1; i < chains.Count; i++)
            {
                lines[i] = bottom + 6 + chains[i].Above + chains[i].Entry;
                bottom = lines[i] + chains[i].Below - chains[i].Entry;
            }
            void Chains(List<SceneNode> nodes, double x, double y)
            {
                for (var i = 0; i < chains.Count; i++)
                    chains[i].Draw(nodes, x, y + lines[i] - chains[i].Entry);
            }
            var over = chains[0].Above + chains[0].Entry;
            if (rung.Logic is null)
                return new Part(chains.Max(c => c.Width), over, bottom, Chains);
            var before = Lead(rung.Logic);
            var lead = Blocks(before);
            var reach = lead.Width + (before.IsNegated ? 20 : 12);
            return new Part(reach + chains.Max(c => c.Width), Math.Max(lead.Above, over), Math.Max(lead.Below, bottom), (nodes, x, y) =>
            {
                lead.Draw(nodes, x, y);
                var end = x + lead.Width;
                if (before.IsNegated)
                {
                    nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {end} {y} a 4 4 0 1 0 8 0 a 4 4 0 1 0 -8 0 Z")) { Stroke = Pen });
                    end += 8;
                }
                var tap = x + reach;
                nodes.Add(Line(end, y, tap, y));
                Chains(nodes, tap, y);
                nodes.Add(Line(tap, y, tap, y + lines[^1]));
            });
        }
        var logicOfRung = rung.Logic is null ? null : Lead(rung.Logic);
        Row Source() => logicOfRung switch
        {
            null => new Row("", null, "", false),
            { Kind: Step7LogicKind.Operand } => new Row("", Wire(14), "", false),
            var e => new Row("", Blocks(e), "", e.IsNegated, _status?.Value(e)),
        };
        if (rung.Coils.Count == 0)
            return logicOfRung is { Kind: not Step7LogicKind.Operand } logic ? Blocks(logic) : Wire(24);
        var coils = rung.Coils.Select((c, i) => Painted(Box(c.Kind, c.Operand, [i == 0 ? Source() : new Row("", Wire(14), "", false)], []),
            _status?.Rlo(c.Address))).ToList();
        if (coils.Count == 1)
            return coils[0];
        // further assignments hang below the first one, fed from its input
        var first = coils[0];
        var source = Source();
        var indent = source.Child?.Width + 10 ?? TextWidth(source.Text) + 14;
        return new Part(Math.Max(first.Width, indent + coils.Skip(1).Max(c => c.Width)), first.Above,
            first.Below + coils.Skip(1).Sum(c => c.Above + c.Below), (nodes, x, y) =>
            {
                first.Draw(nodes, x, y);
                double line = y, tap = x + indent - 4;
                for (var i = 1; i < coils.Count; i++)
                {
                    line += coils[i - 1].Below + coils[i].Above;
                    coils[i].Draw(nodes, tap, line);
                }
                nodes.Add(Line(tap, y, tap, line));
            });
    }

    /// <summary>The logic in front of a coil or a branch: an operand alone stands at a box of its own.</summary>
    private static Step7LogicElement Lead(Step7LogicElement e) => e.Kind == Step7LogicKind.Operand && !ReferenceEquals(e, Tap)
        ? new Step7LogicElement { Kind = Step7LogicKind.And, Inputs = [new Step7LogicPin { Element = e }] }
        : e;

    /// <summary>A box with the enable input EN: a block call, a move, an arithmetic box.</summary>
    private static bool HasEnable(Step7LogicElement e) => e.Kind == Step7LogicKind.Box && !e.Name.StartsWith("CMP ", StringComparison.Ordinal)
        && e.Name is not ("SR" or "RS" or "P" or "N" or "#") && !e.Name.StartsWith("S_", StringComparison.Ordinal);

    private static bool StartsWithEnable(Step7LogicElement e) =>
        HasEnable(e) || (e is { Kind: Step7LogicKind.And, IsNegated: false, Inputs.Count: > 0 } && e.Inputs[0].Element is { } first && StartsWithEnable(first));

    /// <summary>The logic of a branch behind the logic of its rung: a box at its start takes the logic of the rung at
    /// its enable input, anything else is combined with it.</summary>
    private static Step7LogicElement Fed(Step7LogicElement e, Step7LogicElement power)
    {
        if (!StartsWithEnable(e))
            return Both(power, e);
        if (e.Kind == Step7LogicKind.And)
            return new Step7LogicElement { Kind = Step7LogicKind.And, Inputs = [new Step7LogicPin { Element = Fed(e.Inputs[0].Element!, power) }, .. e.Inputs.Skip(1)] };
        var own = e.Inputs.FirstOrDefault(p => p.Name == "EN")?.Element;
        // boxes in a row: the first one takes the logic of the rung
        var enable = own is null ? power : StartsWithEnable(own) ? Fed(own, power) : Both(power, own);
        return new Step7LogicElement
        {
            Kind = e.Kind, Name = e.Name, Operand = e.Operand, IsNegated = e.IsNegated, Outputs = e.Outputs, Address = e.Address,
            Inputs = [new Step7LogicPin { Name = "EN", Element = enable }, .. e.Inputs.Where(p => p.Name != "EN")],
        };
    }

    /// <summary>The logic of the rung and the logic of a branch at one box.</summary>
    private static Step7LogicElement Both(Step7LogicElement power, Step7LogicElement own) => new()
    {
        Kind = Step7LogicKind.And,
        Inputs = [new Step7LogicPin { Element = power }, .. own is { Kind: Step7LogicKind.And, IsNegated: false } ? own.Inputs : [new Step7LogicPin { Element = own }]],
    };

    private static Part Blocks(Step7LogicElement e) => Painted(e.Kind switch
    {
        Step7LogicKind.And => Gate("&", e),
        Step7LogicKind.Or => Gate(">=1", e),
        Step7LogicKind.ExclusiveOr => Gate("XOR", e),
        _ => Block(e, ladder: false),
    }, _status?.Value(e));

    private static Part Gate(string header, Step7LogicElement e) => Box(header, "", [.. e.Inputs.Select(p => Input(p, false))], [new Row("", null, "", false)], low: true);

    private static Row Input(Step7LogicPin pin, bool ladder) => (pin.Element is { } element && !ladder ? Plain(element) : pin.Element) switch
    {
        null => new Row(pin.Name, null, pin.Operand, false),
        var e when ReferenceEquals(e, Tap) => new Row(pin.Name, Wire(14), "", false),
        var e when ladder => new Row(pin.Name, Ladder(e), "", false, _status?.FlowOf(e)),
        { Kind: Step7LogicKind.Operand } o => new Row(pin.Name, null, o.Operand, o.IsNegated, _status?.Signal(o.Address)),
        var e => new Row(pin.Name, Blocks(e), "", e.IsNegated, _status?.Value(e)),
    };

    // ---------- boxes ----------

    /// <summary>A box element: a comparison, a timer, a flip-flop, a block call. In a ladder diagram a box without a
    /// logic at its first input gets one for the power.</summary>
    private static Part Block(Step7LogicElement e, bool ladder)
    {
        var compare = e.Name.StartsWith("CMP ", StringComparison.Ordinal);
        var call = e.Kind == Step7LogicKind.Box && !compare && e.Name is not ("SR" or "RS") && !e.Name.StartsWith("S_", StringComparison.Ordinal);
        var header = e.Kind == Step7LogicKind.ExclusiveOr ? "XOR" : e.Name;
        // an operand alone stands at its input as text, except at the input the power comes in
        var left = e.Inputs.Select((p, i) => Open(p, call) ?? Input(p, ladder
            && !(p.Element is { Kind: Step7LogicKind.Operand, IsNegated: false } && (i > 0 || (call && p.Name != "EN"))))).ToList();
        string result;
        if (e.Kind == Step7LogicKind.ExclusiveOr || compare)
        {
            result = "";
            if (ladder && compare)
                left.Insert(0, new Row("", Wire(14), "", false));
        }
        else if (e.Name is "P" or "N" or "#")
            result = "";
        else if (call)
        {
            result = "ENO";
            if (e.Inputs.All(p => p.Name != "EN"))
                left.Insert(0, new Row("EN", ladder ? Wire(14) : null, ladder ? "" : "...", false));
        }
        else
            result = "Q";
        var right = new List<Row> { new(result, null, "", false) };
        right.AddRange(e.Outputs.Select(p => Open(p, call) ?? new Row(p.Name, null, p.Operand, false)));
        if (ladder)
            return Box(header, e.Operand, left, right);
        // in a function block diagram the output that continues stands below the others
        right.Add(right[0]);
        right.RemoveAt(0);
        return Box(header, e.Operand, left, right, low: true);
    }

    /// <summary>A parameter of a block call that is not connected.</summary>
    private static Row? Open(Step7LogicPin pin, bool call) =>
        call && pin is { Element: null, Operand: "", Name.Length: > 0 } and not { Name: "EN" } ? new Row(pin.Name, null, "...", false) : null;

    /// <summary>A box with a header, an operand above it, rows of inputs on the left (each a text, a part drawn before
    /// it, or open) and rows of outputs on the right; the first output is the line that continues.</summary>
    private static Part Box(string header, string operand, IReadOnlyList<Row> left, IReadOnlyList<Row> right, bool low = false)
    {
        static (double Above, double Below) Extent(Row r) => r.Child is { } c ? (Math.Max(11, c.Above), Math.Max(11, c.Below)) : (11, 11);
        var offsets = new double[left.Count];
        // how far down the parts in front of the inputs reach; a text beside such a part stands right of it
        var reach = double.NegativeInfinity;
        var beside = false;
        for (var i = 0; i < left.Count; i++)
        {
            if (i > 0 && left[i].Child is { } part)
                offsets[i] = Math.Max(offsets[i - 1] + Extent(left[i - 1]).Below + Extent(left[i]).Above, reach + Math.Max(11, part.Above));
            else if (i > 0)
            {
                offsets[i] = offsets[i - 1] + Math.Min(Extent(left[i - 1]).Below, 12) + 11;
                beside |= left[i].Text.Length > 0 && reach > offsets[i] - 9;
            }
            if (left[i].Child is { } child)
                reach = Math.Max(reach, offsets[i] + child.Below);
        }
        var parts = left.Count == 0 ? 0 : left.Max(r => r.Child is { } c ? c.Width + 10 : 0);
        var texts = left.Count == 0 ? 0 : left.Max(r => r.Child is not null ? 0 : r.Text.Length > 0 ? TextWidth(r.Text) + 18 : 14);
        var column = beside ? parts + texts : Math.Max(parts, texts);
        var names = (left.Count == 0 ? 0 : left.Max(r => TextWidth(r.Name))) + (right.Count == 0 ? 0 : right.Max(r => TextWidth(r.Name)));
        var box = Math.Max(44, Math.Max(TextWidth(header) + 16, names + 26));
        var outputs = right.Count == 0 ? 0 : Math.Max(12, right.Max(r => r.Text.Length > 0 ? TextWidth(r.Text) + 16 : 0));
        // the operand above the box may be wider than the box: it stands clear of the parts in front of the box
        outputs = Math.Max(outputs, (TextWidth(operand) - box) / 2 + 4);
        if (parts > 0 && TextWidth(operand) > box)
            column = Math.Max(column, parts - 6 + (TextWidth(operand) - box) / 2);
        const double head = 28;
        var above = Math.Max(head + (operand.Length > 0 ? 18 : 2), left.Count > 0 ? Extent(left[0]).Above : 0);
        var last = Math.Max(left.Count == 0 ? 0 : offsets[^1], (right.Count - 1) * Pitch);
        var bottom = last + 14;
        // low: the outputs stand at the bottom and the last one continues
        var lines = right.Select((_, i) => low ? last - (right.Count - 1 - i) * Pitch : i * Pitch).ToArray();
        var on = low ? right.Count - 1 : 0;
        var exit = low && right.Count > 0 ? last : 0;
        var entry = (left.Count > 0 ? left[0].Child?.Entry ?? 0 : 0) - exit;
        var below = Math.Max(bottom, Math.Max(reach, left.Count == 0 ? 0 : offsets[^1] + Extent(left[^1]).Below));
        return new Part(column + box + outputs, above + exit, below - exit, (nodes, x, y) =>
        {
            y -= exit;
            double bx = x + column, right0 = bx + box;
            nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {bx} {y - head} H {right0} V {y + bottom} H {bx} Z")) { Fill = Face, Stroke = Pen });
            nodes.Add(Label(header, bx + box / 2, y - head + 13, TextAnchor.Middle));
            if (operand.Length > 0)
                nodes.Add(Label(operand, bx + box / 2, y - head - 6, TextAnchor.Middle));
            for (var i = 0; i < left.Count; i++)
            {
                var row = left[i];
                var line = y + offsets[i];
                var end = row.Negated ? bx - 8 : bx;
                if (row.Child is { } child)
                {
                    child.Draw(nodes, x, line);
                    nodes.Add(Line(x + child.Width, line, end, line, row.On));
                }
                else if (row.Text.Length > 0)
                {
                    nodes.Add(Label(row.Text, bx - 14, line + 4, TextAnchor.End));
                    nodes.Add(Line(bx - 10, line, end, line, row.On));
                }
                if (row.Negated)
                    nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {bx - 8} {line} a 4 4 0 1 0 8 0 a 4 4 0 1 0 -8 0 Z")) { Stroke = Pen });
                if (row.Name.Length > 0)
                    nodes.Add(Label(row.Name, bx + 5, line + 4, TextAnchor.Start));
            }
            for (var i = 0; i < right.Count; i++)
            {
                var row = right[i];
                var line = y + lines[i];
                if (row.Name.Length > 0)
                    nodes.Add(Label(row.Name, right0 - 5, line + 4, TextAnchor.End));
                if (i == on)
                    nodes.Add(Line(right0, line, right0 + outputs, line));
                else if (row.Text.Length > 0)
                {
                    nodes.Add(Line(right0, line, right0 + 10, line));
                    nodes.Add(Label(row.Text, right0 + 14, line + 4, TextAnchor.Start));
                }
            }
        }, entry);
    }

    // ---------- primitives ----------

    private static double TextWidth(string text) => text.Length * CharWidth;

    private static ScenePath Line(double x1, double y1, double x2, double y2) =>
        new(string.Create(CultureInfo.InvariantCulture, $"M {x1} {y1} L {x2} {y2}")) { Stroke = Pen };

    private static SceneText Label(string text, double x, double y, TextAnchor anchor) =>
        new(text, x, y, Font) { Fill = Ink, Anchor = anchor, Width = TextWidth(text) };
}
