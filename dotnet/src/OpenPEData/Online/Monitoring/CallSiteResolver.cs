using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OpenPEData.Online.Protocol;

namespace OpenPEData.Online.Monitoring;

/// <summary>
/// FC parameters live in registers inside the FC, so they cannot be addressed in a watch job. Their
/// values come from the actual parameters at the call site. If every call of the FC passes the same
/// global operand (I/Q/M/DB) or constant to an input / in-out parameter, that operand is monitored
/// instead (its live value at the FC's code points is the parameter value).
/// </summary>
internal static class CallSiteResolver
{
    public sealed record Resolution(string Parameter, string ActualName, BlockOperand Actual, int CallSites);

    /// <summary>Find the call sites of <paramref name="fc"/> in all OB/FB/FC (LAD/FBD callers) and resolve its parameters.</summary>
    public static async Task<List<Resolution>> ResolveAsync(S7CommPlusClient client, BlobDecompressor decomp,
        IEnumerable<BlockInfo> blocks, BlockSource fc, IProgress<string>? log = null, CancellationToken ct = default)
    {
        var inputs = InputParameters(fc);
        var actuals = new Dictionary<string, List<BlockOperand>>(StringComparer.Ordinal);
        int sites = 0;
        foreach (var b in blocks.Where(b => b.Type is "OB" or "FB" or "FC" && !(b.Type == fc.Info.Type && b.Number == fc.Info.Number)))
        {
            BlockSource caller;
            try { caller = await BlockSource.LoadAsync(client, b, decomp, ct).ConfigureAwait(false); }
            catch (Exception ex) { log?.Report($"  {b.Type}{b.Number}: {ex.Message}"); continue; }
            var calleeRefs = CalleeRefIds(caller.IntRefData, fc.Info);
            if (calleeRefs.Count == 0) continue;
            foreach (var net in caller.Networks)
            {
                var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
                if (flg is null) continue;
                var ns = flg.Name.Namespace;
                var parts = flg.Element(ns + "Parts")?.Elements().ToList() ?? new();
                var byUid = parts.Where(p => p.Attribute("UId") is not null).ToDictionary(p => (string)p.Attribute("UId")!);
                foreach (var cref in parts.Where(p => p.Name.LocalName == "CRef"))
                {
                    string? cb = (string?)cref.Element(ns + "CodeBlock")?.Attribute("RefId");
                    if (cb is null || !calleeRefs.Contains(cb)) continue;
                    sites++;
                    string uid = (string)cref.Attribute("UId")!;
                    foreach (var w in flg.Element(ns + "Wires")?.Elements(ns + "Wire") ?? Enumerable.Empty<XElement>())
                    {
                        var pin = w.Elements().FirstOrDefault(c => c.Name.LocalName == "PCon" && (string?)c.Attribute("UId") == uid);
                        if (pin is null) continue;
                        string pname = (string?)pin.Attribute("PinName") ?? "";
                        if (!inputs.Contains(pname)) continue;
                        var ocon = w.Elements().FirstOrDefault(c => c.Name.LocalName is "OCon" or "IdentCon");
                        if (ocon is null || !byUid.TryGetValue((string?)ocon.Attribute("UId") ?? "", out var oref)) continue;
                        if ((string?)oref.Attribute("RefId") is not { } r || !caller.Operands.TryGetValue(r, out var op)) continue;
                        if (!actuals.TryGetValue(pname, out var list)) actuals[pname] = list = new();
                        list.Add(op);
                    }
                }
            }
        }
        var res = new List<Resolution>();
        foreach (var (p, list) in actuals)
        {
            if (list.Count != sites) continue;   // not wired at every call site
            var first = list[0];
            bool same = list.All(o => o.Constant is not null ? o.Constant == first.Constant
                : o.Address is not null && first.Address is not null && o.Address.Bytes.SequenceEqual(first.Address.Bytes));
            bool global = first.Constant is not null || first.Address is { } a && a.Bytes[0] is not (0xF8 or 0xF9);
            if (same && global) res.Add(new Resolution(p, first.Constant ?? first.Name, first, sites));
        }
        return res;
    }

    /// <summary>Replace the FC's parameter operands by the resolved actual operands.</summary>
    public static void Apply(BlockSource fc, IEnumerable<Resolution> resolutions)
    {
        foreach (var r in resolutions)
            foreach (var (id, op) in fc.Operands.ToList())
                if (op.Name == "#" + r.Parameter && op.Address is null)
                    fc.Operands[id] = op with
                    {
                        Name = $"{op.Name} (= {r.ActualName})",
                        Address = r.Actual.Address,
                        Size = r.Actual.Address is null ? op.Size : r.Actual.Size,
                        Constant = r.Actual.Constant,
                    };
    }

    private static HashSet<string> InputParameters(BlockSource fc) =>
        new(fc.Sections.Where(kv => kv.Value is "Input" or "InOut").Select(kv => kv.Key), StringComparer.Ordinal);

    private static HashSet<string> CalleeRefIds(XElement? intRef, BlockInfo callee)
    {
        var set = new HashSet<string>();
        if (intRef is null) return set;
        foreach (var id in intRef.Elements().Where(e => e.Name.LocalName == "Ident"))
        {
            var acc = id.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();
            if (acc is null) continue;
            if (acc.Name.LocalName is "FCBlock" or "FBBlock" &&
                (string?)acc.Attribute("BlockType") == callee.Type && (string?)acc.Attribute("BlockNumber") == callee.Number.ToString())
                if ((string?)id.Attribute("RefId") is { } r) set.Add(r);
        }
        return set;
    }
}
