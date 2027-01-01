using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>
/// A LAD network drawn like the TIA Portal block editor in "Monitoring on": power rail on the left, contacts, coils,
/// comparators and boxes with their operands, parallel branches, and the power flow (green solid = 1, blue dashed = 0).
/// <para>The structure comes from the network's FlgNet (parts and wires, read from the CPU); the status of every
/// part from <see cref="NetworkElementStatus"/> (evaluated from the recorded values). The power flow graph is turned
/// into a series/parallel tree: an OR part ("O") closes parallel branches, a wire feeding several parts opens them
/// (several rungs from the rail, several coils after a contact).</para>
/// </summary>
public sealed class LadDiagram : FrameworkElement, IObjectLinks
{
    // ---------------------------------------------------------------- look (TIA-like)
    // sizes and colours measured on the TIA Portal V21 editor at 100 % (monitoring on): network area about 560 px
    // wide, coils in the last column, lime green solid = 1, dark blue dashed = 0, black offline; absolute addresses
    // in teal, constants in blue, monitored values in grey boxes; boxes grey with a darker title band
    private const double CellW = 104, TopArea = 58, ElemH = 82, Gap = 12, BoxPinArea = 132, RailW = 12, NetworkW = 560;
    internal static readonly Brush Ink = Fill("#000000"), MutedInk = Fill("#6E6E6E"),
        OnBrush = Fill("#14D214"), OffBrush = Fill("#0000C8"), UnknownBrush = Fill("#000000"),
        ValueBg = Fill("#D4D4D4"), ValueChangedBg = Fill("#FFE58A"), ComputedInk = Fill("#6B4FBB"),
        BoxFill = Fill("#E4E6EC"), BoxHead = Fill("#D0D3DB"), AddressInk = Fill("#009A9A"),
        ConstInk = Fill("#1C5FC8"), PinLine = Fill("#000000");
    internal static readonly Pen OnPen = Frozen(new Pen(OnBrush, 2)), OffPen = Frozen(new Pen(OffBrush, 1.6) { DashStyle = new DashStyle([2.6, 2], 0) }),
        UnknownPen = Frozen(new Pen(UnknownBrush, 1.2)), BoxPen = Frozen(new Pen(PinLine, 1.2)), RailPen = Frozen(new Pen(OnBrush, 3)),
        RailOffPen = Frozen(new Pen(UnknownBrush, 2.4));
    internal static readonly Typeface Ui = new("Arial"), UiBold = new(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
        Mono = new("Arial");

    internal static Pen Frozen(Pen p) { p.Freeze(); return p; }

    internal static readonly Brush RedInk = Fill("#C0362C");

    internal static SolidColorBrush Fill(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>Absolute address as TIA shows it (%M10.3, %MW20, %ID4); null for DB and instance members.</summary>
    internal static string? AbsAddress(NetworkOperand? o)
    {
        if (o?.Address is not { } t || !t.StartsWith('%')) return null;
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^%([IQM])B(\d+)$");
        if (!m.Success) return t;
        string size = o.Bytes switch { 2 => "W", 4 => "D", 8 => "L", _ => "B" };
        return $"%{m.Groups[1].Value}{size}{m.Groups[2].Value}";
    }

    private readonly Node _root;
    private readonly bool _executed;
    private readonly double _dpi;

    /// <summary>Values shown by this diagram, keyed for change highlighting across samples.</summary>
    public Dictionary<string, string> Values { get; } = new();

    /// <param name="previous">Values of the previous sample (highlighted when changed).</param>
    public LadDiagram(XElement network, IReadOnlyList<NetworkElementStatus> status, IReadOnlyDictionary<string, NetworkOperand> operands,
        bool? executed, IReadOnlyDictionary<string, string>? previous, string keyPrefix, bool monitoring = false)
    {
        _executed = executed == true;   // not executed or no sample yet: grey, like TIA offline
        _dpi = 1.0;
        var g = new Graph(network, status, operands, previous, keyPrefix, Values, monitoring);
        _root = g.Build();
        _root.Measure();
        SnapsToDevicePixels = true;
    }

    /// <summary>True when the network is LAD and its structure could be read.</summary>
    public static bool CanDraw(XElement network) =>
        ((string?)network.Attribute("Lang"))?.StartsWith("LAD", StringComparison.Ordinal) == true &&
        network.Elements().Any(e => e.Name.LocalName == "FlgNet");

    protected override Size MeasureOverride(Size available)
    {
        // like TIA: a fixed network width; wider only when the rung needs it
        return new Size(Math.Max(NetworkW, RailW + _root.W + 20), _root.H + 8);
    }

    private readonly DiagramLinks _links = new();

    // the whole area takes the mouse, also between the lines
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    ObjectLink? IObjectLinks.LinkAt(Point point) => _links.At(point);

    protected override void OnRender(DrawingContext dc)
    {
        double w = Math.Max(NetworkW, RailW + _root.W + 20) - RailW - 20;
        // power rail
        dc.DrawLine(_executed ? RailPen : RailOffPen, new Point(2, 0), new Point(2, _root.H + 4));
        _links.Clear();
        var ctx = new DrawCtx(dc, _executed, _dpi, _links);
        try { _root.Draw(ctx, 2, 2, w + 10, _executed ? true : null); }
        catch (Exception ex)
        {
            // never take the viewer down for one network: show why it could not be drawn
            dc.DrawText(ctx.Text("graphic view failed: " + ex.GetType().Name + ": " + ex.Message + " " +
                (ex.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim(), 11, RedInk), new Point(20, 4));
        }
    }

    // ================================================================ graph -> series/parallel tree

    private sealed class Graph(XElement network, IReadOnlyList<NetworkElementStatus> status, IReadOnlyDictionary<string, NetworkOperand> operands,
        IReadOnlyDictionary<string, string>? previous, string keyPrefix, Dictionary<string, string> values, bool monitoring)
    {
        private readonly XNamespace _ns = network.Elements().First(e => e.Name.LocalName == "FlgNet").Name.Namespace;
        private readonly Dictionary<string, XElement> _parts = new();
        private readonly Dictionary<string, string> _operandRef = new();         // ORef/Access UId -> RefId
        private readonly Dictionary<(string Uid, string Pin), (string? Uid, string? Pin)> _powerSrc = new();   // consumer pin -> source (null uid = rail)
        private readonly Dictionary<(string Uid, string Pin), string> _dataIn = new(), _dataOut = new();       // pin -> operand RefId
        private readonly HashSet<string> _hasPowerOut = new();
        private readonly Dictionary<string, NetworkElementStatus> _status = status.ToDictionary(s => s.Id, s => s);
        private readonly List<string> _order = new();

        private static readonly string[] OutputNames = ["out", "eno", "ENO", "Q", "q", "QU", "QD"];
        private static readonly string[] PowerInPreference = ["pre", "in", "en", "IN", "CU", "CD", "CLK", "s", "S", "s1", "r", "R"];

        public Node Build()
        {
            var flg = network.Elements().First(e => e.Name.LocalName == "FlgNet");
            foreach (var p in flg.Element(_ns + "Parts")?.Elements() ?? [])
            {
                string uid = (string?)p.Attribute("UId") ?? "";
                switch (p.Name.LocalName)
                {
                    case "Part" or "CRef" or "LRef": _parts[uid] = p; _order.Add(uid); break;
                    default: if ((string?)p.Attribute("RefId") is { } r) _operandRef[uid] = r; break;
                }
            }
            foreach (var w in flg.Element(_ns + "Wires")?.Elements(_ns + "Wire") ?? [])
            {
                var cons = w.Elements().ToList();
                var pcons = cons.Where(c => c.Name.LocalName == "PCon").Select(c => ((string?)c.Attribute("UId") ?? "", (string?)c.Attribute("PinName") ?? "")).ToList();
                var operand = cons.FirstOrDefault(c => c.Name.LocalName is "OCon" or "IdentCon");
                if (cons.Any(c => c.Name.LocalName == "Powerrail"))
                {
                    foreach (var pc in pcons) _powerSrc[pc] = (null, null);
                }
                else if (operand is not null)
                {
                    string? r = _operandRef.GetValueOrDefault((string?)operand.Attribute("UId") ?? "");
                    if (r is null) continue;
                    bool input = cons.IndexOf(operand) == 0;
                    foreach (var pc in pcons) (input ? _dataIn : _dataOut)[pc] = r;
                }
                else if (pcons.Count >= 2)
                {
                    var src = pcons.FirstOrDefault(pc => OutputNames.Contains(pc.Item2) || pc.Item2.StartsWith("out", StringComparison.Ordinal));
                    if (src == default) src = pcons[0];
                    _hasPowerOut.Add(src.Item1);
                    foreach (var pc in pcons.Where(pc => pc != src)) _powerSrc[pc] = src;
                }
            }

            // sinks: parts whose power output feeds nothing (coils, boxes at the end of a rung)
            var seqs = new List<List<Node>>();
            foreach (var uid in _order.Where(u => Gate(u) != "O" && !_hasPowerOut.Contains(u)))
                seqs.Add(Flatten(ChainTo(uid)));
            if (seqs.Count == 0) return new SeriesNode([new RailNode()]);
            return Factor(seqs);
        }

        private string Gate(string uid) => _parts[uid].Name.LocalName switch
        {
            "CRef" => "CRef",
            "LRef" => "LRef",
            _ => (string?)_parts[uid].Attribute("Gate") ?? "",
        };

        private string? PowerIn(string uid)
        {
            var pins = _powerSrc.Keys.Where(k => k.Uid == uid).Select(k => k.Pin).ToList();
            return PowerInPreference.FirstOrDefault(pins.Contains) ?? pins.FirstOrDefault();
        }

        /// <summary>Series: the logic in front of a part, then the part.</summary>
        private Node ChainTo(string uid)
        {
            var items = new List<Node>();
            if (PowerIn(uid) is { } pin) items.Add(Source(_powerSrc[(uid, pin)]));
            else items.Add(new RailNode());
            items.Add(Element(uid));
            return new SeriesNode(items);
        }

        private Node Source((string? Uid, string? Pin) src)
        {
            if (src.Uid is null) return new RailNode();
            if (Gate(src.Uid) == "O")
            {
                // OR: the branches feeding in1..inN, closed again in front of the next part
                var branches = _powerSrc.Where(kv => kv.Key.Uid == src.Uid).OrderBy(kv => kv.Key.Pin, StringComparer.Ordinal)
                    .Select(kv => (Node)new SeriesNode(Flatten(Source(kv.Value)).Where(n => n is not RailNode).ToList())).ToList();
                bool fromRail = _powerSrc.Where(kv => kv.Key.Uid == src.Uid).All(kv => StartsAtRail(kv.Value));
                var par = new ParNode(branches, _status.GetValueOrDefault(src.Uid)?.PowerOut);
                return fromRail ? new SeriesNode([new RailNode(), par]) : CommonPrefix(src.Uid, par);
            }
            return ChainTo(src.Uid);
        }

        private bool StartsAtRail((string? Uid, string? Pin) src)
        {
            for (int guard = 0; guard < 200; guard++)
            {
                if (src.Uid is null) return true;
                if (Gate(src.Uid) == "O") return _powerSrc.Where(kv => kv.Key.Uid == src.Uid).All(kv => StartsAtRail(kv.Value));
                if (PowerIn(src.Uid) is not { } p) return true;
                src = _powerSrc[(src.Uid, p)];
            }
            return true;
        }

        /// <summary>OR whose branches start after a common element (contact in front of a parallel pair).</summary>
        private Node CommonPrefix(string orUid, ParNode par)
        {
            var seqs = par.Branches.Select(b => ((SeriesNode)b).Items).ToList();
            // branches that do not start at the rail start at one common source in the generated sequences: the
            // flattened chains already contain the prefix in every branch; strip it
            int k = 0;
            while (seqs.All(s => s.Count > k + 1) && seqs.Select(s => Key(s[k])).Distinct().Count() == 1) k++;
            var prefix = seqs[0].Take(k).ToList();
            var rest = seqs.Select(s => (Node)new SeriesNode(s.Skip(k).ToList())).ToList();
            var items = new List<Node> { new RailNode() };
            items.AddRange(prefix);
            items.Add(new ParNode(rest, par.Out));
            return new SeriesNode(items);
        }

        private static List<Node> Flatten(Node n)
        {
            var list = new List<Node>();
            void Add(Node x)
            {
                if (x is SeriesNode s) foreach (var i in s.Items) Add(i);
                else if (x is RailNode && list.Count > 0) { }
                else list.Add(x);
            }
            Add(n);
            return list;
        }

        private static string Key(Node n) => n switch
        {
            RailNode => "R",
            ElemNode e => "E" + e.Uid,
            ParNode p => "P(" + string.Join("|", p.Branches.Select(b => string.Join(",", Flatten(b).Select(Key)))) + ")",
            SeriesNode s => string.Join(",", s.Items.Select(Key)),
            _ => "?",
        };

        /// <summary>Shared beginnings of several rungs are drawn once; the rest opens into output branches.</summary>
        private static Node Factor(List<List<Node>> seqs)
        {
            seqs = seqs.Where(s => s.Count > 0).ToList();
            if (seqs.Count == 1) return new SeriesNode(seqs[0]);
            var groups = seqs.GroupBy(s => Key(s[0])).ToList();
            if (groups.Count == 1)
            {
                var head = seqs[0][0];
                var tails = seqs.Select(s => s.Skip(1).ToList()).Where(t => t.Count > 0).ToList();
                var items = new List<Node> { head };
                if (tails.Count > 0)
                {
                    var rest = Factor(tails);
                    if (rest is SeriesNode rs) items.AddRange(rs.Items); else items.Add(rest);
                }
                return new SeriesNode(items) { RightAlign = true };
            }
            return new OpenParNode(groups.Select(g => Factor(g.ToList())).ToList());
        }

        // ------------------------------------------------------------ elements

        private Node Element(string uid)
        {
            var p = _parts[uid];
            string gate = Gate(uid);
            var st = _status.GetValueOrDefault(uid);
            bool negated = p.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == "operand");
            OperandText? Op(string pin)
            {
                string? r = _dataIn.GetValueOrDefault((uid, pin)) ?? _dataOut.GetValueOrDefault((uid, pin));
                if (r is null) return null;
                operands.TryGetValue(r, out var o);
                string name = o?.Constant ?? o?.Name ?? r;
                string? value = st?.Pins.FirstOrDefault(x => x.Pin == pin)?.Value;
                string key = $"{keyPrefix}.{uid}.{pin}";
                bool changed = false;
                if (value is not null)
                {
                    values[key] = value;
                    changed = previous is not null && previous.TryGetValue(key, out var old) && old != value;
                }
                bool constant = o?.Constant is not null || (o is null && value == name);
                string? addr = AbsAddress(o);
                return new OperandText(Quote(name, o), constant ? null : value, addr, changed, o?.IsBool == true, constant);
            }
            if (gate is "Contact" or "PContact" or "NContact" or "NotContact" or "Not" or "Coil" or "SCoil" or "RCoil" or "SetCoil" or "ResetCoil")
                return new ElemNode(uid, gate switch
                {
                    "Contact" => negated ? ElemKind.NcContact : ElemKind.NoContact,
                    "PContact" => ElemKind.PContact,
                    "NContact" => ElemKind.NContact,
                    "NotContact" or "Not" => ElemKind.Not,
                    "SCoil" or "SetCoil" => ElemKind.SetCoil,
                    "RCoil" or "ResetCoil" => ElemKind.ResetCoil,
                    _ => negated ? ElemKind.NegCoil : ElemKind.Coil,
                }, st) { Top = Op("operand"), Bottom = gate is "PContact" or "NContact" ? Op("bit") : null };
            if (CoilLetter(gate) is { } coil)
                return new ElemNode(uid, ElemKind.LetterCoil, st) { Top = Op("operand"), Bottom = Op("value") ?? Op("bit") ?? Op("pt"), Symbol = coil };
            if (gate is "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le")
            {
                string sym = gate switch { "Eq" => "==", "Ne" => "<>", "Gt" => ">", "Ge" => ">=", "Lt" => "<", _ => "<=" };
                string type = p.Elements(_ns + "TemplateValue").FirstOrDefault(t => (string?)t.Attribute("Name") == "SrcType")?.Value ?? "";
                return new ElemNode(uid, ElemKind.Compare, st) { Top = Op("in1"), Bottom = Op("in2"), Symbol = sym, SubText = type };
            }
            // box: EN/IN/... on the left, ENO/Q/... on the right, data pins in rows below
            string? powerIn = PowerIn(uid);
            var leftPins = new List<(string Pin, OperandText? Op)>();
            var rightPins = new List<(string Pin, OperandText? Op)>();
            // first row: the power pins (EN / ENO, IN / Q, CU / Q, S / Q), like TIA; a box without them shows EN / ENO
            leftPins.Add((powerIn ?? (gate is "Sr" ? "S" : gate is "Rs" ? "R" : "EN"), null));
            foreach (var (k, _) in _dataIn.Where(kv => kv.Key.Uid == uid && kv.Key.Pin != "operand")) leftPins.Add((k.Pin, Op(k.Pin)));
            foreach (var k in _powerSrc.Keys.Where(k => k.Uid == uid && k.Pin != powerIn)) leftPins.Add((k.Pin, new OperandText("(logic)", null, null, false, true)));
            string? powerOutPin = _hasPowerOut.Contains(uid) ? (new[] { "eno", "ENO", "Q", "q", "out" }.FirstOrDefault(n => IsSource(uid, n)) ?? "ENO") : null;
            var outs = _dataOut.Where(kv => kv.Key.Uid == uid && kv.Key.Pin != "operand").Select(kv => kv.Key.Pin).ToList();
            if (powerOutPin is not null) rightPins.Add((powerOutPin, null));
            else if (outs.FirstOrDefault(o => o is "Q" or "q") is { } q) { rightPins.Add((q, Op(q))); outs.Remove(q); }
            else rightPins.Add(("ENO", null));
            foreach (var o in outs) rightPins.Add((o, Op(o)));
            string title = gate switch
            {
                "CRef" or "LRef" => ((string?)p.Element(_ns + "CodeBlock")?.Attribute("RefId") ?? (string?)p.Attribute("RefId")) is { } tr &&
                                    operands.TryGetValue(tr, out var to) ? to.Name : (st?.Text ?? gate).Replace("Call ", "").Replace("Instruction ", ""),
                "Move" => "MOVE", "Add" => "ADD", "Sub" => "SUB", "Mul" => "MUL", "Div" => "DIV", "Sr" => "SR", "Rs" => "RS",
                "Normalize" => "NORM_X", "Scale" => "SCALE_X",
                _ => gate.ToUpperInvariant(),
            };
            if (gate is "CRef") title = "\"" + title + "\"";
            string? type2 = p.Elements(_ns + "TemplateValue").FirstOrDefault(t => (string?)t.Attribute("Name") == "SrcType")?.Value;
            string? instance = p.Element(_ns + "Instance") is { } inst && (string?)inst.Attribute("RefId") is { } ir && operands.TryGetValue(ir, out var io)
                ? Quote(io.Name, io) : null;
            return new BoxNode(uid, st, title, type2, instance, Op("operand"), leftPins, rightPins) { Monitoring = monitoring, HasPowerOut = powerOutPin is not null, UpperPins = gate != "CRef", EnoDisabled = (string?)p.Attribute("DisableENO") == "true", IsCall = gate == "CRef" };
        }

        /// <summary>The letters in a coil that is neither an assignment nor set or reset: edges, S5 timers, counters, and
        /// the coils of GRAPH steps and transitions.</summary>
        private static string? CoilLetter(string gate) => gate switch
        {
            "PCoil" => "P", "NCoil" => "N", "SpCoil" => "SP", "SeCoil" => "SE", "SdCoil" => "SD", "SsCoil" => "SS", "SfCoil" => "SF",
            "CuCoil" => "CU", "CdCoil" => "CD", "ResetIECTimerCoil" => "RT", "PtCoil" => "PT", "Return" => "RET",
            "TrCoil" => "T", "SvCoil" => "V", "IlCoil" => "C", _ => null,
        };

        private bool IsSource(string uid, string pin) => _powerSrc.Values.Any(v => v.Uid == uid && v.Pin == pin);

        private static string Quote(string name, NetworkOperand? o)
        {
            if (name.Length == 0 || name[0] is '#' or '"' or '\'' or '%' || char.IsDigit(name[0]) || name[0] == '-' || name.Contains('#') ||
                name is "TRUE" or "FALSE" || o?.Constant is not null) return name;
            int dot = name.IndexOf('.');
            return dot > 0 ? "\"" + name[..dot] + "\"" + name[dot..] : "\"" + name + "\"";
        }
    }

    // ================================================================ layout and drawing

    internal sealed record OperandText(string Name, string? Value, string? Address, bool Changed, bool IsBool, bool IsConstant = false);

    /// <summary>What is drawn where, for the mouse.</summary>
    internal sealed class DiagramLinks
    {
        private readonly List<(Rect Area, string Text, bool IsCall)> _areas = [];

        public void Clear() => _areas.Clear();

        public void Add(Rect area, string text, bool call) => _areas.Add((area, text, call));

        // an operand lies above the box it belongs to
        public ObjectLink? At(Point point) => _areas.FindLast(a => a.Area.Contains(point)) is { Text: { } text } found ? new ObjectLink(text) { IsCall = found.IsCall } : null;
    }

    internal sealed class DrawCtx(DrawingContext dc, bool executed, double dpi, DiagramLinks? links = null)
    {
        /// <summary>The place of an object; it is marked when the object is selected.</summary>
        public void Link(string text, Rect area, Rect? mark = null, bool call = false)
        {
            links?.Add(area, text, call);
            if (text == ObjectLinks.Selected) Dc.DrawRectangle(ObjectLinks.Mark, null, mark ?? area);
        }

        public DrawingContext Dc { get; } = dc;
        public bool Executed { get; } = executed;
        public double Dpi { get; } = dpi;

        public Pen PenFor(bool? on) => !Executed ? UnknownPen : on switch { true => OnPen, false => OffPen, null => UnknownPen };
        public Brush BrushFor(bool? on) => !Executed ? UnknownBrush : on switch { true => OnBrush, false => OffBrush, null => UnknownBrush };

        public FormattedText Text(string s, double size, Brush b, Typeface? tf = null, double maxW = 0)
        {
            var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf ?? Ui, size, b, Dpi);
            if (maxW > 0) { ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
            return ft;
        }

        public void Line(bool? on, double x1, double y1, double x2, double y2)
        {
            if (Math.Abs(x2 - x1) < 0.1 && Math.Abs(y2 - y1) < 0.1) return;
            Dc.DrawLine(PenFor(on), new Point(x1, y1), new Point(x2, y2));
        }

        /// <summary>
        /// Operand block like TIA, stacked upwards from <paramref name="bottom"/> (the y below the name):
        /// monitored value (grey box), absolute address (teal, bold), symbolic name (black; constants blue).
        /// <paramref name="align"/>: 0 centered at x, -1 right-aligned ending at x, 1 left-aligned starting at x.
        /// </summary>
        public void OperandStack(OperandText? op, double x, double bottom, double maxW, int align, bool showBoolValue = false)
        {
            if (op is null) return;
            double X(double width) => align switch { 0 => x - width / 2, < 0 => x - width, _ => x };
            var name = Text(op.Name, 11.5, op.IsConstant ? ConstInk : Ink, Ui, maxW);
            double y = bottom - 14;
            double shown = Math.Min(name.Width, maxW), rows = op.Address is null ? 14 : 28;
            if (!op.IsConstant) Link(op.Name, new Rect(X(shown) - 2, bottom - rows, shown + 4, rows), new Rect(X(shown) - 2, y, shown + 4, 14));
            Dc.DrawText(name, new Point(X(shown), y));
            if (op.Address is { } a)
            {
                var at = Text(a, 11, AddressInk, UiBold, maxW);
                y -= 14;
                Dc.DrawText(at, new Point(X(at.Width), y));
            }
            if (op.Value is { } v && (!op.IsBool || showBoolValue)) ValueBox(v, op.Changed, X, y - 16, maxW);
        }

        /// <summary>Operand below an element (second comparator input): name, then its value under it.</summary>
        public void OperandBelow(OperandText? op, double cx, double top, double maxW)
        {
            if (op is null) return;
            var name = Text(op.Name, 11.5, op.IsConstant ? ConstInk : Ink, Ui, maxW);
            double shown = Math.Min(name.Width, maxW);
            if (!op.IsConstant) Link(op.Name, new Rect(cx - shown / 2 - 2, top, shown + 4, 14));
            Dc.DrawText(name, new Point(cx - shown / 2, top));
            if (op.Value is { } v && !op.IsBool) ValueBox(v, op.Changed, w => cx - w / 2, top + 15, maxW);
        }

        private void ValueBox(string v, bool changed, Func<double, double> xOf, double top, double maxW)
        {
            bool computed = v.EndsWith(" (computed)", StringComparison.Ordinal);
            string shown = computed ? v[..^" (computed)".Length] : v == "(not observable)" ? "n/a" : v;
            var vt = Text(shown, 11, computed ? ComputedInk : Ink, Ui, Math.Max(20, maxW - 8));
            double bw = Math.Min(vt.Width, Math.Max(20, maxW - 8)) + 8;
            var r = new Rect(xOf(bw), top, bw, 14);
            Dc.DrawRectangle(changed ? ValueChangedBg : ValueBg, computed ? new Pen(ComputedInk, 1) : null, r);
            Dc.DrawText(vt, new Point(r.X + 4, top));
        }
    }

    private abstract class Node
    {
        public double W, H, Py;
        public abstract void Measure();
        /// <summary>Draws the node in the box (x, y, w); returns the power at its right end.</summary>
        public abstract bool? Draw(DrawCtx c, double x, double y, double w, bool? pin);
    }

    private sealed class RailNode : Node
    {
        // the rung starts right at the rail (parallel branches from the rail join the rail itself, like TIA)
        public override void Measure() { W = 0; H = ElemH; Py = TopArea; }
        public override bool? Draw(DrawCtx c, double x, double y, double w, bool? pin)
        {
            c.Line(pin, x, y + Py, x + w, y + Py);
            return pin;
        }
    }

    private sealed class SeriesNode(List<Node> items) : Node
    {
        public List<Node> Items { get; } = items;
        /// <summary>Extra width goes in front of the last element (coils at the right, like TIA).</summary>
        public bool RightAlign { get; init; }

        public override void Measure()
        {
            foreach (var i in Items) i.Measure();
            Py = Items.Count == 0 ? TopArea : Items.Max(i => i.Py);
            W = Items.Sum(i => i.W);
            H = Items.Count == 0 ? ElemH : Items.Max(i => Py - i.Py + i.H);
        }

        public override bool? Draw(DrawCtx c, double x, double y, double w, bool? pin)
        {
            double extra = Math.Max(0, w - W);
            // coils sit in the last column; boxes stay where they are and the rung continues to the end (TIA)
            bool endsWithOutput = Items.Count > 0 && Items[^1] is ElemNode { IsOutput: true } or OpenParNode;
            int stretchBefore = endsWithOutput ? Items.Count - 1 : -1;
            bool? p = pin;
            for (int i = 0; i < Items.Count; i++)
            {
                var it = Items[i];
                if (i == stretchBefore && extra > 0)
                {
                    if (it is OpenParNode) { p = it.Draw(c, x, y + Py - it.Py, it.W + extra, p); x += it.W + extra; extra = 0; continue; }
                    c.Line(p, x, y + Py, x + extra, y + Py);
                    x += extra; extra = 0;
                }
                if (i == Items.Count - 1 && it is BoxNode && extra > 0)
                {
                    // a box at the end of the rung draws its own line on to the end of the network
                    p = it.Draw(c, x, y + Py - it.Py, it.W + extra, p);
                    return p;
                }
                p = it.Draw(c, x, y + Py - it.Py, it.W, p);
                x += it.W;
            }
            if (extra > 0) c.Line(p, x, y + Py, x + extra, y + Py);
            return p;
        }
    }

    /// <summary>Closed parallel branches (an OR in front of the next element).</summary>
    private sealed class ParNode(List<Node> branches, bool? orResult) : Node
    {
        public List<Node> Branches { get; } = branches;
        public bool? Out { get; } = orResult;

        public override void Measure()
        {
            foreach (var b in Branches) b.Measure();
            W = Branches.Max(b => b.W) + 2 * Gap;
            Py = Branches[0].Py;
            H = Branches.Sum(b => b.H);
        }

        public override bool? Draw(DrawCtx c, double x, double y, double w, bool? pin)
        {
            double yb = y, firstPy = y + Py, lastPy = firstPy;
            var outs = new List<bool?>();
            foreach (var b in Branches)
            {
                double py = yb + b.Py;
                c.Line(pin, x, py, x + Gap, py);
                var o = b.Draw(c, x + Gap, yb, w - 2 * Gap, pin);
                outs.Add(o);
                c.Line(o, x + w - Gap, py, x + w, py);
                lastPy = py;
                yb += b.H;
            }
            c.Line(pin, x, firstPy, x, lastPy);
            bool? result = Out ?? (outs.Any(o => o == true) ? true : outs.All(o => o == false) ? false : null);
            // right junction: each segment in the colour of the branch it comes from, the top one with the result
            c.Line(result, x + w, firstPy, x + w, lastPy);
            return result;
        }
    }

    /// <summary>Open branches: one rung splits into several outputs (or several rungs leave the rail).</summary>
    private sealed class OpenParNode(List<Node> branches) : Node
    {
        public List<Node> Branches { get; } = branches;

        public override void Measure()
        {
            foreach (var b in Branches) b.Measure();
            W = Branches.Max(b => b.W) + Gap;
            Py = Branches[0].Py;
            H = Branches.Sum(b => b.H) + (Branches.Count - 1) * 6;
        }

        public override bool? Draw(DrawCtx c, double x, double y, double w, bool? pin)
        {
            double yb = y, firstPy = y + Py, lastPy = firstPy;
            foreach (var b in Branches)
            {
                double py = yb + b.Py;
                c.Line(pin, x, py, x + Gap, py);
                if (b is SeriesNode) b.Draw(c, x + Gap, yb, w - Gap, pin);
                else new SeriesNode([b]) { RightAlign = true }.Let(s => { s.Measure(); s.Draw(c, x + Gap, yb, w - Gap, pin); });
                lastPy = py;
                yb += b.H + 6;
            }
            c.Line(pin, x, firstPy, x, lastPy);
            return null;
        }
    }

    private enum ElemKind { NoContact, NcContact, PContact, NContact, Not, Coil, NegCoil, SetCoil, ResetCoil, LetterCoil, Compare }

    private sealed class ElemNode(string uid, ElemKind kind, NetworkElementStatus? status) : Node
    {
        public string Uid { get; } = uid;
        public OperandText? Top { get; init; }
        public OperandText? Bottom { get; init; }
        public string Symbol { get; init; } = "";
        public string SubText { get; init; } = "";
        public bool IsOutput => kind is ElemKind.Coil or ElemKind.NegCoil or ElemKind.SetCoil or ElemKind.ResetCoil or ElemKind.LetterCoil;

        public override void Measure()
        {
            W = CellW;
            Py = TopArea;
            H = kind == ElemKind.Compare || Bottom is not null ? Py + 50 : ElemH;
        }

        public override bool? Draw(DrawCtx c, double x, double y, double w, bool? pin)
        {
            bool? pIn = status?.PowerIn ?? pin, pOut = status?.PowerOut;
            if (IsOutput) pOut ??= pIn;
            double cy = y + Py, cx = x + w / 2;
            double arc = kind == ElemKind.LetterCoil && Symbol.Length > 1 ? 9 : 4;   // room for two letters
            double half = kind == ElemKind.Compare ? 11 : kind == ElemKind.Not ? 12 : arc + 2;
            c.Line(pIn, x, cy, cx - half, cy);
            c.Line(pOut, cx + half, cy, x + w, cy);
            // the symbol in the colour of its own state, like TIA: a contact by whether it conducts (NO: operand 1,
            // NC: operand 0), independent of the power in front of it; coils and comparators by their result
            bool? state = pOut;
            if (kind is ElemKind.NoContact or ElemKind.NcContact && Top?.Value is "TRUE" or "FALSE")
                state = (Top.Value == "TRUE") == (kind == ElemKind.NoContact);
            var b = c.BrushFor(state);
            var solid = new Pen(b, 2);
            switch (kind)
            {
                case ElemKind.NoContact or ElemKind.NcContact or ElemKind.PContact or ElemKind.NContact or ElemKind.Not or ElemKind.Compare:
                    double hh = kind == ElemKind.Compare ? 12 : 8;
                    c.Dc.DrawLine(solid, new Point(cx - half, cy - hh), new Point(cx - half, cy + hh));
                    c.Dc.DrawLine(solid, new Point(cx + half, cy - hh), new Point(cx + half, cy + hh));
                    if (kind == ElemKind.NcContact) c.Dc.DrawLine(solid, new Point(cx - half + 1, cy + 6), new Point(cx + half - 1, cy - 6));
                    if (kind == ElemKind.Compare)
                    {
                        var st = c.Text(Symbol, 11, b, UiBold);
                        c.Dc.DrawText(st, new Point(cx - st.Width / 2, cy - 12));
                        var tt = c.Text(SubText, 10.5, b, UiBold, 2 * half + 14);
                        c.Dc.DrawText(tt, new Point(cx - Math.Min(tt.Width, 2 * half + 14) / 2, cy - 1));
                    }
                    string letter = kind switch { ElemKind.PContact => "P", ElemKind.NContact => "N", ElemKind.Not => "NOT", _ => "" };
                    if (letter.Length > 0)
                    {
                        var lt = c.Text(letter, 10, b, UiBold);
                        c.Dc.DrawText(lt, new Point(cx - lt.Width / 2, cy - lt.Height / 2));
                    }
                    break;
                default:
                {
                    // coil: ( ), ( S ), ( R ), ( / )
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(new Point(cx - arc, cy - 8), false, false);
                        g.ArcTo(new Point(cx - arc, cy + 8), new Size(10, 10), 0, false, SweepDirection.Counterclockwise, true, false);
                        g.BeginFigure(new Point(cx + arc, cy - 8), false, false);
                        g.ArcTo(new Point(cx + arc, cy + 8), new Size(10, 10), 0, false, SweepDirection.Clockwise, true, false);
                    }
                    geo.Freeze();
                    c.Dc.DrawGeometry(null, solid, geo);
                    string inner = kind switch { ElemKind.SetCoil => "S", ElemKind.ResetCoil => "R", ElemKind.NegCoil => "/", ElemKind.LetterCoil => Symbol, _ => "" };
                    if (inner.Length > 0)
                    {
                        var it = c.Text(inner, 10, b, UiBold);
                        c.Dc.DrawText(it, new Point(cx - it.Width / 2, cy - it.Height / 2));
                    }
                    break;
                }
            }
            c.OperandStack(Top, cx, cy - (kind == ElemKind.Compare ? 13 : 10), w - 4, 0);
            if (Bottom is not null) c.OperandBelow(Bottom, cx, cy + (kind == ElemKind.Compare ? 13 : 10), w - 4);
            return pOut;
        }
    }

    /// <summary>
    /// Box like TIA: grey body, darker title band (name, data type on a second line), pin names inside, operands
    /// outside (value, address, name stacked), EN/ENO on the first row; frame green / blue dashed by EN when monitored.
    /// </summary>
    private sealed class BoxNode(string uid, NetworkElementStatus? status, string title, string? type, string? instance, OperandText? operandOnTop,
        List<(string Pin, OperandText? Op)> left, List<(string Pin, OperandText? Op)> right) : Node
    {
        private double _boxW, _leftW, _rightW, _top, _head, _rowH;
        /// <summary>The power continues to the right (ENO/Q wired to the next element).</summary>
        public bool HasPowerOut { get; init; }
        /// <summary>Pin names of instructions are shown in capitals (EN, IN1, OUT); block parameters as declared.</summary>
        public bool UpperPins { get; init; }
        /// <summary>ENO switched off for the instruction (TIA shows it grey, joined to EN).</summary>
        public bool EnoDisabled { get; init; }
        /// <summary>The program status is shown: the rows keep the room for values also while the box has none.</summary>
        public bool Monitoring { get; init; }
        /// <summary>The box calls a block, not an instruction.</summary>
        public bool IsCall { get; init; }

        public override void Measure()
        {
            int rows = Math.Max(1, Math.Max(left.Count, right.Count));
            bool rich = Monitoring || left.Concat(right).Any(p => p.Op is { } o && (o.Address is not null || o.Value is not null));
            _rowH = rich ? 40 : 20;
            _leftW = left.Any(l => l.Op is not null) ? BoxPinArea : 24;
            _rightW = right.Any(r => r.Op is not null) ? BoxPinArea : 24;
            _boxW = Math.Max(80, Math.Min(title.Length * 7 + 20, 200));
            _head = type is null ? 18 : 34;
            _top = instance is not null || operandOnTop is not null ? 22 : 6;
            // the EN row carries the rung: align it with the rung line of the neighbours
            Py = _top + _head + 12;
            if (Py < TopArea) { _top += TopArea - Py; Py = TopArea; }
            W = _leftW + _boxW + _rightW;
            H = _top + _head + 12 + (rows - 1) * _rowH + 18;
        }

        private double RowY(double by, int i) => by + _head + 12 + i * _rowH;

        public override bool? Draw(DrawCtx c, double x, double y, double w, bool? pin)
        {
            bool? pIn = status?.PowerIn ?? pin, pOut = status?.PowerOut;
            double bx = x + _leftW, by = y + _top;
            int rows = Math.Max(1, Math.Max(left.Count, right.Count));
            var box = new Rect(bx, by, _boxW, _head + 12 + (rows - 1) * _rowH + 10);
            double cy = y + Py;
            c.Line(pIn, x, cy, bx, cy);
            // the rung goes on after the box: ENO, or (ENO not used) the EN state, like TIA
            bool enoUnused = !HasPowerOut && right[0] is ("ENO", null);
            c.Line(HasPowerOut ? pOut : enoUnused ? pIn ?? pOut : pOut ?? pIn, bx + _boxW, cy, x + w, cy);
            Pen frame = !c.Executed || pIn is null ? new Pen(Fill("#B4B8C2"), 1)
                : pIn == true ? new Pen(OnBrush, 2) : OffPen;
            c.Dc.DrawRectangle(BoxFill, null, box);
            c.Dc.DrawRectangle(BoxHead, null, new Rect(bx, by, _boxW, _head));
            if (IsCall) c.Link(title, box, new Rect(bx, by, _boxW, _head), call: true);
            c.Dc.DrawRectangle(null, frame, box);
            var tt = c.Text(title, 11.5, Ink, UiBold, _boxW - 6);
            c.Dc.DrawText(tt, new Point(bx + (_boxW - Math.Min(tt.Width, _boxW - 6)) / 2, by + 2));
            if (type is not null)
            {
                var ty = c.Text(type, 11, Ink, UiBold, _boxW - 6);
                c.Dc.DrawText(ty, new Point(bx + (_boxW - ty.Width) / 2, by + 18));
            }
            if (instance is not null || operandOnTop is not null)
            {
                var it = c.Text(instance ?? operandOnTop!.Name, 11.5, Ink, Ui, _boxW + 80);
                double shown = Math.Min(it.Width, _boxW + 80), left = bx + _boxW / 2 - shown / 2;
                c.Link(instance ?? operandOnTop!.Name, new Rect(left - 2, by - 16, shown + 4, 14));
                c.Dc.DrawText(it, new Point(left, by - 16));
            }
            string Pin(string p) => UpperPins || p is "en" or "eno" ? p.ToUpperInvariant() : p;
            // like TIA: a box that is not executed (EN = 0) shows no values at its pins
            bool hide = c.Executed && pIn == false;
            for (int i = 0; i < left.Count; i++)
            {
                double py = RowY(by, i);
                var (p, op) = left[i];
                var pt = c.Text(Pin(p), 11, Ink, Ui);
                c.Dc.DrawText(pt, new Point(bx + 3, py - pt.Height / 2));
                if (i > 0 || op is not null) c.Dc.DrawLine(BoxPen, new Point(bx - 12, py), new Point(bx, py));
                if (op is not null) c.OperandStack(hide ? op with { Value = null } : op, bx - 14, py + 7, _leftW - 20, -1);
            }
            for (int i = 0; i < right.Count; i++)
            {
                double py = RowY(by, i);
                var (p, op) = right[i];
                bool disabledEno = i == 0 && EnoDisabled && op is null;
                var pt = c.Text(Pin(p), 11, disabledEno ? MutedInk : Ink, Ui);
                c.Dc.DrawText(pt, new Point(bx + _boxW - pt.Width - 3, py - pt.Height / 2));
                if (disabledEno) c.Dc.DrawLine(new Pen(MutedInk, 1), new Point(bx + 28, py), new Point(bx + _boxW - pt.Width - 6, py));
                if (i > 0 || op is not null) c.Dc.DrawLine(BoxPen, new Point(bx + _boxW, py), new Point(bx + _boxW + 12, py));
                if (op is not null) c.OperandStack(hide ? op with { Value = null } : op, bx + _boxW + 14, py + 7, _rightW - 20, 1);
            }
            return HasPowerOut ? pOut : null;
        }
    }
}

internal static class LetExtension
{
    public static void Let<T>(this T value, Action<T> action) => action(value);
}



