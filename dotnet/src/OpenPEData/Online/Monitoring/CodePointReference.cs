using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpenPEData.Online.Monitoring;

/// <summary>One value the TIA Portal editor reads for a language element, taken from the compiler's debug information.</summary>
/// <param name="Network">Compile unit id = RefID attribute of the network (not its position).</param>
/// <param name="ElementId">UId of the LAD/FBD part, wire or access, or of the SCL/STL token.</param>
/// <param name="Role">InValue, OutValue, RLO_INFO, OPERAND_INFO … (empty in LAD/FBD); "calc" when the element's state is
/// computed by the editor from this value (and others).</param>
/// <param name="CodePoint">Code point (sac) at which TIA records the value.</param>
/// <param name="AddressKey">Canonical location "area:bitOffset" as in <see cref="OperandAddress.Key"/>; null for registers,
/// pointers and immediates, which are never read.</param>
/// <param name="Location">The address as written in the debug information (for the report).</param>
internal sealed record ReferenceValue(int Network, string ElementId, string Role, uint CodePoint, string? AddressKey, string Location);

/// <summary>A deviation between the measuring plan of the model and the reference.</summary>
/// <param name="Kind">network-start, statement-start, moved (same operand, other code point), missing (TIA records the
/// operand at a point the model does not), extra (the model records an operand TIA does not record in this network).</param>
internal sealed record PositionDeviation(string Kind, int Network, string What, string Model, string Reference)
{
    /// <summary>Language of the network (LAD/FBD, SCL, STL), empty for block-level findings.</summary>
    public string Language { get; init; } = "";

    /// <summary>
    /// True when the model records something at another code point than TIA (or labels a call point wrongly).
    /// False for differences in WHAT is recorded: "extra" (the model records an operand TIA shows from a register or
    /// derives) and "missing" (TIA records an operand the model cannot address or does not show).
    /// </summary>
    public bool IsPositionError => Kind is not ("extra" or "missing" or "instruction-call");

    public override string ToString() => $"{Kind,-15} NW{Network,-3} {What}: model {Model}, TIA {Reference}";
}

/// <summary>
/// Ground truth for the POSITION of the measuring points: the debug information the TIA compiler stores in the project
/// for every block. It states for every
/// language element at which code point (sac) which address is recorded, plus the statement break points.
/// The CPU serves the same document as block attribute 2589 (FunctionalObject.DebugInfo, see
/// <see cref="OpenPEData.Online.Blocks.BlockSource.DebugInfoXml"/>). It also verifies the structural code point model
/// offline.
/// </summary>
internal sealed class CodePointReference
{
    public List<ReferenceValue> Values { get; } = new();
    /// <summary>Statement / network break points: (network, element UId, code point).</summary>
    public List<(int Network, string ElementId, uint CodePoint)> BreakPoints { get; } = new();
    /// <summary>Instructions that access an operand (ReverseLookup): (network, element UId, code address). Not triggers.</summary>
    public List<(int Network, string ElementId, uint Address)> Accesses { get; } = new();

    /// <summary>Block calls (CallPathTrigger): the code point right after the call instruction (the return point).</summary>
    public List<(int Network, string ElementId, uint ReturnPoint)> Calls { get; } = new();

    /// <summary>All code points the debug information uses as triggers.</summary>
    public SortedSet<uint> TriggerPoints { get; } = new();

