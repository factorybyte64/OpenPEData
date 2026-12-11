using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPEData.Online.Monitoring;

/// <summary>A block call: the instance (multi-instance member or global instance DB) or the called FC, and the return code point.</summary>
internal sealed record CallSite(string? Instance, bool GlobalInstance, string CalleeName, int FcNumber, uint ReturnCodePoint);

/// <summary>Status of one SCL statement in a sample.</summary>
internal sealed record StatementStatus(SclStatement Statement, bool Executed, bool? Rlo,
    IReadOnlyList<(string Name, string Value)> Reads, (string Name, string Value)? Target);

/// <summary>
/// One measuring point of the monitoring plan: operand <paramref name="RefId"/> of network <paramref name="Network"/>
/// (SCL: of statement <paramref name="Statement"/>) is recorded at code point <paramref name="CodePoint"/>.
/// </summary>
/// <param name="Role">read (value before the network / statement) or write (value after it).</param>
internal sealed record MeasuringPoint(int Network, SclStatement? Statement, string RefId, string Name, string? AddressKey,
    uint CodePoint, string Role)
{
    /// <summary>The code point at which TIA records this operand when this model deliberately uses an equivalent
    /// earlier point (inputs of a block call, see <see cref="LadNetwork.Placements"/>); otherwise null.</summary>
    public uint? TiaCodePoint { get; init; }
}

/// <summary>Status of one network (LAD/FBD: elements, SCL: statements).</summary>
internal sealed record NetworkStatus(int Number, string Language, bool? Executed, uint CodePoint,
    IReadOnlyList<ElementStatus> Elements, IReadOnlyList<StatementStatus> Statements);

/// <summary>
/// Program status of a whole OB/FC/FB, like "Monitoring on" in the TIA Portal block editor, without TIA:
/// <list type="number">
/// <item>the block's networks and operands are read from the CPU (BodyDescription, IntRefData),</item>
/// <item>its debug code points are found by probing (<see cref="CodePointProber"/>),</item>
/// <item>the code points are assigned to networks / SCL statements (structural model),</item>
/// <item>a watch job records each network's operands at its start and its results after it,</item>
/// <item>the power flow of every contact/branch is evaluated from these values (as TIA does).</item>
/// </list>
/// Operands that only live in registers (FC parameters and temps, FB temps) cannot be addressed without
/// the compiler's debug information; they are shown as "(not observable)".
/// </summary>
internal sealed class BlockMonitor
{
    private abstract record Unit(int Number);
    private sealed record LadUnit(int Number, LadNetwork Net) : Unit(Number);
    private sealed record StlUnit(int Number, StlNetwork Net) : Unit(Number);
    private sealed record SclUnit(int Number, SclNetwork Net) : Unit(Number);

    private readonly List<Unit> _units = new();
    private readonly Dictionary<Unit, int> _firstCp = new();        // index into CodePoints
    private readonly Dictionary<SclPoint, uint> _pointCp = new();
    private List<WatchJobLayout>? _layouts;
    private readonly Dictionary<uint, (int Job, int Trigger)> _triggerOfCp = new();

    /// <summary>CPU limit: a watch job accepts at most 50 triggers (0x…800B above, tested on the 1512SP).</summary>
    public const int MaxTriggersPerJob = 50;
    /// <summary>Keep the job definition well below the PDU size (a 5.6 KB request was dropped by the CPU).</summary>
    public const int MaxDefinitionBytes = 3500;

    public BlockSource Source { get; }
    public IReadOnlyList<uint> CodePoints { get; }
    public bool MappingExact { get; private set; }
    /// <summary>The mapping treats code point 0 as a separate block entry point (FC/OB always; an FB only when its
    /// count is one more than the model expects, which is ambiguous, see <see cref="MonitorSafety.CheckPositions"/>).</summary>
    public bool EntryPointAssumed { get; private set; }
    public string MappingInfo { get; private set; } = "";
    public uint EndCodePoint { get; private set; }

    private BlockMonitor(BlockSource source, IReadOnlyList<uint> cps)
    {
        Source = source;
        CodePoints = cps;
        int n = 0;
        // memory-only blocks (PositionCoverage): every store is a memory store, in an FC as in an FB
        bool memoryOnly = PositionCoverage.AllOperandsInMemory(source);
        var placeholders = PositionCoverage.PlaceholderTemps(source);
        bool fb = source.Info.Type == "FB" || memoryOnly;
        var paramSections = Blocks.FlgNetRenderer.ParseParamSections(source.IntRefData);
        bool graphic = source.Networks.Any(net => net.Elements().Any(e => e.Name.LocalName == "FlgNet"));
        foreach (var net in source.Networks)
        {
            n++;
            string lang = (string?)net.Attribute("Lang") ?? "";
            if (net.Elements().Any(e => e.Name.LocalName == "FlgNet")) _units.Add(new LadUnit(n, new LadNetwork(n, net, source.Operands, paramSections, r => IsTemp(r) || IsFcParameter(r), IsFcParameter, placeholders.NeverWrittenBools, placeholders.NeverRead)));
            else if (lang == "STL") _units.Add(new StlUnit(n, new StlNetwork(n, net, source.Operands, IsTemp, IsFcParameter)));
            else if (lang.StartsWith("SCL", StringComparison.OrdinalIgnoreCase))
                _units.Add(new SclUnit(n, new SclNetwork(n, net, fb, n == source.Networks.Count, graphic, IsTemp,
                    r => source.Operands.TryGetValue(r, out var o) && o.Constant is not null, memoryOnly)));
        }
        Map();
    }

