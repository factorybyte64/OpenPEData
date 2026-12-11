using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.Protocol;

namespace OpenPEData.Online.Monitoring;

/// <summary>
/// Turns an instance path such as <c>FB_Top_DB.o2.ia</c> (global instance DB, then multi-instance members)
/// into the call path of a call condition, using only what the CPU provides: the callers' networks
/// (BodyDescription/IntRefData) and their probed code points. Like TIA, an array of instances (<c>ia</c>)
/// selects all elements, because they share one call site.
/// </summary>
internal sealed class InstancePathResolver(S7CommPlusClient client, BlobDecompressor decomp, IReadOnlyList<BlockInfo> blocks,
    string? cacheDir, IProgress<string>? log = null)
{
    private readonly Dictionary<string, BlockMonitor> _monitors = new();
    private readonly Dictionary<string, BlockSource> _sources = new();

    public async Task<List<CallFrame>> ResolveAsync(BlockInfo target, string path, CancellationToken ct = default)
    {
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new ArgumentException("empty instance path");
        var db = blocks.FirstOrDefault(b => b.Type == "DB" && (b.Name == parts[0].Trim('"') || $"DB{b.Number}" == parts[0].ToUpperInvariant()))
                 ?? throw new ArgumentException($"instance DB '{parts[0]}' not found");

        // upwards: who calls the instance DB, then who calls that FC … up to the OB
        var up = new List<CallFrame>();
        var (caller, site) = await FindUniqueCallerAsync(cs => cs.GlobalInstance && cs.Instance == db.Name, db.Name, ct);
        string fbType = site.CalleeName;
        while (true)
        {
            var mon = await MonitorAsync(caller, ct);
            up.Add(new CallFrame(mon.Source.WatchRef, site.ReturnCodePoint));
            if (caller.Type == "OB") break;
            if (caller.Type != "FC")
                throw new NotSupportedException($"{db.Name} is called inside {caller.Type}{caller.Number}; start the path at that FB's instance");
            var fc = caller;
            (caller, site) = await FindUniqueCallerAsync(cs => cs.FcNumber == fc.Number, $"FC{fc.Number}", ct);
        }

        // downwards: the multi-instance members
        var down = new List<CallFrame>();
        foreach (var member in parts.Skip(1))
        {
            string m = member.Split('[')[0];
            var fb = blocks.FirstOrDefault(b => b.Type == "FB" && b.Name == fbType) ?? throw new ArgumentException($"FB {fbType} not found");
            var mon = await MonitorAsync(fb, ct);
            var hits = mon.CallSites().Where(cs => !cs.GlobalInstance && cs.Instance == m).ToList();
            if (hits.Count != 1)
                throw new ArgumentException($"{fb.Name}: {(hits.Count == 0 ? "no call" : $"{hits.Count} calls")} of #{m}");
            down.Add(new CallFrame(mon.Source.WatchRef, hits[0].ReturnCodePoint));
            fbType = hits[0].CalleeName;
        }
        if (fbType != target.Name)
            throw new ArgumentException($"{path} is an instance of {fbType}, not of {target.Name}");
        down.Reverse();
        return down.Concat(up).ToList();
    }

    private async Task<(BlockInfo Caller, CallSite Site)> FindUniqueCallerAsync(Func<CallSite, bool> match, string what, CancellationToken ct)
    {
        var found = new List<(BlockInfo, CallSite)>();
        foreach (var b in blocks.Where(b => b.Type is "OB" or "FB" or "FC"))
        {
            var src = await SourceAsync(b, ct);
            if (src.IntRefData is null || !src.IntRefData.ToString().Contains(what.StartsWith("FC") ? "FCBlock" : what)) continue;
            var mon = await MonitorAsync(b, ct);
            found.AddRange(mon.CallSites().Where(match).Select(cs => (b, cs)));
        }
        if (found.Count != 1)
            throw new ArgumentException($"{what}: {(found.Count == 0 ? "no call site found" : $"{found.Count} call sites, the path is ambiguous")}");
        return found[0];
    }

    private async Task<BlockSource> SourceAsync(BlockInfo b, CancellationToken ct)
    {
        string k = $"{b.Type}{b.Number}";
        if (!_sources.TryGetValue(k, out var s)) _sources[k] = s = await BlockSource.LoadAsync(client, b, decomp, ct).ConfigureAwait(false);
        return s;
    }

    private async Task<BlockMonitor> MonitorAsync(BlockInfo b, CancellationToken ct)
    {
        string k = $"{b.Type}{b.Number}";
        if (!_monitors.TryGetValue(k, out var m))
        {
            log?.Report($"  reading caller {b.Type}{b.Number} {b.Name}");
            _monitors[k] = m = await BlockMonitor.PrepareAsync(client, await SourceAsync(b, ct), cacheDir, null, ct).ConfigureAwait(false);
        }
        return m;
    }
}
