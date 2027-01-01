using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>One debug value that is read: the location of a DebugValue at its code point, encoded for a watch job.</summary>
internal sealed record DebugWatchValue(string Id, uint Sac, OperandAddress Address, OperandSize Size);

/// <summary>What the editor shows for one language element (a LAD/FBD part or wire, an SCL/STL token).</summary>
/// <param name="Network">Compile unit id (cuId) of the network.</param>
/// <param name="ElementId">UId of the element in the network.</param>
/// <param name="Key">MonitoringElement key (InValue, OutValue, Index(RefId(n)) …), empty when the element has one value.</param>
/// <param name="TypeName">Data type of the value (Bool, Int, Real …) from the MonitoringElement type.</param>
/// <param name="Valid">False when the value was not recorded in this sample (code point not reached, not observable).</param>
/// <param name="Bool">The state of a Bool value (TIA: solid green / dashed blue).</param>
/// <param name="Text">TIA-like display text; "-" when not valid.</param>
/// <param name="Source">"read" (recorded operand), "rlo" (stamp), "const", or the calculator name.</param>
internal sealed record ElementValue(int Network, string ElementId, string Key, string TypeName, bool Valid, bool? Bool,
                                  string Text, string Source);

/// <summary>
/// Program status the way TIA builds it, entirely from the compiler debug information the CPU serves (attribute 2589):
/// the watch triggers and operands (<see cref="Plan"/>, <see cref="BuildJobs"/>) and, from
/// the recorded samples, the value of every language element including the values the editor computes itself
/// (Calculators: IAnd, IOr, IXor, INot, ICompare, IConstant, IFp, IFn, ICall, IAdd, ISub, IMul; <see cref="Evaluate"/>).
/// </summary>
internal sealed class DebugInfoWatch
{
    private sealed record Dv(string Id, int BitSize, string Type, uint? Sac, XElement? Location, string? CalcId, string Output = "");
    private sealed record Elem(int Network, string ElementId, string Key, string TypeName, string DvRef);

    private readonly Dictionary<string, Dv> _values = new();
    private readonly Dictionary<string, XElement> _calcs = new();
    private readonly List<Elem> _elems = new();
    private readonly List<uint> _breakPoints = new();

    /// <summary>Debug values grouped by code point, in code point order (built by <see cref="Parse"/>).</summary>
    public List<(uint Sac, List<DebugWatchValue> Values)> Plan { get; private set; } = new();

    /// <summary>Locations that cannot be encoded, one text per location (form, scope/area, bit size).</summary>
    public List<string> Skipped { get; } = new();

    public int ElementCount => _elems.Count;

    /// <summary>A struct the program status does not watch: debug value id, code point, location, size, type name.</summary>
    public sealed record StructValue(string Id, uint Sac, XElement Location, int BitSize, string TypeName);

    /// <summary>One scalar member of a struct, located like the struct (same area / pointer), absolute bit offset.</summary>
    public sealed record StructMember(string Name, int BitOffset, int BitSize, string TypeName);

    private readonly List<StructValue> _structs = new();
    private readonly Dictionary<string, List<(StructMember M, string Id)>> _expanded = new();
    private SortedDictionary<uint, List<DebugWatchValue>> _by = new();

    /// <summary>Structs at block pins and in moves (not watched by the program status, like TIA).</summary>
    public IReadOnlyList<StructValue> Structs => _structs;

