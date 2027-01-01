using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus;
using static OpenPEData.Viewer.LadDiagram;

namespace OpenPEData.Viewer;

/// <summary>
/// An FBD network drawn like the TIA Portal block editor: every output (assignment, set/reset, box) on the right, the
/// logic feeding it as a tree of boxes (&amp;, &gt;=1, X, comparators, instructions) to the left, operands at the open
/// input pins, negated inputs with a small circle. In "Monitoring on" every connection shows its signal state (green
/// solid = 1, blue dashed = 0) and non-Bool operands show their values.
/// </summary>
public sealed class FbdDiagram : FrameworkElement, IObjectLinks
{
    private const double RowH = 42, PinY = 32, LabelW = 150, Gap = 26, LogicW = 80, HeadH = 18, TopPad = 30;

    private readonly List<FNode> _sinks;
    private readonly bool _executed;

    public Dictionary<string, string> Values { get; } = new();

    public FbdDiagram(XElement network, IReadOnlyList<NetworkElementStatus> status, IReadOnlyDictionary<string, NetworkOperand> operands,
        bool? executed, IReadOnlyDictionary<string, string>? previous, string keyPrefix, bool monitoring = false)
    {
        _executed = executed == true;
        var g = new Graph(network, status, operands, previous, keyPrefix, Values, monitoring);
        _sinks = g.Sinks();
        foreach (var s in _sinks) s.Measure();
    }

    public static bool CanDraw(XElement network) =>
        ((string?)network.Attribute("Lang"))?.StartsWith("FBD", StringComparison.Ordinal) == true &&
        network.Elements().Any(e => e.Name.LocalName == "FlgNet");

    protected override Size MeasureOverride(Size available)
    {
        double w = _sinks.Count == 0 ? 100 : _sinks.Max(s => s.W) + 20;
        double h = _sinks.Sum(s => s.H + 12) + 4;
        return new Size(double.IsInfinity(available.Width) ? w : Math.Max(w, available.Width), h);
    }

    private readonly DiagramLinks _links = new();

    // the whole area takes the mouse, also between the lines
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    ObjectLink? IObjectLinks.LinkAt(Point point) => _links.At(point);

    protected override void OnRender(DrawingContext dc)
    {
        _links.Clear();
        var c = new DrawCtx(dc, _executed, 1.0, _links);
        try
        {
            double y = 4;
            foreach (var s in _sinks)
            {
                s.Draw(c, 4, y);
                y += s.H + 12;
            }
        }
        catch (Exception ex)
        {
            dc.DrawText(c.Text("graphic view failed: " + ex.GetType().Name + ": " + ex.Message, 11, RedInk), new Point(10, 4));
        }
    }

    // ================================================================ structure

