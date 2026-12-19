using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>
/// Call sites of a block from what the CPU serves, without probing and without a code point model: the compiler debug
/// information (attribute 2589) lists every call's return code point as <c>CallPathTrigger/Call(cuId, elementId,
/// sac)</c>, and the block's IntRefData names what that element calls: <c>XRefItem(UId = elementId, NetId = cuId)</c>
/// under an FBBlock / FCBlock ident (Usage Call; in SCL a multi-instance carries its member name, <c>Name="#inner"</c>),
/// a global instance under the AufDBBlock ident (Usage InstanceDB), a LAD multi-instance under MultiInstanceAccess (Usage
/// Multiinstance). In LAD the trigger names the Instance element, the FBBlock call sits on the CodeBlock element (another
/// UId); AufDBBlock and MultiInstanceAccess carry the FB type themselves.
/// </summary>
internal static class DebugInfoCalls
{
    static string A(XElement e, string n) => (string?)e.Attributes().FirstOrDefault(a => a.Name.LocalName == n) ?? "";

    /// <summary>A call site with the compile unit (network RefID = cuId) it sits in.</summary>
    public sealed record SiteInUnit(CallSite Site, int Unit);

    /// <summary>The call sites, one per CallPathTrigger entry that IntRefData resolves; the others are left out.</summary>
    public static List<CallSite> Read(string debugInfoXml, XElement? intRefData) =>
        ReadInUnits(debugInfoXml, intRefData).Select(s => s.Site).ToList();

    /// <summary>Like <see cref="Read"/>, each site with its compile unit (for the network number).</summary>
    public static List<SiteInUnit> ReadInUnits(string debugInfoXml, XElement? intRefData)
    {
        var res = new List<SiteInUnit>();
        if (intRefData is null) return res;
        var root = XElement.Parse(debugInfoXml.Trim().TrimEnd('\0'));
        // (NetId, UId) -> the idents that reference it
        var refs = new Dictionary<(string, string), List<(XElement Ident, XElement Item)>>();
        foreach (var id in intRefData.Elements().Where(e => e.Name.LocalName == "Ident"))
            foreach (var x in id.Descendants().Where(e => e.Name.LocalName == "XRefItem"))
            {
                var k = (A(x, "NetId"), A(x, "UId"));
                if (!refs.TryGetValue(k, out var l)) refs[k] = l = new();
                l.Add((id, x));
            }
        foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Call" && e.Parent?.Name.LocalName == "CallPathTrigger"))
        {
            if (!uint.TryParse(A(c, "sac"), out uint sac) || !refs.TryGetValue((A(c, "cuId"), A(c, "elementId")), out var hits)) continue;
            int unit = int.TryParse(A(c, "cuId"), out int cu) ? cu : 0;
            void Add(CallSite s) => res.Add(new SiteInUnit(s, unit));
            XElement? Acc(XElement ident) => ident.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();
            string Kind((XElement Ident, XElement Item) h) => Acc(h.Ident)?.Name.LocalName ?? "";
            // global instance: AufDBBlock (Usage InstanceDB); LAD multi-instance: MultiInstanceAccess (Usage Multiinstance);
            // both name the FB type. LAD puts these on the Instance element (the trigger's elementId) and the FBBlock call
            // on the CodeBlock element (another UId); SCL puts all of them on the Sub element.
            var db = hits.FirstOrDefault(h => A(h.Item, "Usage") == "InstanceDB" && Kind(h) == "AufDBBlock");
            var multi = hits.FirstOrDefault(h => A(h.Item, "Usage") == "Multiinstance" && Kind(h) == "MultiInstanceAccess");
            var call = hits.FirstOrDefault(h => A(h.Item, "Usage") == "Call" && Kind(h) is "FBBlock" or "FCBlock");
            if (call.Ident is not null && Kind(call) == "FCBlock")
            {
                var fcAcc = Acc(call.Ident)!;
                Add(new CallSite(null, false, A(fcAcc, "TypeName") is { Length: > 0 } fn ? fn : System.Xml.XmlConvert.DecodeName(A(call.Ident, "Name")),
                                     int.TryParse(A(fcAcc, "BlockNumber"), out int fc) ? fc : 0, sac));
                continue;
            }
            string? TypeOf((XElement Ident, XElement Item) h) => h.Ident is not null && A(Acc(h.Ident)!, "TypeName") is { Length: > 0 } t ? t : null;
            if (db.Ident is not null && (TypeOf(db) ?? TypeOf(call)) is { } dbType)
                Add(new CallSite(System.Xml.XmlConvert.DecodeName(A(db.Ident, "Name")), true, dbType, 0, sac));
            else if (multi.Ident is not null && TypeOf(multi) is { } mType)
                Add(new CallSite(System.Xml.XmlConvert.DecodeName(A(multi.Ident, "Name")).TrimStart('#').Split('[')[0], false, mType, 0, sac));
            else if (call.Ident is not null && TypeOf(call) is { } cType && A(call.Item, "Name") is { Length: > 1 } m && m.StartsWith('#'))
                Add(new CallSite(m[1..].Split('[')[0], false, cType, 0, sac));
        }
        return res;
    }