    /// <summary>
    /// Watch one struct the way TIA's "Monitor value" tab does: every scalar member is an operand
    /// of its own at the struct's code point, located like the struct with the member's bit offset. Members whose form
    /// cannot be encoded are left out. Returns the number of members added; rebuild the jobs afterwards.
    /// </summary>
    public int ExpandStruct(string debugValueId, IEnumerable<StructMember> members)
    {
        var sv = _structs.FirstOrDefault(x => x.Id == debugValueId) ?? throw new ArgumentException($"no struct debug value {debugValueId}");
        if (!_by.TryGetValue(sv.Sac, out var list)) _by[sv.Sac] = list = new();
        var done = _expanded[debugValueId] = new();
        foreach (var m in members)
        {
            if (m.BitOffset < StructBase(sv) || m.BitOffset + m.BitSize > StructBase(sv) + sv.BitSize) continue;
            var loc = new XElement(sv.Location);
            loc.SetAttributeValue("bitOffset", m.BitOffset);
            if (OperandAddress.FromDebugLocation(loc, m.BitSize, "IsSimple") is not { } enc) continue;
            string id = $"{debugValueId}.{m.Name}";
            _values[id] = new Dv(id, m.BitSize, "IsSimple", sv.Sac, loc, null);
            list.Add(new DebugWatchValue(id, sv.Sac, enc.Address, enc.Size));
            done.Add((m, id));
        }
        Plan = _by.Select(kv => (kv.Key, kv.Value)).ToList();
        return done.Count;
    }

    static int StructBase(StructValue sv) => int.TryParse(A(sv.Location, "bitOffset"), out int b) ? b : 0;

    static string A(XElement e, string n) => (string?)e.Attributes().FirstOrDefault(a => a.Name.LocalName == n) ?? "";

    public static DebugInfoWatch Parse(string debugInfoXml)
    {
        var w = new DebugInfoWatch();
        var root = XElement.Parse(debugInfoXml.Trim().TrimEnd('\0'));
        var by = new SortedDictionary<uint, List<DebugWatchValue>>();
        foreach (var le in root.Descendants().Where(e => e.Name.LocalName == "LanguageElement"))
            foreach (var me in le.Elements().Where(e => e.Name.LocalName == "MonitoringElement"))
                w._elems.Add(new Elem(int.TryParse(A(le, "cuId"), out int cu) ? cu : 0, A(le, "elementId"), A(me, "key"),
                                      TypeNameOf(A(me, "type")), A(me, "debugValueRef")));
        var typeOf = w._elems.GroupBy(e => e.DvRef).ToDictionary(g => g.Key, g => g.Select(e => e.TypeName).ToHashSet());
        foreach (var dv in root.Descendants().Where(e => e.Name.LocalName == "DebugValue"))
        {
            string id = A(dv, "id");
            int bits = int.TryParse(A(dv, "bitSize"), out int bs) ? bs : 0;
            if (dv.Elements().FirstOrDefault(e => e.Name.LocalName == "CalculatorRef") is { } cr)
            {
                w._values[id] = new Dv(id, bits, A(dv, "type"), null, null, A(cr, "id"), A(cr, "name"));
                continue;
            }
            var addr = dv.Elements().FirstOrDefault(e => e.Name.LocalName == "Addr");
            var loc = addr?.Elements().FirstOrDefault();
            if (addr is null || loc is null || !uint.TryParse(A(addr, "sac"), out uint sac)) continue;
            w._values[id] = new Dv(id, bits, A(dv, "type"), sac, loc, null);
            if (IsRlo(loc))
            {
                // the RLO is not an operand: it comes with the trigger stamp of this code point
                if (!by.ContainsKey(sac)) by[sac] = new();
                continue;
            }
            if (loc.Name.LocalName is "Immediate" or "ImmediateLong") continue;   // constant, never watched
            // A complex value is a struct unless the editor shows it as one of the system types TIA watches whole (DTL).
            // TIA does not watch structs in the program status, of any size;
            // its "Monitor value" tab expands one on request (ExpandStruct).
            bool isStruct = A(dv, "type") == "IsComplex" && bits > 1 && !(typeOf.TryGetValue(id, out var ts) && ts.Contains("DTL"));
            if (isStruct)
            {
                w._structs.Add(new StructValue(id, sac, loc, bits, typeOf.TryGetValue(id, out var st) ? string.Join("/", st) : ""));
                w.Skipped.Add($"{loc.Name.LocalName}/{bits} struct @0x{sac:X}");
                continue;
            }
            if (OperandAddress.FromDebugLocation(loc, bits, A(dv, "type")) is { } enc)
            {
                if (!by.TryGetValue(sac, out var l)) by[sac] = l = new();
                l.Add(new DebugWatchValue(id, sac, enc.Address, enc.Size));
            }
            else if (loc.Name.LocalName == "Indirect" || loc.Name.LocalName == "DataBlock")
                w.Skipped.Add($"{loc.Name.LocalName}/{bits} {A(dv, "type")} @0x{sac:X} " +
                              string.Join(" ", loc.Attributes().Select(a => $"{a.Name.LocalName}={a.Value}")));
            else w.Skipped.Add(loc.Name.LocalName + "/" + ((string?)loc.Attribute("scope") ?? (string?)loc.Attribute("area") ?? "") + "/" +
                               bits + (A(dv, "type") is "IsSimple" or "" ? "" : " " + A(dv, "type")));
        }
        // statement break points are triggers too (TIA: executed marks per statement, no operands)
        foreach (var bp in root.Descendants().Where(e => e.Name.LocalName == "BreakPoint"))
            if (uint.TryParse(A(bp, "sac"), out uint bsac))
            {
                w._breakPoints.Add(bsac);
                if (!by.ContainsKey(bsac)) by[bsac] = new();
            }
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Calculator"))
            w._calcs[A(c, "id")] = c;
        w._by = by;
        w.Plan = by.Select(kv => (kv.Key, kv.Value)).ToList();
        return w;
    }

