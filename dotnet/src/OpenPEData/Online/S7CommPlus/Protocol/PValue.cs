using System;
using System.Collections.Generic;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>Datatype tags used on the wire (subset).</summary>
internal enum S7Datatype : byte
{
    Null = 0x00, Bool = 0x01, USInt = 0x02, UInt = 0x03, UDInt = 0x04, ULInt = 0x05,
    SInt = 0x06, Int = 0x07, DInt = 0x08, LInt = 0x09, Byte = 0x0A, Word = 0x0B,
    DWord = 0x0C, LWord = 0x0D, Real = 0x0E, LReal = 0x0F, Timestamp = 0x10,
    Timespan = 0x11, RID = 0x12, AID = 0x13, Blob = 0x14, WString = 0x15, Variant = 0x16, Struct = 0x17, S7String = 0x19,
}

/// <summary>A decoded S7CommPlus typed value (scalar, array or struct).</summary>
internal sealed class PValue
{
    public S7Datatype Datatype { get; init; }
    public byte Flags { get; init; }
    public object? Scalar { get; init; }                 // scalar value (int/uint/long/float/string/byte[]…)
    public List<object?>? Items { get; init; }           // array elements
    public List<uint>? SparseKeys { get; init; }         // keys of a sparse array (parallel to Items)
    public uint StructId { get; init; }
    public Dictionary<uint, PValue>? Members { get; init; } // struct members by element id
    public ulong PackedTimestamp { get; init; }           // packed (system) struct: interface timestamp
    public uint PackedTransportFlags { get; init; }       // packed (system) struct: transport flags

    private const byte FlagsArray = 0x10, FlagsAddressArray = 0x20, FlagsSparseArray = 0x40;

    public override string ToString()
    {
        if (Members != null) return $"Struct(0x{StructId:X}){{{Members.Count} members}}";
        if (Items != null) return $"{Datatype}[{Items.Count}]";
        return $"{Datatype}={Scalar}";
    }

    public static PValue Deserialize(S7Reader r)
    {
        byte flags = r.ReadByte();
        byte dt = r.ReadByte();
        var datatype = (S7Datatype)dt;

        if (flags == FlagsArray || flags == FlagsAddressArray)
            return DeserializeArray(r, datatype, flags);
        if (flags == FlagsSparseArray)
            return DeserializeSparseArray(r, datatype, flags);

        object? v = datatype switch
        {
            S7Datatype.Null => null,
            S7Datatype.Bool => r.ReadByte() != 0,
            S7Datatype.USInt => r.ReadByte(),
            S7Datatype.Byte => r.ReadByte(),
            S7Datatype.UInt => r.ReadUInt16(),
            S7Datatype.Word => r.ReadUInt16(),
            S7Datatype.Int => r.ReadInt16(),
            S7Datatype.UDInt => r.ReadVlqU32(),
            S7Datatype.AID => r.ReadVlqU32(),
            S7Datatype.ULInt => r.ReadVlqU64(),
            S7Datatype.SInt => (sbyte)r.ReadByte(),
            S7Datatype.DInt => r.ReadVlqI32(),
            S7Datatype.LInt => r.ReadVlqI64(),
            S7Datatype.DWord => r.ReadUInt32(),
            S7Datatype.RID => r.ReadUInt32(),
            S7Datatype.LWord => r.ReadUInt64(),
            S7Datatype.Real => r.ReadFloat(),
            S7Datatype.LReal => r.ReadDouble(),
            S7Datatype.Timestamp => r.ReadUInt64(),
            S7Datatype.Timespan => r.ReadVlqI64(),
            S7Datatype.Blob => ReadBlobOrStructured(r),
            S7Datatype.WString => Encoding.UTF8.GetString(r.ReadBytes((int)r.ReadVlqU32())),
            S7Datatype.S7String => Encoding.Latin1.GetString(r.ReadBytes((int)r.ReadVlqU32())),
            S7Datatype.Struct => null,
            _ => throw new NotSupportedException($"datatype 0x{dt:X2}"),
        };

        if (datatype == S7Datatype.Struct)
            return DeserializeStruct(r, flags);
        if (v is StructuredBlob sb)
            return new PValue { Datatype = datatype, Flags = flags, StructId = sb.RootId, Members = sb.Members };

        return new PValue { Datatype = datatype, Flags = flags, Scalar = v };
    }

    private static PValue DeserializeArray(S7Reader r, S7Datatype dt, byte flags)
    {
        uint len = r.ReadVlqU32();
        var items = new List<object?>((int)len);
        for (int i = 0; i < len; i++)
            items.Add(ReadElement(r, dt));
        return new PValue { Datatype = dt, Flags = flags, Items = items };
    }