    /// <summary>The DebugInfo XML of a block as the CPU serves it (attribute 2589); null when it has none.</summary>
    public static async Task<string?> ReadDebugInfoAsync(S7CommPlusClient client, BlockInfo block, BlobDecompressor decomp,
                                                         CancellationToken ct = default)
    {
        var (_, objs) = await client.ExploreAsync(block.RelationId, new uint[] { 2589 }, false, ct).ConfigureAwait(false);
        if (objs.Count == 0 || !objs[0].Attributes.TryGetValue(2589, out var v) || v.Scalar is not byte[] data ||
            data.Length < 8 || BlobDecompressor.DictId(data) is null) return null;
        try
        {
            string xml = Encoding.UTF8.GetString(decomp.Decompress(data));
            return xml.Contains("<DebugInfo", StringComparison.Ordinal) ? xml : null;
        }
        catch { return null; }
    }
}

/// <summary>
/// An instance path such as <c>Outer_DB.inner</c> (global instance DB, then multi-instance members) as a call
/// path, built only from the callers' debug information and IntRefData (<see cref="DebugInfoCalls"/>): no probing, so
/// usable on every firmware. Same walk as <see cref="InstancePathResolver"/>: up from the global instance DB through
/// FC callers to the OB, then down through the multi-instance members. Ambiguous paths (an FC called twice) are refused.
/// </summary>
internal sealed class DebugInfoPathResolver(S7CommPlusClient client, BlobDecompressor decomp, IReadOnlyList<BlockInfo> blocks,
    IProgress<string>? log = null)
{
    private readonly Dictionary<string, (BlockSource Src, List<CallSite> Sites)> _cache = new();

    public async Task<List<CallFrame>> ResolveAsync(BlockInfo target, string path, CancellationToken ct = default)
    {
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new ArgumentException("empty instance path");
        var db = blocks.FirstOrDefault(b => b.Type == "DB" && (b.Name == parts[0].Trim('"') || $"DB{b.Number}" == parts[0].ToUpperInvariant()))
                 ?? throw new ArgumentException($"instance DB '{parts[0]}' not found");

        var up = new List<CallFrame>();
        var (caller, site) = await FindUniqueCallerAsync(cs => cs.GlobalInstance && cs.Instance == db.Name, db.Name, ct);
        string fbType = site.CalleeName;
        while (true)
        {
            up.Add(new CallFrame((await SitesAsync(caller, ct)).Src.WatchRef, site.ReturnCodePoint));
            if (caller.Type == "OB") break;
            if (caller.Type != "FC")
                throw new NotSupportedException($"{db.Name} is called inside {caller.Type}{caller.Number}; start the path at that FB's instance");
            var fc = caller;
            (caller, site) = await FindUniqueCallerAsync(cs => cs.FcNumber == fc.Number, $"FC{fc.Number}", ct);
        }

        var down = new List<CallFrame>();
        foreach (var member in parts.Skip(1))
        {
            string m = member.Split('[')[0];
            var fb = blocks.FirstOrDefault(b => b.Type == "FB" && b.Name == fbType) ?? throw new ArgumentException($"FB {fbType} not found");
            var (src, sites) = await SitesAsync(fb, ct);
            var hits = sites.Where(cs => !cs.GlobalInstance && cs.Instance == m).ToList();
            if (hits.Count != 1)
                throw new ArgumentException($"{fb.Name}: {(hits.Count == 0 ? "no call" : $"{hits.Count} calls")} of #{m}");
            down.Add(new CallFrame(src.WatchRef, hits[0].ReturnCodePoint));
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
            found.AddRange((await SitesAsync(b, ct)).Sites.Where(match).Select(cs => (b, cs)));
        if (found.Count != 1)
            throw new ArgumentException($"{what}: {(found.Count == 0 ? "no call site found" : $"{found.Count} call sites, the path is ambiguous")}");
        return found[0];
    }

    private async Task<(BlockSource Src, List<CallSite> Sites)> SitesAsync(BlockInfo b, CancellationToken ct)
    {
        string k = $"{b.Type}{b.Number}";
        if (_cache.TryGetValue(k, out var c)) return c;
        log?.Report($"  reading {b.Type}{b.Number} {b.Name}");
        var src = await BlockSource.LoadAsync(client, b, decomp, ct).ConfigureAwait(false);
        var di = await DebugInfoCalls.ReadDebugInfoAsync(client, b, decomp, ct).ConfigureAwait(false);
        var sites = di is null ? new List<CallSite>() : DebugInfoCalls.Read(di, src.IntRefData);
        return _cache[k] = (src, sites);
    }
}