    /// <summary>The status word (OS, OV, CC 0, CC 1) an instruction leaves, not its result.</summary>
    static bool IsStatusWord(Dv dv, XElement calculator) => dv.Output == "STW" && A(calculator, "name") != "IGetStw";

    static bool IsRlo(XElement loc) =>
        loc.Name.LocalName == "Native" && A(loc, "scope") == "NativeGlobal" && A(loc, "location") == "SlotBit";

    /// <summary>Type name of a MonitoringElement type such as <c>{Scalar"33554433"Bool}</c> (last word; a length as in
    /// <c>String[20]</c> is left out).</summary>
    public static string TypeNameOf(string type)
    {
        var m = Regex.Match(type, "([A-Za-z_][A-Za-z0-9_]*)(?:\\[\\d+\\])?\\}*$");
        return m.Success ? m.Groups[1].Value : type;
    }

    /// <summary>Operands a CPU records at one code point; it rejects a job with more (0x…800B).</summary>
    private const int MaxOperandsPerTrigger = 50;

    /// <summary>
    /// The watch jobs for <paramref name="plan"/> (default: <see cref="Plan"/>), TIA layout, at most
    /// <paramref name="maxTriggers"/> triggers and <paramref name="maxOperands"/> operands per job; every operand's
    /// tag is its <see cref="DebugWatchValue"/>. Safety checks stay with the caller.
    /// </summary>
    public List<WatchJobLayout> BuildJobs(IReadOnlyList<(uint Sac, List<DebugWatchValue> Values)>? plan = null,
                                          int maxTriggers = 50, int maxOperands = 64)
    {
        var jobs = new List<WatchJobLayout>();
        var cur = new List<(uint Sac, List<DebugWatchValue> Values)>();
        void Flush()
        {
            if (cur.Count == 0) return;
            var b = new WatchJobBuilder { TiaLayout = true };
            foreach (var (sac, vals) in cur)
            {
                int t = b.AddTrigger(sac);
                foreach (var v in vals.DistinctBy(v => Convert.ToHexString(v.Address.Bytes) + "/" + v.Size.Bytes))
                    b.AddOperand(t, v.Address, v.Size, v);
            }
            jobs.Add(b.Build());
            cur = new();
        }
        // a code point with more values (a call with many parameters) is watched by several jobs
        foreach (var p in (plan ?? Plan).SelectMany(p => p.Values.Count <= MaxOperandsPerTrigger ? [p]
                     : p.Values.Chunk(MaxOperandsPerTrigger).Select(c => (p.Sac, Values: c.ToList()))))
        {
            if (cur.Exists(c => c.Sac == p.Sac) || cur.Count >= maxTriggers || cur.Sum(c => c.Values.Count) + p.Values.Count > maxOperands) Flush();
            cur.Add(p);
        }
        Flush();
        return jobs;
    }