    private sealed class Graph(XElement network, IReadOnlyList<NetworkElementStatus> status, IReadOnlyDictionary<string, NetworkOperand> operands,
        IReadOnlyDictionary<string, string>? previous, string keyPrefix, Dictionary<string, string> values, bool monitoring)
    {
        private readonly XElement _flg = network.Elements().First(e => e.Name.LocalName == "FlgNet");
        private readonly Dictionary<string, XElement> _parts = new();
        private readonly List<string> _order = new();
        private readonly Dictionary<string, string?> _operandRef = new();
        private readonly Dictionary<(string Uid, string Pin), (string Uid, string Pin)> _from = new();   // input pin <- part output
        private readonly Dictionary<(string Uid, string Pin), string?> _dataIn = new(), _dataOut = new(); // pin <-> operand (null = open)
        private readonly List<(string Uid, string Pin)> _pinOrder = new();
        private readonly HashSet<string> _feeds = new();
        private readonly Dictionary<string, NetworkElementStatus> _status = status.ToDictionary(s => s.Id, s => s);

        public List<FNode> Sinks()
        {
            var ns = _flg.Name.Namespace;
            foreach (var p in _flg.Element(ns + "Parts")?.Elements() ?? [])
            {
                string uid = (string?)p.Attribute("UId") ?? "";
                if (p.Name.LocalName is "Part" or "CRef" or "LRef") { _parts[uid] = p; _order.Add(uid); }
                else _operandRef[uid] = (string?)p.Attribute("RefId");
            }
            string[] outNames = ["out", "eno", "ENO", "Q", "q", "QU", "QD"];
            foreach (var w in _flg.Element(ns + "Wires")?.Elements(ns + "Wire") ?? [])
            {
                var cons = w.Elements().ToList();
                var pcons = cons.Where(c => c.Name.LocalName == "PCon").Select(c => ((string?)c.Attribute("UId") ?? "", (string?)c.Attribute("PinName") ?? "")).ToList();
                foreach (var pc in pcons) if (!_pinOrder.Contains(pc)) _pinOrder.Add(pc);
                var op = cons.FirstOrDefault(c => c.Name.LocalName is "OCon" or "IdentCon");
                if (op is not null)
                {
                    string? r = _operandRef.GetValueOrDefault((string?)op.Attribute("UId") ?? "");
                    bool input = cons.IndexOf(op) == 0;
                    foreach (var pc in pcons) (input ? _dataIn : _dataOut)[pc] = r;
                }
                else if (pcons.Count >= 2)
                {
                    var src = pcons.FirstOrDefault(pc => outNames.Contains(pc.Item2) || pc.Item2.StartsWith("out", StringComparison.Ordinal));
                    if (src == default) src = pcons[0];
                    _feeds.Add(src.Item1);
                    foreach (var pc in pcons.Where(pc => pc != src)) _from[pc] = src;
                }
            }
            return _order.Where(u => !_feeds.Contains(u)).Select(u => Build(u, 0)).ToList();
        }

        private string Gate(string uid) => _parts[uid].Name.LocalName is "CRef" or "LRef" ? _parts[uid].Name.LocalName : (string?)_parts[uid].Attribute("Gate") ?? "";

        private OperandText? Op(string uid, string pin, string? refId)
        {
            if (refId is null) return null;
            operands.TryGetValue(refId, out var o);
            string name = o?.Constant ?? o?.Name ?? refId;
            string? value = _status.GetValueOrDefault(uid)?.Pins.FirstOrDefault(x => x.Pin == pin)?.Value;
            string key = $"{keyPrefix}.{uid}.{pin}";
            bool changed = false;
            if (value is not null)
            {
                values[key] = value;
                changed = previous is not null && previous.TryGetValue(key, out var old) && old != value;
            }
            bool constant = o?.Constant is not null;
            string? addr = AbsAddress(o);
            return new OperandText(Quote(name, o), constant ? null : value, addr, changed, o?.IsBool == true, constant);
        }

        private static string Quote(string name, NetworkOperand? o)
        {
            if (name.Length == 0 || name[0] is '#' or '"' or '\'' or '%' || char.IsDigit(name[0]) || name[0] == '-' || name.Contains('#') ||
                name is "TRUE" or "FALSE" || o?.Constant is not null) return name;
            int dot = name.IndexOf('.');
            return dot > 0 ? "\"" + name[..dot] + "\"" + name[dot..] : "\"" + name + "\"";
        }

        private FNode Build(string uid, int depth)
        {
            var p = _parts[uid];
            var ns = p.Name.Namespace;
            string gate = Gate(uid);
            var st = _status.GetValueOrDefault(uid);
            var negated = p.Elements(ns + "Negated").Select(n => (string?)n.Attribute("PinName")).ToHashSet();
            var box = new BoxF(uid, st) { Monitoring = monitoring, Gate = gate, FeedsPart = _feeds.Contains(uid) };
            box.Title = gate switch
            {
                "A" => "&", "O" => ">=1", "X" => "x", "Coil" => "=", "SCoil" or "SetCoil" => "S", "RCoil" or "ResetCoil" => "R",
                "Eq" => "==", "Ne" => "<>", "Gt" => ">", "Ge" => ">=", "Lt" => "<", "Le" => "<=",
                "Move" => "MOVE", "Add" => "ADD", "Sub" => "SUB", "Mul" => "MUL", "Div" => "DIV", "Normalize" => "NORM_X", "Scale" => "SCALE_X",
                "Sr" => "SR", "Rs" => "RS", "PContact" => "P", "NContact" => "N", "Not" or "NotContact" => "NOT",
                "CRef" or "LRef" => ((string?)p.Element(ns + "CodeBlock")?.Attribute("RefId") ?? (string?)p.Attribute("RefId")) is { } tr &&
                                    operands.TryGetValue(tr, out var to) ? (gate == "CRef" ? "\"" + to.Name + "\"" : to.Name) : gate,
                _ => gate.ToUpperInvariant(),
            };
            var types = p.Elements(ns + "TemplateValue").Where(t => (string?)t.Attribute("Type") == "Type").Select(t => t.Value).ToList();
            box.SubTitle = types.Count == 0 ? null : string.Join(" to ", types);
            box.Logic = gate is "A" or "O" or "X" or "Coil" or "SCoil" or "RCoil" or "SetCoil" or "ResetCoil" or "Not" or "NotContact";
            if (p.Element(ns + "Instance") is { } inst && (string?)inst.Attribute("RefId") is { } ir && operands.TryGetValue(ir, out var io))
                box.Above = new OperandText(Quote(io.Name, io), null, null, false, false);
            else if ((_dataIn.ContainsKey((uid, "operand")) ? _dataIn[(uid, "operand")] : _dataOut.GetValueOrDefault((uid, "operand"))) is { } opr)
                box.Above = Op(uid, "operand", opr);

            // input pins in the order TIA shows them (en first, then numbered inputs / parameters as wired)
            var ins = _pinOrder.Where(k => k.Uid == uid && k.Pin != "operand" && (_from.ContainsKey(k) || _dataIn.ContainsKey(k))).Select(k => k.Pin).Distinct().ToList();
            ins = ins.OrderBy(x => x == "en" ? 0 : 1).ThenBy(x => x.StartsWith("in") && x.Length > 2 && char.IsDigit(x[2]) ? int.Parse(x[2..]) : 50).ToList();
            foreach (var pin in ins)
            {
                FNode child;
                bool? state;
                if (_from.TryGetValue((uid, pin), out var src) && depth < 40)
                {
                    child = Build(src.Uid, depth + 1);
                    state = _status.GetValueOrDefault(src.Uid)?.PowerOut;
                }
                else if (_dataIn[(uid, pin)] is { } r)
                {
                    var op = Op(uid, pin, r);
                    child = new LabelF(op);
                    state = op?.IsBool == true ? op.Value switch { "TRUE" => true, "FALSE" => false, _ => (bool?)null } : null;
                    if (op?.IsBool != true) state = null;
                }
                else continue;   // open pin (e.g. EN not wired)
                box.Inputs.Add(new PinF(pin, child, state, negated.Contains(pin), IsBoolLine: child is not LabelF l || l.Op?.IsBool == true));
            }
            var outs = _pinOrder.Where(k => k.Uid == uid && _dataOut.ContainsKey(k) && k.Pin != "operand").Select(k => k.Pin).Distinct().ToList();
            foreach (var pin in outs) box.Outputs.Add((pin, Op(uid, pin, _dataOut[(uid, pin)])));
            return box;
        }
    }

