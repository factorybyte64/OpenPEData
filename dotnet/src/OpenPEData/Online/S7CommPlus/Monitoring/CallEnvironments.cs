using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>One call on the way from an OB to the monitored block: the calling block, where it calls and with which instance.</summary>
/// <param name="Caller">The calling block.</param>
/// <param name="CallerRef">Its watch reference (type, number, code timestamp) for the call condition.</param>
/// <param name="Network">Network number (1-based, program order) of the call in the caller; 0 when unknown.</param>
/// <param name="ReturnCodePoint">Code point right after the call instruction (DebugInfo CallPathTrigger sac).</param>
/// <param name="Callee">The called block: FB type name or FC name.</param>
/// <param name="Instance">FB calls: the global instance DB's name or the multi-instance member; null for FC calls.</param>
/// <param name="GlobalInstance">True when <paramref name="Instance"/> is a global instance DB.</param>
internal sealed record CallStep(BlockInfo Caller, WatchBlockRef CallerRef, int Network, uint ReturnCodePoint, string Callee,
                              string? Instance, bool GlobalInstance);

/// <summary>
/// A call environment like TIA's "Call environment" dialog: one complete call path from an OB down to the monitored
/// block. <see cref="Steps"/> run from the OB to the direct caller; <see cref="Frames"/> is the same path in the order
/// <see cref="CallCondition.CallPath"/> wants it (direct caller first, OB last).
/// </summary>
internal sealed record CallEnvironment(IReadOnlyList<CallStep> Steps)
{
    public IReadOnlyList<CallFrame> Frames => Steps.Reverse().Select(s => new CallFrame(s.CallerRef, s.ReturnCodePoint)).ToList();

    /// <summary>The path in the <c>--path</c> syntax ("FB8@32,OB1@658", direct caller first), accepted by
    /// <see cref="CallEnvironments.ParsePathAsync"/> and by <c>DebugInfoPipeline.PrepareAsync</c>.</summary>
    public string Spec => string.Join(",", Steps.Reverse().Select(s => $"{s.Caller.Type}{s.Caller.Number}@{s.ReturnCodePoint}"));

    /// <summary>Readable form: <c>OB1 "Main" NW3 › FC5 "FC_Mid" NW1 › (FB_Top_DB)</c>.</summary>
    public string Label
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var s in Steps)
            {
                if (sb.Length > 0) sb.Append(" › ");
                sb.Append($"{s.Caller.Type}{s.Caller.Number}");
                if (!string.IsNullOrEmpty(s.Caller.Name)) sb.Append($" \"{s.Caller.Name}\"");
                if (s.Network > 0) sb.Append($" NW{s.Network}");
                if (s.Instance is { } i) sb.Append(s.GlobalInstance ? $" ({i})" : $" (#{i})");
            }
            return sb.ToString() + Suffix;
        }
    }

    /// <summary>" (call 2)" when the same caller calls the block twice in one network, else empty.</summary>
    public string Suffix { get; init; } = "";

    /// <summary>The instance path of an FB call environment ("FB_Top_DB.o2.ia"), null when an FC call is part of the
    /// way below the global instance or there is no instance at all.</summary>
    public string? InstancePath
    {
        get
        {
            int g = -1;
            for (int k = Steps.Count - 1; k >= 0; k--) if (Steps[k].GlobalInstance) { g = k; break; }
            if (g < 0) return null;
            var parts = new List<string> { Steps[g].Instance! };
            for (int k = g + 1; k < Steps.Count; k++)
            {
                if (Steps[k].Instance is not { } m || Steps[k].GlobalInstance) return null;
                parts.Add(m);
            }
            return string.Join(".", parts);
        }
    }

    public override string ToString() => Label;
}

