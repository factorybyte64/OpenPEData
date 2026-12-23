using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>Status of one element (contact, coil, box …) of a LAD/FBD network.</summary>
/// <param name="PowerIn">Signal state at the element's input (power flow / RLO in), null = unknown.</param>
/// <param name="PowerOut">Signal state at the element's output.</param>
/// <param name="Operands">Operand pins with name and value text.</param>
internal sealed record ElementStatus(string Uid, string Kind, string Text, bool? PowerIn, bool? PowerOut,
    IReadOnlyList<(string Pin, string Name, string Value)> Operands);

/// <summary>
/// A graphic network (LAD/FBD FlgNet) prepared for monitoring: which operands it reads/writes, how
/// many debug code points it compiles to, and the evaluation of the power flow from recorded values
/// (TIA Portal computes the displayed status the same way from the operand values it records).
/// </summary>
internal sealed class LadNetwork
{
    private readonly XNamespace _ns;
    private readonly Dictionary<string, XElement> _parts = new();
    private readonly List<XElement> _order = new();
    private readonly List<List<XElement>> _wires = new();
    private readonly IReadOnlyDictionary<string, BlockOperand> _ops;
    private readonly Dictionary<(string, string), bool?> _memo = new();
    private Func<string, int, OperandValue?> _at = (_, _) => null;
    private Func<string, OperandValue?> _fallback = _ => null;
    private Dictionary<(string Uid, string RefId), int> _readAt = new(), _writeAt = new();
    private Dictionary<string, int> _firstRead = new(), _lastWrite = new();

    /// <summary>Value of an operand as part <paramref name="uid"/> reads it: recorded at the part's own point. An operand
    /// that is never recorded (a temp) has the value of its last writer earlier in the network, else the value it had
    /// after the earlier networks (<see cref="TempBefore"/>).</summary>
    private OperandValue? Val(string refId, string uid) =>
        (_readAt.TryGetValue((uid, refId), out int i) || _firstRead.TryGetValue(refId, out i) ? _at(refId, i) : null)
        ?? (Unrecorded(refId) ? TempBefore(refId, uid) : _fallback(refId));

    /// <summary>Value of an operand after part <paramref name="uid"/> wrote it: recorded at the point after its store; for
    /// an operand that is never recorded, the value this part wrote (<see cref="TempAfter"/>).</summary>
    private OperandValue? Aft(string refId, string uid) =>
        (_writeAt.TryGetValue((uid, refId), out int i) || _lastWrite.TryGetValue(refId, out i) ? _at(refId, i) : null)
        ?? (Unrecorded(refId) && WritersOf(refId).Contains(uid) ? TempAfter(refId, uid) : Val(refId, uid));

    // ------------------------------------------------------------------ operands that are never recorded (temps)
    // A temp written by several coils of one
    // network is shown by TIA at each coil with the value that coil wrote, and every reader sees the value of the last
    // write before it. The value is followed in program
    // order (the part order the store model uses); a write whose result cannot be derived makes the temp
    // "not observable" from there on, never a guessed value.

    private Dictionary<string, int>? _seq;
    private readonly HashSet<(string, string)> _tempBusy = new();