    /// <summary>Load the block, probe (or load cached) code points and build the mapping.</summary>
    public static async Task<BlockMonitor> PrepareAsync(S7CommPlusClient client, BlockSource source, string? cacheDir,
        IProgress<string>? log = null, CancellationToken ct = default)
    {
        // Firmware with a known STOP at the point right before a parameterless FC call (V2.x): such a block is
        // neither probed nor monitored, because avoiding that point depends on the code point model (MonitorSafety).
        if (MonitorSafety.RefuseParameterlessFcCalls && new BlockMonitor(source, new List<uint>()) is var m0 &&
            (m0.DangerousSlots.Count > 0 || m0.ParameterlessFbCalls > 0))
            throw new MonitorSafetyException($"{source.Info.Type}{source.Info.Number} calls an FC without parameters. On this " +
                "firmware a watch job right before such a call stops the CPU, and avoiding that point depends on the code point " +
                "model. Refused to protect the CPU.");
        List<uint>? cps = null;
        string? cacheFile = cacheDir is null ? null
            : Path.Combine(cacheDir, $"{source.Info.Type}{source.Info.Number}_{source.Timestamp2529:X16}_{source.CodeSize:X}.cps");
        if (cacheFile is not null && File.Exists(cacheFile))
            cps = File.ReadAllText(cacheFile).Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(s => Convert.ToUInt32(s, 16)).ToList();
        if (cps is null && MonitorSafety.RefuseProbing)
            throw new MonitorSafetyException($"{source.Info.Type}{source.Info.Number}: no verified code points for this block version, " +
                "and probing is refused (firmware V2.x or not checked: probing requests addresses that are not debug points, which is not proven safe there). " +
                "Refused to protect the CPU.");
        if (cps is null)
        {
            uint max = Math.Max(source.CodeSize, 0x100) + 0x40;
            log?.Report($"Probing code points 0..0x{max:X} …");
            IReadOnlyList<bool>? dangerFromEnd = null;
            if (CodePointProber.SafeConnectionFactory is not null)
            {
                var model = new BlockMonitor(source, new List<uint>());
                dangerFromEnd = Enumerable.Range(0, model.SlotCount).Reverse().Select(i => model.DangerousSlots.Contains(i)).ToList();
            }
            cps = await CodePointProber.ProbeAsync(client, source.WatchRef, max, null, ct, dangerFromEnd).ConfigureAwait(false);
            if (cacheFile is not null)
            {
                Directory.CreateDirectory(cacheDir!);
                File.WriteAllText(cacheFile, string.Join(" ", cps.Select(c => c.ToString("X"))));
            }
        }
        return new BlockMonitor(source, cps);
    }

    /// <summary>The code point model of a block from its source and its code points (offline, no CPU).</summary>
    public static BlockMonitor Create(BlockSource source, IReadOnlyList<uint> codePoints) => new(source, codePoints);

    /// <summary>Which operand is recorded at which code point (filled by <see cref="BuildJobs"/>).</summary>
    public IReadOnlyList<MeasuringPoint> MeasuringPoints { get; private set; } = Array.Empty<MeasuringPoint>();

    /// <summary>Code point of every SCL statement start (network, statement, code point).</summary>
    public IEnumerable<(int Network, SclStatement Statement, string Role, uint CodePoint)> SclPoints() =>
        _units.OfType<SclUnit>().SelectMany(u => u.Net.Points.Select(p => (u.Number, p.Statement, p.Role, _pointCp[p])));

    /// <summary>Code point at which every STL line begins (network, statement UId, code point).</summary>
    public IEnumerable<(int Network, string Uid, string Text, uint CodePoint)> StlLinePoints() =>
        _units.OfType<StlUnit>().SelectMany(u => u.Net.LinePoints().Select(lp => (u.Number, lp.Line.Uid, lp.Line.Text, PointCp(u, lp.Index))));

    /// <summary>Every SCL statement, also those without a point of their own.</summary>
    public IEnumerable<(int Network, SclStatement Statement)> SclStatements() =>
        _units.OfType<SclUnit>().SelectMany(u => u.Net.Statements.Select(st => (u.Number, st)));

    /// <summary>Start code point of every network and the point after it (next network start or block end).
    /// RefId is the network's RefID attribute = the compile unit id in the compiler's debug information.</summary>
    public IEnumerable<(int Network, int RefId, string Language, uint Start, uint After)> NetworkPoints() =>
        _units.Select(u => (u.Number, (int?)Source.Networks[u.Number - 1].Attribute("RefID") ?? u.Number,
            u is SclUnit ? "SCL" : u is StlUnit ? "STL" : "LAD/FBD", StartCp(u), AfterCp(u)));

    private readonly HashSet<int> _dangerous = new();

    /// <summary>Code points right before a parameterless FC call: never a trigger on FW V2.x (CPU STOP 16#2576).</summary>
    public IReadOnlySet<uint> DangerousCodePoints { get; private set; } = new HashSet<uint>();

    /// <summary>Kind of every mapped code point (network-start, scl-cond, before-fc-call …), see <see cref="MonitorSafety"/>.</summary>
    public IReadOnlyDictionary<uint, string> CodePointKinds { get; private set; } = new Dictionary<uint, string>();

    /// <summary>Number of code points the model predicts (without an entry point).</summary>
    public int SlotCount { get; private set; }