/// <summary>
/// Every call environment of a block, built only from what the CPU serves: each caller's compiler debug information
/// (<c>CallPathTrigger</c>, the return code points) and IntRefData (what each call calls), see
/// <see cref="DebugInfoCalls"/>. No probing, no project, so usable on every firmware. Walks upwards from the target
/// through every caller (FC, FB type, multi-instance) until an OB; a block called from several places gives one
/// environment per path, as TIA lists them. The CPU checks such a path against its call stack
/// (<see cref="CallCondition.CallPath"/>), so the job records only that one call.
/// </summary>
internal sealed class CallEnvironments
{
    /// <summary>Largest nesting depth of an S7-1500 (CPU 1518 with firmware V4.2: 200, other CPUs: 24) plus the OB. A deeper path is cut.</summary>
    public const int MaxDepth = 201;
    /// <summary>More paths than this are cut (a library block called from everywhere); the list says so.</summary>
    public const int MaxPaths = 500;

    private readonly IReadOnlyList<BlockInfo> _blocks;
    private readonly Func<BlockInfo, CancellationToken, Task<CallerInfo>> _load;
    private readonly Dictionary<string, CallerInfo> _cache = new();
    private Dictionary<string, List<(BlockInfo Caller, CallerInfo Info, DebugInfoCalls.SiteInUnit Site)>>? _sitesOfCallee;

    /// <summary>What the walk needs of one calling block.</summary>
    public sealed record CallerInfo(WatchBlockRef Ref, IReadOnlyList<DebugInfoCalls.SiteInUnit> Sites, IReadOnlyDictionary<int, int> NetworkOfUnit);

    /// <summary>True when the last <see cref="ListAsync"/> stopped at <see cref="MaxPaths"/> or left out a path deeper than <see cref="MaxDepth"/>.</summary>
    public bool Truncated { get; private set; }

    public CallEnvironments(IReadOnlyList<BlockInfo> blocks, Func<BlockInfo, CancellationToken, Task<CallerInfo>> load)
    {
        _blocks = blocks;
        _load = load;
    }

    /// <summary>Reads the callers from the CPU.</summary>
    public static CallEnvironments FromCpu(S7CommPlusClient client, BlobDecompressor decomp, IReadOnlyList<BlockInfo> blocks,
                                           IProgress<string>? log = null) =>
        new(blocks, async (b, ct) =>
        {
            log?.Report($"  reading {b.Type}{b.Number} {b.Name}");
            var src = await BlockSource.LoadAsync(client, b, decomp, ct).ConfigureAwait(false);
            var di = await DebugInfoCalls.ReadDebugInfoAsync(client, b, decomp, ct).ConfigureAwait(false);
            var sites = di is null ? new List<DebugInfoCalls.SiteInUnit>() : DebugInfoCalls.ReadInUnits(di, src.IntRefData);
            return new CallerInfo(src.WatchRef, sites, NetworkNumbers(src));
        });

    /// <summary>Compile unit id (network RefID = DebugInfo cuId) → network number in program order.</summary>
    public static Dictionary<int, int> NetworkNumbers(BlockSource src)
    {
        var map = new Dictionary<int, int>();
        for (int i = 0; i < src.Networks.Count; i++)
            if (int.TryParse((string?)src.Networks[i].Attribute("RefID"), out int cu)) map.TryAdd(cu, i + 1);
        return map;
    }

