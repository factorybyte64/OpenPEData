using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenPEData.Online.Monitoring;

/// <summary>
/// Construct gate for the code point model. The model predicts where the compiler puts
/// its debug code points from the block source. That works only where the point structure follows from the source
/// alone. Two mechanisms are NOT determined by the source:
/// <list type="bullet">
/// <item>register allocation and constant propagation: whether a store to a temp or an FC parameter is a real
/// memory store with a point after it, or stays in a register / is propagated as a constant,</item>
/// <item>code layout: where the compiler places the code of CASE branches, loop bodies after CONTINUE / EXIT,
/// jump targets and call parameter copies.</item>
/// </list>
/// A block is <b>covered</b> only when every construct of every network belongs to the small vocabulary listed
/// below, where every store is a store to memory (FB instance, global DB, M/I/Q) and the code is straight-line
/// (IF/ELSIF/ELSE in SCL is the only branching). Everything else is reported as a gap and keeps the block
/// unverified: unknown means refused, never guessed.
/// </summary>
/// <remarks>
/// Vocabulary:
/// <list type="bullet">
/// <item>LAD/FBD: NO/NC contacts, coils (=, S, R), AND/OR/XOR boxes, compare boxes, MOVE / ADD / SUB, with every
/// operand in memory or a constant.</item>
/// <item>SCL: assignments and IF/ELSIF/ELSE whose operands are in memory or constants and whose expressions use
/// only arithmetic, logic and compare operators (no function, conversion, block call or indexed access), and no
/// IF condition the compiler can decide (identical operands, no variable).</item>
/// <item>STL: bit logic (A, AN, O, ON, X, XN), =, S, R, L, T, +I, -I, *I, with every operand in memory or a
/// constant; no compares, jumps or labels.</item>
/// </list>
/// </remarks>
internal static class PositionCoverage
{
    /// <summary>A construct the verified vocabulary does not cover (network number, 1-based; 0 = whole block).</summary>
    public sealed record Gap(int Network, string Construct)
    {
        /// <summary>The construct class this gap belongs to when it is a candidate for unlocking:
        /// fccall, fbcall, timer, edge. Null for everything else (never unlocked by a switch).</summary>
        public string? Key { get; init; }
        /// <summary>Language of the network (LAD, FBD, SCL, STL); a class can be unlocked per language ("fccall@LAD").</summary>
        public string Lang { get; init; } = "";
        public override string ToString() => Network > 0 ? $"NW{Network}: {Construct}" : Construct;
    }

    private static readonly HashSet<string> LadGates = new(StringComparer.Ordinal)
    {
        "Contact", "Coil", "SCoil", "RCoil", "A", "O", "X", "Eq", "Ne", "Gt", "Ge", "Lt", "Le", "Move", "Add", "Sub",
    };

    private static readonly HashSet<string> SclStatements = new(StringComparer.Ordinal)
    {
        "STAss", "IF", "IFE", "IFEI", "IFEE", "IFEIE",
    };

    private static readonly HashSet<string> SclExpressions = new(StringComparer.Ordinal)
    {
        "ExprPrimD", "ExprPrimC", "ExprPrimE", "ExprDot", "ExprAdd", "ExprSub", "ExprTermM", "ExprAnd", "ExprOr",
        "ExprXor", "ExprTermO", "ExprUnaryN", "ExprUnaryM", "ExprEquG", "ExprEquL", "ExprEquEG", "ExprEquLE",
        "ExprCompE", "ExprCompU",
    };

    private static readonly HashSet<string> SclVariables = new(StringComparer.Ordinal) { "Var", "VarDB", "VarStruct", "VarAbs" };
    private static readonly HashSet<string> SclConstants = new(StringComparer.Ordinal) { "ConstInt", "ConstBool", "ConstDInt", "ConstLInt", "ConstTime" };

    /// <summary>Named constants (SymVa) beyond Int and Bool: class "constassign".</summary>
    private static readonly HashSet<string> NamedConstants = new(StringComparer.Ordinal) { "ConstUSInt", "ConstUInt", "ConstWord" };

    private static readonly HashSet<string> StlOps = new(StringComparer.Ordinal)
    {
        "A", "AN", "O", "ON", "X", "XN", "=", "S", "R", "L", "T", "+I", "-I", "*I",
        // INT compares are NOT covered: in front of a store the compare sometimes has a point of its own
        // and sometimes none; the rule is not determined
    };

    /// <summary>
    /// Construct classes beyond the base vocabulary whose positions were verified separately. Only keys
    /// listed here are accepted; every other class stays a gap.
    /// </summary>
    public static readonly IReadOnlySet<string> Unlocked = new HashSet<string>(StringComparer.Ordinal)
    {
        // FC calls, FB calls, IEC timers, edges, SR/RS, MUL/DIV (Int), FB calls with a global instance DB, empty networks.
        // Not yet: FB calls and IEC timers in SCL; temps.
        "fccall@LAD", "fccall@FBD", "fccall@SCL", "fbcall@LAD", "timer@LAD", "timer@FBD", "edge@LAD",
        "srrs@LAD", "srrs@FBD", "mathbox@FBD", "mathbox@LAD", "fbglobal@LAD", "fbglobal@FBD", "emptynet@FBD", "emptynet@LAD",
        // P/N box, NOT, INC/DEC of an Int
        "pbox@LAD", "notrlo@LAD", "incdec@LAD",
        // array elements with a constant index
        "constidx@LAD", "constidx@FBD",
        // a whole UDT passed to an FC/FB call
        "structparam@LAD", "structparam@FBD",
        // GATHER of a whole Struct / Array of Bool
        "gather@LAD", "gather@FBD",
        // whole HW_ANY / CONN_OUC / TCON_IP_v4 / Array / DTL operands passed to calls
        "sysparam@LAD", "sysparam@FBD",
        // a Bool temp written by a coil and passed to a call in the next rung of the same network
        "temphandoff@LAD", "temphandoff@FBD",
        // a constant-index element of a global Array of UDT passed whole to a call
        "structidx@LAD", "structidx@FBD",
        // placeholder temps: a never-written Bool temp only on contacts and a never-read Bool temp only on plain coils
        // (dead stores after non-constant logic stay a keyless gap)
        "dummycontact@LAD",
        // Bool temps aggregating a condition in one LAD network (one plain coil, later NO contacts; a coil with a
        // constant power input is folded, two or more temps from non-constant logic and a temp copying one bit stay
        // keyless gaps)
        "tempready@LAD",
        // placeholder Int and Bool temps on MOVE boxes and call output pins (an unconditional MOVE from a constant or
        // global operand into a never-read temp has no point; from an FB interface member it stays outside the class)
        "dummybox@LAD",
        // a whole global Array or DTL on the in / out1 pin of a LAD MOVE
        "wholemove@LAD",
        // FB calls and IEC timers on an element of a multi-instance array with a constant index
        "instarray@LAD",
        // plain coils to a never-read temp after logic that is not constant
        "deadcoil@LAD",
        // a call whose ENO feeds in-place ABS boxes of SrcType Int, a whole UDT temp on its InOut pin, a never-written
        // temp on a call input
        "abs@LAD", "structtemp@LAD", "dummycallin@LAD",
        // a ladder of two to four ready temps
        "readyladder@LAD",
        // dead coils on a LAD contact tree (a first contact fanning out into sub-rungs, each into a coil to a
        // never-read temp)
        "deadtree@LAD",
        // the FBD forms of the box and call classes
        "pbox@FBD", "incdec@FBD", "wholemove@FBD", "instarray@FBD", "fbcall@FBD", "dummybox@FBD", "abs@FBD",
        "structtemp@FBD", "dummycallin@FBD",
        // FBD placeholder temps and dead coils (power from one operand or an AND / OR / XOR tree of distinct
        // non-constant operands)
        "dummycontact@FBD", "deadcoil@FBD",
        // an array element with one variable index on a LAD / FBD part (index operand in memory, array global or an FB
        // in/out/static). SCL stays locked.
        "varidx@LAD", "varidx@FBD",
        // an FC call with a whole UDT on every wired InOut pin and none on an Input pin has no copy-back point. LAD only
        "udtinout@LAD",
    };