    /// <summary>Model slots (address order) that are the point right before the call of an FC without parameters.</summary>
    public IReadOnlySet<int> DangerousSlots => _dangerous;

    /// <summary>
    /// LAD/FBD FB calls without parameters. They have no before-call point (the address right before the call is
    /// rejected), so no slot is dangerous. Such a block is still refused on V2.x like one with a parameterless FC call.
    /// </summary>
    public int ParameterlessFbCalls { get; private set; }

    private static bool IsParameterlessFcCall(LadNetwork net, System.Xml.Linq.XElement call)
    {
        string uid = (string?)call.Attribute("UId") ?? "";
        return !net.IsParameterlessFbCall(call) && !call.Elements().Any(e => e.Name.LocalName == "Instance") &&
               !net.PinNames(uid).Any(p => p is not ("en" or "eno" or "EN" or "ENO"));
    }

    /// <summary>The SCL network ends with an assignment that needs no store point (temp or FC parameter).</summary>
    private bool EndsInRegister(SclNetwork net)
    {
        var last = net.Statements.LastOrDefault(st => st.Depth == 0);
        if (last is null || last.Kind != "STAss" || last.Target is not { } t) return false;
        if (last.Text.Contains('(')) return false;   // call on the right side: has its own store point
        return IsTemp(t) || IsFcParameter(t);
    }

    // an FC parameter operand of class "fcparam" whose stores are memory stores (an InOut member reached through a
    // pointer, an Output / InOut written once with a memory store after it) is modelled as memory
    private bool IsFcParameter(string refId) =>
        Source.Info.Type == "FC" && !PositionCoverage.FcParamStoreIsMemoryLike(Source, refId) && Source.Operands.TryGetValue(refId, out var o) && o.Name.StartsWith('#') &&
        Source.Sections.TryGetValue(o.Name.TrimStart('#').Split(' ')[0].Split('.')[0], out var sec) &&
        sec is "Input" or "Output" or "InOut" or "Return" && !(StudyFcParamAsMemory?.Invoke(sec, o.Name) ?? false);

    /// <summary>Test hook: (section, operand name) -> true models that FC parameter operand as memory. Never set by
    /// the monitor or the gate.</summary>
    internal static Func<string, string, bool>? StudyFcParamAsMemory
    {
        get => StudyFcHook.Value;
        set => StudyFcHook.Value = value;
    }
    private static readonly AsyncLocal<Func<string, string, bool>?> StudyFcHook = new();

    private bool IsTemp(string refId) =>
        Source.Operands.TryGetValue(refId, out var o) && o.Name.StartsWith('#') &&
        Source.Sections.TryGetValue(o.Name.TrimStart('#').Split(' ')[0].Split('.')[0], out var sec) && sec == "Temp";

    private int Predicted(Unit u) => u switch
    {
        LadUnit l => l.Net.PredictedCodePoints,
        StlUnit t => t.Net.PredictedCodePoints,   // may be 0 (JU over dead code: the next network starts at the same point)
        SclUnit s => Math.Max(1, s.Net.PredictedCodePoints),
        _ => 1,
    };

    private void Map()
    {
        // Code points in address order: the units one after another (an SCL network may queue branches the
        // compiler places later, see SclNetwork.Layout), the block end, then the branches still queued.
        var slots = new List<(Unit? Unit, SclPoint? Point)>();
        var queue = new List<List<object>>();
        var first = new Dictionary<Unit, int>();
        void Emit(Unit u, object item)
        {
            switch (item)
            {
                case SclPoint p: slots.Add((u, p)); break;
                case SclDeferred d: queue.Add(d.Items); break;
                case SclFlush: Flush(); break;
            }
        }
        void Flush()
        {
            var groups = queue.ToList();
            queue.Clear();
            foreach (var g in groups)
                foreach (var it in g) Emit(_units.First(u => u is SclUnit su && Contains(su.Net.Layout, g)), it);
        }
        // A network start is only the point after the previous store. When the previous network ends without
        // one (an SCL assignment to a temp or FC parameter, a LAD network that only writes registers),
        // the next network has no point of its own; the block end then also merges.
        bool prevPoint = true;
        foreach (var u in _units)
        {
            first[u] = prevPoint || slots.Count == 0 ? slots.Count : slots.Count - 1;
            if (u is SclUnit s && s.Net.Points.Count > 0)
            {
                foreach (var it in s.Net.Layout) Emit(u, it);
                prevPoint = !EndsInRegister(s.Net);
                continue;
            }
            int stores = u switch { LadUnit l => l.Net.Stores, StlUnit t => t.Net.PredictedCodePoints, _ => 1 };
            int n = prevPoint ? (u is StlUnit ? stores : Math.Max(1, stores)) : Math.Max(0, stores - 1);
            for (int k = 0; k < n; k++) slots.Add((u, null));
            // a LAD/FBD network without a store leaves no point behind: the next network starts at the same point
            //
            prevPoint = u is LadUnit ? stores >= 1 : prevPoint || stores >= 1;
        }
        int endSlot = prevPoint ? slots.Count : Math.Max(0, slots.Count - 1);
        if (prevPoint) slots.Add((null, null));
        Flush();

        // slots right before the call of an FC without parameters (dangerous on FW V2.x, see CodePointProber)
        _dangerous.Clear();
        ParameterlessFbCalls = 0;
        foreach (var u in _units.OfType<LadUnit>())
            foreach (var (call, before) in u.Net.CallSites())
                if (IsParameterlessFcCall(u.Net, call)) _dangerous.Add(first[u] + before + 1);
                else if (u.Net.IsParameterlessFbCall(call)) ParameterlessFbCalls++;
        // SCL: the "call" point of a call without parameters (<c>"FC"()</c>; a multi-instance #inst(); too,
        // fail-closed)
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Point is { Role: "call" } cp && cp.Statement.Text.Trim() is var t &&
                t.EndsWith("();", StringComparison.Ordinal))
                _dangerous.Add(i);
        SlotCount = slots.Count;

