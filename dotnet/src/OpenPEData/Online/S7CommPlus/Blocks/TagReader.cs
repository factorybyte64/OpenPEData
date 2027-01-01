using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>A PLC tag (inputs, outputs, bit memory, timers, counters) read from the CPU, with its absolute address and current value.</summary>
internal sealed record CpuTag(string Area, string Name, int Softdatatype, string Address, uint Lid, string? Value, long SortKey)
{
    /// <summary>Checksum of the symbol, for the item address.</summary>
    public uint SymbolCrc { get; init; }

    public string TypeName => Area switch { "T" => "Timer", "C" => "Counter", _ => DbReader.SoftdatatypeName(Softdatatype) };
}

/// <summary>
/// Reads the PLC tags (symbol table) of the I, Q, M, T and C areas from the CPU, without a project.
/// The type info of each area (TypeInfo RID 0x9001_0000 / 0x9002_0000 / 0x9003_0000, timers 0x9005_0000, counters 0x9006_0000, Explore) holds
/// the tag names (VarNameList), types and addresses (VarTypeList: OffsetInfo byte address, bit in
/// BitOffsetInfo bits 4-6); the values are read per LID from ControllerArea.ValueActual (3736) of the
/// area object (IArea 80, QArea 81, MArea 82, S7Counters 83, S7Timers 84).
/// </summary>
internal static class TagReader
{
    private const uint ControllerAreaValueActual = 3736;
    private static readonly (string area, uint rid, uint ti, string prefix)[] Areas =
    {
        ("I", 80, 0x90010000, "I"), ("Q", 81, 0x90020000, "Q"), ("M", 82, 0x90030000, "M"),
        ("T", 84, 0x90050000, "T"), ("C", 83, 0x90060000, "C"),
    };

    public static async Task<List<CpuTag>> ReadAsync(S7CommPlusClient client, bool withValues, CancellationToken ct = default)
    {
        var tags = new List<CpuTag>();
        foreach (var (area, rid, ti, prefix) in Areas)
        {
            var (_, objs) = await client.ExploreAsync(ti, Array.Empty<uint>(), false, ct).ConfigureAwait(false);
            var o = objs.FirstOrDefault();
            if (o?.VarTypes is null || o.VarNames is null) continue;
            var list = new List<(VarTypeElement e, string name)>();
            for (int i = 0; i < o.VarTypes.Count && i < o.VarNames.Count; i++) list.Add((o.VarTypes[i], o.VarNames[i]));

            var values = new Dictionary<uint, PValue>();
            if (withValues)
                foreach (var chunk in list.Chunk(50))
                {
                    var items = chunk.Select(t =>
                    {
                        var a = new ItemAddress(rid, ControllerAreaValueActual);
                        a.Lid.Add(t.e.Lid);
                        return a;
                    }).ToList();
                    var res = await client.GetMultiVariablesAsync(items, ct).ConfigureAwait(false);
                    for (int i = 0; i < chunk.Length; i++)
                        if (res.TryGetValue((uint)i + 1, out var pv)) values[chunk[i].e.Lid] = pv;
                }

            foreach (var (e, name) in list)
            {
                string addr = Address(prefix, e);
                string? val = values.TryGetValue(e.Lid, out var v) ? Format(v, e.Softdatatype) : null;
                tags.Add(new CpuTag(area, name, e.Softdatatype, addr, e.Lid, val, (long)e.Offset.OptAddress * 8 + (e.Softdatatype == 1 ? (e.BitOffsetInfo & 0x70) >> 4 : 0))
                {
                    SymbolCrc = SymbolChecksum.OfPath([e.SymbolCrc]),
                });
            }
        }
        return tags;
    }

    /// <summary>Item address of a PLC tag for reading, writing and subscriptions.</summary>
    public static ItemAddress ItemAddressOf(CpuTag t)
    {
        var a = new ItemAddress(Areas.First(x => x.area == t.Area).rid, ControllerAreaValueActual) { SymbolCrc = t.SymbolCrc };
        a.Lid.Add(t.Lid);
        return a;
    }

    /// <summary>Find a tag by symbol ("Motor1" or Motor1) or absolute address (%Q3.0), case-insensitive.</summary>
    public static CpuTag? Find(IEnumerable<CpuTag> tags, string nameOrAddress)
    {
        string n = nameOrAddress.Trim().Trim('"');
        return tags.FirstOrDefault(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase))
            ?? tags.FirstOrDefault(t => string.Equals(t.Address, n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Absolute address: %I0.1, %MW20, %QD4 … (byte address in the offset info, bit in BitOffsetInfo bits 4-6).</summary>
    public static string Address(string area, VarTypeElement e)
    {
        uint b = e.Offset.OptAddress;
        if (area is "T" or "C") return $"%{area}{b}";
        if (e.Softdatatype is 1) return $"%{area}{b}.{(e.BitOffsetInfo & 0x70) >> 4}";
        string size = DbReader.SizeOf(e.Softdatatype) switch { 1 => "B", 2 => "W", 4 => "D", 8 => "L", _ => "?" };
        return $"%{area}{size}{b}";
    }

    private static string Format(PValue v, int sd)
    {
        var ci = CultureInfo.InvariantCulture;
        return v.Scalar switch
        {
            bool x => x ? "TRUE" : "FALSE",
            float f => f.ToString("R", ci),
            double d => d.ToString("R", ci),
            byte b when sd is 2 => $"16#{b:X2}",
            ushort s5 when sd is 12 => $"S5T#{DbReader.S5TimeMs(s5)}MS",
            ushort w when sd is 4 => $"16#{w:X4}",
            uint dw when sd is 6 => $"16#{dw:X8}",
            int t when sd is 11 => $"T#{t}MS",
            IFormattable fm => fm.ToString(null, ci),
            null => "",
            var other => other.ToString() ?? "",
        };
    }
}