    // ---- coverage (offline) ------------------------------------------------------------------------------------

    static readonly HashSet<string> ModelledCalculators = new()
    {
        "IConstant", "INot", "IAnd", "IOr", "IXor", "ICompare", "IFp", "IFn", "ICall", "IAdd", "ISub", "IMul",
        "IConvert", "IIn", "IGetStw", "ISclAgeDependentCalculator",
        // STL code the compiler knows is never executed: the
        // element never gets a value, the same as a statement that was not reached
        "IUnreachable",
    };

    /// <summary>
    /// Offline: can every element get a value? Counts the elements whose value comes only from encodable locations,
    /// the stamp RLO, constants and modelled calculators; the others with the first reason found (form or calculator).
    /// </summary>
    public (int Elements, int Observable, List<string> Missing) Coverage()
    {
        var memo = new Dictionary<string, string?>();
        string? Why(string id, HashSet<string> seen)
        {
            if (memo.TryGetValue(id, out var m)) return m;
            if (!seen.Add(id)) return null;
            string? r;
            if (!_values.TryGetValue(id, out var dv)) r = "no debug value";
            else if (dv.CalcId is { } cid)
            {
                if (!_calcs.TryGetValue(cid, out var c)) r = "no calculator";
                else if (IsStatusWord(dv, c)) r = "status word of " + A(c, "name");
                else if (!ModelledCalculators.Contains(A(c, "name"))) r = "calculator " + A(c, "name");
                else r = c.Attributes().Where(a => a.Name.LocalName is "src1" or "src2" or "value" or "cur" or "save" or "rloBeforeCall" or "callRlo" or "src" or "min" or "in" or "max" or "br" or "age")
                          .Where(a => A(c, "name") != "IConstant")
                          .Select(a => Why(a.Value, seen)).FirstOrDefault(x => x is not null);
            }
            else if (_structs.Any(x => x.Id == id)) r = dv.Location!.Name.LocalName + "/" + dv.BitSize + " struct IsComplex";
            else if (IsRlo(dv.Location!) || dv.Location!.Name.LocalName is "Immediate" or "ImmediateLong") r = null;
            else if (OperandAddress.FromDebugLocation(dv.Location!, dv.BitSize, dv.Type) is null)
                r = dv.Location!.Name.LocalName + "/" + (A(dv.Location!, "scope") is { Length: > 0 } s ? s : A(dv.Location!, "area")) + "/" + dv.BitSize +
                    (dv.Type is "IsSimple" or "" ? "" : " " + dv.Type);
            else r = null;
            memo[id] = r;
            return r;
        }
        var missing = new List<string>();
        int ok = 0;
        foreach (var e in _elems)
            if (Why(e.DvRef, new HashSet<string>()) is { } w) missing.Add(w); else ok++;
        return (_elems.Count, ok, missing);
    }

    // ---- evaluation --------------------------------------------------------------------------------------------

    /// <summary>A value during evaluation: raw bytes (recorded), a number, a real, a bool, or invalid.</summary>
    private readonly record struct V(bool Valid, bool? B = null, long? I = null, double? F = null, byte[]? Raw = null, string Source = "")
    {
        public static readonly V None = new(false);
    }