        int need = slots.Count;
        int avail = CodePoints.Count;
        bool entry = avail > 0 && CodePoints[0] == 0;
        int skip;
        // FC/OB: separate entry point 0 before network 1; FB: network 1 starts at 0
        int preferred = Source.Info.Type == "FB" ? 0 : (entry ? 1 : 0);
        if (avail - preferred == need) skip = preferred;
        else if (entry && avail - 1 == need) skip = 1;
        else if (avail == need) skip = 0;
        else skip = preferred;
        MappingExact = avail - skip == need;
        EntryPointAssumed = skip == 1;
        MappingInfo = $"{avail} code points, model expects {need}{(skip == 1 ? " + entry" : "")} [{string.Join(",", _units.Select(Predicted))}]" +
                      (MappingExact ? " (exact)" : " (deviation, mapping estimated)");
        int Cp(int slot) => Math.Min(skip + slot, Math.Max(0, avail - 1));
        foreach (var u in _units) _firstCp[u] = Cp(first[u]);
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Point is { } p && avail > 0) _pointCp[p] = CodePoints[Cp(i)];
        EndCodePoint = avail > 0 ? CodePoints[Cp(endSlot)] : 0;
        DangerousCodePoints = avail > 0 ? _dangerous.Select(i => CodePoints[Cp(i)]).ToHashSet() : new HashSet<uint>();
        // kind of every code point, for the safety allowlist (MonitorSafety)
        var kinds = new Dictionary<uint, string>();
        if (avail > 0 && skip == 1) kinds[CodePoints[0]] = "entry";
        for (int i = 0; i < slots.Count && avail > 0; i++)
        {
            uint cp = CodePoints[Cp(i)];
            string kind = _dangerous.Contains(i) ? "before-fc-call"
                : slots[i].Point is { } sp ? "scl-" + sp.Role
                : slots[i].Unit is null ? "block-end"
                : first.TryGetValue(slots[i].Unit!, out int f0) && f0 == i ? "network-start"
                : slots[i].Unit is StlUnit ? "stl-point" : "lad-point";
            // a code point shared by several slots takes the most restrictive kind
            if (!kinds.TryGetValue(cp, out var old) || MonitorSafety.AllowedTriggerKinds.Contains(old)) kinds[cp] = kind;
        }
        CodePointKinds = kinds;
        foreach (var u in _units.OfType<SclUnit>())
            foreach (var p in u.Net.MergedWithEnd) _pointCp[p] = EndCodePoint;
    }

    /// <summary>
    /// Block calls of this block with the code point right after the call instruction (the return point that a
    /// call condition compares, see <see cref="CallCondition"/>). LAD/FBD: second point of the call;
    /// SCL: the "return" point of the statement.
    /// </summary>
    public List<CallSite> CallSites()
    {
        var idents = Idents(Source.IntRefData);
        var res = new List<CallSite>();
        CallSite? Make(string? refId, string? name, uint cp, string? codeBlockRef)
        {
            IdentInfo? inst = refId is not null && idents.TryGetValue(refId, out var i1) ? i1
                : name is { Length: > 0 } ? idents.Values.FirstOrDefault(i => i.Name == name || i.Name == "#" + name) : null;
            IdentInfo? callee = codeBlockRef is not null && idents.TryGetValue(codeBlockRef, out var c1) ? c1 : null;
            if (inst is null && callee is null) return null;
            if (inst is { Kind: "FC" }) { callee = inst; inst = null; }
            return new CallSite(inst?.Name.TrimStart('#').Replace("[*]", ""), inst?.Kind == "GlobalDB",
                inst?.TypeName ?? callee?.TypeName ?? "", callee?.Kind == "FC" ? callee.Number : 0, cp);
        }
        foreach (var u in _units)
        {
            if (u is LadUnit l)
                foreach (var (call, before) in l.Net.CallSites())
                {
                    int idx = _firstCp[u] + before + 2;
                    if (idx >= CodePoints.Count) continue;
                    string? instRef = (string?)call.Elements().FirstOrDefault(e => e.Name.LocalName == "Instance")?.Attribute("RefId");
                    string? cbRef = (string?)call.Elements().FirstOrDefault(e => e.Name.LocalName == "CodeBlock")?.Attribute("RefId");
                    if (Make(instRef, null, CodePoints[idx], cbRef) is { } cs) res.Add(cs);
                }
            else if (u is SclUnit s)
                foreach (var p in s.Net.Points.Where(p => p.Role == "return"))
                    if (Make(p.CallRefId, p.CallName, _pointCp[p], null) is { } cs) res.Add(cs);
        }
        return res;
    }

    private sealed record IdentInfo(string Name, string Kind, string TypeName, int Number);

    /// <summary>IntRefData idents: RefId → decoded name, kind (Multi, GlobalDB, FC, FB) and FB/FC type name.</summary>
    private static Dictionary<string, IdentInfo> Idents(System.Xml.Linq.XElement? intRef)
    {
        var d = new Dictionary<string, IdentInfo>();
        if (intRef is null) return d;
        foreach (var id in intRef.Elements().Where(e => e.Name.LocalName == "Ident"))
        {
            if ((string?)id.Attribute("RefId") is not { } r) continue;
            string name = System.Xml.XmlConvert.DecodeName((string?)id.Attribute("Name") ?? "");
            var acc = id.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();
            // CPU format (block read from the CPU): AufDBBlock / FCBlock / FBBlock with BlockNumber and TypeName;
            // project export format: DepAufDBBlock / DepFCBlock / DepFBBlock without them. Both must
            // give the same call sites; the number stays 0 in the export.
            string kind = acc?.Name.LocalName switch
            {
                "MultiInstanceAccess" => "Multi", "AufDBBlock" or "DepAufDBBlock" => "GlobalDB",
                "FCBlock" or "DepFCBlock" => "FC", "FBBlock" or "DepFBBlock" => "FB", _ => "",
            };
            if (kind == "") continue;
            int nr = int.TryParse((string?)acc!.Attribute("BlockNumber"), out var n) ? n : 0;
            d[r] = new IdentInfo(name, kind, kind == "FC" ? name : (string?)acc.Attribute("TypeName") ?? (kind == "FB" ? name : ""), nr);
        }
        return d;
    }

    /// <summary>The code point assignment as text: network starts and the points of SCL statements.</summary>
    public string DescribeMapping()
    {
        var sb = new StringBuilder();
        foreach (var u in _units)
        {
            sb.AppendLine($"Network {u.Number} ({(u is SclUnit ? "SCL" : u is StlUnit ? "STL" : "LAD/FBD")}) start @0x{StartCp(u):X}, {Predicted(u)} points");
            if (u is SclUnit s)
                foreach (var p in s.Net.Points)
                    sb.AppendLine($"  0x{_pointCp[p]:X4} {p.Role,-6} {new string(' ', 2 * p.Statement.Depth)}{p.Statement.Text}");
        }
        sb.AppendLine($"Block end @0x{EndCodePoint:X}");
        return sb.ToString();
    }

    private static bool Contains(List<object> items, List<object> group) =>
        items.Any(it => ReferenceEquals(it, group) || it is SclDeferred d && (ReferenceEquals(d.Items, group) || Contains(d.Items, group)));

    /// <summary>Code point of the network's point <paramref name="index"/> (0 = start, k = after its k-th store).</summary>
    private uint PointCp(Unit u, int index) =>
        CodePoints.Count == 0 ? 0 : CodePoints[Math.Min(_firstCp[u] + index, CodePoints.Count - 1)];

    private uint StartCp(Unit u) => CodePoints.Count == 0 ? 0 : CodePoints[_firstCp[u]];
    private uint AfterCp(Unit u)
    {
        int i = _units.IndexOf(u);
        return i + 1 < _units.Count ? StartCp(_units[i + 1]) : EndCodePoint;
    }

    /// <summary>Build the watch job for networks <paramref name="from"/>..<paramref name="to"/> (1-based).
    /// Throws if it does not fit into one job; use <see cref="BuildJobs"/> for large blocks.</summary>
    public WatchJobLayout BuildJob(int from = 1, int to = int.MaxValue)
    {
        var jobs = BuildJobs(from, to);
        if (jobs.Count != 1) throw new InvalidOperationException($"{jobs.Count} watch jobs needed; use BuildJobs.");
        return jobs[0];
    }

    /// <summary>
    /// Build the watch jobs for networks <paramref name="from"/>..<paramref name="to"/>. The CPU runs only one
    /// job per block at a time and limits a job to 50 triggers, so large blocks are split into several jobs
    /// that are sampled one after another (see <see cref="WatchSession"/>); <see cref="Evaluate"/> merges them.
    /// </summary>
    public List<WatchJobLayout> BuildJobs(int from = 1, int to = int.MaxValue)
    {
        var perCp = new SortedDictionary<uint, HashSet<string>>();
        var plan = new List<MeasuringPoint>();
        int planNet = 0;
        void Rec(uint cp, IEnumerable<string> refs, string role = "read", SclStatement? st = null, uint? tiaCp = null)
        {
            if (!perCp.TryGetValue(cp, out var set)) perCp[cp] = set = new HashSet<string>();
            foreach (var r in refs)
                if (Source.Operands.TryGetValue(r, out var o) && o.Address is not null)
                {
                    set.Add(r);
                    plan.Add(new MeasuringPoint(planNet, st, r, o.Name, o.Address.Key, cp, role) { TiaCodePoint = tiaCp == cp ? null : tiaCp });
                }
        }
        foreach (var u in _units.Where(u => u.Number >= from && u.Number <= to))
        {
            planNet = u.Number;
            switch (u)
            {
                case LadUnit l:
                    foreach (var (r, _, index, write, tiaIndex) in l.Net.Placements())
                        Rec(PointCp(u, index), new[] { r }, write ? "write" : "read", null, PointCp(u, tiaIndex));
                    break;
                case StlUnit t:
                    foreach (var (r, _, index, write) in t.Net.Placements())
                        Rec(PointCp(u, index), new[] { r }, write ? "write" : "read");
                    break;
                case SclUnit s:
                    var pts = s.Net.Points;
                    for (int i = 0; i < pts.Count; i++)
                    {
                        uint cp = _pointCp[pts[i]];
                        // never a trigger right before a call
                        if (pts[i].Role != "call")
                        {
                            Rec(cp, Array.Empty<string>());
                            if (pts[i].Role == "start")
                                foreach (var r in pts[i].Statement.Reads)
                                    Rec(cp, new[] { r }, "read", pts[i].Statement,
                                        pts[i].Statement.TiaReadPoint.TryGetValue(r, out var tp) ? _pointCp[tp] : null);
                            if (pts[i].Role == "start")
                                foreach (var (r, ap) in pts[i].Statement.TiaAlsoReadAt)
                                    if (_pointCp.TryGetValue(ap, out var acp)) Rec(cp, new[] { r }, "read", pts[i].Statement, acp);
                        }
                        if (pts[i].Role == "start" && pts[i].Statement.Target is { } t)
                        {
                            // the target after the whole statement (a call has more points: never record at the
                            // point right before an FC call, which stops a FW V2.x CPU for FCs without parameters)
                            int j = i + 1;
                            while (j < pts.Count && pts[j].Statement == pts[i].Statement) j++;
                            Rec(j < pts.Count ? _pointCp[pts[j]] : AfterCp(u), new[] { t }, "write", pts[i].Statement);
                        }
                    }
                    foreach (var st in s.Net.Statements)
                        if (st.StorePoint is { } sp && st.Target is { } tt) Rec(_pointCp[sp], new[] { tt }, "write", st);
                    Rec(AfterCp(u), Array.Empty<string>());
                    break;
            }
        }
        // last guard: never a trigger at a point that can stop a CPU; its operands move to the next point
        foreach (var d in DangerousCodePoints.Where(perCp.ContainsKey).ToList())
        {
            var refs = perCp[d];
            perCp.Remove(d);
            foreach (var next in perCp.Keys.Where(k => k > d).Take(1))
            {
                perCp[next].UnionWith(refs);
                for (int i = 0; i < plan.Count; i++) if (plan[i].CodePoint == d) plan[i] = plan[i] with { CodePoint = next };
            }
        }
        MeasuringPoints = plan;
        _triggerOfCp.Clear();
        var layouts = new List<WatchJobLayout>();
        var b = new WatchJobBuilder();
        int bytes = 16;
        foreach (var (cp, refs) in perCp)
        {
            int need = 6 + refs.Sum(r => 12 + Source.Operands[r].Address!.Bytes.Length);
            if (b.TriggerCount >= MaxTriggersPerJob || b.TriggerCount > 0 && bytes + need > MaxDefinitionBytes)
            {
                layouts.Add(b.Build());
                b = new WatchJobBuilder();
                bytes = 16;
            }
            int t = b.AddTrigger(cp, cp);
            _triggerOfCp[cp] = (layouts.Count, t);
            bytes += need;
            foreach (var r in refs.OrderBy(r => r))
            {
                var o = Source.Operands[r];
                b.AddOperand(t, o.Address!, o.Size, r);
            }
        }
        if (b.TriggerCount > 0) layouts.Add(b.Build());
        _layouts = layouts;
        return layouts;
    }

    public IReadOnlyList<NetworkStatus> Evaluate(WatchSample sample, int from = 1, int to = int.MaxValue) =>
        Evaluate(new[] { sample }, from, to);

    /// <summary>Evaluate one sample per job of <see cref="BuildJobs"/> (same order).</summary>
    public IReadOnlyList<NetworkStatus> Evaluate(IReadOnlyList<WatchSample> samples, int from = 1, int to = int.MaxValue)
    {
        if (_layouts is null) throw new InvalidOperationException("BuildJobs first.");
        OperandValue? At(uint cp, string refId)
        {
            if (!_triggerOfCp.TryGetValue(cp, out var jt) || jt.Job >= samples.Count) return null;
            return samples[jt.Job].Operands.FirstOrDefault(v => v.Slot.TriggerIndex == jt.Trigger && (string?)v.Slot.Tag == refId);
        }
        TriggerState? Stamp(uint cp) => _triggerOfCp.TryGetValue(cp, out var jt) && jt.Job < samples.Count
            ? samples[jt.Job].Triggers[jt.Trigger] : null;

        // values of operands that cannot be read (temps, FC outputs) as computed by earlier networks
        var simulated = new Dictionary<string, bool>();
        var dummy = new WatchOperandSlot(-1, -1, new OperandAddress(Array.Empty<byte>(), ""), OperandSize.Bool, 0, 0, -1, null);
        OperandValue? Sim(string r) => Source.Operands.TryGetValue(r, out var o) && o.Address is null && o.Constant is null &&
                                       simulated.TryGetValue(r, out bool b) ? new OperandValue(dummy, new[] { b ? (byte)1 : (byte)0 }, 0x0F) : null;
        // temps / FC parameters computed from SCL assignments (SclExpression), never read from the CPU
        var computed = new Dictionary<string, object>();
        bool Unrecorded(string r) => Source.Operands.TryGetValue(r, out var o) && o.Address is null && o.Constant is null;
        // a write whose value cannot be derived: from here on the operand is "not observable", never an older value
        void Forget(string r) { if (Unrecorded(r)) { computed.Remove(r); simulated.Remove(r); } }
        // what an SCL statement may write: the target of an assignment; for a call (STSub: output parameters), a FOR
        // (its loop variable) and any statement kind not known to write nothing, every operand it names
        void ForgetWrites(SclStatement x)
        {
            if (x.Target is { } t) Forget(t);
            if (x.Kind is not ("STAss" or "IF" or "IFE" or "IFEI" or "IFEIE" or "STCAS" or "STWHI" or "STREP" or "STRegion"
                               or "STRET" or "STEXI" or "STCON"))
                foreach (var r in x.Reads) Forget(r);
        }
        object? Value(uint cp, string r)
        {
            if (!Source.Operands.TryGetValue(r, out var o)) return null;
            if (o.Constant is { } c) return SclExpression.Evaluate(new System.Xml.Linq.XElement("Expression", new System.Xml.Linq.XAttribute("SI", "ExprPrimC"),
                new System.Xml.Linq.XElement("Const", new System.Xml.Linq.XAttribute("TE", c))), _ => null);
            if (o.Address is null) return o.IsElement || o.HasVariableIndex ? null   // may be another element
                : computed.TryGetValue(r, out var cv) ? cv : simulated.TryGetValue(r, out bool sb) ? sb : null;
            return At(cp, r) is { } v ? SclExpression.Decode(o, v) : null;
        }
        var result = new List<NetworkStatus>();
        foreach (var u in _units.Where(u => u.Number >= from && u.Number <= to))
        {
            uint s0 = StartCp(u), s1 = AfterCp(u);
            switch (u)
            {
                case LadUnit l:
                {
                    // every part reads its operands at its own point of the network (LadNetwork.Placements)
                    // temps written in this network are followed in program order inside the network (LadNetwork.TempBefore):
                    // a coil shows the value it wrote, a reader the value of the last write before it; the next networks
                    // get the value after the last write, or nothing when it is not derivable
                    var els = l.Net.Evaluate((r, i) => At(PointCp(u, i), r), Sim);
                    foreach (var (r, v) in l.Net.TempResults())
                    {
                        computed.Remove(r);   // a value an SCL network computed earlier is overwritten here
                        if (v is { } b) simulated[r] = b; else simulated.Remove(r);
                    }
                    result.Add(new NetworkStatus(u.Number, l.Net.Language, Stamp(s0)?.Executed, s0, els, Array.Empty<StatementStatus>()));
                    break;
                }
                case StlUnit t:
                {
                    // the simulation starts from each operand's first recorded read and shows the last recorded write
                    var places = t.Net.Placements();
                    OperandValue? First(string r) => places.Where(p => p.RefId == r && !p.Write).OrderBy(p => p.Index)
                        .Select(p => At(PointCp(u, p.Index), r)).FirstOrDefault(v => v is not null);
                    OperandValue? Last(string r) => places.Where(p => p.RefId == r && p.Write).OrderByDescending(p => p.Index)
                        .Select(p => At(PointCp(u, p.Index), r)).FirstOrDefault(v => v is not null);
                    var els = t.Net.Evaluate(r => First(r) ?? Sim(r), r => Last(r) ?? First(r) ?? Sim(r));
                    // temps the network writes: the simulated value for the next networks, or nothing when it is not
                    // derivable (unknown RLO, unknown path); a write on a path that was not taken keeps the old value
                    foreach (var r in t.Net.WrittenOperands().Where(Unrecorded).ToList())
                    {
                        if (t.Net.Complete && !t.Net.Written.ContainsKey(r)) continue;
                        computed.Remove(r);
                        if (t.Net.Complete && t.Net.Written[r] is { } w && Source.Operands[r] is { IsBool: true, IsElement: false, HasVariableIndex: false }) simulated[r] = w != 0;
                        else simulated.Remove(r);
                    }
                    result.Add(new NetworkStatus(u.Number, "STL", Stamp(s0)?.Executed, s0, els, Array.Empty<StatementStatus>()));
                    break;
                }
                case SclUnit s:
                {
                    var list = new List<StatementStatus>();
                    var pts = s.Net.Points;
                    int loopDepth = int.MaxValue;   // statements deeper than this are inside a loop: run several times
                    // a temp copied unchanged into an operand the CPU records ("DB".CycleTime_s := #cycle) has that
                    // operand's recorded value: used when the temp's own assignment cannot be computed (RUNTIME)
                    var stmts = s.Net.Statements;
                    (uint Start, uint Next, bool Executed)? Span(SclStatement x)
                    {
                        int a = pts.FindIndex(p => p.Statement == x && p.Role == "start");
                        if (a < 0) return null;
                        int b = a + 1;
                        while (b < pts.Count && pts[b].Statement == x) b++;
                        uint c0 = _pointCp[pts[a]];
                        return (c0, b < pts.Count ? _pointCp[pts[b]] : s1, Stamp(c0) is { Executed: true });
                    }
                    object? CopiedLater(int i, string temp)
                    {
                        for (int j = i + 1; j < stmts.Count; j++)
                        {
                            var x = stmts[j];
                            if (Span(x) is not { Executed: true } sp) continue;
                            if (x.Target == temp) return null;   // assigned again before any copy
                            if (x.Rhs is { } rh && (string?)rh.Attribute("SI") == "ExprPrimD" &&
                                rh.Elements().FirstOrDefault(e => e.Name.LocalName == "SymVa") is { } sv &&
                                (string?)sv.Attribute("SyId") is { } sy && s.Net.RefOfSym(sy) == temp &&
                                x.Target is { } xt && Source.Operands.TryGetValue(xt, out var xo) && xo.Address is not null &&
                                At(sp.Next, xt) is { } xv)
                                return SclExpression.Decode(xo, xv);
                        }
                        return null;
                    }
                    int si_ = -1;
                    foreach (var st in s.Net.Statements)
                    {
                        si_++;
                        if (st.Depth <= loopDepth) loopDepth = int.MaxValue;
                        if (st.Kind is "STFOR" or "STWHI" or "STREP")
                        {
                            if (st.Depth < loopDepth) loopDepth = st.Depth;
                            // the body may run several times: a temp it writes has no single value inside or after the loop
                            ForgetWrites(st);
                            for (int j = si_ + 1; j < stmts.Count && stmts[j].Depth > st.Depth; j++) ForgetWrites(stmts[j]);
                        }
                        int pi = pts.FindIndex(p => p.Statement == st && p.Role == "start");
                        if (pi < 0)
                        {
                            ForgetWrites(st);   // no point of its own: whether and what it wrote is not known
                            list.Add(new StatementStatus(st, true, null, Array.Empty<(string, string)>(), null));
                            continue;
                        }
                        uint cp = _pointCp[pts[pi]];
                        int pj = pi + 1;
                        while (pj < pts.Count && pts[pj].Statement == st) pj++;
                        uint next = pj < pts.Count ? _pointCp[pts[pj]] : s1;
                        var stamp = Stamp(cp);
                        int ci = pts.FindIndex(p => p.Statement == st && p.Role == "cond");
                        bool? rlo = ci >= 0 && Stamp(_pointCp[pts[ci]]) is { Executed: true } cs ? cs.Rlo : null;
                        var reads = st.Reads.Where(Displayable).Select(r => (Name(r), Fmt(At(cp, r), r, computed))).ToList();
                        // temp / FC parameter target (no address): computed from the recorded values (never read from
                        // the CPU), only for a statement that ran once in this cycle (not inside a loop)
                        // a statement that may have run (executed or no stamp) overwrote what it writes; a skipped branch
                        // keeps the old value
                        if (stamp is not { Executed: false }) ForgetWrites(st);
                        if (st.Target is { } tt && st.Rhs is not null && Unrecorded(tt) &&
                            Source.Operands[tt] is { IsElement: false, HasVariableIndex: false })   // one location, not "any element"
                        {
                            if (stamp is { Executed: true } && st.Depth <= loopDepth && loopDepth == int.MaxValue &&
                                (SclExpression.Evaluate(st.Rhs, sy => s.Net.RefOfSym(sy) is { } rr ? Value(cp, rr) : null) ?? CopiedLater(si_, tt)) is { } cv)
                            {
                                computed[tt] = cv;
                                if (cv is bool cb) simulated[tt] = cb;
                            }
                        }
                        (string, string)? target = st.Target is { } t ? (Name(t), Fmt(At(next, t), t, computed)) : null;
                        list.Add(new StatementStatus(st, stamp?.Executed ?? false, rlo, reads, target));
                    }
                    result.Add(new NetworkStatus(u.Number, "SCL", Stamp(s0)?.Executed, s0, Array.Empty<ElementStatus>(), list));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>Hide whole DBs, structs and arrays without an address (only their members carry values).</summary>
    private bool Displayable(string refId) =>
        Source.Operands.TryGetValue(refId, out var o) &&
        (o.Address is not null || o.Constant is not null || BlockSource.TypeSize(o.TypeName) > 0);

    private string Name(string refId) => Source.Operands.TryGetValue(refId, out var o) ? o.Constant ?? o.Name : refId;

    private string Fmt(OperandValue? v, string refId, IReadOnlyDictionary<string, object>? computed = null)
    {
        if (!Source.Operands.TryGetValue(refId, out var o)) return "?";
        if (o.Constant is { } c) return c;
        if (o.Address is null)
            return computed is not null && computed.TryGetValue(refId, out var cv) ? SclExpression.Format(o, cv) + " (computed)" : "(not observable)";
        return v is null ? "-" : LadNetwork.Format(o, v);
    }

    /// <summary>Plain-text rendering of a sample (one block per network).</summary>
    public static string Render(IReadOnlyList<NetworkStatus> status)
    {
        static string B(bool? b) => b switch { true => "1", false => "0", null => "?" };
        var sb = new StringBuilder();
        foreach (var n in status)
        {
            sb.Append($"Network {n.Number} ({n.Language}) @0x{n.CodePoint:X}: ")
              .AppendLine(n.Executed switch { true => "executed", false => "not executed", null => "?" });
            foreach (var e in n.Elements.Where(_ => n.Language == "STL"))
            {
                // STL like TIA: RLO and value per line
                sb.Append($"   {e.Text,-22} RLO={B(e.PowerOut)}");
                foreach (var (_, name, val) in e.Operands) sb.Append($"   {name} = {val}");
                sb.AppendLine();
            }
            foreach (var e in n.Elements.Where(_ => n.Language != "STL"))
            {
                sb.Append($"   {e.Text,-22} in={B(e.PowerIn)} out={B(e.PowerOut)}");
                foreach (var (pin, name, val) in e.Operands) sb.Append($"   {pin}: {name} = {val}");
                sb.AppendLine();
            }
            foreach (var s in n.Statements)
            {
                string ind = new(' ', 3 + 2 * s.Statement.Depth);
                string mark = !s.Executed ? "[-]" : "   ";
                sb.Append($"{ind}{mark} {s.Statement.Text}");
                var parts = new List<string>();
                if (s.Rlo is { } rlo) parts.Add("Result = " + (rlo ? "TRUE" : "FALSE"));
                if (s.Target is { } t) parts.Add($"{t.Name} = {t.Value}");
                parts.AddRange(s.Reads.Select(r => $"{r.Name} = {r.Value}"));
                if (parts.Count > 0) sb.Append("   // ").Append(string.Join(", ", parts));
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }
}