    /// <summary>Sparse array: (key VLQ, element) pairs until key 0. Keys go to <see cref="SparseKeys"/>.</summary>
    private static PValue DeserializeSparseArray(S7Reader r, S7Datatype dt, byte flags)
    {
        var items = new List<object?>();
        var keys = new List<uint>();
        uint key = r.ReadVlqU32();
        while (key > 0)
        {
            keys.Add(key);
            items.Add(ReadElement(r, dt));
            key = r.ReadVlqU32();
        }
        return new PValue { Datatype = dt, Flags = flags, Items = items, SparseKeys = keys };
    }

    private static object? ReadElement(S7Reader r, S7Datatype dt)
    {
            return dt switch
            {
                S7Datatype.Bool => r.ReadByte() != 0,
                S7Datatype.USInt or S7Datatype.Byte => r.ReadByte(),
                S7Datatype.SInt => (sbyte)r.ReadByte(),
                S7Datatype.UInt or S7Datatype.Word => r.ReadUInt16(),
                S7Datatype.Int => r.ReadInt16(),
                S7Datatype.UDInt => r.ReadVlqU32(),
                S7Datatype.AID => r.ReadVlqU32(),
                S7Datatype.DInt => r.ReadVlqI32(),
                S7Datatype.DWord or S7Datatype.RID => r.ReadUInt32(),
                S7Datatype.ULInt => r.ReadVlqU64(),
                S7Datatype.LInt => r.ReadVlqI64(),
                S7Datatype.LWord or S7Datatype.Timestamp => r.ReadUInt64(),
                S7Datatype.Real => r.ReadFloat(),
                S7Datatype.LReal => r.ReadDouble(),
                S7Datatype.Blob => ReadBlob(r),
                S7Datatype.WString => Encoding.UTF8.GetString(r.ReadBytes((int)r.ReadVlqU32())),
                _ => throw new NotSupportedException($"array of datatype {dt}"),
            };
    }

    private static PValue DeserializeStruct(S7Reader r, byte flags)
    {
        uint id = r.ReadUInt32();
        var members = new Dictionary<uint, PValue>();
        // Packed structs (DTL et al.) carry a timestamp + blob; detect the common packed id range.
        if (IsPackedStructId(id))
        {
            ulong pts = r.ReadUInt64();      // packed interface timestamp
            uint tf = r.ReadVlqU32();        // transport flags
            uint ec = r.ReadVlqU32();        // element count / size
            if ((tf & (1 << 10)) != 0) ec = r.ReadVlqU32();
            byte[] blob = r.ReadBytes((int)ec);
            members[id] = new PValue { Datatype = S7Datatype.Blob, Scalar = blob };
            return new PValue { Datatype = S7Datatype.Struct, Flags = flags, StructId = id, Members = members,
                                PackedTimestamp = pts, PackedTransportFlags = tf };
        }
        uint key = r.ReadVlqU32();
        while (key > 0)
        {
            members[key] = Deserialize(r);
            key = r.ReadVlqU32();
        }
        return new PValue { Datatype = S7Datatype.Struct, Flags = flags, StructId = id, Members = members };
    }

    private static bool IsPackedStructId(uint id)
    {
        // Mirrors the reference isPackedStructId heuristic for packed (system) struct ids.
        return id is > 0x90000000 and < 0x9fffffff or > 0x02000000 and < 0x02ffffff;
    }

    private sealed record StructuredBlob(uint RootId, Dictionary<uint, PValue> Members);

    /// <summary>
    /// Blob whose root id names a struct class and whose blob type is 0x00: instead of bytes it carries
    /// (VLQ member id, value) pairs up to id 0 — e.g. SecureBLOB 1848 {1849 EncryptedData, 1850 AdditionalData}.
    /// Other blobs return their bytes.
    /// </summary>
    private static object ReadBlobOrStructured(S7Reader r)
    {
        int start = r.Pos;
        uint rootId = r.ReadVlqU32();
        if (rootId > 1)
        {
            r.ReadUInt64();
            byte blobType = r.ReadByte();
            if (blobType == 0x00)
            {
                var members = new Dictionary<uint, PValue>();
                uint key = r.ReadVlqU32();
                while (key > 0)
                {
                    members[key] = Deserialize(r);
                    key = r.ReadVlqU32();
                }
                return new StructuredBlob(rootId, members);
            }
        }
        r.Pos = start;
        return ReadBlob(r);
    }

    /// <summary>
    /// Blob: VLQ root id, then (root id &gt; 1) 8 reserved bytes + a blob type byte, then VLQ length + bytes.
    /// </summary>
    private static byte[] ReadBlob(S7Reader r)
    {
        uint rootId = r.ReadVlqU32();
        if (rootId > 1)
        {
            r.ReadUInt64();
            byte blobType = r.ReadByte();
            if (blobType is not (0x02 or 0x03))
                throw new NotSupportedException($"blob type 0x{blobType:X2} (root id {rootId})");
        }
        return r.ReadBytes((int)r.ReadVlqU32());
    }
}