    /// <summary>
    /// The value of every language element from one sample of every job (same order as <see cref="BuildJobs"/>).
    /// Values of code points not reached are not valid; calculators are valid only when their inputs are (an AND with
    /// one valid FALSE input is FALSE, an OR with one valid TRUE input is TRUE).
    /// </summary>
    public List<ElementValue> Evaluate(IReadOnlyList<(WatchJobLayout Layout, WatchSample Sample)> samples)
    {
        var stamps = new Dictionary<uint, TriggerState>();
        var reads = new Dictionary<string, OperandValue>();   // sac/address/size → value
        foreach (var (layout, smp) in samples)
        {
            foreach (var t in layout.Triggers) stamps[t.CodePoint] = smp.Triggers[t.Index];
            foreach (var ov in smp.Operands)
                if (ov.Slot.Tag is DebugWatchValue d) reads[ReadKey(d.Sac, d.Address, d.Size)] = ov;
        }
        var cache = new Dictionary<string, V>();
        var result = new List<ElementValue>();
        foreach (var e in _elems)
        {
            var v = Value(e.DvRef, e.TypeName, stamps, reads, cache, new HashSet<string>());
            if (_expanded.TryGetValue(e.DvRef, out var members))
            {
                foreach (var (m, id) in members)
                {
                    var mv = Value(id, m.TypeName, stamps, reads, cache, new HashSet<string>());
                    result.Add(new ElementValue(e.Network, e.ElementId, (e.Key.Length > 0 ? e.Key + " " : "") + m.Name, m.TypeName,
                                                mv.Valid, mv.Valid ? Bool(mv) : null, Format(mv, m.TypeName), mv.Source));
                }
                continue;
            }
            // the status word itself is not recorded; for the basic math instructions it follows from their operands
            if (e.Key.StartsWith("EXTRA_INFO:STW", StringComparison.Ordinal) && StatusBits(e.DvRef, stamps, reads, cache) is { } bits)
                result.Add(new ElementValue(e.Network, e.ElementId, e.Key, e.TypeName, true, null, bits, A(_calcs[_values[e.DvRef].CalcId!], "name")));
            else
                result.Add(new ElementValue(e.Network, e.ElementId, e.Key, e.TypeName, v.Valid, v.Valid ? Bool(v) : null, Format(v, e.TypeName), v.Source));
        }
        return result;
    }

    /// <summary>The status bits of a math instruction, from its result: OV, CC 0 and CC 1, and OS when the instruction sets
    /// it (otherwise OS keeps the state it had, which is not recorded). Null when the value is no math instruction.</summary>
    private string? StatusBits(string id, Dictionary<uint, TriggerState> stamps, Dictionary<string, OperandValue> reads, Dictionary<string, V> cache)
    {
        if (!_values.TryGetValue(id, out var dv) || dv.CalcId is not { } cid || !_calcs.TryGetValue(cid, out var calc) || A(calc, "name") is not ("IAdd" or "ISub" or "IMul")) return null;
        string type = A(calc, "type");
        V a = Value(A(calc, "src1"), type, stamps, reads, cache, []), b = Value(A(calc, "src2"), type, stamps, reads, cache, []);
        return a.Valid && b.Valid && a.I is { } x && b.I is { } y ? StatusBits(A(calc, "name"), type, x, y) : null;
    }

    internal static string? StatusBits(string name, string type, long a, long b)
    {
        if (type is not ("Int" or "DInt")) return null;
        long exact = name switch { "IAdd" => a + b, "ISub" => a - b, _ => a * b };
        long wrapped = type == "Int" ? (short)exact : (int)exact;
        bool overflow = wrapped != exact;
        // a sum or difference out of range gives the sign of the result that is left, a product its own sign
        int sign = Math.Sign(name == "IMul" ? exact : wrapped);
        return (overflow ? "OS=1 OV=1" : "OV=0") + (sign < 0 ? " CC0=1 CC1=0" : sign > 0 ? " CC0=0 CC1=1" : " CC0=0 CC1=0");
    }

    static string ReadKey(uint sac, OperandAddress a, OperandSize s) => $"{sac}/{Convert.ToHexString(a.Bytes)}/{s.Bytes}";

