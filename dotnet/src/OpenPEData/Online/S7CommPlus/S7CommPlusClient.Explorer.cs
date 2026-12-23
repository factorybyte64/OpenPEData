using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>Result of a GetMultiVariables (link id form) read with per-item detail.</summary>
internal sealed class AttributeReadResult
{
    /// <summary>Overall return value of the response.</summary>
    public ulong ReturnValue;
    /// <summary>Attribute id → decoded value.</summary>
    public readonly Dictionary<uint, PValue> Values = new();
    /// <summary>Attribute id → raw value bytes (flags + datatype + value), as on the wire.</summary>
    public readonly Dictionary<uint, byte[]> Raw = new();
    /// <summary>Attribute id → error code the CPU returned for that item.</summary>
    public readonly Dictionary<uint, ulong> Errors = new();
    /// <summary>Set when a value could not be decoded; items after it are lost (caller re-reads them singly).</summary>
    public string? DecodeError;
    /// <summary>Attribute id whose value could not be decoded (see <see cref="DecodeError"/>).</summary>
    public uint? DecodeErrorAttribute;
    /// <summary>The whole response PDU.</summary>
    public byte[] Response = Array.Empty<byte>();
}

/// <summary>
/// Read-only object model exploration helpers: Explore and attribute
/// reads that keep the raw response, per-item errors and survive values that cannot be decoded yet.
/// </summary>
internal sealed partial class S7CommPlusClient
{
    /// <summary>
    /// Explore with the raw response kept. Objects that fail to decode are cut off; the raw bytes are
    /// returned so nothing is lost.
    /// </summary>
    public async Task<(ulong returnValue, List<PObject> objects, byte[] raw, string? decodeError)> ExploreRawAsync(
        uint exploreId, uint exploreRequestId, IReadOnlyList<uint> attributes, bool recursive, CancellationToken ct = default)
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
        if (unchecked((long)rv) < 0) return (rv, objects, resp, null);
        string? err = null;
        try
        {
            r.ReadUInt32();
            r.ReadVlqU32();
            while (r.Remaining > 0 && r.PeekByte() == 0xA1)
                objects.Add(PObject.Decode(r));
        }
        catch (Exception ex) { err = $"{ex.GetType().Name}: {ex.Message} at offset {r.Pos}"; }
        return (rv, objects, resp, err);
    }

    /// <summary>
    /// GetMultiVariables with a link id (several attributes of one object), keeping raw values and
    /// per-item error codes. Decoding stops at the first value that cannot be decoded.
    /// </summary>
    public async Task<AttributeReadResult> ReadAttributesDetailedAsync(uint objectId, IReadOnlyList<uint> attributes, CancellationToken ct = default)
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
        var res = new AttributeReadResult { Response = resp };
        var r = new S7Reader(resp);
        r.ReadByte(); r.ReadUInt16();
        ushort func = r.ReadUInt16();
        r.ReadUInt16(); r.ReadUInt16(); r.ReadByte();
        if (func != S7Func.GetMultiVariables)
            throw new System.IO.IOException($"Unexpected GetMultiVariables response func=0x{func:X4}");
        res.ReturnValue = r.ReadVlqU64();
        if (unchecked((long)res.ReturnValue) < 0) return res;
        uint AttrOf(uint item) => item >= 1 && item <= attributes.Count ? attributes[(int)item - 1] : 0xFFFFFFFF;
        uint itemnr = r.ReadVlqU32();
        while (itemnr > 0)
        {
            int start = r.Pos;
            try
            {
                var v = PValue.Deserialize(r);
                res.Values[AttrOf(itemnr)] = v;
                res.Raw[AttrOf(itemnr)] = r.Slice(start, r.Pos);
            }
            catch (Exception ex)
            {
                res.DecodeError = $"{ex.GetType().Name}: {ex.Message}";
                res.DecodeErrorAttribute = AttrOf(itemnr);
                res.Raw[AttrOf(itemnr)] = r.Slice(start, Math.Min(resp.Length, start + 64));
                return res;
            }
            itemnr = r.ReadVlqU32();
        }
        // error list: (VLQ item number, VLQ64 error) until item number 0
        try
        {
            itemnr = r.ReadVlqU32();
            while (itemnr > 0)
            {
                res.Errors[AttrOf(itemnr)] = r.ReadVlqU64();
                itemnr = r.ReadVlqU32();
            }
        }
        catch (Exception) { /* trailer variants: keep what was read */ }
        return res;
    }
}