    public static CodePointReference Parse(string debugInfoXml)
    {
        var r = new CodePointReference();
        var root = XElement.Parse(debugInfoXml.Trim().TrimEnd('\0'));
        static string A(XElement e, string n) => (string?)e.Attribute(n) ?? "";
        var values = new Dictionary<string, (uint Sac, string? Key, string Loc)>();
        // A value can be derived by the editor from other values (CalculatorRef → Calculator with references to
        // debug values: src1/src2 of IAnd/IOr/ICompare, value of INot, cur/save of edges, age of IConstant …).
        var calcOf = new Dictionary<string, string>();          // debug value id → calculator id
        var calcRefs = new Dictionary<string, List<string>>();  // calculator id → debug value ids
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Calculator"))
            calcRefs[A(c, "id")] = c.Attributes()
                .Where(a => a.Name.LocalName is not ("name" or "id" or "type" or "relation") && !a.IsNamespaceDeclaration &&
                            !(a.Name.LocalName == "value" && A(c, "name") == "IConstant") && a.Value.All(char.IsDigit) && a.Value.Length > 0)
                .Select(a => a.Value).ToList();
        foreach (var dv in root.Descendants().Where(e => e.Name.LocalName == "DebugValue"))
        {
            var addr = dv.Elements().FirstOrDefault(e => e.Name.LocalName == "Addr");
            if (addr is null)
            {
                if (dv.Elements().FirstOrDefault(e => e.Name.LocalName == "CalculatorRef") is { } cr) calcOf[A(dv, "id")] = A(cr, "id");
                continue;
            }
            var loc = addr.Elements().FirstOrDefault();
            if (loc is null) continue;
            uint sac = uint.Parse(A(addr, "sac"));
            string? key = loc.Name.LocalName switch
            {
                "DataBlock" => $"DB{A(loc, "blockNumber")}:{A(loc, "bitOffset")}",
                "Direct" => A(loc, "area") switch { "Memory" => "M", "Input" => "I", "Output" => "Q", _ => null } is { } a
                    ? $"{a}:{A(loc, "bitOffset")}" : null,
                // pointer 4 of the block = the FB's own instance
                "Indirect" when A(loc, "pointerScope") == "NativeBlock" && A(loc, "pointerNumber") == "4" => $"DI:{A(loc, "bitOffset")}",
                _ => null,
            };
            string text = loc.Name.LocalName + " " + string.Join(" ", loc.Attributes()
                .Where(a => a.Name.LocalName is not ("typeSafe" or "granted")).Select(a => $"{a.Name.LocalName}={a.Value}"));
            values[A(dv, "id")] = (sac, key, text);
        }
        IEnumerable<string> Resolve(string id, HashSet<string> seen)
        {
            if (!seen.Add(id)) yield break;
            if (values.ContainsKey(id)) { yield return id; yield break; }
            if (calcOf.TryGetValue(id, out var c) && calcRefs.TryGetValue(c, out var refs))
                foreach (var x in refs.SelectMany(x => Resolve(x, seen))) yield return x;
        }
        foreach (var le in root.Descendants().Where(e => e.Name.LocalName == "LanguageElement"))
            foreach (var me in le.Elements().Where(e => e.Name.LocalName == "MonitoringElement"))
            {
                string dvRef = A(me, "debugValueRef");
                bool direct = values.ContainsKey(dvRef);
                foreach (var id in Resolve(dvRef, new HashSet<string>()))
                {
                    var v = values[id];
                    r.Values.Add(new ReferenceValue(int.Parse(A(le, "cuId")), A(le, "elementId"), direct ? A(me, "key") : "calc", v.Sac, v.Key, v.Loc));
                    r.TriggerPoints.Add(v.Sac);
                }
            }
        foreach (var bp in root.Descendants().Where(e => e.Name.LocalName == "BreakPoint"))
        {
            r.BreakPoints.Add((int.Parse(A(bp, "cuId")), A(bp, "elementId"), uint.Parse(A(bp, "sac"))));
            r.TriggerPoints.Add(uint.Parse(A(bp, "sac")));
        }
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Call" && e.Attribute("sac") is not null))
            r.Calls.Add((int.Parse(A(c, "cuId")), A(c, "elementId"), uint.Parse(A(c, "sac"))));
        foreach (var op in root.Descendants().Where(e => e.Name.LocalName == "Operand" && e.Attribute("sac") is not null))
            r.Accesses.Add((int.Parse(A(op, "cuId")), A(op, "elementId"), uint.Parse(A(op, "sac"))));
        return r;
    }

