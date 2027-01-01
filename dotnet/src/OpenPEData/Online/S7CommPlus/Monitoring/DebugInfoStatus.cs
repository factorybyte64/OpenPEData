using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Blocks;


namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>
/// Turns the element values of the DebugInfo path (<see cref="ElementValue"/>: one value per editor element, keyed by
/// the network's compile unit and the element's UId) into the network statuses the diagrams
/// draw. LAD/FBD: a wire's value is the power on it, a part's value its result, an operand reference's value the
/// operand. SCL: the values of a statement's tokens. Nothing here is computed from a model: every state is what the
/// CPU recorded (or what TIA's own calculators give from it).
/// </summary>
internal static class DebugInfoStatus
{
    private static readonly string[] PowerInPins = ["pre", "in", "en", "IN", "CU", "CD", "CLK", "s", "S", "s1", "r", "R", "in1"];
    private static readonly string[] PowerOutPins = ["out", "eno", "ENO", "Q", "q", "QU", "QD"];

    public static List<NetworkStatus> Build(BlockSource src, IReadOnlyList<ElementValue> values)
    {
        var byCu = values.GroupBy(v => v.Network).ToDictionary(g => g.Key, g => g.ToList());
        ILookup<int, SclStatement>? scl = null;
        try { scl = NetworkStatusText.SclStatements(src).ToLookup(x => x.Network, x => x.Statement); }
        catch { /* statements only for SCL text */ }
        Dictionary<string, string>? names = null;
        var result = new List<NetworkStatus>();
        for (int i = 0; i < src.Networks.Count; i++)
        {
            var net = src.Networks[i];
            string lang = (string?)net.Attribute("Lang") ?? "";
            int cu = int.TryParse((string?)net.Attribute("RefID"), out int r) ? r : i + 1;
            var vals = byCu.GetValueOrDefault(cu) ?? new List<ElementValue>();
            var byUid = vals.GroupBy(v => v.ElementId).ToDictionary(g => g.Key, g => g.ToList());
            bool? executed = vals.Count == 0 ? null : vals.Any(v => v.Valid);
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (flg is not null)
                result.Add(new NetworkStatus(i + 1, lang, executed, 0, Elements(flg, byUid, src), Array.Empty<StatementStatus>()));
            else if (lang.StartsWith("STL", StringComparison.Ordinal))
            {
                names ??= Blocks.ReferenceNames.Parse(src.IntRefData);
                var lines = Lines(net, byUid, names, src.IntRefData, out bool any);
                result.Add(new NetworkStatus(i + 1, lang, vals.Count == 0 ? null : any, 0, lines, Array.Empty<StatementStatus>()));
            }
            else
                result.Add(new NetworkStatus(i + 1, lang, executed, 0, Array.Empty<ElementStatus>(),
                    scl is null ? Array.Empty<StatementStatus>() : Statements(scl[i + 1], byUid, src)));
        }
        return result;
    }

    private static ElementValue? One(Dictionary<string, List<ElementValue>> byUid, string uid, string? key = null) =>
        byUid.TryGetValue(uid, out var l) ? (key is null ? l.FirstOrDefault(v => v.Key.Length == 0) ?? l[0] : l.FirstOrDefault(v => v.Key == key)) : null;

    private static string Text(ElementValue v) => !v.Valid ? "-" : v.TypeName == "Bool" ? (v.Bool == true ? "TRUE" : "FALSE")
        // a Real shows with single precision, like TIA (0.07, not 0.07000000029802322)
        : v.TypeName == "Real" && double.TryParse(v.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)
            ? ((float)d).ToString(System.Globalization.CultureInfo.InvariantCulture) : v.Text;