    /// <summary>
    /// Firmware other than V2.9 and the classes that were also checked for it (identical compiler debug information).
    /// A class that is not listed is accepted on V2.9 only.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ClassFirmwareEvidence =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["4.1"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "fccall", "fbcall", "timer", "edge",
                "srrs", "mathbox", "fbglobal", "emptynet", "pbox", "notrlo", "incdec",
                "constidx", "structparam", "gather", "sysparam",
                "temphandoff", "structidx", "dummycontact", "tempready", "dummybox", "wholemove", "instarray", "deadcoil",
                "abs", "structtemp", "dummycallin", "readyladder", "deadtree", "varidx", "udtinout",
            },
        };

    /// <summary>The unlocked classes that hold for code compiled for <paramref name="firmwareKey"/> ("2.9", "4.1"):
    /// all of <see cref="Unlocked"/> for V2.9 and for offline callers (null), the classes checked for that firmware otherwise.</summary>
    public static IReadOnlySet<string> UnlockedFor(string? firmwareKey) =>
        firmwareKey is null or "2.9" ? Unlocked
        : new HashSet<string>(Unlocked.Where(k => ClassFirmwareEvidence.TryGetValue(firmwareKey, out var cls) && cls.Contains(k.Split('@')[0])),
                              StringComparer.Ordinal);

    /// <summary>True when every construct of the block is in the verified vocabulary.</summary>
    public static bool IsCovered(BlockSource source) => Uncovered(source).Count == 0;

    /// <summary>Every construct of the block outside the verified vocabulary (empty: the block is covered).</summary>
    public static IReadOnlyList<Gap> Uncovered(BlockSource source) => Uncovered(source, Unlocked);

    /// <summary>The gaps of the block when the construct classes <paramref name="unlocked"/> are accepted (used by
    /// tests to evaluate a class before it is unlocked).</summary>
    public static IReadOnlyList<Gap> Uncovered(BlockSource source, IReadOnlySet<string> unlocked) =>
        AllGaps(source).Where(g => g.Key is null || !(unlocked.Contains(g.Key) || unlocked.Contains(g.Key + "@" + g.Lang))).ToList();

    /// <summary>Every construct outside the base vocabulary, with its class key where it has one.</summary>
    public static IReadOnlyList<Gap> AllGaps(BlockSource source)
    {
        var gaps = new List<Gap>();
        if (source.Info.Type is not ("FB" or "FC" or "OB"))
            gaps.Add(new Gap(0, $"block type {source.Info.Type}"));
        // no readable network: know-how protected, system / F-system or empty block
        if (source.Networks.Count == 0)
            gaps.Add(new Gap(0, "no readable network (know-how protected, system or empty block)"));
        // only empty networks: no code, so nothing a measurement could confirm
        else if (source.Networks.All(IsEmptyNetwork))
            gaps.Add(new Gap(0, "block without code (only empty networks)"));
        // two different operands at the same address: one of the offsets is wrong; never shown
        if (SharedAddress(source) is { } shared)
            gaps.Add(new Gap(0, $"operands {shared} have the same address"));
        int n = 0;
        foreach (var net in source.Networks)
        {
            n++;
            string lang = (string?)net.Attribute("Lang") ?? "";
            int before = gaps.Count;
            string code;
            if (net.Elements().Any(e => e.Name.LocalName == "FlgNet"))
            {
                Lad(source, n, net, gaps);
                if (FoldsNeverWrittenTemp(source, n, net))
                    gaps.Add(new Gap(n, "never-written Bool temp in a network with a box, call or set/reset coil (folded to FALSE by the compiler)"));
                if (FoldsLiteralBool(source, n, net))
                    gaps.Add(new Gap(n, "contact on a TRUE / FALSE literal makes the power input of a box, call or set/reset coil constant (folded by the compiler)") { Key = "literalfold" });
                if (StoresLogicToNeverReadTemp(source, n, net, out bool deadCoilDecided, out bool deadTree))
                    gaps.Add(new Gap(n, "coil to a never-read temp after logic that is not constant (the compiler keeps or drops the dead store)")
                        { Key = deadCoilDecided ? "deadcoil" : deadTree ? "deadtree" : null });
                if (NonConstantReadyTemps(source, net) >= 2)
                    // The rung of the second such temp has a point after its first non-constant contact
                    // (LadNetwork.ReadySplitContact); class "readyladder" when that rung is a plain series of contacts
                    gaps.Add(new Gap(n, "two or more temps aggregated from logic that is not constant in one network (the compiler schedules their stores)")
                        { Key = ReadySplitKnown(source, net) ? "readyladder" : null });
                if (ReadyTempCopiesOneBit(source, net))
                    gaps.Add(new Gap(n, "temp written from a single contact and read later in the network (the compiler may keep it as an alias of the bit)"));
                code = lang.StartsWith("FBD", StringComparison.OrdinalIgnoreCase) ? "FBD" : "LAD";
            }
            else if (!net.HasElements && lang is "LAD_CLASSIC" or "LAD" or "FBD_CLASSIC" or "FBD")
            {
                // an empty network (no code); class "emptynet"
                code = lang.StartsWith("FBD", StringComparison.OrdinalIgnoreCase) ? "FBD" : "LAD";
                gaps.Add(new Gap(n, "empty network") { Key = "emptynet" });
            }
            else if (lang == "STL") { Stl(source, n, net, gaps); code = "STL"; }
            else if (lang.StartsWith("SCL", StringComparison.OrdinalIgnoreCase)) { Scl(source, n, net, gaps); code = "SCL"; }
            else { gaps.Add(new Gap(n, $"language {lang}")); code = lang; }
            for (int i = before; i < gaps.Count; i++) gaps[i] = gaps[i] with { Lang = code };
        }
        foreach (int t in TimerOutputCopyAcrossCall(source))
            // when the next
            // network with code starts with a block call on the power rail (LAD) or with an open EN (FBD), the compiler
            // puts that network's start before the timer's ET copy: one point more than the model. In an FB whose only
            // global DB access is a whole UDT on an InOut pin there is no entry prologue, so the extra point passes as
            // the entry and the count check accepts wrong positions. Never unlocked
            gaps.Add(new Gap(t, "IEC timer with its Q output open, followed by a network that starts with a block call on the power rail (the compiler moves the timer's output copy behind that network's start)")
                { Lang = gaps.FirstOrDefault(g => g.Network == t)?.Lang ?? "LAD" });
        return gaps;
    }

    /// <summary>Networks with an IEC timer (TON / TOF / TP) whose Q output is not wired, when the next network with code
    /// starts with a block call that is not behind a contact: its EN wired straight to the power rail (LAD) or not wired
    /// at all (FBD). A next network in another language (SCL, STL), never measured after such a timer, counts as well
    /// (fail-closed).</summary>
    private static IEnumerable<int> TimerOutputCopyAcrossCall(BlockSource source)
    {
        var nets = source.Networks;
        for (int i = 0; i < nets.Count; i++)
        {
            var flg = nets[i].Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (flg is null) continue;
            bool openTimer = flg.Descendants().Where(e => e.Name.LocalName == "LRef")
                .Any(l => Name(source, (string?)l.Attribute("RefId") ?? "").ToUpperInvariant() is "TON" or "TOF" or "TP"
                          && !WiredPins(flg, (string?)l.Attribute("UId")).Any(pin => pin.Equals("Q", StringComparison.OrdinalIgnoreCase)));
            if (!openTimer) continue;
            int j = i + 1;
            while (j < nets.Count && IsEmptyNetwork(nets[j])) j++;
            if (j == nets.Count) continue;
            var next = nets[j].Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (next is null || StartsWithCall(next)) yield return i + 1;
        }
    }

    /// <summary>The wire into the call's EN has another consumer besides the call (the power rail excluded: it is no
    /// RLO to save).</summary>
    private static bool EnSharedWithOtherParts(XElement flg, string? uid)
    {
        foreach (var w in flg.Descendants().Where(w => w.Name.LocalName == "Wire"))
        {
            var cons = w.Elements().ToList();
            if (!cons.Any(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid &&
                               ((string?)c.Attribute("PinName") ?? "").Equals("en", StringComparison.OrdinalIgnoreCase))) continue;
            if (cons.Any(c => c.Name.LocalName == "Powerrail")) return false;
            // one source (an out / eno / Q pin or an operand) and more than one consumer (any other pin: fail-closed)
            int consumers = cons.Count(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("PinName") is not ("out" or "eno" or "ENO" or "Q" or "out1"));
            return consumers > 1;
        }
        return false;
    }

    /// <summary>A block call of the network has its EN on the power rail or open (not wired, or wired to an operand
    /// without a reference: FBD's open EN).</summary>
    private static bool StartsWithCall(XElement flg)
    {
        var emptyOperands = flg.Descendants().Where(e => e.Name.LocalName == "ORef" && e.Attribute("RefId") is null)
            .Select(e => (string?)e.Attribute("UId")).ToHashSet();
        foreach (var call in flg.Descendants().Where(e => e.Name.LocalName == "CRef"))
        {
            string? uid = (string?)call.Attribute("UId");
            var enWires = flg.Descendants().Where(w => w.Name.LocalName == "Wire" && w.Elements().Any(c =>
                c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid && ((string?)c.Attribute("PinName") ?? "").Equals("en", StringComparison.OrdinalIgnoreCase))).ToList();
            if (enWires.Count == 0 || enWires.Any(w => w.Elements().Any(c => c.Name.LocalName == "Powerrail"
                    || c.Name.LocalName == "OCon" && emptyOperands.Contains((string?)c.Attribute("UId"))))) return true;
        }
        return false;
    }

    /// <summary>
    /// The operand lives in memory, where every store is a real store the compiler cannot keep in a register:
    /// a global operand (M, I, Q, DB member) or an Input / Output / Static member of an FB (its instance DB).
    /// Temps, InOut and every FC / OB parameter are refused (register allocation). Indexed access is refused.
    /// </summary>
    public static bool IsMemory(BlockSource source, string refId)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || o.Address is null) return false;
        if (o.Name.Contains('[')) return false;
        if (!o.Name.StartsWith('#')) return true;
        if (source.Info.Type != "FB") return false;
        string first = o.Name.TrimStart('#').Split(' ')[0].Split('.')[0];
        return source.Sections.TryGetValue(first, out var sec) && sec is "Input" or "Output" or "Static";
    }

    /// <summary>
    /// Every operand the block's networks use is in memory or a constant (no temp, InOut or parameter; an array element
    /// with a constant index in memory has a fixed address and counts as memory). The SCL
    /// rules for such code follow the store mechanism directly (SclNetwork <c>memoryOnly</c>); this is independent
    /// of whether the block is covered.
    /// </summary>
    public static bool AllOperandsInMemory(BlockSource source) =>
        !Uncovered(source).Any(g => g.Construct.StartsWith("operand ", StringComparison.Ordinal) && g.Key is not ("constidx" or "wholemove"));

    /// <summary>The block accesses a member of a global DB (IntRefData GlobalAccess).</summary>
    public static bool AccessesGlobalDb(BlockSource source) =>
        source.IntRefData?.Descendants().Any(e => e.Name.LocalName == "GlobalAccess") == true;

    /// <summary>The FB is expected to start with an entry prologue: it accesses a global DB other than by passing a whole
    /// UDT / Struct (an FB whose only global accesses are whole structures has no prologue). An extra point the model does not know would otherwise pass as the entry
    /// of such an FB.</summary>
    public static bool ExpectsEntryPrologue(BlockSource source) =>
        source.IntRefData?.Descendants().Any(e => e.Name.LocalName == "GlobalAccess" &&
            (string?)e.Attribute("Type") is not ("Block_UDT" or "Struct" or "Block_SDT")) == true;

    /// <summary>Shortest FB entry prologue measured: the first point after it is at 0x0F or later (the prologue grows with the block). An assumed entry that ends earlier is something else.</summary>
    public const uint MinPrologueEnd = 0x0F;

    /// <summary>A non-indexed, elementary member of the Temp section.</summary>
    private static bool IsPlainTemp(BlockSource source, string refId)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || !o.Name.StartsWith('#') || o.Name.Contains('[') || o.Name.Contains('.')) return false;
        return source.Sections.TryGetValue(o.Name.TrimStart('#').Split(' ')[0], out var sec) && sec == "Temp" &&
               BlockSource.TypeSize(o.TypeName) > 0;
    }

    /// <summary>
    /// Class "fcparam": an elementary, non-indexed operand of an FC parameter used only on LAD
    /// contacts, compare contacts, plain / set / reset coils and MOVE / ADD / SUB pins:
    /// an Input parameter the block never writes; an elementary member of a structured InOut parameter (<c>#pu.x</c>,
    /// reached through a pointer: every store is a memory store with a point); an elementary Output / InOut
    /// parameter written exactly once, by an ADD / SUB or by a plain coil in a network that reads memory (a global
    /// operand or an InOut member; <c>#qb := #b</c> keeps no point), with a store to memory in a later
    /// network (set / reset coils and MOVE are ambiguous). The other elementary Output /
    /// InOut stores live in a local slot the compiler may merge with a later write of the same parameter or sink into the block end when nothing with a point follows: keyless gaps.
    /// </summary>
    private static bool IsFcParameterOperand(BlockSource source, string refId) => FcParamClass(source).TryGetValue(refId, out var c) && c != FcParam.None;

    /// <summary>An FC parameter operand of class "fcparam" whose stores are memory stores with a point (an InOut
    /// member, or an elementary Output / InOut written once with a memory store in a later network); BlockMonitor
    /// models it as memory.</summary>
    public static bool FcParamStoreIsMemoryLike(BlockSource source, string refId) =>
        FcParamClass(source).TryGetValue(refId, out var c) && c == FcParam.MemoryLike;

    private enum FcParam { None, ReadOnlyInput, MemoryLike }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockSource, Dictionary<string, FcParam>> FcParamCache = new();

    private static Dictionary<string, FcParam> FcParamClass(BlockSource source) => FcParamCache.GetValue(source, src =>
    {
        var res = new Dictionary<string, FcParam>();
        if (src.Info.Type != "FC") return res;
        string? Section(BlockOperand o) => o.Name.StartsWith('#') && !o.Name.Contains('[')
            && src.Sections.TryGetValue(o.Name.TrimStart('#').Split(' ')[0].Split('.')[0], out var s) && s is "Input" or "Output" or "InOut"
            && BlockSource.TypeSize(o.TypeName) > 0 ? s : null;
        bool IsMember(BlockOperand o) => o.Name.Contains('.');
        var writes = new Dictionary<string, List<int>>(); var other = new HashSet<string>(); var reads = new HashSet<string>();
        var memStoreNets = new HashSet<int>(); var memReadNets = new HashSet<int>();
        int n = 0;
        foreach (var net in src.Networks)
        {
            n++;
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            var parts = flg?.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements().ToList();
            if (flg is null || parts is null || (string?)flg.Attribute("Lang") is not ("LAD_CLASSIC" or "LAD"))
            {
                // a parameter used outside LAD stays outside the class
                foreach (var r in net.Descendants().Select(e => (string?)e.Attribute("RefId")).Where(r => r is not null)) other.Add(r!);
                continue;
            }
            foreach (var use in parts.Where(e => e.Name.LocalName is "Access" or "ORef" && e.Attribute("RefId") is not null))
            {
                string r = (string)use.Attribute("RefId")!, uid = (string?)use.Attribute("UId") ?? "";
                if (!src.Operands.TryGetValue(r, out var o) || o.Constant is not null) continue;
                var wire = flg.Descendants().Where(e => e.Name.LocalName == "Wire")
                    .FirstOrDefault(w => w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && (string?)c.Attribute("UId") == uid));
                var pins = wire?.Elements().Where(c => c.Name.LocalName is "PCon" or "NameCon").ToList();
                var pin = pins is { Count: 1 } ? pins[0] : null;
                var part = pin is null ? null : parts.FirstOrDefault(e => e.Name.LocalName == "Part" && (string?)e.Attribute("UId") == (string?)pin.Attribute("UId"));
                string gate = (string?)part?.Attribute("Gate") ?? "", pn = (string?)pin?.Attribute("PinName") ?? "";
                bool write = gate is "Coil" or "SCoil" or "RCoil" && pn == "operand" || gate is "Move" or "Add" or "Sub" && pn is "out" or "out1";
                bool read = gate is "Contact" && pn == "operand" || gate is "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le" && pn is "in1" or "in2"
                            || gate is "Move" && pn == "in" || gate is "Add" or "Sub" && pn is "in1" or "in2";
                bool param = Section(o) is not null;
                if (write && (!o.Name.StartsWith('#') || param && IsMember(o))) memStoreNets.Add(n);
                if (read && (!o.Name.StartsWith('#') || param && IsMember(o))) memReadNets.Add(n);
                if (!param) continue;
                if (write) (writes.TryGetValue(r, out var l) ? l : writes[r] = new List<int>()).Add(gate is "SCoil" or "RCoil" or "Move" ? -n : gate == "Coil" ? n : 1000 + n);
                else if (read) reads.Add(r);
                else other.Add(r);
            }
        }
        foreach (var (r, o) in src.Operands)
        {
            if (other.Contains(r) || Section(o) is not { } sec) continue;
            var w = writes.GetValueOrDefault(r);
            if (sec == "Input") { if (w is null && reads.Contains(r)) res[r] = FcParam.ReadOnlyInput; }
            else if (IsMember(o)) { if (sec == "InOut") res[r] = FcParam.MemoryLike; }
            // write codes: -n set / reset coil or MOVE in network n (outside the class), n plain coil, 1000 + n ADD / SUB
            else if (w is { Count: 1 } && w[0] > 0 && (w[0] % 1000) is var wn && memStoreNets.Any(k => k > wn)
                     && (w[0] > 1000 || memReadNets.Contains(wn))) res[r] = FcParam.MemoryLike;
        }
        return res;
    });

    private static bool IsConstant(BlockSource source, string refId) =>
        source.Operands.TryGetValue(refId, out var o) && o.Constant is not null;

    private static string Name(BlockSource source, string refId) =>
        source.Operands.TryGetValue(refId, out var o) ? o.Constant ?? o.Name : "operand " + refId;

    private static void Operand(BlockSource source, int n, string? refId, List<Gap> gaps)
    {
        if (refId is null || IsConstant(source, refId) || IsMemory(source, refId)) return;
        if (IsConstantIndexedMemory(source, refId))
        {
            gaps.Add(new Gap(n, $"operand {Name(source, refId)} is an array element with a constant index") { Key = "constidx" });
            return;
        }
        if (IsConstantIndexedMemory(source, refId, requireAddress: false))
        {
            // in memory, but the element's address cannot be derived (BlockSource.ElementOffset: a Bool element
            // of an FB interface array or of an SCL access); not "operand ...": the code is memory-only code all the same
            gaps.Add(new Gap(n, $"array element {Name(source, refId)} whose address cannot be derived"));
            return;
        }
        if (IsPlainTemp(source, refId) && DummyTemps(source).Contains(refId))
        {
            gaps.Add(new Gap(n, $"operand {Name(source, refId)} is a temp that is only read or only written")
                { Key = IsContactCoilDummy(source, refId) ? "dummycontact" : DummyBoxKey(source, refId, n) ?? "dummytemp" });
            return;
        }
        if (IsPlainTemp(source, refId) && HandoffTemps(source).Contains(refId))
        {
            gaps.Add(new Gap(n, $"temp {Name(source, refId)} written by a coil and passed to a call in the same network") { Key = "temphandoff" });
            return;
        }
        if (IsPlainTemp(source, refId) && ReadyTemps(source).Contains(refId))
        {
            gaps.Add(new Gap(n, $"temp {Name(source, refId)} written by a coil and read on contacts later in the same network") { Key = "tempready" });
            return;
        }
        if (IsVariableIndexedMemory(source, refId))
        {
            gaps.Add(new Gap(n, $"operand {Name(source, refId)} is an array element with a variable index") { Key = "varidx" });
            return;
        }
        if (IsWholeMoveOperand(source, refId))
        {
            gaps.Add(new Gap(n, $"operand {Name(source, refId)} is a whole global Array or DTL on a MOVE") { Key = "wholemove" });
            return;
        }
        if (IsCallStructTemp(source, refId))
        {
            gaps.Add(new Gap(n, $"whole struct temp {Name(source, refId)} passed to calls only") { Key = "structtemp" });
            return;
        }
        gaps.Add(new Gap(n, $"operand {Name(source, refId)} is not in memory (temp, parameter, InOut or indexed)")
            { Key = IsPlainTemp(source, refId) ? "temp" : IsFcParameterOperand(source, refId) ? "fcparam" : null });
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockSource, HashSet<string>> DummyTempCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockSource, HashSet<string>> NeverWrittenCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockSource, HashSet<string>> HandoffCache = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockSource, HashSet<string>> ReadyCache = new();

    /// <summary>
    /// Bool temps that aggregate a condition inside one LAD network (a "ready" pattern: rungs end in
    /// <c>Coil(#tempReady1)</c> .. <c>Coil(#tempReady4)</c>, a later rung of the same network reads them in series on
    /// contacts). The temp is used in exactly one network of the block, written there by exactly one plain coil and
    /// otherwise only read on NO contacts that come after the coil in the network's part order. Class "tempready".
    /// </summary>
    private static HashSet<string> ReadyTemps(BlockSource source) => ReadyCache.GetValue(source, src =>
    {
        var ok = new HashSet<string>(); var bad = new HashSet<string>(); var seen = new HashSet<string>();
        foreach (var net in src.Networks)
        {
            var refs = net.Descendants().Select(e => (string?)e.Attribute("RefId")).Where(r => r is not null).Select(r => r!).ToHashSet();
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            string lang = (string?)net.Attribute("Lang") ?? "";
            if (flg is null || lang is not ("LAD" or "LAD_CLASSIC")) { bad.UnionWith(refs); continue; }
            var order = flg.Descendants().Where(e => e.Name.LocalName is "Part" or "CRef" or "LRef" or "Call")
                           .Select((e, i) => (uid: (string?)e.Attribute("UId") ?? "", e, i)).ToDictionary(x => x.uid, x => (x.e, x.i));
            var orefs = flg.Descendants().Where(e => e.Name.LocalName is "ORef" or "Access" or "IdentCon" && e.Attribute("RefId") is not null).ToList();
            foreach (var g in orefs.GroupBy(o => (string)o.Attribute("RefId")!))
            {
                if (!src.Operands.TryGetValue(g.Key, out var op) || !op.IsBool || !IsPlainTemp(src, g.Key)) continue;
                if (!seen.Add(g.Key)) { bad.Add(g.Key); continue; }   // used in a second network
                var uids = g.Select(o => (string?)o.Attribute("UId")).ToHashSet();
                var ends = flg.Descendants().Where(w => w.Name.LocalName == "Wire" &&
                               w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && uids.Contains((string?)c.Attribute("UId"))))
                              .SelectMany(w => w.Elements().Where(c => c.Name.LocalName == "PCon"))
                              .Select(c => (part: order.TryGetValue((string?)c.Attribute("UId") ?? "", out var pt) ? pt : default,
                                            pin: (string?)c.Attribute("PinName") ?? "")).ToList();
                bool Plain(XElement? q, string gate) => q is not null && q.Name.LocalName == "Part" && (string?)q.Attribute("Gate") == gate
                                                        && !q.Elements().Any(x => x.Name.LocalName == "Negated");
                var coils = ends.Where(e => Plain(e.part.e, "Coil") && e.pin == "operand").ToList();
                var contacts = ends.Where(e => Plain(e.part.e, "Contact") && e.pin == "operand").ToList();
                if (coils.Count == 1 && contacts.Count >= 1 && coils.Count + contacts.Count == ends.Count
                    && contacts.All(c => c.part.i > coils[0].part.i)) ok.Add(g.Key);
                else bad.Add(g.Key);
            }
            // a temp the network uses without an operand wire (an SCL / STL part of the network) is not covered
            bad.UnionWith(refs.Where(r => !orefs.Any(o => (string?)o.Attribute("RefId") == r)));
        }
        ok.ExceptWith(bad);
        return ok;
    });

    /// <summary>
    /// Bool temps used only as a handoff inside one network (rung 1 ends in <c>Coil(#tempBool)</c>,
    /// rung 2 passes <c>#tempBool</c> to a call input). In every LAD/FBD network that uses the temp it is written by
    /// exactly one plain coil and otherwise only wired to block call (CRef) pins; no other network kind uses it.
    /// Class "temphandoff".
    /// </summary>
    private static HashSet<string> HandoffTemps(BlockSource source) => HandoffCache.GetValue(source, src =>
    {
        var ok = new HashSet<string>(); var bad = new HashSet<string>();
        var sections = Blocks.FlgNetRenderer.ParseParamSections(src.IntRefData);
        foreach (var net in src.Networks)
        {
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (flg is null)
            {
                foreach (var r in net.Descendants().Select(e => (string?)e.Attribute("RefId")).Where(r => r is not null)) bad.Add(r!);
                continue;
            }
            var parts = flg.Descendants().Where(e => e.Name.LocalName is "Part" or "CRef" or "LRef" or "Call")
                           .ToDictionary(e => (string?)e.Attribute("UId") ?? "", e => e);
            var orefs = flg.Descendants().Where(e => e.Name.LocalName is "ORef" or "Access" or "IdentCon" && e.Attribute("RefId") is not null)
                           .ToList();
            foreach (var g in orefs.GroupBy(o => (string)o.Attribute("RefId")!))
            {
                if (!src.Operands.TryGetValue(g.Key, out var op) || !op.IsBool || !IsPlainTemp(src, g.Key)) continue;
                var uids = g.Select(o => (string?)o.Attribute("UId")).ToHashSet();
                var ends = flg.Descendants().Where(w => w.Name.LocalName == "Wire" &&
                               w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && uids.Contains((string?)c.Attribute("UId"))))
                              .SelectMany(w => w.Elements().Where(c => c.Name.LocalName == "PCon")
                                  // the wire runs from the operand to the pin (input) when the operand comes first
                                  .Select(c => (c, intoPin: w.Elements().First().Name.LocalName is "OCon" or "IdentCon")))
                              .Select(x => (part: parts.TryGetValue((string?)x.c.Attribute("UId") ?? "", out var pt) ? pt : null,
                                            pin: (string?)x.c.Attribute("PinName") ?? "", x.intoPin)).ToList();
                int coils = ends.Count(e => e.part is { } q && q.Name.LocalName == "Part" && (string?)q.Attribute("Gate") == "Coil"
                                            && e.pin == "operand" && !q.Elements().Any(x => x.Name.LocalName == "Negated"));
                // a call input, never an output or InOut: the callee's parameter section is Input where the operand table
                // carries it, and the wire runs into the pin
                int calls = ends.Count(e => e.part is { } q && q.Name.LocalName == "CRef" && e.intoPin
                                            && !((string?)q.Attribute("RefId") is { } cr && sections.TryGetValue(cr, out var secs)
                                                 && secs.TryGetValue(e.pin, out var sec) && sec != "Input"));
                if (coils == 1 && calls >= 1 && coils + calls == ends.Count) ok.Add(g.Key); else bad.Add(g.Key);
            }
        }
        ok.ExceptWith(bad);
        return ok;
    });

    // Parts whose code points do not depend on whether their power input is a constant: contacts, logic boxes,
    // comparators and plain coils.
    private static readonly HashSet<string> FoldNeutralGates = new(StringComparer.Ordinal)
        { "Contact", "NotContact", "Coil", "A", "O", "X", "Not", "Eq", "Ne", "Gt", "Ge", "Lt", "Le" };

    private static readonly OperandValue FalseValue = new(null!, new byte[] { 0 }, 0x0F);

    /// <summary>
    /// A never-written Bool temp of an optimized block reads as FALSE, and the compiler folds it: a call whose EN it
    /// switches off disappears with all its code points, a set/reset coil it switches
    /// off has no store. The network is evaluated with these temps FALSE and every other operand unknown;
    /// when the power input of a part outside <see cref="FoldNeutralGates"/> becomes a constant, the network is a gap
    /// without a class key. A never-written temp in an OR branch next to unknown logic leaves the power flow unknown.
    /// </summary>
    private static bool FoldsNeverWrittenTemp(BlockSource source, int n, XElement net)
    {
        DummyTemps(source);
        if (!NeverWrittenCache.TryGetValue(source, out var never) || never.Count == 0) return false;
        var bools = never.Where(r => source.Operands.TryGetValue(r, out var o) && o.IsBool).ToHashSet();
        if (!net.Descendants().Any(e => (string?)e.Attribute("RefId") is { } r && bools.Contains(r))) return false;
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData);
        var unknown = new LadNetwork(n, net, source.Operands, paramSections)
            .Evaluate((_, _) => null, _ => null).ToDictionary(e => e.Uid, e => e.PowerIn);
        var folded = new LadNetwork(n, net, source.Operands, paramSections)
            .Evaluate((r, _) => bools.Contains(r) ? FalseValue : null, r => bools.Contains(r) ? FalseValue : null);
        return folded.Any(e => !FoldNeutralGates.Contains(e.Kind) && e.PowerIn is not null
                               && (!unknown.TryGetValue(e.Uid, out var u) || u is null));
    }

    private static readonly OperandValue TrueValue = new(null!, new byte[] { 1 }, 0x0F);

    /// <summary>
    /// A contact on a TRUE / FALSE literal is folded by the compiler: a call whose EN it drives has
    /// no EN condition point, a MOVE it switches off disappears. Not verified:
    /// when folding the literals makes the power input of a part outside <see cref="FoldNeutralGates"/> constant, the
    /// network is a gap without a key. Contacts, logic and plain coils behind a literal stay covered.
    /// </summary>
    private static bool FoldsLiteralBool(BlockSource source, int n, XElement net)
    {
        OperandValue? Lit(string r) => source.Operands.TryGetValue(r, out var o) && o.IsBool && o.Constant is { } c
            ? c.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || c == "1" ? TrueValue
            : c.Equals("FALSE", StringComparison.OrdinalIgnoreCase) || c == "0" ? FalseValue : null
            : null;
        if (!net.Descendants().Any(e => (string?)e.Attribute("RefId") is { } r && Lit(r) is not null)) return false;
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData);
        var unknown = new LadNetwork(n, net, source.Operands, paramSections)
            .Evaluate((_, _) => null, _ => null).ToDictionary(e => e.Uid, e => e.PowerIn);
        var folded = new LadNetwork(n, net, source.Operands, paramSections).Evaluate((r, _) => Lit(r), Lit);
        var flg = net.Elements().First(e => e.Name.LocalName == "FlgNet");
        var hit = folded.Where(e => !FoldNeutralGates.Contains(e.Kind) && e.PowerIn is not null
                               && (!unknown.TryGetValue(e.Uid, out var u) || u is null)
                               && LiteralContactFeeds(flg, e.Uid, r => Lit(r) is not null, new HashSet<string>())).ToList();
        return hit.Count > 0;
    }

    private static readonly HashSet<string> LogicGates = new(StringComparer.Ordinal) { "Contact", "NotContact", "A", "O", "X", "Not" };

    /// <summary>A contact on a literal lies on the power path into part <paramref name="uid"/> through contacts and
    /// logic only.</summary>
    private static bool LiteralContactFeeds(XElement flg, string uid, Func<string, bool> isLiteral, HashSet<string> seen)
    {
        if (!seen.Add(uid)) return false;
        var parts = flg.Descendants().Where(e => e.Name.LocalName is "Part" or "CRef" or "LRef" && e.Attribute("UId") is not null)
            .ToDictionary(e => (string)e.Attribute("UId")!);
        var orefs = flg.Descendants().Where(e => e.Name.LocalName == "ORef" && e.Attribute("RefId") is not null)
            .ToDictionary(e => (string)e.Attribute("UId")!, e => (string)e.Attribute("RefId")!);
        foreach (var w in flg.Descendants().Where(e => e.Name.LocalName == "Wire"))
        {
            var ends = w.Elements().ToList();
            if (!ends.Any(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid && (string?)c.Attribute("PinName") is not ("out" or "eno" or "ENO" or "operand"))) continue;
            foreach (var c in ends.Where(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") != uid && (string?)c.Attribute("PinName") is "out"))
            {
                string src = (string?)c.Attribute("UId") ?? "";
                if (!parts.TryGetValue(src, out var sp) || !LogicGates.Contains((string?)sp.Attribute("Gate") ?? "")) continue;
                bool lit = flg.Descendants().Where(e => e.Name.LocalName == "Wire").Any(x =>
                    x.Elements().Any(e => e.Name.LocalName == "PCon" && (string?)e.Attribute("UId") == src && (string?)e.Attribute("PinName") == "operand") &&
                    x.Elements().Any(e => e.Name.LocalName == "OCon" && orefs.TryGetValue((string?)e.Attribute("UId") ?? "", out var r) && isLiteral(r)));
                if (lit || LiteralContactFeeds(flg, src, isLiteral, seen)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Temps the block only reads (never written in any network) or only writes (never read in any network), all of
    /// them in LAD/FBD networks (a temp in an SCL or STL network is never in the set). Programs use such placeholders
    /// (a dummy input on contacts, a dummy output on unused outputs). Class "dummytemp": the hypothesis is that
    /// a read of a never-written temp and a dead store to a never-read temp do not change the code points.
    /// </summary>
    private static HashSet<string> DummyTemps(BlockSource source) => DummyTempCache.GetValue(source, src =>
    {
        var read = new HashSet<string>(); var written = new HashSet<string>(); var elsewhere = new HashSet<string>();
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(src.IntRefData);
        int n = 0;
        foreach (var net in src.Networks)
        {
            n++;
            if (net.Elements().Any(e => e.Name.LocalName == "FlgNet"))
            {
                var lad = new LadNetwork(n, net, src.Operands, paramSections);
                read.UnionWith(lad.ReadOperands());
                written.UnionWith(lad.WrittenOperands());
            }
            else
                foreach (var r in net.Descendants().Select(e => (string?)e.Attribute("RefId")).Where(r => r is not null)) elsewhere.Add(r!);
        }
        var result = new HashSet<string>();
        foreach (var r in read.Union(written))
            if (!elsewhere.Contains(r) && (!written.Contains(r) || !read.Contains(r))) result.Add(r);
        var never = new HashSet<string>(result.Where(r => !written.Contains(r) && IsPlainTemp(src, r)));
        NeverWrittenCache.AddOrUpdate(src, never);
        return result;
    });

    /// <summary>
    /// Held-out RH: a plain coil to a temp the block never reads (#tempDummyOut) behind logic that is not
    /// constant after the never-written temps fold to FALSE is a dead store the compiler sometimes keeps as a local slot
    /// store with a point of its own and sometimes drops (no rule from
    /// the source separates them). Such a network is a gap without a class key. A pure placeholder chain (constant FALSE)
    /// into the temp is folded away and stays in class "dummycontact".
    /// </summary>
    /// <summary>
    /// In a "tempready" network the model is exact when at most one temp coil has a
    /// power input that is not constant (17 of 17); with two or more the compiler stores the earlier temp late, after it
    /// has already read the first contacts of the next rung, and the extra point is not predictable from the source (31
    /// of 31 such blocks off by 0 to 2 points). Counts the coils to "tempready" temps whose power input stays unknown
    /// when constants (TRUE/FALSE, never-written temps, temps written from constants) are folded.
    /// </summary>
    private static int NonConstantReadyTemps(BlockSource source, XElement net)
    {
        var ready = ReadyTemps(source);
        if (ready.Count == 0 || !net.Descendants().Any(e => (string?)e.Attribute("RefId") is { } r && ready.Contains(r))) return 0;
        var (never, neverRead) = PlaceholderTemps(source);
        var lad = new LadNetwork(0, net, source.Operands, Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData),
                                 r => IsPlainTemp(source, r), null, never, neverRead);
        return lad.Coils().Count(c => c.Operand is { } r && ready.Contains(r) && lad.ConstantPowerIn(c.Uid) is null);
    }

    private static bool ReadySplitKnown(BlockSource source, XElement net)
    {
        var (never, neverRead) = PlaceholderTemps(source);
        var lad = new LadNetwork(0, net, source.Operands, Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData),
                                 r => IsPlainTemp(source, r), null, never, neverRead);
        // measured only with a global DB bit there; an M bit there moves the point
        // (the M bit is recorded elsewhere): not in the class
        // a ready rung with a single contact that is not constant moves TIA's points: keyless gap
        if (lad.ReadyRungWithOneContact()) return false;
        return lad.ReadySplitContact() is { } c && lad.ContactOperand(c) is { } r && source.Operands.TryGetValue(r, out var o)
               && o.Address?.Key is { } k && k.StartsWith("DB", StringComparison.Ordinal);
    }

    /// <summary>
    /// A "tempready" temp written by a coil whose
    /// power input is a single contact on the rail has no store when the network reads it again into a TON; the
    /// compiler keeps it as an alias of the bit. Refused (a keyless gap) wherever the temp copies one bit.
    /// </summary>
    private static bool ReadyTempCopiesOneBit(BlockSource source, XElement net)
    {
        var ready = ReadyTemps(source);
        if (ready.Count == 0 || !net.Descendants().Any(e => (string?)e.Attribute("RefId") is { } r && ready.Contains(r))) return false;
        var (never, neverRead) = PlaceholderTemps(source);
        var lad = new LadNetwork(0, net, source.Operands, Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData),
                                 r => IsPlainTemp(source, r), null, never, neverRead);
        return lad.Coils().Any(c => c.Operand is { } r && ready.Contains(r) && lad.FedBySingleContact(c.Uid));
    }

    /// <param name="decided">Every such coil is one the dead coil model decides (class "deadcoil", see
    /// <c>LadNetwork.DeadCoilUndecided</c>), and none copies a single DB / instance data bit right before a call output into
    /// the same temp.</param>
    /// <param name="tree">Not decided, but every undecided coil sits on a contact tree (<c>LadNetwork.DeadCoilOnContactTree</c>,
    /// class "deadtree", locked) and none copies a single data bit before a call output.</param>
    private static bool StoresLogicToNeverReadTemp(BlockSource source, int n, XElement net, out bool decided, out bool tree)
    {
        decided = false; tree = false;
        var (never, neverRead) = PlaceholderTemps(source);
        if (neverRead.Count == 0) return false;
        var flg = net.Elements().First(e => e.Name.LocalName == "FlgNet");
        var coils = new List<string>();
        foreach (var part in flg.Descendants().Where(e => e.Name.LocalName == "Part" && (string?)e.Attribute("Gate") == "Coil"))
        {
            string uid = (string?)part.Attribute("UId") ?? "";
            // the operand wired to the coil's operand pin
            var wire = flg.Descendants().Where(e => e.Name.LocalName == "Wire").FirstOrDefault(w => w.Elements().Any(c =>
                c.Name.LocalName is "PCon" or "NameCon" && (string?)c.Attribute("UId") == uid && (string?)c.Attribute("PinName") == "operand"));
            var con = wire?.Elements().FirstOrDefault(c => c.Name.LocalName is "OCon" or "IdentCon");
            string? cuid = (string?)con?.Attribute("UId");
            string? refId = (string?)con?.Attribute("RefId") ?? (string?)flg.Descendants()
                .FirstOrDefault(e => e.Name.LocalName is "ORef" or "Access" && (string?)e.Attribute("UId") == cuid)?.Attribute("RefId");
            if (refId is not null && neverRead.Contains(refId)) coils.Add(uid);
        }
        if (coils.Count == 0) return false;
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData);
        var folded = new LadNetwork(0, net, source.Operands, paramSections)
            .Evaluate((r, _) => never.Contains(r) ? FalseValue : null, r => never.Contains(r) ? FalseValue : null)
            .ToDictionary(e => e.Uid, e => e.PowerIn);
        var dead = coils.Where(c => !folded.TryGetValue(c, out var v) || v is null).ToList();
        if (dead.Count == 0) return false;
        var lad = new LadNetwork(0, net, source.Operands, paramSections, r => IsPlainTemp(source, r), null, never, neverRead);
        // a coil that copies a single DB / instance data bit drops its store when the next write of the temp is a coil or the
        // block end; before a call output into the same temp it kept a point 9 times and
        // dropped it once: undecided
        bool BeforeCall(string c) => lad.CopiesSingleDataBit(c) && lad.Coils().First(x => x.Uid == c).Operand is { } t && NextWriteIsCall(source, n, c, t);
        decided = dead.All(c => !lad.DeadCoilUndecided(c) && !BeforeCall(c));
        tree = !decided && dead.All(c => (!lad.DeadCoilUndecided(c) || lad.DeadCoilOnContactTree(c)) && !BeforeCall(c));
        return true;
    }

    /// <summary>The next write of the temp after coil <paramref name="coil"/> of network <paramref name="n"/>, in program
    /// order over the block's LAD/FBD networks, is an output pin of a box or call (not a coil, not the block end).</summary>
    private static bool NextWriteIsCall(BlockSource source, int n, string coil, string refId)
    {
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData);
        int i = 0; bool after = false;
        foreach (var net in source.Networks)
        {
            i++;
            if (i < n || !net.Elements().Any(e => e.Name.LocalName == "FlgNet")) continue;
            foreach (var (uid, isCoil) in new LadNetwork(i, net, source.Operands, paramSections).WritesOf(refId))
            {
                if (after) return !isCoil;
                if (i == n && uid == coil) after = true;
            }
        }
        return false;
    }

    /// <summary>Placeholder temps of the block for the point model: Bool temps never written (read as FALSE)
    /// and temps never read, both used in LAD/FBD networks only.</summary>
    public static (IReadOnlySet<string> NeverWrittenBools, IReadOnlySet<string> NeverRead) PlaceholderTemps(BlockSource source)
    {
        var all = DummyTemps(source);
        var never = NeverWrittenCache.TryGetValue(source, out var nw) ? nw : new HashSet<string>();
        var bools = never.Where(r => source.Operands.TryGetValue(r, out var o) && o.IsBool).ToHashSet();
        var neverRead = all.Where(r => !never.Contains(r) && IsPlainTemp(source, r)).ToHashSet();
        return (bools, neverRead);
    }

    /// <summary>
    /// Class "dummycontact": a Bool placeholder temp used only as a dummy input or dummy
    /// output. Never written: read only on the operand pin of LAD contacts (plain or negated). Never read: written
    /// only on the operand pin of plain LAD coils. Placeholders on boxes, calls, set/reset coils and
    /// Int placeholders stay in the locked class "dummytemp".
    /// </summary>
    private static bool IsContactCoilDummy(BlockSource source, string refId)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || o.TypeName != "Bool") return false;
        bool never = NeverWrittenCache.TryGetValue(source, out var nw) && nw.Contains(refId);
        string want = never ? "Contact" : "Coil";
        foreach (var net in source.Networks)
        {
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (flg is null) continue;
            var uses = flg.Descendants().Where(e => e.Name.LocalName is "ORef" or "IdentCon" && (string?)e.Attribute("RefId") == refId)
                .Select(e => (string?)e.Attribute("UId")).ToList();
            if (uses.Count == 0) continue;
            if (!IsFlgLang(flg)) return false;
            bool fbd = IsFbd(flg);
            var gates = flg.Descendants().Where(e => e.Name.LocalName == "Part")
                .ToDictionary(e => (string?)e.Attribute("UId") ?? "", e => (string?)e.Attribute("Gate") ?? "");
            foreach (var uid in uses)
            {
                // the operand's wire: its connector (OCon / IdentCon) and the part pins it feeds
                var wire = flg.Descendants().Where(e => e.Name.LocalName == "Wire")
                    .FirstOrDefault(w => w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && (string?)c.Attribute("UId") == uid));
                if (wire is null) return false;
                var pins = wire.Elements().Where(c => c.Name.LocalName is "PCon" or "NameCon").ToList();
                if (pins.Count != 1 || !gates.TryGetValue((string?)pins[0].Attribute("UId") ?? "", out var gate)) return false;
                string pin = (string?)pins[0].Attribute("PinName") ?? "";
                // FBD: a never-written temp read on an AND / OR / XOR input or as the whole input of an
                // assignment; a never-read temp written by a plain assignment (operand pin) as in LAD
                if (!(pin == "operand" && gate == want || fbd && never && FbdBitInput(gate, pin))) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Class "dummybox": the other shapes of the placeholder temps. Per use, in LAD networks only: a never-written temp on the "in" pin of a MOVE; a never-read temp
    /// on an "out" pin of a MOVE or on a pin of a block call (CRef FC call or multi-instance Call; never read, so an
    /// output); the shapes of class "dummycontact" (contact / plain coil operand pin) may occur in other networks of
    /// the same block. The key of network <paramref name="n"/> is "dummybox" when the temp's uses there are all box or
    /// call uses, "dummycontact" when they are all contact / coil uses; null (class "dummytemp") when any use of the
    /// temp in the block has another shape or a network mixes the two.
    /// </summary>
    private static string? DummyBoxKey(BlockSource source, string refId, int n)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || BlockSource.TypeSize(o.TypeName) == 0) return null;
        bool never = NeverWrittenCache.TryGetValue(source, out var nw) && nw.Contains(refId);
        string? key = null; int i = 0;
        foreach (var net in source.Networks)
        {
            i++;
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (flg is null) continue;
            var uses = flg.Descendants().Where(e => e.Name.LocalName is "ORef" or "IdentCon" && (string?)e.Attribute("RefId") == refId)
                .Select(e => (string?)e.Attribute("UId")).ToList();
            if (uses.Count == 0) continue;
            if (!IsFlgLang(flg)) return null;
            bool fbd = IsFbd(flg);
            var kinds = flg.Descendants().Where(e => e.Name.LocalName is "Part" or "CRef" or "Call")
                .ToDictionary(e => (string?)e.Attribute("UId") ?? "", e => e.Name.LocalName == "Part" ? (string?)e.Attribute("Gate") ?? "" : "@call");
            var netKinds = new HashSet<string>();
            foreach (var uid in uses)
            {
                var wire = flg.Descendants().Where(e => e.Name.LocalName == "Wire")
                    .FirstOrDefault(w => w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && (string?)c.Attribute("UId") == uid));
                var pins = wire?.Elements().Where(c => c.Name.LocalName is "PCon" or "NameCon").ToList();
                if (pins is null || pins.Count != 1 || !kinds.TryGetValue((string?)pins[0].Attribute("UId") ?? "", out var kind)) return null;
                string pin = (string?)pins[0].Attribute("PinName") ?? "";
                // an unconditional MOVE into a never-read temp is a dead store without a point (LadNetwork) only with a
                // constant or global input; from an FB interface member the compiler kept it once and dropped it
                // once: not in the class
                if (!never && kind == "Move" && !MoveInConstantOrGlobal(source, flg, (string?)pins[0].Attribute("UId") ?? "")) return null;
                if (never && kind == "Contact" && pin == "operand" || !never && kind == "Coil" && pin == "operand" && o.IsBool
                    || fbd && never && o.IsBool && FbdBitInput(kind, pin))
                    netKinds.Add("dummycontact");
                else if (never && kind == "Move" && pin == "in" || !never && kind == "Move" && pin.StartsWith("out", StringComparison.Ordinal)
                         || !never && kind == "@call")
                    netKinds.Add("dummybox");
                // a never-written temp on a call pin (so an input): class "dummycallin"
                else if (never && kind == "@call")
                    netKinds.Add("dummycallin");
                else return null;
            }
            // a never-read temp written by coils and by a call / MOVE output in the same network: class "deadcoil"
            if (netKinds.Count == 2 && !never) { if (i == n) key = "deadcoil"; continue; }
            if (netKinds.Count != 1) return null;
            if (i == n) key = netKinds.First();
        }
        return key;
    }

    /// <summary>
    /// Class "wholemove": a whole Array or DTL of a global DB (IntRefData GlobalAccess of type Array or
    /// DTL, no index) whose every use is the "in" or "out1" pin of a LAD MOVE (a contact before a MOVE of one array
    /// into another, an unconditional MOVE of a DTL constant).
    /// </summary>
    private static bool IsWholeMoveOperand(BlockSource source, string refId)
    {
        return WholeUses(source, refId, "Move", pin => pin is "in" or "out1", requireGlobal: true);
    }

    /// <summary>
    /// Class "structtemp": a whole temp of a UDT or Struct type (no member, no index) whose every use
    /// is a pin of a block call (CRef / multi-instance Call) in a LAD network (a never-written
    /// structure temp on the InOut pin of an FB).
    /// </summary>
    private static bool IsCallStructTemp(BlockSource source, string refId)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || !o.Name.StartsWith('#') || o.Name.Contains('[') || o.Name.Contains('.')
            || o.TypeName is not ("Block_UDT" or "Struct")) return false;
        if (!source.Sections.TryGetValue(o.Name.TrimStart('#').Split(' ')[0], out var sec) || sec != "Temp") return false;
        return WholeUses(source, refId, "@call", _ => true, requireGlobal: false);
    }

    /// <summary>
    /// Every use of the operand is a single wire into the given pin of a part with the given gate ("@call": a CRef or
    /// Call) in a LAD network, and there is at least one use.
    /// </summary>
    private static bool WholeUses(BlockSource source, string refId, string gate, Func<string, bool> pinOk, bool requireGlobal)
    {
        if (requireGlobal && !IsGlobalArrayOrDtl(source, refId)) return false;
        bool any = false;
        foreach (var net in source.Networks)
        {
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            var parts = flg?.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements().ToList();
            if (parts is null) continue;
            foreach (var use in parts.Where(e => (string?)e.Attribute("RefId") == refId && e.Name.LocalName is "Access" or "ORef"))
            {
                if (!IsFlgLang(flg!)) return false;
                string uid = (string?)use.Attribute("UId") ?? "";
                var wire = flg.Descendants().Where(e => e.Name.LocalName == "Wire")
                    .FirstOrDefault(w => w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && (string?)c.Attribute("UId") == uid));
                var pins = wire?.Elements().Where(c => c.Name.LocalName is "PCon" or "NameCon").ToList();
                if (pins is null || pins.Count != 1) return false;
                var box = parts.FirstOrDefault(e => e.Name.LocalName is "Part" or "CRef" or "Call" && (string?)e.Attribute("UId") == (string?)pins[0].Attribute("UId"));
                string kind = box is null ? "" : box.Name.LocalName == "Part" ? (string?)box.Attribute("Gate") ?? "" : "@call";
                if (kind != gate || !pinOk((string?)pins[0].Attribute("PinName") ?? "")) return false;
                any = true;
            }
        }
        return any;
    }

    private static bool IsFlgLang(XElement flg) => (string?)flg.Attribute("Lang") is "LAD_CLASSIC" or "LAD" or "FBD_CLASSIC" or "FBD";
    private static bool IsFbd(XElement flg) => (string?)flg.Attribute("Lang") is "FBD_CLASSIC" or "FBD";

    /// <summary>FBD: a Bool read on an input of an AND / OR / XOR box (plain or negated) or as the whole input of an
    /// assignment (Coil "in"), the FBD forms of a LAD contact.</summary>
    private static bool FbdBitInput(string gate, string pin) =>
        gate is "A" or "O" or "X" && pin.StartsWith("in", StringComparison.Ordinal) || gate == "Coil" && pin == "in";

    private static bool IsGlobalArrayOrDtl(BlockSource source, string refId)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || o.Name.StartsWith('#') || o.Name.Contains('[')) return false;
        var ident = source.IntRefData?.Elements().FirstOrDefault(e => e.Name.LocalName == "Ident" && (string?)e.Attribute("RefId") == refId);
        var ga = ident?.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();
        if (ga is null || ga.Name.LocalName != "GlobalAccess" || (string?)ga.Attribute("Type") is not ("Array" or "DTL")) return false;
        return true;
    }

    /// <summary>The MOVE's EN comes from logic, or its "in" operand is a constant or a global operand (DB, M, I, Q).</summary>
    private static bool MoveInConstantOrGlobal(BlockSource source, XElement flg, string moveUid)
    {
        var wires = flg.Descendants().Where(e => e.Name.LocalName == "Wire").ToList();
        bool At(XElement w, string pin) => w.Elements().Any(c => c.Name.LocalName is "PCon" or "NameCon" && (string?)c.Attribute("UId") == moveUid
                                                                 && string.Equals((string?)c.Attribute("PinName"), pin, StringComparison.OrdinalIgnoreCase));
        bool enRail = wires.Any(w => At(w, "en") && w.Elements().Any(c => c.Name.LocalName == "Powerrail"))
                      || IsFbd(flg) && !wires.Any(w => At(w, "en"));   // FBD: no EN wire, unconditional
        if (!enRail) return true;
        return wires.Where(w => At(w, "in")).SelectMany(w => w.Elements()).Where(c => c.Name.LocalName is "IdentCon" or "OCon")
            .Select(c => (string?)c.Attribute("UId")).All(u =>
            {
                string? r = flg.Descendants().FirstOrDefault(e => e.Name.LocalName != "IdentCon" && (string?)e.Attribute("UId") == u)?.Attribute("RefId")?.Value;
                return r is not null && source.Operands.TryGetValue(r, out var o) && (o.Constant is not null || !o.Name.StartsWith('#'));
            });
    }

    /// <summary>Every index in the operand's name is a constant (the IntRefData ident carries each index as a nested
    /// ident with a Constant access, or the brackets hold numbers only); a variable index is an Expression ident.</summary>
    private static bool HasOnlyConstantIndices(BlockSource source, string refId)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || !o.Name.Contains('[')) return false;
        var ident = source.IntRefData?.Elements().FirstOrDefault(e => e.Name.LocalName == "Ident" && (string?)e.Attribute("RefId") == refId);
        var nested = ident?.Descendants().Where(e => e.Name.LocalName == "Ident").ToList() ?? new();
        return nested.Count > 0
            ? nested.All(x => x.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault()?.Name.LocalName == "Constant")
            : System.Text.RegularExpressions.Regex.Matches(o.Name, @"\[([^\]]*)\]").All(m => System.Text.RegularExpressions.Regex.IsMatch(m.Groups[1].Value, @"^\s*-?\d+(\s*,\s*-?\d+)*\s*$"));
    }

    /// <summary>
    /// An array element whose every index is a constant (the IntRefData ident carries the index as a nested ident with
    /// a Constant access) and whose array lives in memory: a global DB, M/I/Q, or an FB Input/Output/Static member.
    /// Class "constidx"; a variable index (an Expression ident) is never in it.
    /// </summary>
    private static bool IsConstantIndexedMemory(BlockSource source, string refId, bool requireAddress = true)
    {
        if (!source.Operands.TryGetValue(refId, out var o) || requireAddress && o.Address is null || !o.Name.Contains('[')) return false;
        var ident = source.IntRefData?.Elements().FirstOrDefault(e => e.Name.LocalName == "Ident" && (string?)e.Attribute("RefId") == refId);
        if (ident is null) return false;
        var nested = ident.Descendants().Where(e => e.Name.LocalName == "Ident").ToList();
        // LAD/FBD: a nested ident with a Constant access; SCL: a nested Expression ident with a ConstantValue
        bool constantIndex = nested.Count > 0
            ? nested.All(x => x.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault() is { } a &&
                              (a.Name.LocalName == "Constant" || a.Name.LocalName == "Expression" && a.Attribute("ConstantValue") is not null))
            : System.Text.RegularExpressions.Regex.Matches(o.Name, @"\[([^\]]*)\]").All(m => System.Text.RegularExpressions.Regex.IsMatch(m.Groups[1].Value, @"^\s*-?\d+(\s*,\s*-?\d+)*\s*$"));
        if (!constantIndex) return false;
        if (!o.Name.StartsWith('#')) return true;                 // global: DB member or M/I/Q
        if (source.Info.Type != "FB") return false;
        string first = o.Name.TrimStart('#').Split(' ')[0].Split('.')[0].Split('[')[0];
        return source.Sections.TryGetValue(first, out var sec) && sec is "Input" or "Output" or "Static";
    }

    /// <summary>
    /// Class "varidx" in LAD / FBD: an array element with one variable index (the IntRefData ident nests one
    /// Expression ident that names a top-level operand) whose array is in memory (a global DB, M/I/Q or an FB Input /
    /// Output / Static member) and whose index operand is a plain operand in memory; used only on contacts, coils and
    /// boxes without an instance. The element's
    /// address cannot be derived (TIA reads it through a pointer), so the element itself has no value; only its position is modelled.
    /// </summary>
    private static bool IsVariableIndexedMemory(BlockSource source, string refId)
    {
        // one nested index ident, not a constant, naming a top-level operand (export: an Expression ident; CPU: the
        // index variable's own ident, BlockOperand.VariableIndexRefId)
        if (!source.Operands.TryGetValue(refId, out var o) || o.Constant is not null || o.VariableIndexRefId is not { } index) return false;
        if (index is null || !source.Operands.TryGetValue(index, out var io) || io.Name.Contains('[') || !IsMemory(source, index)) return false;
        if (!o.Name.StartsWith('#')) { /* global array */ }
        else
        {
            if (source.Info.Type != "FB") return false;
            string first = o.Name.TrimStart('#').Split('[')[0].Split('.')[0];
            if (!(source.Sections.TryGetValue(first, out var sec) && sec is "Input" or "Output" or "Static")) return false;
        }
        bool any = false;
        foreach (var net in source.Networks)
        {
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            var parts = flg?.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements().ToList();
            if (parts is null) continue;
            foreach (var use in parts.Where(e => (string?)e.Attribute("RefId") == refId && e.Name.LocalName is "Access" or "ORef"))
            {
                string uid = (string?)use.Attribute("UId") ?? "";
                var wire = flg!.Descendants().Where(e => e.Name.LocalName == "Wire")
                    .FirstOrDefault(w => w.Elements().Any(c => c.Name.LocalName is "OCon" or "IdentCon" && (string?)c.Attribute("UId") == uid));
                var pins = wire?.Elements().Where(c => c.Name.LocalName is "PCon" or "NameCon").ToList();
                if (pins is null || pins.Count != 1) return false;
                var box = parts.FirstOrDefault(e => (string?)e.Attribute("UId") == (string?)pins[0].Attribute("UId"));
                if (box is null || box.Name.LocalName != "Part" || box.Elements().Any(e => e.Name.LocalName == "Instance")) return false;
                any = true;
            }
        }
        return any;
    }

    private static string? TemplateValue(XElement part, string name) =>
        part.Elements().FirstOrDefault(e => e.Name.LocalName == "TemplateValue" && (string?)e.Attribute("Name") == name)?.Value;

    /// <summary>
    /// For every Bool operand the network reads both plain and negated: evaluate the power flow with it TRUE and with it
    /// FALSE (every other operand unknown). When a part outside <see cref="FoldNeutralGates"/> gets the same constant
    /// power input both times while it is unknown without the operand, the input does not depend on the operand at all:
    /// the compiler folds it.
    /// </summary>
    private static bool FoldsContradiction(BlockSource source, int n, XElement net, XElement flg)
    {
        // only M bits: the compiler folds x AND NOT x for a bit memory operand, not for DB or
        // instance members
        var both = BothPolarities(flg).Where(r => source.Operands.TryGetValue(r, out var o) && o.Address?.Key is { } k
                                                  && k.StartsWith("M:", StringComparison.Ordinal)).ToList();
        if (both.Count == 0) return false;
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData);
        var unknown = new LadNetwork(n, net, source.Operands, paramSections).Evaluate((_, _) => null, _ => null)
                          .ToDictionary(e => e.Uid, e => e.PowerIn);
        var trueValue = new OperandValue(null!, new byte[] { 1 }, 0x0F);
        foreach (var r in both)
        {
            var t = new LadNetwork(n, net, source.Operands, paramSections)
                .Evaluate((x, _) => x == r ? trueValue : null, x => x == r ? trueValue : null).ToDictionary(e => e.Uid, e => (e.Kind, e.PowerIn));
            var f = new LadNetwork(n, net, source.Operands, paramSections)
                .Evaluate((x, _) => x == r ? FalseValue : null, x => x == r ? FalseValue : null).ToDictionary(e => e.Uid, e => (e.Kind, e.PowerIn));
            if (t.Any(e => !FoldNeutralGates.Contains(e.Value.Kind) && e.Value.PowerIn is { } v && f.TryGetValue(e.Key, out var fe)
                           && fe.PowerIn == v && (!unknown.TryGetValue(e.Key, out var u) || u is null)))
                return true;
        }
        return false;
    }

    /// <summary>The operands of the network read by a plain and by a negated contact or logic input.</summary>
    private static List<string> BothPolarities(XElement flg)
    {
        var parts = flg.Descendants().Where(e => e.Name.LocalName is "Part" or "ORef" or "Access" or "IdentCon")
                       .ToDictionary(e => (string?)e.Attribute("UId") ?? "", e => e);
        var seen = new Dictionary<string, int>();   // RefId -> bit 1 plain, bit 2 negated
        foreach (var w in flg.Descendants().Where(e => e.Name.LocalName == "Wire"))
        {
            var src = w.Elements().FirstOrDefault(c => c.Name.LocalName is "OCon" or "IdentCon");
            if (src is null || !parts.TryGetValue((string?)src.Attribute("UId") ?? "", out var o) || (string?)o.Attribute("RefId") is not { } r) continue;
            foreach (var pc in w.Elements().Where(c => c.Name.LocalName == "PCon"))
            {
                if (!parts.TryGetValue((string?)pc.Attribute("UId") ?? "", out var part)) continue;
                string gate = (string?)part.Attribute("Gate") ?? "", pin = (string?)pc.Attribute("PinName") ?? "";
                bool contact = gate == "Contact" && pin == "operand", logic = gate is "A" or "O" or "X";
                if (!contact && !logic) continue;
                bool neg = part.Elements().Any(x => x.Name.LocalName == "Negated" && (contact || (string?)x.Attribute("PinName") == pin));
                seen[r] = (seen.TryGetValue(r, out var m) ? m : 0) | (neg ? 2 : 1);
            }
        }
        return seen.Where(kv => kv.Value == 3).Select(kv => kv.Key).ToList();
    }

    /// <summary>The RefId of the operand wired to <paramref name="pin"/> of the part (null: no operand there).</summary>
    private static string? PinOperand(XElement flg, XElement part, string pin)
    {
        string uid = (string?)part.Attribute("UId") ?? "";
        var parts = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements().ToList() ?? new();
        foreach (var w in flg.Descendants().Where(e => e.Name.LocalName == "Wire"))
        {
            var cons = w.Elements().ToList();
            if (!cons.Any(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid && (string?)c.Attribute("PinName") == pin)) continue;
            foreach (var c in cons.Where(c => c.Name.LocalName is "OCon" or "IdentCon"))
                if (parts.FirstOrDefault(x => (string?)x.Attribute("UId") == (string?)c.Attribute("UId")) is { } o
                    && (string?)o.Attribute("RefId") is { } r) return r;
        }
        return null;
    }

    /// <summary>Two operands of the same type and size whose paths are not one inside the other (a structure and its
    /// first member legitimately share an offset) but whose addresses are equal; null when there are none.</summary>
    private static string? SharedAddress(BlockSource source)
    {
        foreach (var g in source.Operands.Values.Where(o => o.Address is not null && o.Constant is null && !o.Name.Contains('['))
                     .GroupBy(o => (o.Address!.Key, o.TypeName, o.Size)))
        {
            var names = g.Select(o => o.Name).Distinct().ToList();
            for (int i = 0; i < names.Count; i++)
                for (int j = i + 1; j < names.Count; j++)
                    if (!names[i].StartsWith(names[j] + ".", StringComparison.Ordinal) && !names[j].StartsWith(names[i] + ".", StringComparison.Ordinal))
                        return $"{names[i]} and {names[j]}";
        }
        return null;
    }

    /// <summary>An input pin of the flip-flop is wired straight to the output of a coil.</summary>
    private static bool FlipFlopFedByCoil(XElement flg, XElement ff)
    {
        string uid = (string?)ff.Attribute("UId") ?? "";
        var gates = (flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
            .Where(x => x.Name.LocalName == "Part").ToDictionary(x => (string?)x.Attribute("UId") ?? "", x => (string?)x.Attribute("Gate") ?? "");
        foreach (var w in flg.Descendants().Where(e => e.Name.LocalName == "Wire"))
        {
            var cons = w.Elements().Where(c => c.Name.LocalName == "PCon").ToList();
            if (!cons.Any(c => (string?)c.Attribute("UId") == uid && (string?)c.Attribute("PinName") != "operand")) continue;
            if (cons.Any(c => (string?)c.Attribute("PinName") == "out" && gates.TryGetValue((string?)c.Attribute("UId") ?? "", out var g) &&
                              g is "Coil" or "SCoil" or "RCoil")) return true;
        }
        return false;
    }

    private static void Lad(BlockSource source, int n, XElement net, List<Gap> gaps)
    {
        var flg = net.Elements().First(e => e.Name.LocalName == "FlgNet");
        if (FoldsContradiction(source, n, net, flg))
            // x AND NOT x (or x OR NOT x) is a constant: the compiler folds it like x <> x, and a set/reset coil or call
            // it switches off has no code point; never unlocked
            gaps.Add(new Gap(n, "LAD/FBD M bit read plain and negated makes the input of a box, call or set/reset coil constant (folded by the compiler)"));
        var parts = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements() ?? Enumerable.Empty<XElement>();
        foreach (var p in parts)
        {
            switch (p.Name.LocalName)
            {
                case "Part":
                    string gate = (string?)p.Attribute("Gate") ?? "?";
                    if (gate is "PContact" or "NContact") gaps.Add(new Gap(n, $"LAD edge contact {gate}") { Key = "edge" });
                    else if (gate is "Move" or "Add" or "Sub" or "Mul" or "Div" or "Abs" && (string?)p.Attribute("DisableENO") != "true")
                        // every box checked has ENO disabled; with ENO the compiler adds
                        // the overflow / ENO logic, which was never measured: never unlocked
                        gaps.Add(new Gap(n, $"LAD/FBD box {gate} with ENO enabled"));
                    else if (gate is "Sr" or "Rs")
                    {
                        gaps.Add(new Gap(n, $"LAD/FBD flip-flop {gate}") { Key = "srrs" });
                        // a coil in the middle of a rung whose output drives the set / reset input: TIA places the points of this network differently from the model
                        if (FlipFlopFedByCoil(flg, p))
                            gaps.Add(new Gap(n, $"LAD coil whose output drives an input of the flip-flop {gate}"));
                    }
                    else if (gate is "PBox" or "NBox") gaps.Add(new Gap(n, $"LAD/FBD edge box {gate}") { Key = "pbox" });
                    else if (gate is "Not") gaps.Add(new Gap(n, "LAD/FBD NOT on the RLO") { Key = "notrlo" });
                    else if (gate is "Inc" or "Dec")
                        // measured only for DestType Int; other types stay a gap without a key
                        gaps.Add(new Gap(n, $"LAD/FBD box {gate} ({TemplateValue(p, "DestType") ?? "?"})")
                            { Key = TemplateValue(p, "DestType") == "Int" ? "incdec" : null });
                    else if (gate is "Mul" or "Div")
                        // measured only for SrcType Int; other types stay a gap without a key
                        gaps.Add(new Gap(n, $"LAD/FBD box {gate} ({TemplateValue(p, "SrcType") ?? "?"})")
                            { Key = TemplateValue(p, "SrcType") == "Int" ? "mathbox" : null });
                    else if (gate is "Abs")
                        // SrcType Int, in place after a call's or an ABS's ENO: class "abs"; other types stay a gap without a key
                        gaps.Add(new Gap(n, $"LAD/FBD box Abs ({TemplateValue(p, "SrcType") ?? "?"})")
                            { Key = TemplateValue(p, "SrcType") == "Int" ? "abs" : null });
                    else if (!LadGates.Contains(gate)) gaps.Add(new Gap(n, $"LAD/FBD element {gate}"));
                    if (gate == "Move" && WiredPins(flg, (string?)p.Attribute("UId")).Any(pin => pin.StartsWith("out", StringComparison.Ordinal) && pin != "out1"))
                        // a second MOVE output gives positions other than TIA's (TIA records out1 at its own earlier
                        // point). Never unlocked
                        // until modelled
                        gaps.Add(new Gap(n, "LAD/FBD MOVE with more than one output"));
                    if (gate is "Sr" or "Rs" && Feeders(flg, (string?)p.Attribute("UId"), pin => pin != "operand")
                            .Any(f => (string?)f.Attribute("Gate") is "Sr" or "Rs"))
                        // a flip-flop whose set / reset input is the output of another flip-flop: positions other than
                        // TIA's. Never unlocked until modelled
                        gaps.Add(new Gap(n, $"LAD/FBD flip-flop {gate} fed by the output of another flip-flop"));
                    if (gate is "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le" && PinOperand(flg, p, "in1") is { } c1 && c1 == PinOperand(flg, p, "in2")
                        && parts.Any(x => x.Name.LocalName is "CRef" or "LRef" or "Call"
                                          || x.Name.LocalName == "Part" && !FoldNeutralGates.Contains((string?)x.Attribute("Gate") ?? "")))
                        // x <> x is a constant: the compiler folds it, and a set/reset coil or call it switches off has
                        // no code point. With only contacts, logic and plain coils in the network
                        // the points stay; otherwise a gap without a key
                        gaps.Add(new Gap(n, $"LAD/FBD comparison {gate} of an operand with itself in a network with a box, call or set/reset coil (folded by the compiler)"));
                    break;
                case "CRef":
                {
                    // a block call; its actual parameters are ORef parts of the network and are checked as operands
                    var inst = p.Elements().FirstOrDefault(e => e.Name.LocalName == "Instance");
                    bool fb = inst is not null;
                    string callee = Name(source, (string?)(p.Elements().FirstOrDefault(e => e.Name.LocalName == "CodeBlock") ?? inst)?.Attribute("RefId") ?? "?");
                    if (fb && !WiredPins(flg, (string?)p.Attribute("UId")).Any(pin => pin is not ("en" or "eno" or "EN" or "ENO")))
                        // multi-instance and global instance DB: not verified on a
                        // CPU; TIA's debug information has no point right before the call, the model one more per call.
                        // Whether the CPU has that point, and whether it is
                        // dangerous on V2.x like the one before a parameterless FC call, is open: a gap without a key
                        // until measured in the simulator
                        gaps.Add(new Gap(n, $"FB call {callee} without parameters") { Key = "fbnoparam" });
                    else if (fb && WholeStructOnInOutOnly(source, flg, p))
                        // with a whole UDT on
                        // every wired InOut pin and none on an Input pin TIA has one point more than the model; the FB
                        // form measured exact (FB_GenCalleeS) has a whole UDT on an Input pin too. Never generated or
                        // measured: a locked gap
                        gaps.Add(new Gap(n, $"FB call {callee} with a whole UDT / Struct on an InOut pin and none on an Input pin") { Key = "fbudtinout" });
                    else if (fb && !IsInstanceMember(source, (string?)inst!.Attribute("RefId")))
                        gaps.Add(IsGlobalInstanceDb(source, (string?)inst.Attribute("RefId"))
                            ? new Gap(n, $"FB call {callee} with the global instance DB {Name(source, (string?)inst.Attribute("RefId") ?? "")}") { Key = "fbglobal" }
                            : IsConstIndexedInstance(source, (string?)inst.Attribute("RefId"))
                                ? new Gap(n, $"FB call {callee} on a multi-instance array element with a constant index") { Key = "instarray" }
                                : new Gap(n, $"FB call {callee} with a global or indexed instance"));
                    else if (!fb && !WiredPins(flg, (string?)p.Attribute("UId")).Any(pin => pin is not ("en" or "eno" or "EN" or "ENO")))
                        gaps.Add(new Gap(n, $"FC call {callee} without parameters"));   // never unlocked (CPU safety rule 4)
                    else if (!fb && WholeStructOnInOutOnly(source, flg, p))
                        // TIA's return point is one later than the model (class "udtinout", LAD only)
                        gaps.Add(new Gap(n, $"FC call {callee} with a whole UDT / Struct on an InOut pin and none on an Input pin") { Key = "udtinout" });
                    else gaps.Add(new Gap(n, $"{(fb ? "FB" : "FC")} call {callee}") { Key = fb ? "fbcall" : "fccall" });
                    // calls whose EN is not plain logic but the output of a
                    // coil (12 blocks, none exact: TIA's return / entry points differ from the model), of an IEC timer (2,
                    // none exact), or a call with a whole structure argument behind a box (MOVE → FC_GenCalleeS). Calls
                    // behind boxes or other calls without structure arguments measured exact.
                    // Fail-closed gaps without a key until modelled
                    var feeders = Feeders(flg, (string?)p.Attribute("UId"), pin => pin.Equals("en", StringComparison.OrdinalIgnoreCase));
                    if (feeders.Any(f => (string?)f.Attribute("Gate") is "Coil" or "SCoil" or "RCoil"))
                        gaps.Add(new Gap(n, $"{(fb ? "FB" : "FC")} call {callee} whose EN is the output of a coil"));
                    if (feeders.Any(f => f.Name.LocalName == "LRef"))
                        gaps.Add(new Gap(n, $"{(fb ? "FB" : "FC")} call {callee} whose EN is the output of an IEC timer or instruction"));
                    if (feeders.Any(f => (string?)f.Attribute("Gate") is "Move" or "Add" or "Sub" or "Mul" or "Div" or "Abs" or "Inc" or "Dec")
                        && HasWholeStructArgument(source, flg, p))
                        gaps.Add(new Gap(n, $"{(fb ? "FB" : "FC")} call {callee} with a whole structure argument whose EN is the output of a box"));
                    if (EnSharedWithOtherParts(flg, (string?)p.Attribute("UId")))
                        // when the wire into the call's EN also feeds other parts
                        // (a contact fanning out into branches), the compiler saves the shared RLO in a local slot with a
                        // point of its own after the shared logic and restores it before later branches; the model puts an
                        // EN point right before the call instead. Same count, wrong positions.
                        // Never unlocked until modelled
                        gaps.Add(new Gap(n, $"{(fb ? "FB" : "FC")} call {callee} whose EN wire also feeds other parts (branch fan-out)"));
                    break;
                }
                case "LRef":
                {
                    string name = Name(source, (string?)p.Attribute("RefId") ?? "").ToUpperInvariant();
                    var inst = p.Elements().FirstOrDefault(e => e.Name.LocalName == "Instance");
                    bool member = inst is not null && IsInstanceMember(source, (string?)inst.Attribute("RefId"));
                    if (name is "TON" or "TOF" or "TP" && member) gaps.Add(new Gap(n, $"IEC timer {name}") { Key = "timer" });
                    else if (name is "TON" or "TOF" or "TP" && inst is not null && IsConstIndexedInstance(source, (string?)inst.Attribute("RefId")))
                        gaps.Add(new Gap(n, $"IEC timer {name} on a multi-instance array element with a constant index") { Key = "instarray" });
                    else if (name == "GATHER")
                        gaps.Add(new Gap(n, "GATHER") { Key = "gather" });
                    else gaps.Add(new Gap(n, $"LAD/FBD instruction {name}"));
                    break;
                }
                case "ORef" or "IdentCon":
                    if (IsStructCallArgument(source, flg, p))
                        gaps.Add(new Gap(n, $"whole structure {Name(source, (string?)p.Attribute("RefId") ?? "")} passed to a call")
                            { Key = !source.Operands.TryGetValue((string?)p.Attribute("RefId") ?? "", out var so) ? "sysparam"
                                    : so.Name.Contains('[') ? "structidx"
                                    : so.TypeName is "Block_UDT" or "Struct" ? "structparam" : "sysparam" });
                    else if (IsWholeOperandInto(source, flg, p, gatherOnly: true))
                        gaps.Add(new Gap(n, $"whole structure {Name(source, (string?)p.Attribute("RefId") ?? "")} into GATHER") { Key = "gather" });
                    else Operand(source, n, (string?)p.Attribute("RefId"), gaps);
                    break;
                default:
                    gaps.Add(new Gap(n, $"LAD/FBD element {p.Name.LocalName}" +
                                        ((string?)p.Attribute("RefId") is { } r ? " " + Name(source, r) : "")));
                    break;
            }
        }
    }

    private static void Scl(BlockSource source, int n, XElement net, List<Gap> gaps)
    {
        var src = net.Descendants().FirstOrDefault(e => e.Name.LocalName == "SCLSource");
        if (src is null)
        {
            // an SCL network without source is encrypted (know-how protected); nothing to place points on
            gaps.Add(new Gap(n, net.Descendants().Any(e => e.Name.LocalName == "EncryptedData")
                ? "SCL network encrypted (know-how protected)" : "SCL network without source"));
            return;
        }
        var symToRef = new Dictionary<string, string>();
        foreach (var s in src.Elements().FirstOrDefault(e => e.Name.LocalName == "Symbols")?.Elements() ?? Enumerable.Empty<XElement>())
            if ((string?)s.Attribute("SymID") is { } id && (string?)s.Attribute("RefId") is { } r) symToRef[id] = r;
        var root = src.Elements().FirstOrDefault(e => e.Name.LocalName == "RootStatements");
        foreach (var e in root?.Descendants() ?? Enumerable.Empty<XElement>())
        {
            string si = (string?)e.Attribute("SI") ?? "";
            switch (e.Name.LocalName)
            {
                case "Statement" when si == "STSub":
                    break;   // a call statement: its Sub is checked below
                case "Statement" when !SclStatements.Contains(si):
                    gaps.Add(new Gap(n, $"SCL statement {(string?)e.Attribute("TE") ?? si}"));
                    break;
                case "Expression" when si == "ExprInd":
                {
                    // an array element: a constant index (class "constidx") or one plain operand as the index (class
                    // "varidx"); the element itself is checked at its VarElem symbol below, the index operand
                    // at its own symbol
                    var index = e.Elements().Where(x => x.Name.LocalName == "Expression").Skip(1).ToList();
                    if (index.Count > 0 && index.All(x => (string?)x.Attribute("SI") == "ExprPrimC"))
                        gaps.Add(new Gap(n, "SCL array element with a constant index") { Key = "constidx" });
                    else if (index.Count == 1 && PlainOperand(index[0]))
                        gaps.Add(new Gap(n, "SCL array element with a variable index") { Key = "varidx" });
                    else gaps.Add(new Gap(n, "SCL array element with an index expression"));
                    break;
                }
                case "Expression" when !SclExpressions.Contains(si):
                    gaps.Add(new Gap(n, $"SCL expression {si}"));
                    break;
                case "Expression" when InCondition(e) && CompileTimeDecidable(e):
                    // the compiler folds it and removes dead code
                    gaps.Add(new Gap(n, $"SCL expression decidable at compile time ({si} with identical operands or no variable)"));
                    break;
                case "Sub":
                {
                    string odn = (string?)e.Attribute("ODN") ?? si;
                    bool instruction = ((string?)e.Attribute("Deco") ?? "").StartsWith("Instruction", StringComparison.Ordinal);
                    string? subRef = (string?)e.Attribute("SyId") is { } ssy && symToRef.TryGetValue(ssy, out var sr) ? sr : null;
                    bool member = subRef is not null && IsInstanceMember(source, subRef);
                    bool hasArgs = e.Parent?.Descendants().Any(d => d.Name.LocalName == "Param") == true;
                    if (si == "FC" && hasArgs && IsAssignmentRhs(e) && TargetIsAlsoOutput(e))
                        gaps.Add(new Gap(n, $"SCL FC call {odn} whose target is also an output argument"));   // an extra store point
                    else if (si == "FC" && hasArgs && IsAssignmentRhs(e))
                        gaps.Add(new Gap(n, $"SCL FC call {odn}") { Key = "fccall" });
                    else if (si is "FB" && !instruction && member && !((string?)e.Attribute("Deco") ?? "").StartsWith("ArrayElement"))
                        gaps.Add(new Gap(n, $"SCL FB call {odn}") { Key = "fbcall" });
                    else if (si is "DB" && instruction && member && Regex.IsMatch((string?)e.Attribute("Deco") ?? "", "time_type"))
                        gaps.Add(new Gap(n, $"SCL IEC timer {odn}") { Key = "timer" });
                    else gaps.Add(new Gap(n, $"SCL call {odn}"));
                    break;
                }
                case "Const" when !SclConstants.Contains(si):
                    gaps.Add(new Gap(n, $"SCL constant {si}"));
                    break;
                case "SymVa":
                    if (si is "ConstInt" or "ConstBool") break;   // named constant
                    // a named constant of another elementary type (global user constants of type USInt / UInt /
                    // CONN_OUC, the system constant of a PROFINET interface as a Word), class "constassign"
                    if (NamedConstants.Contains(si)) { gaps.Add(new Gap(n, $"SCL named constant {si}") { Key = "constassign" }); break; }
                    // a structure on the way to a member ("DB".config.tcp.port: "config" and "tcp") is no operand of
                    // its own: nothing reads or writes it, the member below it is checked at its own symbol
                    if (si == "VarStruct" && e.Parent is { } sp && (string?)sp.Attribute("SI") is "ExprDot" or "ExprPrimD" &&
                        (string?)sp.Parent?.Attribute("SI") is "ExprDot" or "ExprInd" && !sp.ElementsBeforeSelf().Any()) break;
                    // the array of an indexed access: its element (VarElem) is the operand that is read or written
                    if (si == "VarArray" && e.Parent is { } pa && (string?)pa.Attribute("SI") is "ExprDot" or "ExprPrimD" &&
                        (string?)pa.Parent?.Attribute("SI") == "ExprInd" && pa.ElementsBeforeSelf().Any() == false) break;
                    if (si == "VarElem" && (string?)e.Parent?.Attribute("SI") == "ExprInd")
                    {
                        if ((string?)e.Attribute("SyId") is { } ey && symToRef.TryGetValue(ey, out var er)) Operand(source, n, er, gaps);
                        else gaps.Add(new Gap(n, "SCL array element without an operand"));
                        break;
                    }
                    if (!SclVariables.Contains(si)) { gaps.Add(new Gap(n, $"SCL access {si}")); break; }
                    // a DB symbol is the base of "DB".member: the member is checked on its own
                    if ((string?)e.Attribute("SyId") is { } sy && symToRef.TryGetValue(sy, out var r) &&
                        !(si == "VarDB" && source.Operands.TryGetValue(r, out var o) && o.Address is null))
                        Operand(source, n, r, gaps);
                    break;
            }
        }
    }

    /// <summary>The SCL expression is one operand without any operator or index (#x, "DB".member, #s.member).</summary>
    private static bool PlainOperand(XElement expr) =>
        expr.DescendantsAndSelf().Where(x => x.Name.LocalName == "Expression").All(x => (string?)x.Attribute("SI") is "ExprPrimD" or "ExprDot") &&
        !expr.Descendants().Any(x => x.Name.LocalName.StartsWith("Op", StringComparison.Ordinal));

    /// <summary>A network without code: no content at all, or a FlgNet without any part (a power rail only).</summary>
    private static bool IsEmptyNetwork(XElement net) =>
        !net.HasElements || net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet") is { } f &&
        !f.Descendants().Any(e => e.Name.LocalName is "Part" or "Access" or "Call" or "CallRef" or "CRef" or "LRef" or "ORef");

    /// <summary>The instance is a whole global (single-instance) DB, not indexed and not a member of another DB.</summary>
    private static bool IsGlobalInstanceDb(BlockSource source, string? refId) =>
        refId is not null && source.Operands.TryGetValue(refId, out var o) && o.Scope == "Global" &&
        !o.Name.Contains('[') && !o.Name.Contains('.');

    /// <summary>The instance is a (non-indexed) Static member of this FB: a multi-instance in the FB's own instance DB.</summary>
    /// <summary>An element of a multi-instance array of the FB with a constant index (<c>#ca[2]</c>); class "instarray".</summary>
    private static bool IsConstIndexedInstance(BlockSource source, string? refId)
    {
        if (source.Info.Type != "FB" || refId is null || !source.Operands.TryGetValue(refId, out var o)) return false;
        var m = System.Text.RegularExpressions.Regex.Match(o.Name, @"^#(\w+)\[(\d+)\]$");
        return m.Success && source.Sections.TryGetValue(m.Groups[1].Value, out var sec) && sec == "Static";
    }

    private static bool IsInstanceMember(BlockSource source, string? refId)
    {
        if (source.Info.Type != "FB" || refId is null || !source.Operands.TryGetValue(refId, out var o)) return false;
        if (!o.Name.StartsWith('#') || o.Name.Contains('[')) return false;
        string first = o.Name.TrimStart('#').Split(' ')[0].Split('.')[0];
        return source.Sections.TryGetValue(first, out var sec) && sec == "Static";
    }

    /// <summary>Pin names wired at a part of a FlgNet.</summary>
    /// <summary>
    /// A whole structured operand (UDT or Struct, not indexed) in memory (a global DB member or an FB Input/Output/
    /// Static member) wired only to pins of block calls. Class "structparam"; any other use of a whole
    /// structure (MOVE, compare) is not in it.
    /// </summary>
    /// <summary>Whole operands of system and array types passed to calls: class "sysparam" (a TCP
    /// communication pattern). HW_ANY / CONN_OUC / HW_IOSYSTEM are word-sized system types without a byte address in
    /// the interface description; TCON_IP_v4 is a system data type (Block_SDT).</summary>
    private static readonly HashSet<string> SysParamTypes = new(StringComparer.Ordinal)
        { "Array", "Block_SDT", "DTL", "HW_ANY", "CONN_OUC", "HW_IOSYSTEM" };

    private static bool IsStructCallArgument(BlockSource source, XElement flg, XElement oref) =>
        IsWholeOperandInto(source, flg, oref, gatherOnly: false);

    /// <summary>A whole Struct / UDT (or, for GATHER, an Array of Bool) in memory wired only to block calls, or only to
    /// the input of GATHER instructions.</summary>
    private static bool IsWholeOperandInto(BlockSource source, XElement flg, XElement oref, bool gatherOnly)
    {
        string? refId = (string?)oref.Attribute("RefId"), uid = (string?)oref.Attribute("UId");
        if (refId is null || uid is null || !source.Operands.TryGetValue(refId, out var o)) return false;
        // an element of an array: only a whole UDT / Struct with constant indices passed to calls (class structidx)
        // global DB elements only: an element of an FB's own static Array of UDT compiles differently
        // (more points than the model) and stays a gap
        if (o.Name.Contains('[') && (gatherOnly || o.Name.StartsWith('#') || !HasOnlyConstantIndices(source, refId))) return false;
        if (o.Address is not null || !(o.TypeName is "Block_UDT" or "Struct" || gatherOnly && o.TypeName == "Array"
                                       || !gatherOnly && SysParamTypes.Contains(o.TypeName))) return false;
        if (o.Name.StartsWith('#'))
        {
            if (source.Info.Type != "FB") return false;
            string first = o.Name.TrimStart('#').Split(' ')[0].Split('.')[0];
            if (!(source.Sections.TryGetValue(first, out var sec) && sec is "Input" or "Output" or "Static")) return false;
        }
        var parts = flg.Descendants().Where(e => e.Name.LocalName is "Part" or "CRef" or "LRef" or "Call")
                       .ToDictionary(e => (string?)e.Attribute("UId") ?? "", e => e.Name.LocalName);
        var ends = flg.Descendants().Where(w => w.Name.LocalName == "Wire" &&
                       w.Elements().Any(c => c.Name.LocalName is "IdentCon" or "OCon" && (string?)c.Attribute("UId") == uid))
                      .SelectMany(w => w.Elements().Where(c => c.Name.LocalName == "PCon")).ToList();
        if (!gatherOnly)
            return ends.Count > 0 && ends.All(c => parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var k) && k == "CRef");
        var lrefs = flg.Descendants().Where(e => e.Name.LocalName == "LRef")
                       .ToDictionary(e => (string?)e.Attribute("UId") ?? "", e => Name(source, (string?)e.Attribute("RefId") ?? "").ToUpperInvariant());
        return ends.Count > 0 && ends.All(c => lrefs.TryGetValue((string?)c.Attribute("UId") ?? "", out var nm) && nm == "GATHER" &&
                                               string.Equals((string?)c.Attribute("PinName"), "in", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A whole UDT / Struct operand is wired to an InOut pin of the call and none to an Input pin.</summary>
    private static bool WholeStructOnInOutOnly(BlockSource source, XElement flg, XElement call)
    {
        string uid = (string?)call.Attribute("UId") ?? "";
        if ((string?)call.Attribute("RefId") is not { } itf || !Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData).TryGetValue(itf, out var secs))
            return false;
        var orefs = flg.Descendants().Where(e => e.Name.LocalName == "ORef" && e.Attribute("RefId") is not null)
            .ToDictionary(e => (string)e.Attribute("UId")!, e => (string)e.Attribute("RefId")!);
        var sections = new HashSet<string>();
        foreach (var w in flg.Descendants().Where(e => e.Name.LocalName == "Wire"))
        {
            var pins = w.Elements().Where(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid)
                .Select(c => (string?)c.Attribute("PinName") ?? "").ToList();
            if (pins.Count == 0) continue;
            bool whole = w.Elements().Any(c => c.Name.LocalName == "OCon" && orefs.TryGetValue((string?)c.Attribute("UId") ?? "", out var r)
                && source.Operands.TryGetValue(r, out var o) && o.TypeName is "Block_UDT" or "Struct");
            if (whole) foreach (var pin in pins) if (secs.TryGetValue(pin, out var sec)) sections.Add(sec);
        }
        return sections.Contains("InOut") && !sections.Contains("Input");
    }

    /// <summary>The parts whose output (out / eno / Q …) is wired to a pin of part <paramref name="uid"/> that
    /// <paramref name="pinFilter"/> selects.</summary>
    private static List<XElement> Feeders(XElement flg, string? uid, Func<string, bool> pinFilter)
    {
        var parts = new Dictionary<string, XElement>();
        foreach (var x in flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
            parts[(string?)x.Attribute("UId") ?? ""] = x;
        var res = new List<XElement>();
        foreach (var w in flg.Descendants().Where(e => e.Name.LocalName == "Wire"))
        {
            var cons = w.Elements().Where(c => c.Name.LocalName == "PCon").ToList();
            if (!cons.Any(c => (string?)c.Attribute("UId") == uid && pinFilter((string?)c.Attribute("PinName") ?? ""))) continue;
            foreach (var c in cons.Where(c => (string?)c.Attribute("UId") != uid
                         && ((string?)c.Attribute("PinName") ?? "").ToLowerInvariant() is "out" or "out1" or "eno" or "q"))
                if (parts.TryGetValue((string?)c.Attribute("UId") ?? "", out var src)) res.Add(src);
        }
        return res;
    }

    /// <summary>A pin of the call is wired to a whole UDT / Struct operand.</summary>
    private static bool HasWholeStructArgument(BlockSource source, XElement flg, XElement call)
    {
        string uid = (string?)call.Attribute("UId") ?? "";
        var orefs = flg.Descendants().Where(e => e.Name.LocalName == "ORef" && e.Attribute("RefId") is not null)
            .ToDictionary(e => (string)e.Attribute("UId")!, e => (string)e.Attribute("RefId")!);
        return flg.Descendants().Where(e => e.Name.LocalName == "Wire")
            .Where(w => w.Elements().Any(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid))
            .Any(w => w.Elements().Any(c => c.Name.LocalName == "OCon" && orefs.TryGetValue((string?)c.Attribute("UId") ?? "", out var r)
                && source.Operands.TryGetValue(r, out var o) && o.TypeName is "Block_UDT" or "Struct"));
    }

    private static IEnumerable<string> WiredPins(XElement flg, string? uid) =>
        flg.Descendants().Where(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid)
           .Select(c => (string?)c.Attribute("PinName") ?? "");

    /// <summary>The assignment target of an FC call is also passed to one of its outputs (<c>#n := "FC"(r =&gt; #n)</c>).</summary>
    private static bool TargetIsAlsoOutput(XElement sub)
    {
        var stmt = sub.Ancestors().First(a => a.Name.LocalName == "Statement");
        var lhs = stmt.Elements().FirstOrDefault(e => e.Name.LocalName == "Expression");
        // the DB symbol of "DB".member is shared by every member of that DB: compare the members only
        static bool Member(XElement e) => e.Name.LocalName == "SymVa" && (string?)e.Attribute("SI") != "VarDB";
        var targets = lhs?.DescendantsAndSelf().Where(Member).Select(e => (string?)e.Attribute("SyId")).ToHashSet() ?? new();
        return sub.Parent?.Descendants().Where(e => e.Name.LocalName == "Param" && (string?)e.Attribute("SI") == "ParaOut")
            .SelectMany(pa => pa.Descendants().Where(Member))
            .Any(d => targets.Contains((string?)d.Attribute("SyId"))) == true;
    }

    /// <summary>The FC call is the whole right side of an assignment (<c>#x := "FC"(…)</c>): its return value is stored.</summary>
    private static bool IsAssignmentRhs(XElement sub)
    {
        var stmt = sub.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Statement");
        if ((string?)stmt?.Attribute("SI") != "STAss") return false;
        // nested in a larger expression (#x := "FC"(…) + 1) is not covered: the call must be the whole right side
        int exprs = sub.Ancestors().TakeWhile(a => a != stmt).Count(a => a.Name.LocalName == "Expression");
        return exprs <= 1;
    }

    /// <summary>
    /// An operation whose two operands are the same expression (<c>#x &gt; #x</c>, <c>#b AND #b</c>) or a
    /// condition / operation without any variable: its value is known to the compiler, which folds it and drops the
    /// code it makes unreachable. The model cannot follow that, so such code is refused.
    /// </summary>
    private static bool CompileTimeDecidable(XElement e)
    {
        string si = (string?)e.Attribute("SI") ?? "";
        if (si is "ExprPrimD" or "ExprPrimC" or "ExprDot" or "ExprPrimE" or "ExprInd") return false;
        // an array element (VarElem) is a variable like a member
        if (!e.Descendants().Any(d => d.Name.LocalName == "SymVa" && (string?)d.Attribute("SI") is "Var" or "VarAbs" or "VarStruct" or "VarElem"))
            return true;
        // in a condition: x > x, x = x, x XOR x, x - x are constants, x AND x / x OR x reduce to x (not x * x or x + x)
        if (si is "ExprTermM" or "ExprAdd" or "ExprUnaryN" or "ExprUnaryM") return false;
        var ops = e.Elements().Where(c => c.Name.LocalName == "Expression").ToList();
        return ops.Count == 2 && Shape(ops[0]) == Shape(ops[1]);
    }

    /// <summary>The expression is part of the condition of an IF / ELSIF (not of a branch body): a condition the
    /// compiler can decide removes a branch. A folded value in an assignment removes no code.</summary>
    private static bool InCondition(XElement e)
    {
        foreach (var a in e.Ancestors())
        {
            if (a.Name.LocalName == "Statements") return false;
            if (a.Name.LocalName == "Statement")
                return (string?)a.Attribute("SI") is "IF" or "IFE" or "IFEI" or "IFEE" or "IFEIE";
        }
        return false;
    }

    private static string Shape(XElement e) => string.Join("|", e.DescendantsAndSelf()
        .Select(d => d.Name.LocalName + ":" + ((string?)d.Attribute("SI") ?? "") + ":" + ((string?)d.Attribute("SyId") ?? "") +
                     ":" + ((string?)d.Attribute("TE") ?? "")));

    private static void Stl(BlockSource source, int n, XElement net, List<Gap> gaps)
    {
        var stl = new StlNetwork(n, net, source.Operands);
        foreach (var l in stl.Lines)
        {
            if (l.Label is not null) gaps.Add(new Gap(n, $"STL label {l.Label}"));
            if (!StlOps.Contains(l.Op)) { gaps.Add(new Gap(n, $"STL instruction {l.Op}")); continue; }
            Operand(source, n, l.OperandRef, gaps);
        }
    }
}
