using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using OpenPEData.Online.S7CommPlus.Diagnostics;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>
/// Generic object access used by the online diagnostics (as TIA Portal's "Online &amp; diagnostics"
/// does it): read several attributes of one object, read an attribute with a member path, and follow
/// object links.
/// </summary>
internal sealed partial class S7CommPlusClient
{
    private const ushort FuncGetLink = 0x0524;

    /// <summary>
    /// GetMultiVariables with a link id: reads the given attributes of one object in a single request
    /// (the request carries the object id instead of item addresses). Returns attribute id → value;
    /// attributes the CPU rejects are missing from the result.
    /// </summary>
    public async Task<Dictionary<uint, PValue>> ReadAttributesAsync(uint objectId, IReadOnlyList<uint> attributes, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.GetMultiVariables, NextSequence(), SessionId, 0x34);
        w.WriteUInt32(objectId);
        w.WriteVlqU32((uint)attributes.Count);
        w.WriteVlqU32((uint)attributes.Count);
        foreach (uint a in attributes) w.WriteVlqU32(a);
        S7Messages.WriteObjectQualifier(w);
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        var byItem = MultiVariablesResponse.Parse(resp).Values;
        var result = new Dictionary<uint, PValue>();
        foreach (var kv in byItem)
            if (kv.Key >= 1 && kv.Key <= attributes.Count) result[attributes[(int)kv.Key - 1]] = kv.Value;
        return result;
    }

    /// <summary>
    /// GetVarSubStreamed with an address path: attribute id followed by struct member ids
    /// (e.g. 2371, 63553 reads one member of a PROFINET interface struct).
    /// </summary>
    public async Task<(ulong returnValue, PValue value)> GetVarSubStreamedPathAsync(uint objectId, IReadOnlyList<uint> path, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.GetVarSubStreamed, NextSequence(), SessionId, 0x34);
        w.WriteUInt32(objectId);
        w.WriteByte(0x20);                      // address array
        w.WriteByte((byte)S7Datatype.UDInt);
        w.WriteVlqU32((uint)path.Count);
        foreach (uint id in path) w.WriteVlqU32(id);
        S7Messages.WriteObjectQualifier(w);
        w.WriteUInt16(0x0001);
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);
        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ParseGetVarSubStreamedResponse(resp);
    }

    /// <summary>
    /// Explore with an explore request id (a relation/class filter, e.g. 2667 = alarm objects below the
    /// AlarmSubsystem RID 8). Same response handling as <see cref="ExploreAsync"/>.
    /// </summary>
    public async Task<(ulong returnValue, List<PObject> objects)> ExploreFilteredAsync(
        uint exploreId, uint exploreRequestId, IReadOnlyList<uint> attributes, bool recursive = true, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.Explore, NextSequence(), SessionId, 0x34);
        w.WriteUInt32(exploreId);
        w.WriteVlqU32(exploreRequestId);
        w.WriteByte(recursive ? (byte)1 : (byte)0);
        w.WriteByte(1);
        w.WriteByte(0);
        w.WriteByte(0);
        w.WriteVlqU32((uint)attributes.Count);
        foreach (uint a in attributes) w.WriteVlqU32(a);
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);
        w.WriteByte(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        var r = new S7Reader(resp);
        r.ReadByte(); r.ReadUInt16();
        ushort func = r.ReadUInt16();
        r.ReadUInt16(); r.ReadUInt16(); r.ReadByte();
        if (func != S7Func.Explore) throw new System.IO.IOException($"Explore: unexpected func 0x{func:X4}");
        ulong rv = r.ReadVlqU64();
        var objects = new List<PObject>();
        if (unchecked((long)rv) < 0) return (rv, objects);
        r.ReadUInt32();
        r.ReadVlqU32();
        while (r.Remaining > 0 && r.PeekByte() == 0xA1)
            objects.Add(PObject.Decode(r));
        return (rv, objects);
    }

    /// <summary>
    /// GetLink (function 0x0524): the object ids linked from <paramref name="objectId"/> via the
    /// relation attribute <paramref name="relation"/> (e.g. CPU 0x31 / 2270 = the hardware objects
    /// TIA queries for diagnostic state).
    /// </summary>
    public async Task<List<uint>> GetLinkAsync(uint objectId, uint relation, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, FuncGetLink, NextSequence(), SessionId, 0x34);
        w.WriteUInt32(objectId);
        w.WriteVlqU32(relation);
        w.WriteByte(0);
        w.WriteByte(0);
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);
        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        var r = new S7Reader(resp);
        r.ReadByte(); r.ReadUInt16();
        ushort func = r.ReadUInt16();
        r.ReadUInt16(); r.ReadUInt16(); r.ReadByte();
        ulong rv = r.ReadVlqU64();
        if (func != FuncGetLink) throw new System.IO.IOException($"GetLink: unexpected func 0x{func:X4}");
        var ids = new List<uint>();
        if (unchecked((long)rv) < 0) return ids;
        uint n = r.ReadVlqU32();
        for (int i = 0; i < n && r.Remaining >= 4; i++) ids.Add(r.ReadUInt32());
        return ids;
    }

    // ---- high-level diagnostics ------------------------------------------------------------------

    /// <summary>Diagnostic buffer (ASLog RID 9, attribute 2447), newest entry first.</summary>
    public async Task<(List<DiagBufferEntry> entries, int count, int changeCounter)> ReadDiagnosticBufferAsync(CancellationToken ct = default)
    {
        var a = await ReadAttributesAsync(DiagIds.DiagBufferRid,
            new[] { DiagIds.DiagBuffer, DiagIds.DiagBufferCount, DiagIds.DiagBufferChangeCounter }, ct).ConfigureAwait(false);
        var entries = a.TryGetValue(DiagIds.DiagBuffer, out var b) && b.Items is { } items
            ? DiagBufferEntry.DecodeAll(items) : new List<DiagBufferEntry>();
        int Int(uint id) => a.TryGetValue(id, out var v) && v.Scalar is not null ? Convert.ToInt32(v.Scalar) : -1;
        return (entries, Int(DiagIds.DiagBufferCount), Int(DiagIds.DiagBufferChangeCounter));
    }

    /// <summary>Hardware tree (Explore of RID 2) with the state attributes of every object.</summary>
    public async Task<HwNode> ReadHardwareTreeAsync(bool withIdent = true, CancellationToken ct = default)
    {
        var (rv, objs) = await ExploreFilteredAsync(DiagIds.HwConfigurationRid, 0,
            new[] { DiagIds.Name, DiagIds.StateInfo, DiagIds.DisplayState, DiagIds.SubordinateState, DiagIds.HwIdentifier }, true, ct).ConfigureAwait(false);
        if (unchecked((long)rv) < 0 || objs.Count == 0)
            throw new System.IO.IOException($"Explore of the hardware configuration failed (returnValue=0x{rv:X})");
        var root = HwNode.FromObject(objs[0], null);
        if (withIdent)
            foreach (var n in root.Descendants().Where(n => n.State is not null))
            {
                var (irv, iv) = await GetVarSubStreamedAsync(n.RelId, (ushort)DiagIds.Identification, ct).ConfigureAwait(false);
                if (unchecked((long)irv) >= 0) n.Ident = ModuleIdent.Parse(iv.Scalar as byte[]);
            }
        return root;
    }

    /// <summary>Pending alarms of the alarm subsystem (incl. system diagnostic alarms with CPU-side texts).</summary>
    public async Task<List<ActiveAlarm>> ReadActiveAlarmsAsync(CancellationToken ct = default)
    {
        var (rv, objs) = await ExploreFilteredAsync(DiagIds.AlarmSubsystemRid, DiagIds.AlarmExploreRequest, Array.Empty<uint>(), true, ct).ConfigureAwait(false);
        if (unchecked((long)rv) < 0) throw new System.IO.IOException($"Explore of the alarm subsystem failed (returnValue=0x{rv:X})");
        var list = new List<ActiveAlarm>();
        void Walk(PObject o)
        {
            if (o.ClassId == 2681) list.Add(ActiveAlarm.FromObject(o));
            foreach (var c in o.Children) Walk(c);
        }
        foreach (var o in objs) Walk(o);
        return list;
    }

    /// <summary>CPU LEDs (RID 0x32 attribute 3701) and memory usage.</summary>
    public async Task<CpuDiagInfo> ReadCpuDiagInfoAsync(CancellationToken ct = default)
    {
        var m = await ReadAttributesAsync(DiagIds.CpuModuleRid, new[] { DiagIds.Leds, DiagIds.ModeSelector,
            DiagIds.RetainTotal, DiagIds.RetainUsed, DiagIds.CodeWorkTotal, DiagIds.CodeWorkUsed, DiagIds.DataWorkTotal, DiagIds.DataWorkUsed }, ct).ConfigureAwait(false);
        var l = await ReadAttributesAsync(DiagIds.CardReaderRid, new[] { DiagIds.LoadMemTotal, DiagIds.LoadMemUsed }, ct).ConfigureAwait(false);
        long Get(Dictionary<uint, PValue> d, uint id) => d.TryGetValue(id, out var v) && v.Scalar is not null ? Convert.ToInt64(v.Scalar) : -1;
        var leds = new Dictionary<uint, int>();
        if (m.TryGetValue(DiagIds.Leds, out var lv) && lv.Members is { } lm)
            foreach (var kv in lm) if (kv.Value.Scalar is not null) leds[kv.Key] = Convert.ToInt32(kv.Value.Scalar);
        return new CpuDiagInfo(leds, (int)Get(m, DiagIds.ModeSelector),
            new MemoryArea("Load memory", Get(l, DiagIds.LoadMemTotal), Get(l, DiagIds.LoadMemUsed)),
            new MemoryArea("Code work memory", Get(m, DiagIds.CodeWorkTotal), Get(m, DiagIds.CodeWorkUsed)),
            new MemoryArea("Data work memory", Get(m, DiagIds.DataWorkTotal), Get(m, DiagIds.DataWorkUsed)),
            new MemoryArea("Retain memory", Get(m, DiagIds.RetainTotal), Get(m, DiagIds.RetainUsed)));
    }

    /// <summary>PROFINET interface and port state (record 0xF841 PDRealData of the interface object).</summary>
    public async Task<PnInterfaceInfo?> ReadPnInterfaceAsync(uint interfaceRid = DiagIds.PnInterfaceRid, CancellationToken ct = default)
    {
        var (rv, v) = await GetVarSubStreamedPathAsync(interfaceRid, new[] { DiagIds.PnRecord, 0xF841u }, ct).ConfigureAwait(false);
        return unchecked((long)rv) >= 0 && v.Scalar is byte[] { Length: > 0 } rec ? PnInterfaceInfo.Parse(rec) : null;
    }

    /// <summary>Read a CPU text library (0x8A37llll text lists / 0x8A36llll alarm texts), see <see cref="CpuTextLibrary"/>.</summary>
    public async Task<CpuTextLibrary?> ReadTextLibraryAsync(uint rid, CancellationToken ct = default)
    {
        var a = await ReadAttributesAsync(rid, new uint[] { 608, 609 }, ct).ConfigureAwait(false);
        if (!a.TryGetValue(608, out var dir) || dir.Items is not { Count: >= 2 } di || di[0] is not byte[] d || di[1] is not byte[] ix
            || !a.TryGetValue(609, out var pv) || pv.Scalar is not byte[] pool)
            return null;
        return CpuTextLibrary.Parse((int)(rid & 0xFFFF), d, ix, pool);
    }
}