    /// <summary>
    /// Compare the measuring plan of <paramref name="monitor"/> (all networks) with this reference.
    /// Returns the deviations; an empty list means every operand is recorded exactly where TIA records it.
    /// </summary>
    public List<PositionDeviation> Compare(BlockMonitor monitor)
    {
        var dev = new List<PositionDeviation>();
        monitor.BuildJobs();
        var plan = monitor.MeasuringPoints;
        static string Hex(IEnumerable<uint> cps) => string.Join("/", cps.Distinct().OrderBy(c => c).Select(c => $"0x{c:X}"));

        // every trigger of the reference must be a code point the CPU confirmed
        var cps = monitor.CodePoints.ToHashSet();
        foreach (var t in TriggerPoints.Where(t => !cps.Contains(t)))
            dev.Add(new PositionDeviation("unknown-point", 0, $"0x{t:X}", "not a probed code point", "trigger"));

        // block calls: the return points (call conditions) and, one point before each, the before-call point that is
        // never a trigger for an FC without parameters (CPU STOP on FW V2.9)
        var returns = monitor.CallSites().Select(c => c.ReturnCodePoint).ToHashSet();
        var refReturns = Calls.Select(c => c.ReturnPoint).ToHashSet();
        foreach (uint c in refReturns.Where(c => !returns.Contains(c)))
            dev.Add(new PositionDeviation("instruction-call", 0, "call of an instruction with instance (R_TRIG, CTU …)", "not listed as a block call", $"0x{c:X}"));
        foreach (uint c in returns.Where(c => !refReturns.Contains(c)))
            dev.Add(new PositionDeviation("call-return", 0, "block call", $"0x{c:X}", "no call here"));
        var ordered = monitor.CodePoints.ToList();
        foreach (uint d in monitor.DangerousCodePoints)
        {
            int i = ordered.IndexOf(d);
            if (i < 0 || i + 1 >= ordered.Count || !refReturns.Contains(ordered[i + 1]))
                dev.Add(new PositionDeviation("before-call", 0, "point before a parameterless FC call", $"0x{d:X}", "not right before a call"));
        }

        var sclStatements = monitor.SclPoints().ToList();
        foreach (var (net, cu, lang, start, _) in monitor.NetworkPoints())
        {
            var refVals = Values.Where(v => v.Network == cu).ToList();
            var refBps = BreakPoints.Where(b => b.Network == cu).ToList();
            int devStart = dev.Count;
            // SCL: the first break point of the network is its start. (LAD/FBD has no break points, its positions are
            // covered operand by operand below; STL has break points only on lines that begin at a new point.)
            if (lang == "STL")
                foreach (var (_, uid, text, cp) in monitor.StlLinePoints().Where(l => l.Network == net))
                    foreach (var bp in refBps.Where(b => b.ElementId == uid && b.CodePoint != cp))
                        dev.Add(new PositionDeviation("statement-start", net, text, $"0x{cp:X}", $"0x{bp.CodePoint:X}"));
            if (lang == "SCL" && refBps.Count > 0 && refBps.Min(b => b.CodePoint) != start)
                dev.Add(new PositionDeviation("network-start", net, lang, $"0x{start:X}", $"0x{refBps.Min(b => b.CodePoint):X}"));
            var stmts = monitor.SclStatements().Where(s => s.Network == net).Select(s => s.Statement).ToList();
            SclStatement? StatementOf(string elementId) => stmts.FirstOrDefault(s => s.UIds.Contains(elementId));

            if (lang == "SCL")
            {
                // statement start = break point on one of the statement's own tokens
                foreach (var st in stmts)
                {
                    var bps = refBps.Where(b => st.UIds.Contains(b.ElementId)).Select(b => b.CodePoint).ToList();
                    var starts = sclStatements.Where(s => s.Network == net && s.Statement == st && s.Role == "start").Select(s => s.CodePoint).ToList();
                    if (bps.Count == 0 || starts.Count == 0) continue;
                    if (!bps.Contains(starts[0]))
                        dev.Add(new PositionDeviation("statement-start", net, st.Text, Hex(starts), Hex(bps)));
                }
            }

            // operands: same address must be recorded at the same code points
            var mine = plan.Where(p => p.Network == net && p.AddressKey is not null).ToList();
            var theirs = refVals.Where(v => v.AddressKey is not null).ToList();
            if (lang == "SCL")
            {
                foreach (var g in mine.GroupBy(p => (p.Statement, p.AddressKey, p.Role)))
                {
                    var st = g.Key.Statement;
                    string role = g.Key.Role == "write" ? "OutValue" : "InValue";
                    var refs = theirs.Where(v => v.AddressKey == g.Key.AddressKey && v.Role == role && st is not null && st.UIds.Contains(v.ElementId))
                        .Select(v => v.CodePoint).ToHashSet();
                    string what = $"{g.First().Name} ({g.Key.Role}) in `{st?.Text}`";
                    var own = g.Select(p => p.TiaCodePoint ?? p.CodePoint).ToHashSet();
                    if (refs.Count == 0) dev.Add(new PositionDeviation("extra", net, what, Hex(own), "not recorded"));
                    else if (own.SetEquals(refs)) { }
                    // a value the compiler still holds in a register from an earlier statement: TIA shows that earlier
                    // record; reading the operand again at the statement start gives the same value
                    else if (g.Key.Role == "read" && refs.All(r => r < own.Min()))
                        dev.Add(new PositionDeviation("extra", net, what, Hex(own), "reused from " + Hex(refs)));
                    else dev.Add(new PositionDeviation("moved", net, what, Hex(own), Hex(refs)));
                }
                foreach (var g in theirs.Where(v => v.Role is "InValue" or "OutValue").GroupBy(v => (St: StatementOf(v.ElementId), v.AddressKey, v.Role)))
                {
                    string role = g.Key.Role == "OutValue" ? "write" : "read";
                    if (g.Key.St is null) { dev.Add(new PositionDeviation("unmapped", net, $"element {g.First().ElementId} {g.Key.AddressKey}", "-", Hex(g.Select(v => v.CodePoint)))); continue; }
                    if (!mine.Any(p => p.Statement == g.Key.St && p.AddressKey == g.Key.AddressKey && p.Role == role))
                        dev.Add(new PositionDeviation("missing", net, $"{g.Key.AddressKey} ({role}) in `{g.Key.St.Text}`", "not recorded", Hex(g.Select(v => v.CodePoint))));
                }
            }
            else
            {
                foreach (var g in mine.GroupBy(p => p.AddressKey))
                {
                    var refs = theirs.Where(v => v.AddressKey == g.Key).Select(v => v.CodePoint).ToHashSet();
                    var own = g.Select(p => p.TiaCodePoint ?? p.CodePoint).ToHashSet();
                    string what = $"{g.First().Name} [{g.Key}]";
                    if (refs.Count == 0) dev.Add(new PositionDeviation("extra", net, what, Hex(own), "not recorded"));
                    else if (!refs.IsSubsetOf(own)) dev.Add(new PositionDeviation("moved", net, what, Hex(own), Hex(refs)));
                    else if (!own.SetEquals(refs)) dev.Add(new PositionDeviation("extra", net, what, Hex(own.Except(refs)), "only " + Hex(refs)));
                }
                foreach (var g in theirs.GroupBy(v => v.AddressKey))
                    if (!mine.Any(p => p.AddressKey == g.Key))
                        dev.Add(new PositionDeviation("missing", net, $"[{g.Key}]", "not recorded", Hex(g.Select(v => v.CodePoint))));
            }
            for (int i = devStart; i < dev.Count; i++) dev[i] = dev[i] with { Language = lang };
        }
        return dev;
    }