    /// <summary>One element per STL statement: the RLO and the value of its operand (keys RLO_INFO and
    /// OPERAND_INFO), and the additional value of the statement (EXTRA_INFO).</summary>
    private static List<ElementStatus> Lines(XElement net, Dictionary<string, List<ElementValue>> byUid, Dictionary<string, string> names, XElement? intRef, out bool any)
    {
        var statements = net.Elements().FirstOrDefault(e => e.Name.LocalName == "Statements")?.Elements().Where(e => e.Name.LocalName == "Statement").ToList() ?? [];
        var text = Blocks.StlRenderer.EditorLines(net, names, intRef);
        static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
        string Instruction(int i) => (string?)Child(statements[i], "Token")?.Attribute("DispName") ?? "";
        List<ElementValue> Own(int i) => byUid.GetValueOrDefault((string?)statements[i].Attribute("UId") ?? "") ?? [];
        // A constant has a value whether its statement ran or not: the statement ran when the next one did, or for a jump
        // the one before it.
        bool? Ran(int i, int step = 0)
        {
            if (i < 0 || i >= statements.Count) return null;
            var recorded = Own(i).Where(v => v.Source is not ("const" or "IConstant")).ToList();
            if (recorded.Count > 0) return recorded.Any(v => v.Valid);
            bool jump = Instruction(i) is ['J', ..] or ['B', 'E', ..] or "LOOP";
            if (step == 0) step = jump ? -1 : 1;
            if (step > 0 ? jump : Child(statements[i], "Label") is not null) return null;
            if (step < 0 && i > 0 && Instruction(i - 1) is "JU" or "BE" or "BEU" or "JL") return null;
            return Ran(i + step, step);
        }
        any = false;
        var list = new List<ElementStatus>();
        for (int i = 0; i < statements.Count; i++)
        {
            var own = Own(i);
            bool ran = own.Count > 0 && Ran(i) != false;
            any |= ran && own.Any(v => v.Valid);
            var rlo = own.FirstOrDefault(v => v.Key == "RLO_INFO");
            var ops = new List<(string, string, string)>();
            if (ran && own.FirstOrDefault(v => v.Key == "OPERAND_INFO") is { Valid: true } value)
                ops.Add(("operand", names.GetValueOrDefault((string?)Child(statements[i], "OpdAccess")?.Attribute("RefId") ?? "") ?? "", Text(value)));
            if (ran && own.FirstOrDefault(v => v.Key.StartsWith("EXTRA_INFO", StringComparison.Ordinal)) is { Valid: true } extra)
                ops.Add(("extra", "", Text(extra)));
            list.Add(new ElementStatus((string?)statements[i].Attribute("UId") ?? "", Instruction(i), text[i].Split('\n')[0], null,
                ran && rlo is { Valid: true } ? rlo.Bool : null, ops));
        }
        return list;
    }