    // ================================================================ layout / drawing

    private abstract class FNode
    {
        public double W, H, OutY;
        public abstract void Measure();
        public abstract void Draw(DrawCtx c, double x, double y);
    }

    private sealed record PinF(string Pin, FNode Child, bool? State, bool Negated, bool IsBoolLine);

    /// <summary>An operand at an open input, like TIA: value box (also TRUE/FALSE), absolute address, name; right-aligned.</summary>
    private sealed class LabelF(OperandText? op) : FNode
    {
        public OperandText? Op { get; } = op;
        public override void Measure()
        {
            W = LabelW;
            OutY = Op?.Address is not null ? PinY + 12 : PinY;
            H = OutY + 10;
        }
        public override void Draw(DrawCtx c, double x, double y)
        {
            if (Op is null) return;
            c.OperandStack(Op, x + W - 3, y + OutY + 7, LabelW - 10, -1, showBoolValue: true);
        }
    }

    /// <summary>
    /// A box like TIA: grey body with a darker title band (title, data types on a second line), pin names of
    /// instructions inside, the frame solid green (1) / dashed blue (0) by its result when monitored.
    /// </summary>
    private sealed class BoxF(string uid, NetworkElementStatus? status) : FNode
    {
        public string Uid { get; } = uid;
        /// <summary>The program status is shown: the box keeps the room for values also while it has none.</summary>
        public bool Monitoring { get; set; }
        public string Gate { get; set; } = "";
        public string Title { get; set; } = "";
        public string? SubTitle { get; set; }
        public bool Logic { get; set; }
        /// <summary>The Bool result (out / ENO / Q) is wired to another box.</summary>
        public bool FeedsPart { get; set; }
        public OperandText? Above { get; set; }
        public List<PinF> Inputs { get; } = new();
        public List<(string Pin, OperandText? Op)> Outputs { get; } = new();