    /// <summary>Text report: every code point with what the reference and the model place there.</summary>
    public string Describe(BlockMonitor monitor)
    {
        monitor.BuildJobs();
        var nwOf = monitor.NetworkPoints().ToDictionary(n => n.RefId, n => n.Network);
        int Nw(int cu) => nwOf.TryGetValue(cu, out int n) ? n : -cu;
        var sb = new StringBuilder();
        var scl = monitor.SclPoints().ToList();
        string Stmt(int cu, string el) => nwOf.TryGetValue(cu, out int n) &&
            scl.FirstOrDefault(p => p.Network == n && p.Statement.UIds.Contains(el)).Statement is { } st ? $" `{st.Text}`" : "";
        foreach (uint cp in monitor.CodePoints)
        {
            foreach (var p in scl.Where(p => p.CodePoint == cp))
                sb.AppendLine($"       {"",-14} model {p.Role,-6} `{p.Statement.Text}`");
            monitor.CodePointKinds.TryGetValue(cp, out var kind);
            var bps = BreakPoints.Where(b => b.CodePoint == cp).Select(b => $"BP nw{Nw(b.Network)}#{b.ElementId}{Stmt(b.Network, b.ElementId)}");
            var vals = Values.Where(v => v.CodePoint == cp).GroupBy(v => (v.Network, v.AddressKey ?? v.Location))
                .Select(g => $"nw{Nw(g.Key.Network)} {g.Key.Item2}");
            var mine = monitor.MeasuringPoints.Where(p => p.CodePoint == cp).Select(p => $"nw{p.Network} {p.AddressKey}").Distinct();
            sb.AppendLine($"0x{cp:X4} {kind ?? "?",-14} TIA: {string.Join(", ", bps.Concat(vals))}");
            sb.AppendLine($"       {"",-14} own: {string.Join(", ", mine)}");
        }
        return sb.ToString();
    }
}