    private V Value(string id, string typeName, Dictionary<uint, TriggerState> stamps, Dictionary<string, OperandValue> reads,
                    Dictionary<string, V> cache, HashSet<string> seen)
    {
        if (cache.TryGetValue(id, out var c)) return c;
        if (!seen.Add(id) || !_values.TryGetValue(id, out var dv)) return V.None;
        V r;
        if (dv.CalcId is { } cid) r = _calcs.TryGetValue(cid, out var calc) && !IsStatusWord(dv, calc) ? Calc(calc, typeName, stamps, reads, cache, seen) : V.None;
        else
        {
            var loc = dv.Location!;
            uint sac = dv.Sac!.Value;
            if (IsRlo(loc))
                r = stamps.TryGetValue(sac, out var st) && st.Executed ? new V(true, B: st.Rlo, Source: "rlo") : new V(false, Source: "not reached");
            else if (loc.Name.LocalName == "Immediate" && long.TryParse(A(loc, "value"), out long iv))
                r = new V(true, B: iv != 0, I: iv, Source: "const");
            else if (loc.Name.LocalName == "ImmediateLong")
                r = new V(true, Raw: Convert.FromHexString(A(loc, "value").Replace("-", "")), Source: "const");
            else if (_structs.Any(x => x.Id == id) || OperandAddress.FromDebugLocation(loc, dv.BitSize, dv.Type) is not { } enc)
                r = new V(false, Source: _structs.Any(x => x.Id == id) ? "struct" : "not watched");
            else if (!stamps.TryGetValue(sac, out var st2) || !reads.TryGetValue(ReadKey(sac, enc.Address, enc.Size), out var ov))
                r = new V(false, Source: "not in job");
            else if (!st2.Executed)
                r = new V(false, Source: "not reached");
            else if (!ov.IsValid)
                r = new V(false, Source: $"status {ov.Status:X2}");
            else r = FromRaw(ov, dv.BitSize == 1 ? "Bool" : typeName);
        }
        cache[id] = r;
        return r;
    }

    static V FromRaw(OperandValue ov, string typeName)
    {
        // 64-bit values of these jobs come big-endian,
        // unlike the length-form reads of the model path (OperandValue.AsSigned)
        long? i = ov.IsValid && ov.Raw.Length == 8 ? System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(ov.Raw) : ov.AsSigned;
        double? f = typeName switch
        {
            "Real" when ov.Raw.Length == 4 && i is { } x => BitConverter.Int32BitsToSingle((int)x),
            "LReal" when ov.Raw.Length == 8 && i is { } y => BitConverter.Int64BitsToDouble(y),
            _ => null,
        };
        if (i is { } u && IsUnsigned(typeName) && ov.Raw.Length < 8) i = u & (long)((1UL << (8 * ov.Raw.Length)) - 1);
        return new V(true, B: ov.Slot.Size.IsBool || typeName == "Bool" ? (ov.Raw[0] & 1) != 0 : null, I: i, F: f, Raw: ov.Raw, Source: "read");
    }

    static bool IsUnsigned(string t) => t is "USInt" or "UInt" or "UDInt" or "ULInt" or "Byte" or "Word" or "DWord" or "LWord" or "Char";