        private double _childW, _boxW, _boxTop, _boxBottom, _head, _outRow;
        private readonly List<double> _rowTop = new(), _pinY = new();

        private bool IsAssign => Gate is "Coil" or "SCoil" or "RCoil" or "SetCoil" or "ResetCoil";

        public override void Measure()
        {
            foreach (var i in Inputs) i.Child.Measure();
            _childW = Inputs.Count == 0 ? 0 : Inputs.Max(i => i.Child.W);
            _boxW = Logic ? LogicW : Math.Max(80, Math.Max(Title.Length * 7.5, (SubTitle?.Length ?? 0) * 6.5) + 20);
            _head = SubTitle is null ? HeadH : HeadH + 16;
            _outRow = Monitoring || Outputs.Any(o => o.Op is { } p && (p.Value is not null || p.Address is not null)) ? 40 : 20;
            // space above the first pin: title band, and the operand / instance above the box (value, address, name)
            double above = Above is null ? 0 : 16 + (Above.Address is not null ? 14 : 0) + (Above.Value is not null || Monitoring ? 16 : 0);
            double need = 8 + _head + above;
            _rowTop.Clear(); _pinY.Clear();
            double bottom = 0, prevPin = double.NegativeInfinity;
            for (int k = 0; k < Inputs.Count; k++)
            {
                var ch = Inputs[k].Child;
                double pin = k == 0 ? Math.Max(ch.OutY, need) : Math.Max(bottom + ch.OutY - 12, prevPin + 20);
                _pinY.Add(pin);
                _rowTop.Add(pin - ch.OutY);
                bottom = pin - ch.OutY + ch.H;
                prevPin = pin;
            }
            double firstPin = _pinY.Count > 0 ? _pinY[0] : need;
            double lastPin = _pinY.Count > 0 ? _pinY[^1] : firstPin;
            int outRows = Outputs.Count + (HasMainOutput ? 1 : 0);
            double lastOut = firstPin + Math.Max(0, outRows - 1) * _outRow;
            _boxTop = firstPin - 6 - _head;
            _boxBottom = Math.Max(lastPin, lastOut) + 8;
            OutY = IsAssign ? firstPin : HasMainOutput ? firstPin : firstPin;
            W = _childW + (Inputs.Count > 0 ? Gap : 0) + _boxW + (Outputs.Count > 0 ? LabelW : HasMainOutput || IsAssign ? Gap : 0);
            H = Math.Max(bottom, _boxBottom) + 6;
        }

        /// <summary>A Bool result on the first row (logic boxes, comparators, instructions with Q/ENO).</summary>
        private bool HasMainOutput => !IsAssign && (FeedsPart || !Outputs.Any(o => o.Pin is "out" or "out1" or "Q" or "q"));