    /// <summary>
    /// All call environments of <paramref name="target"/> (FC: every call of its number; FB: every call of its type,
    /// global instance or multi-instance), OB first in each path, in program order. Empty when nothing calls it.
    /// </summary>
    public async Task<List<CallEnvironment>> ListAsync(BlockInfo target, CancellationToken ct = default)
    {
        Truncated = false;
        var sites = await SitesOfCalleeAsync(ct).ConfigureAwait(false);
        var res = new List<CallEnvironment>();
        // depth-first upwards; 'below' = the steps found so far, nearest to the target first
        void Walk(BlockInfo callee, List<CallStep> below, HashSet<string> onPath)
        {
            if (CalleeKey(callee) is not { } called || !sites.TryGetValue(called, out var calls)) return;
            foreach (var (caller, info, s) in calls)
            {
                if (res.Count >= MaxPaths) { Truncated = true; return; }
                string key = $"{caller.Type}{caller.Number}";
                if (onPath.Contains(key)) continue;   // recursion is not allowed; be safe anyway
                if (below.Count >= MaxDepth) { Truncated = true; return; }
                var step = new CallStep(caller, info.Ref, info.NetworkOfUnit.TryGetValue(s.Unit, out int nw) ? nw : 0,
                                        s.Site.ReturnCodePoint, s.Site.CalleeName, s.Site.Instance, s.Site.GlobalInstance);
                var path = new List<CallStep>(below) { step };
                if (caller.Type == "OB") { path.Reverse(); res.Add(new CallEnvironment(path)); continue; }
                onPath.Add(key);
                Walk(caller, path, onPath);
                onPath.Remove(key);
            }
        }
        Walk(target, new List<CallStep>(), new HashSet<string> { $"{target.Type}{target.Number}" });
        // program order: OB number, then network and code point of each call on the way down
        var sorted = res.OrderBy(e => string.Concat(e.Steps.Select(s => $"{s.Caller.Type}{s.Caller.Number:D6}{s.Network:D6}{s.ReturnCodePoint:D10}")),
                                 StringComparer.Ordinal).ToList();
        // two calls in the same network look alike: number them in program order (return code point)
        foreach (var g in sorted.GroupBy(e => e.Label).Where(g => g.Count() > 1).ToList())
        {
            int k = 0;
            foreach (var e in g) sorted[sorted.IndexOf(e)] = e with { Suffix = $" (call {++k})" };
        }
        return sorted;
    }

    /// <summary>What a call site names: an FC by its number, an FB by the name of its type. Null for a site that names neither.</summary>
    private static string? CalleeKey(CallSite s) =>
        s.Instance is null ? (s.FcNumber != 0 ? "FC" + s.FcNumber.ToString(CultureInfo.InvariantCulture) : null) : s.FcNumber == 0 ? "FB " + s.CalleeName : null;

    private static string? CalleeKey(BlockInfo b) => b.Type switch
    {
        "FC" => "FC" + b.Number.ToString(CultureInfo.InvariantCulture),
        "FB" => "FB " + b.Name,
        _ => null,
    };