    private V Calc(XElement c, string typeName, Dictionary<uint, TriggerState> stamps, Dictionary<string, OperandValue> reads,
                   Dictionary<string, V> cache, HashSet<string> seen)
    {
        string name = A(c, "name"), type = A(c, "type") is { Length: > 0 } t ? t : typeName;
        V In(string attr) => Value(A(c, attr), type, stamps, reads, cache, seen);
        V Out(V v) => v with { Source = name };
        switch (name)
        {
            case "IConstant":
            {
                string s = A(c, "value");
                if (bool.TryParse(s, out bool b)) return new V(true, B: b, I: b ? 1 : 0, Source: name);
                if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return new V(true, B: l != 0, I: l, Source: name);
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return new V(true, F: d, Source: name);
                return V.None;
            }
            case "INot":
            {
                var v = In("value");
                if (!v.Valid) return V.None;
                return v.B is { } b && (type == "Bool" || v.I is null) ? Out(new V(true, B: !b, I: b ? 0 : 1)) : v.I is { } i ? Out(new V(true, I: ~i)) : V.None;
            }
            case "IAnd" or "IOr" or "IXor":
            {
                // AN, ON, XN: the second operand is negated
                string negated = A(c, "negated");
                if (negated is not ("" or "NegateSrc1" or "NegateSrc2")) return V.None;
                V Operand(string attr, string negate) => In(attr) is var v && negated != negate ? v
                    : v with { B = !v.B, I = type == "Bool" ? v.B is { } bit ? bit ? 0 : 1 : null : ~v.I };
                V a = Operand("src1", "NegateSrc1"), b = Operand("src2", "NegateSrc2");
                if (type == "Bool")
                {
                    if (name == "IAnd" && (a is { Valid: true, B: false } || b is { Valid: true, B: false })) return Out(new V(true, B: false, I: 0));
                    if (name == "IOr" && (a is { Valid: true, B: true } || b is { Valid: true, B: true })) return Out(new V(true, B: true, I: 1));
                    if (!a.Valid || !b.Valid || a.B is not { } x || b.B is not { } y) return V.None;
                    bool r = name switch { "IAnd" => x && y, "IOr" => x || y, _ => x ^ y };
                    return Out(new V(true, B: r, I: r ? 1 : 0));
                }
                if (!a.Valid || !b.Valid || a.I is not { } p || b.I is not { } q) return V.None;
                return Out(new V(true, I: name switch { "IAnd" => p & q, "IOr" => p | q, _ => p ^ q }));
            }
            case "ICompare":
            {
                V a = In("src1"), b = In("src2");
                if (!a.Valid || !b.Valid) return V.None;
                int? cmp = a.F is { } fa || b.F is { } ? Num(a)?.CompareTo(Num(b) ?? double.NaN)
                         : a.I is { } ia && b.I is { } ib ? ia.CompareTo(ib)
                         : a.Raw is { } ra && b.Raw is { } rb && ra.SequenceEqual(rb) ? 0 : null;
                if (cmp is not { } k) return V.None;
                bool r = A(c, "relation") switch
                {
                    "EQ" => k == 0, "NE" => k != 0, "LT" => k < 0, "LE" => k <= 0, "GT" => k > 0, "GE" => k >= 0, _ => false,
                };
                return Out(new V(true, B: r, I: r ? 1 : 0));
            }
            case "IFp" or "IFn":
            {
                // cur = the signal, save = the edge memory before the instruction updates it
                V cur = In("cur"), save = In("save");
                if (cur.B is not { } x || save.B is not { } y || !cur.Valid || !save.Valid) return V.None;
                bool r = name == "IFp" ? x && !y : !x && y;
                return Out(new V(true, B: r, I: r ? 1 : 0));
            }
            case "ICall":
            {
                // the call box output: called (RLO before the call) and the RLO the call returned
                V before = In("rloBeforeCall"), call = In("callRlo");
                if (before is { Valid: true, B: false }) return Out(new V(true, B: false, I: 0));
                if (!before.Valid || !call.Valid || call.B is not { } r) return V.None;
                return Out(new V(true, B: r, I: r ? 1 : 0));
            }
            case "IAdd" or "ISub" or "IMul":
            {
                V a = In("src1"), b = In("src2");
                if (!a.Valid || !b.Valid) return V.None;
                if (a.F is not null || b.F is not null)
                {
                    double x = Num(a) ?? double.NaN, y = Num(b) ?? double.NaN;
                    return Out(new V(true, F: name switch { "IAdd" => x + y, "ISub" => x - y, _ => x * y }));
                }
                if (a.I is not { } p || b.I is not { } q) return V.None;
                return Out(new V(true, I: name switch { "IAdd" => p + q, "ISub" => p - q, _ => p * q }));
            }
            case "IConvert":
            {
                // integer conversion between Int/DInt/UInt/…: wraps to the destination width
                V v = Value(A(c, "src"), A(c, "srcType"), stamps, reads, cache, seen);
                if (!v.Valid || v.I is not { } x) return v.Valid && v.F is { } f ? Out(new V(true, F: f)) : V.None;
                long r = A(c, "destType") switch
                {
                    "SInt" => (sbyte)x, "Int" => (short)x, "DInt" => (int)x, "USInt" => (byte)x, "UInt" => (ushort)x,
                    "UDInt" => (uint)x, _ => x,
                };
                return Out(new V(true, I: r));
            }
            case "IIn":
            {
                // IN_RANGE: min <= in <= max
                string st = A(c, "SrcType") is { Length: > 0 } t2 ? t2 : type;
                V lo = Value(A(c, "min"), st, stamps, reads, cache, seen), x = Value(A(c, "in"), st, stamps, reads, cache, seen),
                  hi = Value(A(c, "max"), st, stamps, reads, cache, seen);
                if (!lo.Valid || !x.Valid || !hi.Valid || Num(lo) is not { } l || Num(x) is not { } v || Num(hi) is not { } h) return V.None;
                bool r = l <= v && v <= h;
                return Out(new V(true, B: r, I: r ? 1 : 0));
            }
            case "IGetStw":
            {
                // the BR bit of the status word (ENO of a box): the recorded bit itself
                V br = In("br");
                return br.Valid ? Out(br with { I = br.B == true ? 1 : 0 }) : V.None;
            }
            case "ISclAgeDependentCalculator":
            {
                // an SCL value shown only when its statement ran in this cycle (age = the RLO stamp at the same point)
                V age = In("age");
                if (!age.Valid) return new V(false, Source: "not reached");
                V v = In("value");
                return v.Valid ? Out(v) : V.None;
            }
            case "IUnreachable":
                return new V(false, Source: "unreachable code");
            default:
                return V.None;   // not modelled, shown as not valid
        }
    }