        public override void Draw(DrawCtx c, double x, double y)
        {
            double bx = x + _childW + (Inputs.Count > 0 ? Gap : 0);
            bool? pOut = status?.PowerOut;
            var rect = new Rect(bx, y + _boxTop, _boxW, Math.Max(_head + 14, _boxBottom - _boxTop));
            c.Dc.DrawRectangle(BoxFill, null, rect);
            c.Dc.DrawRectangle(BoxHead, null, new Rect(bx, rect.Y, _boxW, _head));
            // frame: the result of a logic box / assignment, the EN state of an instruction (TIA)
            bool? frame = Logic || Gate is "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le" ? pOut : status?.PowerIn ?? pOut;
            Pen fp = !c.Executed || frame is null ? new Pen(Fill("#B4B8C2"), 1) : frame == true ? new Pen(OnBrush, 2) : OffPen;
            if (Gate == "CRef") c.Link(Title, rect, new Rect(bx, rect.Y, _boxW, _head), call: true);
            c.Dc.DrawRectangle(null, fp, rect);
            var tt = c.Text(Title, 11.5, Ink, UiBold, _boxW - 6);
            c.Dc.DrawText(tt, new Point(bx + (_boxW - Math.Min(tt.Width, _boxW - 6)) / 2, rect.Y + 2));
            if (SubTitle is not null)
            {
                var st = c.Text(SubTitle, 11, Ink, UiBold, _boxW - 6);
                c.Dc.DrawText(st, new Point(bx + (_boxW - Math.Min(st.Width, _boxW - 6)) / 2, rect.Y + 18));
            }
            if (Above is not null) c.OperandStack(Above, bx + _boxW / 2, rect.Y - 2, _boxW + 80, 0, showBoolValue: false);
            for (int i = 0; i < Inputs.Count; i++)
            {
                var pin = Inputs[i];
                double cx = x + _childW - pin.Child.W;
                double py = y + _pinY[i];
                pin.Child.Draw(c, cx, y + _rowTop[i]);
                double lineEnd = pin.Negated ? bx - 7 : bx;
                if (pin.IsBoolLine) c.Line(pin.State, x + _childW, py, lineEnd, py);
                else c.Dc.DrawLine(BoxPen, new Point(x + _childW, py), new Point(lineEnd, py));
                if (pin.Negated)
                {
                    bool? inverted = pin.State is { } s ? !s : null;
                    c.Dc.DrawEllipse(c.Executed && inverted is not null ? c.BrushFor(inverted) : Brushes.White, new Pen(Ink, 1), new Point(bx - 3.5, py), 3.5, 3.5);
                }
                if (!Logic)
                {
                    var pt = c.Text(pin.Pin.ToUpperInvariant(), 11, Ink);
                    c.Dc.DrawText(pt, new Point(bx + 3, py - pt.Height / 2));
                }
            }
            // outputs: the Bool result on the first row, data outputs with their operand on the following rows
            double oy = y + OutY;
            if (HasMainOutput || IsAssign)
            {
                c.Line(IsAssign ? status?.PowerIn ?? pOut : pOut, bx + _boxW, oy, IsAssign ? bx + _boxW + 14 : x + W, oy);
                string? label = Logic ? null : Gate switch
                {
                    "LRef" => "Q", "Sr" or "Rs" => "Q",
                    "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le" or "PContact" or "NContact" => null,
                    _ => "ENO",
                };
                if (label is not null)
                {
                    var qt = c.Text(label, 11, Ink);
                    c.Dc.DrawText(qt, new Point(bx + _boxW - qt.Width - 3, oy - qt.Height / 2));
                }
                oy += _outRow;
            }
            foreach (var (pin, op) in Outputs)
            {
                if (!Logic)
                {
                    var pt = c.Text(pin.ToUpperInvariant(), 11, Ink);
                    c.Dc.DrawText(pt, new Point(bx + _boxW - pt.Width - 3, oy - pt.Height / 2));
                }
                c.Dc.DrawLine(BoxPen, new Point(bx + _boxW, oy), new Point(bx + _boxW + 12, oy));
                if (op is not null) c.OperandStack(op, bx + _boxW + 15, oy + 7, LabelW - 20, 1, showBoolValue: true);
                oy += _outRow;
            }
        }
    }
}