    /// <summary>The call sites of the program by the block they call. Calls in blocks no OB reaches are left out: they
    /// give no environment, and following them upwards could take very long in a deep program.</summary>
    private async Task<Dictionary<string, List<(BlockInfo Caller, CallerInfo Info, DebugInfoCalls.SiteInUnit Site)>>> SitesOfCalleeAsync(CancellationToken ct)
    {
        if (_sitesOfCallee is not null) return _sitesOfCallee;
        var code = _blocks.Where(b => b.Type is "OB" or "FB" or "FC").ToList();
        var infos = new Dictionary<BlockInfo, CallerInfo>();
        foreach (var b in code)
        {
            string k = $"{b.Type}{b.Number}";
            if (!_cache.TryGetValue(k, out var info))
            {
                try { info = await _load(b, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    info = new CallerInfo(new WatchBlockRef(WatchBlockRef.TypeCode(b.Type), b.Number, 0), Array.Empty<DebugInfoCalls.SiteInUnit>(),
                                          new Dictionary<int, int>());
                }
                _cache[k] = info;
            }
            infos[b] = info;
        }

        var callees = code.Where(b => CalleeKey(b) is not null).ToLookup(b => CalleeKey(b)!);
        var reached = code.Where(b => b.Type == "OB").ToHashSet();
        var open = new Queue<BlockInfo>(reached);
        while (open.TryDequeue(out var b))
            foreach (var s in infos[b].Sites)
                if (CalleeKey(s.Site) is { } key)
                    foreach (var callee in callees[key])
                        if (reached.Add(callee)) open.Enqueue(callee);

        var all = new Dictionary<string, List<(BlockInfo Caller, CallerInfo Info, DebugInfoCalls.SiteInUnit Site)>>();
        foreach (var b in code.Where(reached.Contains))
            foreach (var s in infos[b].Sites)
                if (CalleeKey(s.Site) is { } key)
                {
                    if (!all.TryGetValue(key, out var list)) all[key] = list = new();
                    list.Add((b, infos[b], s));
                }
        return _sitesOfCallee = all;
    }

    /// <summary>
    /// A call path in the <c>--path</c> syntax ("FB8@32,OB1@0x292": direct caller first, return code point decimal or
    /// hex) as frames, the callers' timestamps read from the CPU. Null when <paramref name="spec"/> is not in that syntax.
    /// </summary>
    public static async Task<List<CallFrame>?> ParsePathAsync(S7CommPlusClient client, IReadOnlyList<BlockInfo> blocks, string spec,
                                                              CancellationToken ct = default)
    {
        var parts = spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        var parsed = new List<(BlockInfo Block, uint Cp)>();
        foreach (var f in parts)
        {
            var m = PathFrame.Match(f);
            if (!m.Success) return null;
            string type = m.Groups[1].Value.ToUpperInvariant();
            int nr = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var b = blocks.FirstOrDefault(x => x.Type == type && x.Number == nr) ?? throw new ArgumentException($"{type}{nr} not found in the CPU");
            string v = m.Groups[3].Value;
            uint cp = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt32(v[2..], 16) : uint.Parse(v, CultureInfo.InvariantCulture);
            parsed.Add((b, cp));
        }
        if (parsed[^1].Block.Type != "OB") throw new ArgumentException("a call path ends with the OB (direct caller first)");
        var frames = new List<CallFrame>();
        foreach (var (b, cp) in parsed)
            frames.Add(new CallFrame(new WatchBlockRef(WatchBlockRef.TypeCode(b.Type), b.Number,
                await BlockSource.ReadTimestampAsync(client, b, ct).ConfigureAwait(false)), cp));
        return frames;
    }

    /// <summary>The condition of a watch job for one call path of <paramref name="target"/>. The other call paths are read
    /// from the CPU only when the path is too long to be sent whole.</summary>
    public static async Task<byte[]> ConditionAsync(S7CommPlusClient client, BlobDecompressor decomp, IReadOnlyList<BlockInfo> blocks,
                                                    BlockInfo target, IReadOnlyList<CallFrame> frames, CancellationToken ct = default)
    {
        var whole = CallCondition.CallPath(frames);
        if (whole.Length <= CallCondition.MaxLength && frames.Count <= CallCondition.MaxCallers) return whole;
        var env = FromCpu(client, decomp, blocks);
        var all = await env.ListAsync(target, ct).ConfigureAwait(false);
        static string Key(IEnumerable<CallFrame> path) => string.Join(",", path.Select(f => $"{f.Caller.BlockType}.{f.Caller.Number}@{f.ReturnCodePoint}"));
        if (!env.Truncated && !all.Any(e => Key(e.Frames) == Key(frames)))
            throw new ArgumentException($"{target.Type}{target.Number} is not called along this path");
        return (env.Truncated ? null : CallCondition.ShortCallPath(frames, all.Select(e => e.Frames)))
            ?? throw new NotSupportedException($"The call path has {frames.Count} callers. The CPU tests the nearest {CallCondition.MaxCallers} only, which does not tell it from the other call paths of the block.");
    }

    private static readonly Regex PathFrame = new(@"^(OB|FC|FB)(\d+)@(0x[0-9A-Fa-f]+|\d+)$", RegexOptions.IgnoreCase);

    /// <summary>True when <paramref name="spec"/> looks like a call path ("FB8@32,OB1@658").</summary>
    public static bool IsPathSpec(string spec) =>
        spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } p && p.All(f => PathFrame.IsMatch(f));
}