    static double? Num(V v) => v.F ?? (v.I is { } i ? i : null);

    static bool? Bool(V v) => v.B;

    /// <summary>TIA-like display text of a value of type <paramref name="t"/>.</summary>
    static string Format(V v, string t)
    {
        if (!v.Valid) return "-";
        if (t == "Bool") return v.B == true || (v.B is null && v.I is not null and not 0) ? "TRUE" : "FALSE";
        if (v.F is { } f) return f.ToString(CultureInfo.InvariantCulture);
        if (t is "String" && v.Raw is { Length: >= 2 } s)
            return "'" + System.Text.Encoding.Latin1.GetString(s, 2, Math.Min(s[1], s.Length - 2)) + "'";
        if (t is "WString" && v.Raw is { Length: >= 4 } w)
            return "'" + System.Text.Encoding.BigEndianUnicode.GetString(w, 4, Math.Min((w[2] << 8 | w[3]) * 2, w.Length - 4)) + "'";
        if (t is "Char" && v.I is { } ch) return "'" + (char)(ch & 0xFF) + "'";
        if (t is "Byte" or "Word" or "DWord" or "LWord" && v.Raw is { } hx) return "16#" + Convert.ToHexString(hx);
        if (t is "Byte" or "Word" or "DWord" && v.I is { } h) return "16#" + h.ToString(t == "Byte" ? "X2" : t == "Word" ? "X4" : "X8");
        if (t is "Time" && v.I is { } ms) return $"T#{ms}MS";
        if (v.I is { } i) return i.ToString(CultureInfo.InvariantCulture);
        return v.Raw is { } r ? "16#" + Convert.ToHexString(r) : "-";
    }
}