    private int Seq(string uid)
    {
        _seq ??= _order.Select((p, k) => ((string?)p.Attribute("UId") ?? "", k)).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().k);
        return _seq.TryGetValue(uid, out int s) ? s : -1;
    }

    private bool Unrecorded(string refId) => _ops.TryGetValue(refId, out var o) && o.Address is null && o.Constant is null;

    /// <summary>The operand names one location: not an array element without an address (<c>#vb[*]</c> may be any element).</summary>
    private bool Single(string refId) => _ops.TryGetValue(refId, out var o) && !o.IsElement && !o.HasVariableIndex;

    /// <summary>Parts (UIds, program order) that write the operand: coil / set / reset / SR / RS operand, box and call outputs.</summary>
    private List<string> WritersOf(string refId)
    {
        var list = new List<string>();
        foreach (var p in _order)
        {
            string g = Gate(p), uid = (string?)p.Attribute("UId") ?? "";
            if (PinsOf(uid).Any(pin => OperandRef(uid, pin) == refId &&
                                       (IsOutputPin(p, pin) || (CoilGates.Contains(g) || g is "Sr" or "Rs") && pin == "operand")))
                list.Add(uid);
        }
        return list;
    }

    /// <summary>Value of a never-recorded operand right after part <paramref name="uid"/> wrote it: a plain coil writes
    /// its power input (inverted when the operand is negated), a set / reset coil sets or resets on power and keeps the
    /// value before it without; any other writer (box or call output, SR / RS, edge coils) is not derivable (null).</summary>
    private OperandValue? TempAfter(string refId, string uid)
    {
        if (!Single(refId) || !_parts.TryGetValue(uid, out var p) || !_tempBusy.Add((uid, refId))) return null;
        try
        {
            string g = Gate(p);
            if (g is not ("Coil" or "SCoil" or "SetCoil" or "RCoil" or "ResetCoil") || OperandRef(uid, "operand") != refId) return null;
            if (In(uid, "in") is not { } power) return null;
            bool negated = p.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == "operand");
            if (g == "Coil") return negated ? (power ? FoldedFalse : FoldedTrue) : (power ? FoldedTrue : FoldedFalse);
            if (power) return g is "SCoil" or "SetCoil" ? FoldedTrue : FoldedFalse;
            return TempBefore(refId, uid);
        }
        finally { _tempBusy.Remove((uid, refId)); }
    }

    /// <summary>Value of a never-recorded operand as part <paramref name="uid"/> sees it: the value after the last writer
    /// earlier in program order, else the value after the earlier networks (the fallback).</summary>
    private OperandValue? TempBefore(string refId, string uid)
    {
        if (!Single(refId)) return null;
        int s = Seq(uid);
        var earlier = WritersOf(refId).Where(w => Seq(w) < s).ToList();
        return earlier.Count == 0 ? _fallback(refId) : TempAfter(refId, earlier[^1]);
    }

    /// <summary>After <see cref="Evaluate"/>: every never-recorded Bool operand the network writes, with its value after
    /// the network's last write (null = not derivable; the next networks must not use an older value).</summary>
    public Dictionary<string, bool?> TempResults()
    {
        var res = new Dictionary<string, bool?>();
        foreach (var r in WrittenOperands().Where(Unrecorded))
        {
            var w = WritersOf(r);
            res[r] = w.Count == 0 ? null : Bool(TempAfter(r, w[^1]));
        }
        return res;
    }

    public int Number { get; }
    public string Language { get; }

    private static readonly HashSet<string> CoilGates = new() { "Coil", "SCoil", "RCoil", "SetCoil", "ResetCoil", "NCoil", "PCoil" };
    private static readonly Dictionary<string, string> Cmp = new()
    {
        ["Eq"] = "==", ["Ne"] = "<>", ["Gt"] = ">", ["Ge"] = ">=", ["Lt"] = "<", ["Le"] = "<=",
    };

    private readonly Dictionary<string, Dictionary<string, string>> _paramSections;

    /// <param name="paramSections">Call parameter directions (IntRefData BlockInterfaceInfo), keyed by the CRef's RefId.</param>
    private readonly Func<string, bool> _isTemp;
    private readonly Func<string, bool> _isFcParameter;
    // block level (PositionCoverage.PlaceholderTemps): Bool temps the block never writes (they read as FALSE and the
    // compiler folds them) and temps it never reads (placeholder outputs)
    private readonly IReadOnlySet<string>? _neverWritten, _neverRead;
    private Dictionary<string, bool?>? _foldedPowerIn;
    private readonly XElement _network;
    private static readonly OperandValue FoldedFalse = new(null!, new byte[] { 0 }, 0x0F);

    /// <summary>Power input of a part with the never-written Bool temps folded to FALSE and every other operand unknown
    /// (null = not constant).</summary>
    private bool? FoldedPowerIn(string uid)
    {
        if (_neverWritten is null || _neverWritten.Count == 0) return null;
        // a separate instance without placeholder knowledge: Evaluate uses the store model, which calls this method
        _foldedPowerIn ??= new LadNetwork(Number, _network, _ops, _paramSections, _isTemp, _isFcParameter)
            .Evaluate((r, _) => _neverWritten.Contains(r) ? FoldedFalse : null, r => _neverWritten.Contains(r) ? FoldedFalse : null)
            .ToDictionary(e => e.Uid, e => e.PowerIn);
        return _foldedPowerIn.TryGetValue(uid, out var v) ? v : null;
    }

    private Dictionary<string, bool?>? _constTempPowerIn;
    private bool _foldInstance;   // an instance that only evaluates for ConstTempPowerIn (no temp folding of its own)

    /// <summary>
    /// Power input of a part when a coil to a temp with a constant power input passes its constant on to the readers of
    /// that temp later in the network (<c>Contact(TRUE)</c> into <c>Coil(#tempReady)</c> is folded, the
    /// temp has no store and its contacts read the constant). Evaluated to a fixed point with every other operand
    /// unknown and the never-written Bool temps FALSE (null = not constant).
    /// </summary>
    private bool? ConstTempPowerIn(string uid)
    {
        if (_constTempPowerIn is null)
        {
            var known = new Dictionary<string, OperandValue>();
            OperandValue? V(string r) => known.TryGetValue(r, out var v) ? v : _neverWritten is not null && _neverWritten.Contains(r) ? FoldedFalse
                : _ops.TryGetValue(r, out var o) && o.IsBool && o.Constant is { } c
                  ? c.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || c == "1" ? FoldedTrue
                  : c.Equals("FALSE", StringComparison.OrdinalIgnoreCase) || c == "0" ? FoldedFalse : null
                : null;
            List<ElementStatus> res;
            while (true)
            {
                res = new LadNetwork(Number, _network, _ops, _paramSections, _isTemp, _isFcParameter) { _foldInstance = true }.Evaluate((r, _) => V(r), V);
                bool grew = false;
                foreach (var e in res)
                    if (e.Kind == "Coil" && e.PowerIn is { } pin && OperandRef(e.Uid, "operand") is { } t && _isTemp(t) && !_isFcParameter(t)
                        && !known.ContainsKey(t))
                    { known[t] = pin ? FoldedTrue : FoldedFalse; grew = true; }
                if (!grew) break;
            }
            _constTempPowerIn = res.ToDictionary(e => e.Uid, e => e.PowerIn);
        }
        return _constTempPowerIn.TryGetValue(uid, out var v) ? v : null;
    }
    private static readonly OperandValue FoldedTrue = new(null!, new byte[] { 1 }, 0x0F);

    private Dictionary<string, bool?>? _literalPowerIn;

    /// <summary>Power input of a part with only the Bool literals (TRUE / FALSE / 1 / 0) known (null = not constant).</summary>
    private bool? LiteralPowerIn(string uid)
    {
        if (_literalPowerIn is null)
        {
            if (!_ops.Values.Any(o => o.IsBool && o.Constant is not null)) _literalPowerIn = new();
            else
            {
                OperandValue? V(string r) => _ops.TryGetValue(r, out var o) && o.IsBool && o.Constant is { } c
                    ? c.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || c == "1" ? FoldedTrue
                    : c.Equals("FALSE", StringComparison.OrdinalIgnoreCase) || c == "0" ? FoldedFalse : null
                    : null;
                _literalPowerIn = new LadNetwork(Number, _network, _ops, _paramSections, _isTemp, _isFcParameter) { _foldInstance = true }
                    .Evaluate((r, _) => V(r), V).ToDictionary(e => e.Uid, e => e.PowerIn);
            }
        }
        return _literalPowerIn.TryGetValue(uid, out var v) ? v : null;
    }

    /// <summary>Power input of a part with constants, never-written Bool temps and temps written from constants folded
    /// (null = not constant; <see cref="ConstTempPowerIn"/>).</summary>
    public bool? ConstantPowerIn(string uid) => ConstTempPowerIn(uid);

    /// <summary>A coil whose power input is exactly one contact (NO or NC) on the power rail: the coil copies one bit.</summary>
    public bool FedBySingleContact(string uid)
    {
        var into = WiresAt(uid, "in").SelectMany(x => x.w.Where(c => c != x.c)).ToList();
        if (into.Count != 1 || into[0].Name.LocalName != "PCon" || (string?)into[0].Attribute("PinName") != "out") return false;
        string cu = (string?)into[0].Attribute("UId") ?? "";
        return _parts.TryGetValue(cu, out var contact) && Gate(contact) == "Contact"
               && WiresAt(cu, "in").Any(x => x.w.Any(c => c.Name.LocalName == "Powerrail"))
               && OperandRef(cu, "operand") is { } r && !(_ops.TryGetValue(r, out var o) && o.Constant is not null);
    }

    /// <summary>The plain coils of the network and the operand each writes.</summary>
    public IEnumerable<(string Uid, string? Operand)> Coils() =>
        _order.Where(p => Gate(p) == "Coil").Select(p => ((string?)p.Attribute("UId") ?? "", OperandRef((string?)p.Attribute("UId") ?? "", "operand")));

    public LadNetwork(int number, XElement network, IReadOnlyDictionary<string, BlockOperand> ops,
        Dictionary<string, Dictionary<string, string>>? paramSections = null, Func<string, bool>? isTemp = null,
        Func<string, bool>? isFcParameter = null, IReadOnlySet<string>? neverWrittenBools = null,
        IReadOnlySet<string>? neverReadTemps = null)
    {
        _isFcParameter = isFcParameter ?? (_ => false);
        _neverWritten = neverWrittenBools;
        _neverRead = neverReadTemps;
        _network = network;
        Number = number;
        _isTemp = isTemp ?? (_ => false);
        _paramSections = paramSections ?? new();
        Language = (string?)network.Attribute("Lang") ?? "LAD";
        _ops = ops;
        var flg = network.Elements().First(e => e.Name.LocalName == "FlgNet");
        _ns = flg.Name.Namespace;
        foreach (var p in flg.Element(_ns + "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
            if ((string?)p.Attribute("UId") is { } uid) { _parts[uid] = p; _order.Add(p); }
        foreach (var w in flg.Element(_ns + "Wires")?.Elements(_ns + "Wire") ?? Enumerable.Empty<XElement>())
            _wires.Add(w.Elements().ToList());
    }

    private string Gate(XElement p) => p.Name.LocalName == "Part" ? (string?)p.Attribute("Gate") ?? "?" : p.Name.LocalName;

    /// <summary>Debug code points this network compiles to.</summary>
    public int PredictedCodePoints
    {
        get
        {
            // A debug point follows every store of the network; the last one is the start of the next network.
            // Stores: coils (not to temps, those stay in registers), box outputs wired to an operand,
            // block calls (3 points, + Ret_Val copy for an FC or each wired output for an FB, +1 if ENO drives further logic),
            // instructions with instance (call + each wired output). At least one point per network.
            // SR/RS boxes: 2 points (see below).
            return Math.Max(1, CountStores(null));
        }
    }

    /// <summary>Number of stores (points after a store) without the minimum of one point per network.</summary>
    public int Stores => CountStores(null);

    /// <summary>
    /// Block calls of the network (CRef) with the index of the point that precedes the before-call point
    /// (<c>StoresBefore</c>): the before-call point is <c>StoresBefore + 1</c>, the point right after the call
    /// instruction (the return point used in call conditions) <c>StoresBefore + 2</c>.
    /// </summary>
    public List<(XElement Call, int StoresBefore)> CallSites()
    {
        var list = new List<(XElement, int)>();
        CountStores(list);
        return list;
    }

    private int CountStores(List<(XElement, int)>? calls)
    {
        int stores = 0;
        foreach (var (p, before, count) in PartStores())
        {
            // with a conditional EN the call's first point is the one after the condition: the before-call point and
            // the return point follow one later (safety: BlockMonitor marks StoresBefore + 1 as the before-call point)
            // an FB call without parameters has no before-call point: StoresBefore + 2 stays its return point
            if (Gate(p) == "CRef") calls?.Add((p, before + (EnConditional((string?)p.Attribute("UId") ?? "") ? 1 : 0) - (IsParameterlessFbCall(p) ? 1 : 0)));
            stores = before + count;
        }
        return stores;
    }

    /// <summary>
    /// Every part in program order with the number of stores (= debug points) before it and its own stores.
    /// Point index 0 is the network start, index k the point after the k-th store; the index after the last store
    /// is the start of the next network.
    /// </summary>
    /// <summary>Test hook: replaces the number of stores of
    /// a part (network, part UId, modelled count) to enumerate compiler choices; flows across awaits (AsyncLocal). Never set
    /// by monitor or the gate.</summary>
    internal static Func<int, string, int, int>? StudyStoreOverride
    {
        get => StudyHook.Value;
        set => StudyHook.Value = value;
    }
    private static readonly AsyncLocal<Func<int, string, int, int>?> StudyHook = new();

    private IEnumerable<(XElement Part, int Before, int Count)> PartStores()
    {
        int stores = 0;
        string? split = ReadySplitContact();
        foreach (var p in _order)
        {
            string g = Gate(p), uid = (string?)p.Attribute("UId") ?? "";
            int n = 0;
            if (CoilGates.Contains(g))
            {
                // a coil to a temp is no store; a coil to an FC parameter is one only when the network also works with memory
                // operands; a pure register copy has no point
                if (OperandRef(uid, "operand") is not { } t || !_isTemp(t) || _isFcParameter(t) && ReadsMemory()
                    || g is "SCoil" or "RCoil" && ReadsMemory()   // set/reset of a temp after memory logic: a local slot store
                    || g == "Coil" && !_isFcParameter(t) && ReadOperands().Contains(t)) n = 1;   // a temp the network reads again is stored
                // A coil with a constant power input to a temp the network reads again is
                // folded; the readers see the constant and the temp has no store
                if (n == 1 && g == "Coil" && OperandRef(uid, "operand") is { } ct && _isTemp(ct) && !_isFcParameter(ct)
                    && ReadOperands().Contains(ct) && !_foldInstance && ConstTempPowerIn(uid) is not null) n = 0;
                // A plain coil to a temp the block never reads (#tempDummyOut) is a store into a local
                // slot when its input is not constant after the never-written temps fold to FALSE and the network reads an
                // M bit or instance data; with global DB bits only it is a dead
                // store, and a pure placeholder chain is folded away
                if (n == 0 && g == "Coil" && OperandRef(uid, "operand") is { } d && _neverRead is not null && _neverRead.Contains(d)
                    && !_isFcParameter(d) && FoldedPowerIn(uid) is null && DeadCoilKeeps(uid)) n = 1;
            }
            else if (g is "Contact" or "NotContact" or "Not" or "PContact" or "NContact" or "A" or "O" or "X" or "ORef" or "Access"
                     || Cmp.ContainsKey(g)) n = uid == split ? 1 : 0;
            else
            {
                int wiredOut = PinsOf(uid).Count(pin => pin is not ("eno" or "ENO") && IsOutputPin(p, pin) &&
                                                        WiresAt(uid, pin).Any(w => w.w.Any(x => RefOf(x) is { } r && !_isTemp(r))));
                if (g is "Inc" or "Dec") n = 1;          // the store of the InOut operand
                // P_Trig / N_Trig box: no point of its own
                else if (g is "Sr" or "Rs")
                {
                    // set/reset flip-flop: a point after the first (power-flow) input, a point after the store of the operand
                    n = 2;
                }
                else if (g == "CRef")
                {
                    // FC: outputs are passed by reference, only a wired Ret_Val is copied; FB: every wired output is copied
                    bool fb = p.Elements().Any(e => e.Name.LocalName == "Instance");
                    bool retVal = WiresAt(uid, "Ret_Val").Concat(WiresAt(uid, "RET_VAL")).Any(w => w.w.Any(x => RefOf(x) is not null));
                    // The points of a call: [after the EN condition], before the call, right after the call, [after the
                    // Ret_Val copy / each FB output copy], after the call statement (ENO). The EN condition has a point
                    // when EN comes from logic; not when EN is on the
                    // power rail or comes from the ENO of the previous box.
                    // FB: one point after all output copies from the instance;
                    // FC: outputs and Ret_Val are written during the call, only an InOut copy-back adds a point
                    //
                    // An FC call whose InOut pins all carry a
                    // whole UDT / Struct and whose Input pins carry none has no copy-back point; the return point reads
                    // the InOut operand (key udtinout, PositionCoverage).
                    n = 3 + (fb ? (wiredOut > 0 ? 1 : 0) : HasInOut(p, uid) && !InOutWholeStructsOnly(p, uid) ? 1 : 0) + (EnConditional(uid) ? 1 : 0);
                    // FB call without parameters: no point before the call; the address right before the call is
                    // rejected (0x8081), unlike the one before a parameterless FC call.
                    // Still a locked gap (key fbnoparam, PositionCoverage).
                    if (IsParameterlessFbCall(p)) n--;
                }
                else if (g == "LRef") n = InstructionStores(p, uid, wiredOut);
                else
                {
                    // a box whose only outputs go to registers still has its point
                    bool anyOut = PinsOf(uid).Any(pin => pin is not ("eno" or "ENO") && IsOutputPin(p, pin) &&
                                                         WiresAt(uid, pin).Any(w => w.w.Any(x => RefOf(x) is not null)));
                    n = Math.Max(wiredOut, anyOut ? 1 : 0);
                    // An unconditional LAD MOVE whose every wired output goes to a temp the block never
                    // reads (MOVE 3 → #tempDummyInt_Out) is a dead store: no point;
                    // with an EN condition the point stays; known only with a constant or
                    // global input (an FB interface input is outside the class, see
                    // PositionCoverage.DummyBoxKey); FBD arithmetic into such a temp keeps a local slot store.
                    // The same dead MOVE in FBD (no EN wire) has no point either
                    if (g == "Move" && (Language.StartsWith("LAD", StringComparison.Ordinal) || Language.StartsWith("FBD", StringComparison.Ordinal)) && wiredOut == 0 && !EnConditional(uid) && InputsConstantOrGlobal(p, uid) && _neverRead is not null && PinsOf(uid).Where(pin => pin is not ("eno" or "ENO") && IsOutputPin(p, pin))
                            .SelectMany(pin => WiresAt(uid, pin)).SelectMany(w => w.w).Select(RefOf).Where(r => r is not null)
                            .All(r => _neverRead.Contains(r!) && !_isFcParameter(r!))) n = 0;
                }
            }
            // Every read of an array element with a variable index has a point of its own right after the
            // index is read (the element address is computed); the element is read after that point.
            // A write through a variable index has none.
            n += VarIndexReads(p, uid);
            // A part whose power input is constant FALSE through a TRUE / FALSE
            // literal contact is removed by the compiler and has no point. Still a locked gap (key literalfold, PositionCoverage).
            if (n > 0 && !_foldInstance && (!CoilGates.Contains(g) || g is "SCoil" or "RCoil") && LiteralPowerIn(uid) == false) n = 0;
            if (StudyStoreOverride is { } study) n = study(Number, uid, n);
            yield return (p, stores, n);
            stores += n;
        }
    }

    /// <summary>An array element with a variable index (export: the name carries [*]; CPU: the index variable's name;
    /// <see cref="BlockOperand.HasVariableIndex"/>).</summary>
    internal bool IsVarIndexed(string refId) =>
        _ops.TryGetValue(refId, out var o) && o.Constant is null && o.HasVariableIndex;

    /// <summary>The read pins of the part (not coil operands, not outputs) whose operand is an array element with a
    /// variable index, in pin order.</summary>
    private List<string> VarIndexReadPins(XElement p, string uid)
    {
        string g = Gate(p);
        var list = new List<string>();
        foreach (var pin in PinsOf(uid))
        {
            if (OperandRef(uid, pin) is not { } r || !IsVarIndexed(r)) continue;
            bool output = IsOutputPin(p, pin) || CoilGates.Contains(g) && pin == "operand" || g is "Sr" or "Rs" && pin == "operand";
            if (!output || g is "Inc" or "Dec") list.Add(pin);
        }
        return list;
    }

    private int VarIndexReads(XElement p, string uid) => VarIndexReadPins(p, uid).Count;

    private int PinIndex(string uid, string pin) => PinsOf(uid).ToList().IndexOf(pin);

    /// <summary>Every wired input of the part (EN aside) is a constant or a global operand (DB, M, I, Q).</summary>
    private bool InputsConstantOrGlobal(XElement part, string uid) =>
        PinsOf(uid).Where(pin => pin is not ("en" or "EN") && !IsOutputPin(part, pin))
            .SelectMany(pin => WiresAt(uid, pin)).SelectMany(w => w.w).Select(RefOf).Where(r => r is not null)
            .All(r => _ops.TryGetValue(r!, out var o) && (o.Constant is not null || !o.Name.StartsWith('#')));

    /// <summary>A wired InOut parameter of the called block (IntRefData BlockInterfaceInfo).</summary>
    private bool HasInOut(XElement part, string uid) =>
        (string?)part.Attribute("RefId") is { } r && _paramSections.TryGetValue(r, out var secs) &&
        PinsOf(uid).Any(pin => secs.TryGetValue(pin, out var sec) && sec == "InOut");

    /// <summary>Every wired InOut pin of the call carries a whole UDT / Struct operand and no Input pin does.</summary>
    private bool InOutWholeStructsOnly(XElement part, string uid)
    {
        if ((string?)part.Attribute("RefId") is not { } r || !_paramSections.TryGetValue(r, out var secs)) return false;
        bool Whole(string pin) => OperandRef(uid, pin) is { } o && _ops.TryGetValue(o, out var op) && op.TypeName is "Block_UDT" or "Struct";
        var inOut = PinsOf(uid).Where(pin => secs.TryGetValue(pin, out var s) && s == "InOut").ToList();
        return inOut.Count > 0 && inOut.All(Whole)
            && !PinsOf(uid).Any(pin => secs.TryGetValue(pin, out var s) && s == "Input" && Whole(pin));
    }

    /// <summary>EN of the box comes from logic: not from the power rail and not from the ENO of another box.</summary>
    private bool EnConditional(string uid)
    {
        var wires = WiresAt(uid, "en").Concat(WiresAt(uid, "EN")).Select(w => w.w).ToList();
        if (wires.Count == 0 || EnOpen(uid)) return false;   // FBD: EN not connected
        return !wires.Any(w => w.Any(x => x.Name.LocalName == "Powerrail" ||
            x.Name.LocalName == "PCon" && (string?)x.Attribute("UId") != uid && (string?)x.Attribute("PinName") is "eno" or "ENO"));
    }

    /// <summary>The network reads an operand that lives in memory (not a temp, FC parameter or constant).</summary>
    /// <summary>
    /// A plain coil
    /// to a never-read temp after logic that is not constant keeps its local slot store when its power comes from Bool
    /// logic of its own (two or more contacts, a negated contact, a single M / I / Q bit, a comparison); it has no point
    /// when it shares its power with another part (a wire with more ends, a coil, box or call ENO before it) or copies a
    /// single plain contact of a DB bit or of instance data from the power rail.
    /// </summary>
    private bool DeadCoilKeeps(string uid)
    {
        var at = WiresAt(uid, "in").ToList();
        if (at.Count != 1 || at[0].w.Count != 2) return false;   // shared power
        var from = at[0].w.First(c => c != at[0].c);
        // power from another coil, a box or call ENO: no point; only Bool logic of its own keeps one
        if (from.Name.LocalName == "PCon" && _parts.TryGetValue((string?)from.Attribute("UId") ?? "", out var src)
            && !(Gate(src) is "Contact" or "A" or "O" or "X" or "Not" or "NotContact" || Cmp.ContainsKey(Gate(src)))) return false;
        if (SingleContactFromRail(uid) is { } r && _ops.TryGetValue(r, out var o) && o.Address?.Key is { } k
            && (k.StartsWith("DB", StringComparison.Ordinal) || k.StartsWith("DI", StringComparison.Ordinal))) return false;
        return true;
    }

    /// <summary>The coil copies a single plain contact of a DB bit or of instance data from the power rail (a dead
    /// store without a point when the next write of the temp is a coil or the block end).</summary>
    internal bool CopiesSingleDataBit(string uid) =>
        SingleContactFromRail(uid) is { } r && _ops.TryGetValue(r, out var o) && o.Address?.Key is { } k
        && (k.StartsWith("DB", StringComparison.Ordinal) || k.StartsWith("DI", StringComparison.Ordinal));

    /// <summary>Writes of the operand in program order: the part's UId, true for a coil operand, false for an output pin
    /// of a box or call.</summary>
    internal List<(string Uid, bool Coil)> WritesOf(string refId)
    {
        var list = new List<(string, bool)>();
        foreach (var p in _order)
        {
            string g = Gate(p), uid = (string?)p.Attribute("UId") ?? "";
            if (g is "Access" or "ORef" or "IRef" or "NameCon") continue;
            if (CoilGates.Contains(g)) { if (OperandRef(uid, "operand") == refId) list.Add((uid, true)); continue; }
            if (PinsOf(uid).Any(pin => pin is not ("eno" or "ENO") && IsOutputPin(p, pin) && OperandRef(uid, pin) == refId))
                list.Add((uid, false));
        }
        return list;
    }

    /// <summary>A dead coil that is not decided: a single plain contact whose operand address is unknown or
    /// in another area, a call feeding the coil (one sample), or a network that reads one operand on two contacts.</summary>
    internal bool DeadCoilUndecided(string uid)
    {
        // FBD: the coil's power is one operand wired straight into it (the LAD single-contact rule)
        // or an AND / OR / XOR gate tree whose inputs are distinct operands that are not constant; anything else
        // (shared power, a constant input, a box or call output, an operand read twice) stays undecided
        bool fbd = Language.StartsWith("FBD", StringComparison.OrdinalIgnoreCase);
        if (fbd && SingleContactFromRail(uid) is null)
            return FbdGateLeaves(uid, "in") is not { } leaves || leaves.Count != leaves.Distinct().Count();
        var chain = fbd ? new List<string>() : ContactsBefore(uid);
        if (chain is null || chain.Count != chain.Distinct().Count()) return true;
        if (SingleContactFromRail(uid) is { } r)
            return !(_ops.TryGetValue(r, out var o) && o.Address?.Key is { } k
                     && (k.StartsWith("DB", StringComparison.Ordinal) || k.StartsWith("DI", StringComparison.Ordinal) || k[0] is 'M' or 'I' or 'Q'));
        var at = WiresAt(uid, "in").ToList();
        return at.Count == 1 && at[0].w.Count == 2 && at[0].w.First(c => c != at[0].c) is { } from && from.Name.LocalName == "PCon"
               && _parts.TryGetValue((string?)from.Attribute("UId") ?? "", out var src) && Gate(src) == "CRef";   // a call's ENO or output
    }

    /// <summary>
    /// Dead rungs on a contact tree: the dead
    /// coil's power input is a path of plain contacts from the power rail on which a wire may also fan out to the
    /// power inputs of other contacts or coils (a shared first contact branching into several sub-rungs, each into a
    /// never-read temp), but never joins two sources; the operands on the path are distinct. A plain series (no fan-out)
    /// is already decided by <see cref="DeadCoilKeeps"/>.
    /// </summary>
    internal bool DeadCoilOnContactTree(string uid)
    {
        var ops = new List<string>();
        bool fanOut = false;
        for (string cur = uid; ;)
        {
            var at = WiresAt(cur, "in").ToList();
            if (at.Count != 1) return false;
            var others = at[0].w.Where(c => c != at[0].c).ToList();
            var sources = others.Where(c => c.Name.LocalName == "Powerrail" || c.Name.LocalName == "PCon" && (string?)c.Attribute("PinName") != "in").ToList();
            if (sources.Count != 1) return false;
            foreach (var o in others.Where(c => c != sources[0]))
            {
                if (o.Name.LocalName != "PCon" || (string?)o.Attribute("PinName") != "in"
                    || !_parts.TryGetValue((string?)o.Attribute("UId") ?? "", out var q) || Gate(q) is not ("Contact" or "Coil")) return false;
                fanOut = true;
            }
            if (sources[0].Name.LocalName == "Powerrail") return fanOut && ops.Count == ops.Distinct().Count();
            if ((string?)sources[0].Attribute("PinName") != "out") return false;
            cur = (string?)sources[0].Attribute("UId") ?? "";
            if (!_parts.TryGetValue(cur, out var part) || Gate(part) != "Contact" || OperandRef(cur, "operand") is not { } r) return false;
            if (_ops.TryGetValue(r, out var ro) && ro.Constant is not null) return false;
            ops.Add(r);
        }
    }

    /// <summary>
    /// The
    /// rung of the second such temp has a point right after its first contact that is not constant (TRUE contacts fold
    /// away); every other rung follows the store model. The contact's UId, or null when the network has fewer than two
    /// such temps or that rung is not a plain series of contacts from the power rail. A "ready" temp here: a temp written
    /// by exactly one plain coil whose power input is not constant, and read again in the network only on NO contacts
    /// after that coil.
    /// </summary>
    internal string? ReadySplitContact()
    {
        if (_foldInstance) return null;
        var coils = ReadyCoils();
        if (coils.Count < 2) return null;
        var chain = ContactUidsBefore(coils[1]);
        return chain?.FirstOrDefault(c => !IsConstantContact(c));
    }

    /// <summary>
    /// Round E analysis: in a network with two or more ready temps, a ready rung with
    /// exactly one contact that is not constant (a one-bit copy, often behind a TRUE contact) changes TIA's points in a
    /// way the split rule does not predict (37 of 37 wrong blocks have one, 0 of 140 exact ones). True when such a rung
    /// exists or a ready rung is not a plain series of contacts (unknown, fail-closed).
    /// </summary>
    internal bool ReadyRungWithOneContact()
    {
        var coils = ReadyCoils();
        if (coils.Count < 2) return false;
        foreach (var c in coils)
        {
            if (ContactUidsBefore(c) is not { } chain) return true;
            if (chain.Count(x => !IsConstantContact(x)) == 1) return true;
        }
        return false;
    }

    private bool IsConstantContact(string uid) =>
        OperandRef(uid, "operand") is { } r && _ops.TryGetValue(r, out var o) && o.Constant is not null;

    /// <summary>The plain coils (UIds, in order) that write a ready temp from logic that is not constant
    /// (see <see cref="ReadySplitContact"/>).</summary>
    private List<string> ReadyCoils()
    {
        var coils = new List<string>();
        if (_foldInstance) return coils;
        for (int i = 0; i < _order.Count; i++)
        {
            var p = _order[i];
            string uid = (string?)p.Attribute("UId") ?? "";
            if (Gate(p) != "Coil" || p.Elements(_ns + "Negated").Any() || OperandRef(uid, "operand") is not { } t || !_isTemp(t) || _isFcParameter(t)) continue;
            if (ConstTempPowerIn(uid) is not null) continue;
            var uses = _order.Select((q, k) => (q, k)).Where(x => x.q != p && PinsOf((string?)x.q.Attribute("UId") ?? "")
                .Any(pin => OperandRef((string?)x.q.Attribute("UId") ?? "", pin) == t)).ToList();
            if (uses.Count == 0 || uses.Any(x => Gate(x.q) != "Contact" || x.q.Elements(_ns + "Negated").Any() || x.k < i)) continue;
            coils.Add(uid);
        }
        return coils;
    }

    /// <summary>The operand (RefId) on a contact's operand pin.</summary>
    internal string? ContactOperand(string uid) => OperandRef(uid, "operand");

    /// <summary>The contacts (UIds) in series from the power rail to the part's power input, rail first; null when the
    /// path is not a plain series of contacts.</summary>
    private List<string>? ContactUidsBefore(string uid)
    {
        var list = new List<string>();
        for (string cur = uid; ;)
        {
            var at = WiresAt(cur, "in").ToList();
            if (at.Count != 1) return null;
            var others = at[0].w.Where(c => c != at[0].c).ToList();
            if (others.Any(c => c.Name.LocalName == "Powerrail")) { list.Reverse(); return list; }
            if (others.Count != 1 || others[0].Name.LocalName != "PCon" || (string?)others[0].Attribute("PinName") != "out") return null;
            cur = (string?)others[0].Attribute("UId") ?? "";
            if (!_parts.TryGetValue(cur, out var part) || Gate(part) != "Contact") return null;
            list.Add(cur);
        }
    }

    /// <summary>FBD: the operands that feed the part's input <paramref name="pin"/> through a tree of AND / OR / XOR gates
    /// (each wire with exactly two ends, each leaf an operand that is not constant); null for any other shape.</summary>
    private List<string>? FbdGateLeaves(string uid, string pin)
    {
        var at = WiresAt(uid, pin).ToList();
        if (at.Count != 1 || at[0].w.Count != 2) return null;
        var from = at[0].w.First(c => c != at[0].c);
        if (RefOf(from) is { } r)
            return _ops.TryGetValue(r, out var o) && o.Constant is null ? new List<string> { r } : null;
        if (from.Name.LocalName != "PCon" || (string?)from.Attribute("PinName") != "out") return null;
        string g = (string?)from.Attribute("UId") ?? "";
        if (!_parts.TryGetValue(g, out var gate) || Gate(gate) is not ("A" or "O" or "X")) return null;
        var ops = new List<string>();
        var inputs = NumberedInputs(g).ToList();
        if (inputs.Count < 2) return null;
        foreach (var inPin in inputs)
        {
            if (FbdGateLeaves(g, inPin) is not { } sub) return null;
            ops.AddRange(sub);
        }
        return ops;
    }

    /// <summary>The operands of the contacts in series between the power rail and the part's power input; null when the
    /// path is not a plain series of contacts (a branch, a box, a call).</summary>
    private List<string>? ContactsBefore(string uid)
    {
        var ops = new List<string>();
        for (string cur = uid; ;)
        {
            var at = WiresAt(cur, "in").ToList();
            if (at.Count != 1) return null;
            var others = at[0].w.Where(c => c != at[0].c).ToList();
            if (others.Any(c => c.Name.LocalName == "Powerrail")) return ops;
            if (others.Count != 1 || others[0].Name.LocalName != "PCon" || (string?)others[0].Attribute("PinName") != "out") return null;
            cur = (string?)others[0].Attribute("UId") ?? "";
            if (!_parts.TryGetValue(cur, out var part) || Gate(part) != "Contact" || OperandRef(cur, "operand") is not { } r) return null;
            ops.Add(r);
        }
    }

    private bool ReadsNonGlobalDb() => ReadOperands().Any(r => !_isTemp(r) && _ops.TryGetValue(r, out var o) && o.Constant is null
                                                               && o.Address?.Key is { } k && !k.StartsWith("DB", StringComparison.Ordinal));
    private bool ReadsMemory() => ReadOperands().Any(r => !_isTemp(r) && _ops.TryGetValue(r, out var o) && o.Constant is null);

    /// <summary>
    /// Where TIA records each operand of the network (verified against the compiler debug information):
    /// an operand a part reads at the last point before the part, an operand it writes at the point
    /// right after its store. <c>Index</c> counts the network's points from its start (0).
    /// </summary>
    /// <remarks>
    /// <c>TiaIndex</c> differs from <c>Index</c> for the inputs of a block call: TIA records them at the point right
    /// before the call instruction. This model records them one point earlier (before the parameters are passed, the
    /// values are the same), because the before-call point of an FC without parameters stops FW V2.9 and
    /// no before-call point is ever used for operands.
    /// </remarks>
    public List<(string RefId, string PartUid, int Index, bool Write, int TiaIndex)> Placements()
    {
        var list = new List<(string, string, int, bool, int)>();
        foreach (var (p, before, count) in PartStores())
        {
            string g = Gate(p), uid = (string?)p.Attribute("UId") ?? "";
            if (g is "ORef" or "IRef" or "Access" or "NameCon") continue;
            string name = g == "LRef" && _ops.TryGetValue((string?)p.Attribute("RefId") ?? "", out var io) ? io.Name.ToUpperInvariant() : "";
            bool counter = name is "CTU" or "CTD" or "CTUD", timer = name is "TON" or "TOF" or "TP" or "TONR";
            bool resetOperand = counter && new[] { "R", "LD" }.Any(x => OperandRef(uid, x) is { } rr && _ops.TryGetValue(rr, out var ro) && ro.Constant is null);
            int outputIndex = 0;
            var varPins = VarIndexReadPins(p, uid);
            foreach (var pin in PinsOf(uid))
            {
                if (OperandRef(uid, pin) is not { } r) continue;
                bool coil = CoilGates.Contains(g) && pin == "operand";
                bool flip = g is "Sr" or "Rs" && pin == "operand";
                // INC/DEC: the InOut operand is read before the part and written after its store
                bool inOut = g is "Inc" or "Dec" && pin == "operand";
                bool output = IsOutputPin(p, pin) || coil || flip || inOut;
                bool edgeBit = pin == "bit";
                if (output)
                {
                    // timer: ET right after the call; counter: CV after the call (behind the R/LD point); else after the part
                    int at = timer ? before + 1 + outputIndex++
                           : counter ? before + 1 + (resetOperand ? 1 : 0)
                           : before + count;
                    list.Add((r, uid, Math.Min(at, before + count), true, Math.Min(at, before + count)));
                    // A single NO contact on an M bit straight from the power rail into a stored coil to a temp
                    // is recorded by TIA again at the coil's store point (the bit is copied M -> temp); a DB bit is not
                    if (g == "Coil" && count == 1 && _isTemp(r) && !_isFcParameter(r) && SingleContactFromRail(uid) is { } m
                        && _ops.TryGetValue(m, out var mo) && mo.Address?.Key is { } mk && mk.StartsWith("M:", StringComparison.Ordinal))
                        list.Add((m, uid, before + count, false, before + count));
                }
                if (!output || edgeBit || inOut)
                {
                    // second input of SR/RS and the R/LD input of a counter are read one point later (after the first input)
                    int at = g == "Sr" && pin == "r1" || g == "Rs" && pin == "s1" || counter && pin is "R" or "LD" ? before + 1 : before;
                    // An element with a variable index is read after its own address point, and so is every input
                    // the part reads after it
                    int vi = varPins.IndexOf(pin);
                    if (vi >= 0) at = before + 1 + vi;
                    else if (varPins.Count > 0) at += varPins.Count(vp => PinIndex(uid, vp) < PinIndex(uid, pin));
                    // a call's parameters are recorded by TIA right before the call; an operand wired directly to EN (FBD)
                    // is read before the EN condition, at the part's own point
                    list.Add((r, uid, at, false, g == "CRef" && pin is not ("en" or "EN") ? before + 1 + (EnConditional(uid) ? 1 : 0) : at));
                }
            }
        }
        return list;
    }

    /// <summary>
    /// Points of an instruction with instance (LRef), verified against the debug information:
    /// TON/TOF/TP/TONR: the point after the call (ET is valid here), + one per further wired output and one for Q when Q
    /// drives something; CTU/CTD/CTUD: [after the count input, when R/LD is an operand: R/LD is read here], after the
    /// call (CV), [+1 when PV is an operand or the count input comes from a logic box];
    /// R_TRIG/F_TRIG: before the call, after the call, after the call statement, + wired outputs (LAD and FBD alike).
    /// A coil on Q is counted as a coil.
    /// </summary>
    private int InstructionStores(XElement p, string uid, int wiredOut)
    {
        string name = _ops.TryGetValue((string?)p.Attribute("RefId") ?? "", out var o) ? o.Name.ToUpperInvariant() : "";
        bool Operand(string pin) => WiresAt(uid, pin).Any(w => w.w.Any(x => RefOf(x) is { } r &&
                                         _ops.TryGetValue(r, out var op) && op.Constant is null));
        bool FromBox(string pin) => WiresAt(uid, pin).Any(w => w.w.Any(x => x.Name.LocalName == "PCon" &&
                                         (string?)x.Attribute("UId") != uid && _parts.TryGetValue((string?)x.Attribute("UId") ?? "", out var q) &&
                                         Gate(q) is "A" or "O" or "X"));
        bool fbd = Language.StartsWith("FBD", StringComparison.OrdinalIgnoreCase);
        switch (name)
        {
            case "GATHER" or "SCATTER":
                return 1;   // one store of OUT, whose point is the next part's
            case "CTU" or "CTD" or "CTUD":
                return 1 + (Operand("R") || Operand("LD") ? 1 : 0) +
                       (Operand("PV") || fbd && (FromBox("CU") || FromBox("CD")) ? 1 : 0);
            case "R_TRIG" or "F_TRIG":
                return 3 + wiredOut;
            case "TON" or "TOF" or "TP" or "TONR":
            {
                // with Q unused the outputs need no point of their own (ET is stored with the call)
                bool qUsed = WiresAt(uid, "Q").Any(w => w.w.Count > 1);
                // Q driving only coils to temps that the network reads again (the handoff pattern) adds no
                // point of its own; the coil's store into the temp slot is the point
                bool qToTempCoilOnly = qUsed && WiresAt(uid, "Q").All(w => w.w.Where(c => c != w.c).All(c =>
                    c.Name.LocalName == "PCon" && _parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var q) && Gate(q) == "Coil"
                    && OperandRef((string?)q.Attribute("UId") ?? "", "operand") is { } t && _isTemp(t) && !_isFcParameter(t)
                    && ReadOperands().Contains(t)));   // the temp is read again in the network
                return qUsed && !qToTempCoilOnly ? 1 + wiredOut : 1;
            }
            default:
                return 1 + wiredOut;
        }
    }

    /// <summary>The operand of the one non-negated contact whose input is the power rail and whose output is the only
    /// thing wired to <paramref name="uid"/>'s input (LAD), or the operand wired straight into that input (FBD, a rung
    /// that starts with the operand); null otherwise.</summary>
    private string? SingleContactFromRail(string uid)
    {
        var into = WiresAt(uid, "in").SelectMany(x => x.w.Where(c => c != x.c)).ToList();
        if (into.Count == 1 && into[0].Name.LocalName is "OCon" or "IdentCon" && RefOf(into[0]) is { } direct
            && !(_parts.TryGetValue(uid, out var coil) && coil.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == "in")))
            return direct;
        if (into.Count != 1 || into[0].Name.LocalName != "PCon" || (string?)into[0].Attribute("PinName") != "out") return null;
        string cu = (string?)into[0].Attribute("UId") ?? "";
        if (!_parts.TryGetValue(cu, out var contact) || Gate(contact) != "Contact" || contact.Elements(_ns + "Negated").Any()) return null;
        bool fromRail = WiresAt(cu, "in").Any(x => x.w.Any(c => c.Name.LocalName == "Powerrail"));
        return fromRail ? OperandRef(cu, "operand") : null;
    }

    private IEnumerable<(List<XElement> w, XElement c)> WiresAt(string uid, string pin) =>
        from w in _wires from c in w
        where c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid && (string?)c.Attribute("PinName") == pin
        select (w, c);

    /// <summary>EN of the box is not connected: no wire, or only a wire to an empty operand (FBD shows "...").</summary>
    private bool EnOpen(string uid) =>
        WiresAt(uid, "en").Concat(WiresAt(uid, "EN")).All(x => x.w.All(c => c == x.c ||
            c.Name.LocalName == "OCon" && (string?)c.Attribute("UId") is { } o && _parts.TryGetValue(o, out var r) &&
            r.Name.LocalName == "ORef" && r.Attribute("RefId") is null));

    /// <summary>Pin names wired at a part.</summary>
    public IEnumerable<string> PinNames(string uid) => PinsOf(uid);

    /// <summary>An FB call (CRef with an Instance) with no pin besides EN / ENO, open placeholder pins included.</summary>
    public bool IsParameterlessFbCall(XElement call) =>
        call.Elements().Any(e => e.Name.LocalName == "Instance") &&
        !PinsOf((string?)call.Attribute("UId") ?? "").Any(pin => pin is not ("en" or "eno" or "EN" or "ENO"));


    private IEnumerable<string> PinsOf(string uid) =>
        _wires.SelectMany(w => w).Where(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid)
              .Select(c => (string?)c.Attribute("PinName") ?? "").Distinct();

    private string? RefOf(XElement con)
    {
        if (con.Name.LocalName is not ("OCon" or "IdentCon")) return null;
        return _parts.TryGetValue((string?)con.Attribute("UId") ?? "", out var o) ? (string?)o.Attribute("RefId") : null;
    }

    private string InstructionName(XElement part) =>
        _ops.TryGetValue((string?)part.Attribute("RefId") ?? "", out var o) ? o.Name.ToUpperInvariant() : "";

    private bool IsOutputPin(XElement part, string pin)
    {
        string g = Gate(part);
        if (CoilGates.Contains(g)) return pin == "out";
        if (pin is "out" or "eno" or "ENO" or "Ret_Val" or "RET_VAL" or "Q" or "QU" or "QD" or "ET" or "CV") return true;
        if (pin.StartsWith("out", StringComparison.Ordinal)) return true;
        // GATHER / SCATTER (LRef) name their output OUT
        if (pin == "OUT" && g == "LRef" && InstructionName(part) is "GATHER" or "SCATTER") return true;
        if (g == "CRef" && (string?)part.Attribute("RefId") is { } r && _paramSections.TryGetValue(r, out var secs) &&
            secs.TryGetValue(pin, out var sec))
            return sec is "Output" or "Return";
        return false;
    }

    /// <summary>Operand RefIds read by the network (contact operands, box inputs).</summary>
    public IEnumerable<string> ReadOperands()
    {
        var set = new HashSet<string>();
        foreach (var w in _wires)
        {
            var refs = w.Select(RefOf).Where(r => r is not null).Cast<string>().ToList();
            if (refs.Count == 0) continue;
            bool writes = w.Any(c => c.Name.LocalName == "PCon" && _parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var p) &&
                                     IsOutputPin(p, (string?)c.Attribute("PinName") ?? ""));
            // the coil's operand pin; an operand wired straight into a coil's power input (FBD: RUNG #x Coil(#y)) is read
            //
            bool coilOperand = w.Any(c => c.Name.LocalName == "PCon" && _parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var p) &&
                                          CoilGates.Contains(Gate(p)) && (string?)c.Attribute("PinName") != "in");
            bool edgeBit = w.Any(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("PinName") == "bit");
            if (!writes && !coilOperand || edgeBit) foreach (var r in refs) set.Add(r);
        }
        return set;
    }

    /// <summary>Operand RefIds written by the network (coils, box outputs).</summary>
    public IEnumerable<string> WrittenOperands()
    {
        var set = new HashSet<string>();
        foreach (var w in _wires)
        {
            var refs = w.Select(RefOf).Where(r => r is not null).Cast<string>().ToList();
            if (refs.Count == 0) continue;
            bool writes = w.Any(c => c.Name.LocalName == "PCon" && _parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var p) &&
                                     (IsOutputPin(p, (string?)c.Attribute("PinName") ?? "") ||
                                      (CoilGates.Contains(Gate(p)) || Gate(p) is "Sr" or "Rs") && (string?)c.Attribute("PinName") == "operand"));
            if (writes) foreach (var r in refs) set.Add(r);
        }
        return set;
    }

    // ------------------------------------------------------------------ evaluation

    private static bool? Bool(OperandValue? v) => v?.AsBool;

    private string Name(string? refId) =>
        refId is not null && _ops.TryGetValue(refId, out var o) ? (o.Constant ?? o.Name) : refId ?? "?";

    private double? Number_(string? refId, string uid)
    {
        if (refId is null || !_ops.TryGetValue(refId, out var o)) return null;
        if (o.Constant is { } c)
        {
            if (TimeLiteral(c) is { } ms) return ms;
            string t = c.Replace("_", "");
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
            return null;
        }
        var v = Val(refId, uid);
        if (v is null || !v.IsValid) return null;
        if (o.TypeName is "Real" && v.Raw.Length == 4)
            return BitConverter.Int32BitsToSingle((int)v.AsSigned!.Value);
        if (o.TypeName is "LReal" && v.Raw.Length == 8)
            return BitConverter.Int64BitsToDouble(v.AsSigned!.Value);
        if (o.TypeName is "UInt" or "Word" or "HW_ANY" or "CONN_OUC" && v.Raw.Length == 2) return (ushort)v.AsSigned!.Value;
        if (o.TypeName is "USInt" or "Byte" or "Char" && v.Raw.Length == 1) return v.Raw[0];
        if (o.TypeName is "UDInt" or "DWord" && v.Raw.Length == 4) return (uint)v.AsSigned!.Value;
        return v.AsSigned;
    }

    private string ValueText(string? refId, bool after, string uid)
    {
        if (refId is null || !_ops.TryGetValue(refId, out var o)) return "?";
        if (o.Constant is { } c) return c;
        var v = after ? Aft(refId, uid) : Val(refId, uid);
        if (o.Address is null)
            return v is null ? "(not observable)" : Format(o, v) + " (computed)";
        return v is null ? "-" : Format(o, v);
    }

    /// <summary>Display text of a recorded operand value (TIA-like).</summary>
    public static string Format(BlockOperand o, OperandValue v)
    {
        if (!v.IsValid) return "-";
        if (o.IsBool) return v.AsBool == true ? "TRUE" : "FALSE";
        return o.TypeName switch
        {
            "Real" when v.Raw.Length == 4 => BitConverter.Int32BitsToSingle((int)v.AsSigned!.Value).ToString(CultureInfo.InvariantCulture),
            "LReal" when v.Raw.Length == 8 => BitConverter.Int64BitsToDouble(v.AsSigned!.Value).ToString(CultureInfo.InvariantCulture),
            "Time" when v.Raw.Length == 4 => $"T#{v.AsSigned}MS",
            "Word" or "DWord" or "Byte" or "LWord" => "16#" + Convert.ToHexString(v.Raw),
            "UInt" or "USInt" or "UDInt" or "HW_ANY" or "CONN_OUC" => ((ulong)(v.AsSigned ?? 0) & (v.Raw.Length == 1 ? 0xFFul : v.Raw.Length == 2 ? 0xFFFFul : 0xFFFFFFFFul)).ToString(),
            "String" when v.Raw.Length >= 2 => "'" + System.Text.Encoding.Latin1.GetString(v.Raw, 2, Math.Min(v.Raw[1], v.Raw.Length - 2)) + "'",
            _ => v.AsSigned?.ToString() ?? Convert.ToHexString(v.Raw),
        };
    }

    /// <summary>Signal at an input pin (power rail, another element's output, or an operand).</summary>
    private bool? In(string uid, string pin)
    {
        var at = WiresAt(uid, pin).FirstOrDefault();
        if (at.w is null) return null;
        bool? r = null;
        bool any = false;
        bool? Join(bool? acc, bool? v) { if (!any) { any = true; return v; } return Or(acc, v); }
        foreach (var c in at.w)
        {
            if (c == at.c) continue;
            switch (c.Name.LocalName)
            {
                case "Powerrail": r = Join(r, true); break;
                case "PCon":
                    string su = (string?)c.Attribute("UId") ?? "", sp = (string?)c.Attribute("PinName") ?? "";
                    if (_parts.TryGetValue(su, out var sp_) && IsOutputPin(sp_, sp)) r = Join(r, Out(su, sp));
                    break;
                case "OCon" or "IdentCon":
                    r = Join(r, Bool(ReadValue(RefOf(c) ?? "", uid)));
                    break;
            }
        }
        if (_parts.TryGetValue(uid, out var part) && part.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == pin))
            r = r is null ? null : !r;
        return r;
    }

    /// <summary>
    /// Value of an operand as seen by element <paramref name="readerUid"/>: if a coil earlier in the network
    /// writes it, the value recorded after
    /// the network is used, else the value recorded at the network start.
    /// </summary>
    private OperandValue? ReadValue(string refId, string readerUid)
    {
        int reader = _order.FindIndex(p => (string?)p.Attribute("UId") == readerUid);
        bool writtenBefore = _order.Take(Math.Max(0, reader)).Any(p => CoilGates.Contains(Gate(p)) &&
            OperandRef((string?)p.Attribute("UId") ?? "", "operand") == refId);
        // recorded at the reader's own point (after the coil's store); the old lookup remains for unrecorded operands
        if (_readAt.TryGetValue((readerUid, refId), out int at) && _at(refId, at) is { } own) return own;
        return writtenBefore && _lastWrite.TryGetValue(refId, out int w) && _at(refId, w) is { IsValid: true } a ? a : Val(refId, readerUid);
    }

    private static bool? Or(bool? a, bool? b) => a == true || b == true ? true : a is null || b is null ? null : false;
    private static bool? And(bool? a, bool? b) => a == false || b == false ? false : a is null || b is null ? null : true;

    private string? OperandRef(string uid, string pin)
    {
        var at = WiresAt(uid, pin).FirstOrDefault();
        return at.w?.Select(RefOf).FirstOrDefault(r => r is not null);
    }

    private IEnumerable<string> NumberedInputs(string uid) =>
        PinsOf(uid).Where(p => p.StartsWith("in", StringComparison.Ordinal) && p.Length > 2 && char.IsDigit(p[2]))
                   .OrderBy(p => int.Parse(p[2..]));

    private bool? Out(string uid, string pin)
    {
        if (_memo.TryGetValue((uid, pin), out var m)) return m;
        _memo[(uid, pin)] = null;   // cycle guard
        var p = _parts[uid];
        string g = Gate(p);
        bool? flow = PinsOf(uid).Contains("pre") ? In(uid, "pre") : PinsOf(uid).Contains("in") ? In(uid, "in") : true;
        bool? r = g switch
        {
            "Contact" => And(flow, In(uid, "operand")),
            "NotContact" or "Not" => flow is null ? null : !flow,
            _ when CoilGates.Contains(g) => flow,
            // edge result is not observable; P_TRIG / N_TRIG boxes (PBox / NBox) included: Q needs the edge memory
            // before the box, which is not recorded
            "PContact" or "NContact" or "PBox" or "NBox" => flow == false ? false : null,
            "A" => NumberedInputs(uid).Select(i => In(uid, i)).Aggregate((bool?)true, And),
            "O" => NumberedInputs(uid).Select(i => In(uid, i)).Aggregate((bool?)false, Or),
            "X" => NumberedInputs(uid).Select(i => In(uid, i)).Aggregate((bool?)false, (a, b) => a is null || b is null ? null : a != b),
            _ when Cmp.ContainsKey(g) => And(flow, Compare(g, uid)),
            "Sr" or "Rs" when pin is "q" or "Q" => FlipFlop(g, uid),
            "LRef" when pin == "Q" => TimerQ(uid),
            // without DisableENO the instruction or the called block sets ENO, which is not recorded
            _ when pin is "eno" or "ENO" => Eno(uid, Blocks.EnoSwitch.FollowsEn(p)),
            _ => null,
        };
        if (p.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == pin)) r = r is null ? null : !r;
        _memo[(uid, pin)] = r;
        return r;
    }

    private bool? Eno(string uid, bool followsEn)
    {
        bool? en = PinsOf(uid).Contains("en") ? In(uid, "en") : true;
        return followsEn || en == false ? en : null;
    }

    /// <summary>SR / RS output: the operand after the box (recorded), else computed from the inputs.</summary>
    private bool? FlipFlop(string gate, string uid)
    {
        string? op = OperandRef(uid, "operand");
        if (op is not null && Bool(Aft(op, uid)) is { } recorded) return recorded;
        bool? old = op is null ? null : Bool(Val(op, uid));
        if (gate == "Sr")
        {
            bool? s = In(uid, "s"), r = In(uid, "r1");
            return r == true ? false : s == true ? true : r == false && s == false ? old : null;
        }
        bool? set = In(uid, "s1"), reset = In(uid, "r");
        return set == true ? true : reset == true ? false : set == false && reset == false ? old : null;
    }

    /// <summary>Q of a TON / TOF / TP instance from IN and the elapsed time recorded after the box.</summary>
    private bool? TimerQ(string uid)
    {
        string kind = Name((string?)_parts[uid].Attribute("RefId")).ToUpperInvariant();
        bool? inp = In(uid, "IN");
        double? pt = Number_(OperandRef(uid, "PT"), uid);
        double? et = OperandRef(uid, "ET") is { } e && _ops.TryGetValue(e, out var eo) && eo.Address is not null &&
                     Aft(e, uid) is { IsValid: true } ev ? ev.AsSigned : null;
        if (kind is "CTU" or "CTD" or "CTUD" or "R_TRIG" or "F_TRIG")
        {
            // Q wired to an operand: its recorded value; counter: CV >= PV (CTU) / CV <= 0 (CTD)
            if (OperandRef(uid, "Q") is { } qo && Bool(Aft(qo, uid)) is { } qv) return qv;
            double? cv = OperandRef(uid, "CV") is { } c && Aft(c, uid) is { IsValid: true } cvv ? cvv.AsSigned : null;
            double? pv = Number_(OperandRef(uid, "PV"), uid);
            return kind == "CTU" && cv is not null && pv is not null ? cv >= pv : kind == "CTD" && cv is not null ? cv <= 0 : null;
        }
        if (pt is null || et is null) return kind == "TOF" && inp == true ? true : kind == "TON" && inp == false ? false : null;
        return kind switch
        {
            "TON" => inp is null ? null : inp.Value && et >= pt,
            "TOF" => inp is null ? null : inp.Value || et > 0 && et < pt,
            "TP" => et > 0 && et < pt,
            _ => null,
        };
    }

    /// <summary>Milliseconds of a TIME literal such as T#1S, T#500MS, T#1M30S.</summary>
    private static double? TimeLiteral(string c)
    {
        var m = System.Text.RegularExpressions.Regex.Match(c.ToUpperInvariant().Replace("_", ""),
            @"^(?:L?T|L?TIME)#(-)?(?:(\d+)D)?(?:(\d+)H)?(?:(\d+)M(?!S))?(?:(\d+)S)?(?:(\d+)MS)?$");
        if (!m.Success) return null;
        double ms = 0;
        double G(int i) => m.Groups[i].Success ? double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        ms = G(2) * 86400000 + G(3) * 3600000 + G(4) * 60000 + G(5) * 1000 + G(6);
        return m.Groups[1].Success ? -ms : ms;
    }

    private bool? Compare(string gate, string uid)
    {
        double? a = Number_(OperandRef(uid, "in1"), uid), b = Number_(OperandRef(uid, "in2"), uid);
        if (a is null || b is null) return null;
        return gate switch
        {
            "Eq" => a == b, "Ne" => a != b, "Gt" => a > b, "Ge" => a >= b, "Lt" => a < b, "Le" => a <= b, _ => null,
        };
    }

    /// <summary>Results of plain coils after <see cref="Evaluate"/>: operand RefId → assigned value.</summary>
    public Dictionary<string, bool> CoilResults { get; } = new();

    /// <summary>
    /// Evaluate the network from values recorded at one point before and one point after it (GRAPH conditions,
    /// which are not placed per part).
    /// </summary>
    public List<ElementStatus> Evaluate(Func<string, OperandValue?> before, Func<string, OperandValue?> after)
    {
        int last = Math.Max(1, Stores);
        return Evaluate((r, i) => i >= last ? after(r) ?? before(r) : i == 0 ? before(r) : null, before);
    }

    /// <summary>
    /// Evaluate the network. <paramref name="at"/> gives the value of an operand recorded at point
    /// <c>index</c> of the network (see <see cref="Placements"/>): every part sees its operands as recorded at its own
    /// point, like TIA. <paramref name="fallback"/> supplies operands that are not recorded (computed temps).
    /// </summary>
    public List<ElementStatus> Evaluate(Func<string, int, OperandValue?> at, Func<string, OperandValue?> fallback)
    {
        _at = at;
        _fallback = fallback;
        _readAt = new(); _writeAt = new(); _firstRead = new(); _lastWrite = new();
        foreach (var (r, uid, index, write, _) in Placements())
        {
            if (write)
            {
                _writeAt[(uid, r)] = index;
                if (!_lastWrite.TryGetValue(r, out int w) || index > w) _lastWrite[r] = index;
            }
            else
            {
                _readAt[(uid, r)] = index;
                if (!_firstRead.TryGetValue(r, out int f) || index < f) _firstRead[r] = index;
            }
        }
        _memo.Clear();
        CoilResults.Clear();
        var list = new List<ElementStatus>();
        foreach (var p in _order)
        {
            string g = Gate(p), uid = (string?)p.Attribute("UId") ?? "";
            if (g is "ORef" or "IRef" or "Access" or "NameCon") continue;
            var pins = PinsOf(uid).ToList();
            var operands = new List<(string, string, string)>();
            // one operand written by several output pins of this part (Ret_Val and an
            // output both into one DB variable): the value after the part is the last copy only, and TIA shows at each
            // pin the value that pin wrote. Which copy is last is not known here, so none is shown.
            var outRefs = pins.Where(pin => IsOutputPin(p, pin)).Select(pin => OperandRef(uid, pin)).Where(r => r is not null).ToList();
            foreach (var pin in pins)
            {
                string? r = OperandRef(uid, pin);
                if (r is null) continue;
                bool isOut = IsOutputPin(p, pin) || (CoilGates.Contains(g) || g is "Sr" or "Rs") && pin == "operand";
                bool shared = isOut && IsOutputPin(p, pin) && outRefs.Count(x => x == r) > 1 && _ops.TryGetValue(r, out var so) && so.Constant is null;
                operands.Add((pin, Name(r), shared ? "(not observable)" : ValueText(r, isOut, uid)));
            }
            bool contactLike = g is "Contact" or "NotContact" or "Not" or "PContact" or "NContact" or "PBox" or "NBox" || CoilGates.Contains(g);
            string? dataIn = g == "LRef" ? new[] { "IN", "CU", "CD", "CLK" }.FirstOrDefault(pins.Contains) : null;
            bool? pin_ = pins.Contains("pre") ? In(uid, "pre") : dataIn is not null ? In(uid, dataIn) : pins.Contains("en") ? In(uid, "en")
                       : g == "Sr" ? In(uid, "s") : g == "Rs" ? In(uid, "r")
                       : contactLike && pins.Contains("in") ? In(uid, "in") : Cmp.ContainsKey(g) ? true : null;
            bool? pout = contactLike || Cmp.ContainsKey(g) ? Out(uid, "out")
                       : pins.Contains("ENO") ? Out(uid, "ENO") : Out(uid, "eno");
            // a box whose EN is not wired always runs
            if (pin_ is null && EnOpen(uid) && !contactLike && !Cmp.ContainsKey(g) && g is not ("A" or "O" or "X" or "Sr" or "Rs" or "LRef"))
            {
                pin_ = true;
                pout ??= true;
            }
            if (g is "A" or "O" or "X") { pin_ = null; pout = Out(uid, "out"); }
            if (g is "Sr" or "Rs") pout = Out(uid, pins.Contains("Q") ? "Q" : "q");
            if (g == "LRef" && pins.Contains("Q")) pout = Out(uid, "Q");
            if (CoilGates.Contains(g) && pin_ is null && g == "Coil" && Bool(Aft(OperandRef(uid, "operand") ?? "", uid)) is { } coil)
                pin_ = pout = coil;   // input not computable (e.g. TON.Q): the coil's result shows it
            if (g == "Coil" && pin_ is { } assigned && OperandRef(uid, "operand") is { } target)
                CoilResults[target] = p.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == "operand") ? !assigned : assigned;
            string text = g switch
            {
                "Contact" => p.Elements(_ns + "Negated").Any() ? "NC contact" : "NO contact",
                "Coil" => "Coil", "SCoil" or "SetCoil" => "Set coil", "RCoil" or "ResetCoil" => "Reset coil",
                "PContact" => "P edge", "NContact" => "N edge", "NotContact" or "Not" => "NOT",
                "A" => "AND", "O" => "OR", "X" => "XOR",
                "CRef" => "Call " + Name((string?)p.Element(_ns + "CodeBlock")?.Attribute("RefId") ?? (string?)p.Attribute("RefId")),
                "LRef" => "Instruction " + Name((string?)p.Attribute("RefId")),
                _ when Cmp.TryGetValue(g, out var op) => "Compare " + op,
                _ => g.ToUpperInvariant(),
            };
            list.Add(new ElementStatus(uid, g, text, pin_, pout, operands));
        }
        return list;
    }
}