    private static List<ElementStatus> Elements(XElement flg, Dictionary<string, List<ElementValue>> byUid, BlockSource src)
    {
        // the operand behind an operand connection, by the name it has in the block
        var access = (flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements() ?? [])
            .Where(p => p.Attribute("UId") is not null).GroupBy(p => (string)p.Attribute("UId")!).ToDictionary(g => g.Key, g => g.First());
        string Name(string? refId) => refId is not null && src.Operands.TryGetValue(refId, out var o) ? o.Constant ?? o.Name : "";
        string OperandName(string oref) => access.TryGetValue(oref, out var a) ? Name((string?)a.Attribute("RefId")) : "";
        var ns = flg.Name.Namespace;
        var parts = flg.Element(ns + "Parts")?.Elements().Where(p => p.Name.LocalName is "Part" or "CRef" or "LRef").ToList() ?? new();
        var wires = flg.Element(ns + "Wires")?.Elements(ns + "Wire").ToList() ?? new();
        // pin -> (wire uid, wire has power rail, operand reference uid)
        var pinWire = new Dictionary<(string, string), (string Wire, bool Rail, string? ORef)>();
        foreach (var w in wires)
        {
            string wid = (string?)w.Attribute("UId") ?? "";
            bool rail = w.Elements().Any(c => c.Name.LocalName == "Powerrail");
            string? oref = w.Elements().FirstOrDefault(c => c.Name.LocalName is "OCon" or "IdentCon")?.Attribute("UId")?.Value;
            foreach (var pc in w.Elements().Where(c => c.Name.LocalName == "PCon"))
                pinWire[((string?)pc.Attribute("UId") ?? "", (string?)pc.Attribute("PinName") ?? "")] = (wid, rail, oref);
        }
        bool? B(ElementValue? v) => v is { Valid: true } ? v.Bool : null;
        var list = new List<ElementStatus>();
        foreach (var p in parts)
        {
            string uid = (string?)p.Attribute("UId") ?? "";
            string gate = p.Name.LocalName is "CRef" or "LRef" ? p.Name.LocalName : (string?)p.Attribute("Gate") ?? "";
            var pins = pinWire.Keys.Where(k => k.Item1 == uid).Select(k => k.Item2).ToList();
            bool? powerIn = null, powerOut = null;
            if (PowerInPins.FirstOrDefault(n => pins.Contains(n) && pinWire[(uid, n)].ORef is null) is { } pi)
            {
                var (w, rail, _) = pinWire[(uid, pi)];
                powerIn = B(One(byUid, w)) ?? (rail && byUid.Values.SelectMany(x => x).Any(v => v.Valid) ? true : null);
            }
            powerIn ??= B(One(byUid, uid, "InValue"));
            if (PowerOutPins.FirstOrDefault(n => pins.Contains(n) && pinWire[(uid, n)].ORef is null) is { } po)
                powerOut = B(One(byUid, pinWire[(uid, po)].Wire));
            powerOut ??= B(One(byUid, uid, "OutValue")) ?? B(One(byUid, uid));
            var ops = new List<(string, string, string)>();
            foreach (var pin in pins)
                if (pinWire[(uid, pin)].ORef is { } oref)
                {
                    var v = One(byUid, oref) ?? One(byUid, pinWire[(uid, pin)].Wire);
                    // like TIA: the value is drawn at the operand, only when recorded; a struct pin
                    // (not watched by the program status) and a code point not reached show no value
                    if (v is { Valid: true }) ops.Add((pin, OperandName(oref), Text(v)));
                }
            bool negated = p.Elements().Any(c => c.Name.LocalName == "Negated");
            string text = gate switch
            {
                "Contact" => negated ? "NC contact" : "NO contact",
                "Coil" => "Coil", "SCoil" or "SetCoil" => "Set coil", "RCoil" or "ResetCoil" => "Reset coil",
                "PContact" => "P edge", "NContact" => "N edge", "NotContact" or "Not" => "NOT",
                "A" => "AND", "O" => "OR", "X" => "XOR",
                "CRef" => "Call " + Name((string?)p.Elements().FirstOrDefault(c => c.Name.LocalName == "CodeBlock")?.Attribute("RefId") ?? (string?)p.Attribute("RefId")),
                "LRef" => "Instruction " + Name((string?)p.Attribute("RefId")),
                "Eq" => "Compare ==", "Ne" => "Compare <>", "Gt" => "Compare >", "Ge" => "Compare >=", "Lt" => "Compare <", "Le" => "Compare <=",
                _ => gate.ToUpperInvariant(),
            };
            list.Add(new ElementStatus(uid, gate, text, powerIn, powerOut, ops));
        }
        return list;
    }

    private static List<StatementStatus> Statements(IEnumerable<SclStatement> stmts, Dictionary<string, List<ElementValue>> byUid, BlockSource src)
    {
        string Name(string r) => src.Operands.TryGetValue(r, out var o) ? o.Constant ?? o.Name : r;
        var list = new List<StatementStatus>();
        foreach (var st in stmts)
        {
            var own = st.UIds.Where(byUid.ContainsKey).SelectMany(u => byUid[u]).ToList();
            bool executed = own.Any(v => v.Valid);
            var reads = new List<(string, string)>();
            (string, string)? target = null;
            foreach (var (uid, refId) in st.UIdRefs)
            {
                if (One(byUid, uid) is not { } v) continue;
                if (refId == st.Target && target is null) target = (Name(refId), Text(v));
                else if (!reads.Any(x => x.Item1 == Name(refId))) reads.Add((Name(refId), Text(v)));
            }
            list.Add(new StatementStatus(st, executed || own.Count == 0, null, reads, target));
        }
        return list;
    }
}
