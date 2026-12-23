using System.Collections.Generic;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>Well-known S7CommPlus object/attribute ids (subset).</summary>
internal static class S7Ids
{
    public const uint ObjectRoot = 201;
    public const uint ServerSessionVersion = 306;
    public const uint SystemLimits = 1037;
    public const uint EffectiveProtectionLevel = 1842;
    public const uint CpuExecUnitRid = 52;              // NativeObjects.theCPUexecUnit
    public const uint CpuExecUnitOperatingState = 2167; // operatingStateReq (write: 1 = STOP, 3 = RUN)
    public const uint CpuExecUnitStateInfo = 2237;      // struct 0xD99 with the current state
    public const uint CpuStateInfoOperatingState = 3486; // member: 8 = RUN, 4 = STOP
    public const uint ServerSessionRequest = 303;       // legitimation challenge
    public const uint ServerSessionResponse = 304;      // legitimation response (legacy)
    public const uint Legitimate = 1846;                // legitimation response (new/UMAC)
    public const uint LegitPayloadStruct = 40400;
    public const uint LegitPayloadType = 40401;
    public const uint LegitPayloadUsername = 40402;
    public const uint LegitPayloadPassword = 40403;
    public const uint ObjectQualifier = 1256;
    public const uint ParentRID = 1257;
    public const uint CompositionAID = 1258;
    public const uint KeyQualifier = 1259;
    public const uint Db_ValueActual = 2550;

    // Program / block browsing (Explore)
    public const uint PlcProgramRid = 3;                // NativeObjects.thePLCProgram
    public const uint PlcProgramClass = 2520;
    public const uint ObjectVariableTypeName = 233;     // object name (WString)
    public const uint BlockNumber = 2521;               // Block.BlockNumber
    public const uint AsObjectEsComment = 4288;         // ASObjectES.Comment
    public const uint DbClass = 2574;
}

internal static class S7Func
{
    public const ushort CreateObject = 0x04CA;
    public const ushort DeleteObject = 0x04D4;
    public const ushort SetMultiVariables = 0x0542;
    public const ushort GetMultiVariables = 0x054C;
    public const ushort GetVarSubStreamed = 0x0586;
    public const ushort SetVariable = 0x04F2;
    public const ushort Explore = 0x04BB;
}

/// <summary>An S7CommPlus item address: an object (accessArea/subArea) plus a LID path to a leaf.</summary>
internal sealed class ItemAddress
{
    public uint SymbolCrc;
    public uint AccessArea;
    public uint AccessSubArea;
    public readonly List<uint> Lid = new();

    public ItemAddress(uint accessArea, uint accessSubArea)
    {
        AccessArea = accessArea;
        AccessSubArea = accessSubArea;
    }

    public int FieldCount => 4 + Lid.Count;

    public void Serialize(S7Writer w)
    {
        w.WriteVlqU32(SymbolCrc);
        w.WriteVlqU32(AccessArea);
        w.WriteVlqU32((uint)(Lid.Count + 1));
        w.WriteVlqU32(AccessSubArea);
        foreach (uint id in Lid) w.WriteVlqU32(id);
    }
}

/// <summary>Helpers to build request PDUs and the shared object-qualifier trailer.</summary>
internal static class S7Messages
{
    public const byte OpcodeRequest = 0x31;
    public const byte OpcodeResponse = 0x32;

    /// <summary>The sequence number after <paramref name="sequence"/>: 65535 is followed by 1.</summary>
    public static ushort NextSequence(ushort sequence) => sequence == ushort.MaxValue ? (ushort)1 : (ushort)(sequence + 1);

    /// <summary>Whether <paramref name="pdu"/> answers <paramref name="request"/>: a response (opcode 0x32) repeats the
    /// sequence number of its request.</summary>
    public static bool IsAnswerTo(ReadOnlySpan<byte> pdu, ReadOnlySpan<byte> request) =>
        pdu.Length < SequenceEnd || request.Length < SequenceEnd || pdu[0] != OpcodeResponse ||
        pdu[SequenceStart..SequenceEnd].SequenceEqual(request[SequenceStart..SequenceEnd]);

    // opcode, reserved (2), function (2), reserved (2), sequence number (2)
    private const int SequenceStart = 7, SequenceEnd = 9;

    public static void WriteRequestHeader(S7Writer w, ushort func, ushort seq, uint sessionId, byte transportFlags)
    {
        w.WriteByte(OpcodeRequest);
        w.WriteUInt16(0);          // reserved1
        w.WriteUInt16(func);
        w.WriteUInt16(0);          // reserved2
        w.WriteUInt16(seq);
        w.WriteUInt32(sessionId);
        w.WriteByte(transportFlags);
    }

    public static void WriteObjectQualifier(S7Writer w)
    {
        w.WriteUInt32(S7Ids.ObjectQualifier);
        w.WriteVlqU32(S7Ids.ParentRID);
        WriteRid(w, 0);
        w.WriteVlqU32(S7Ids.CompositionAID);
        WriteAid(w, 0);
        w.WriteVlqU32(S7Ids.KeyQualifier);
        WriteUDInt(w, 0);
        w.WriteByte(0);
    }

    private static void WriteRid(S7Writer w, uint v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.RID); w.WriteUInt32(v); }
    private static void WriteAid(S7Writer w, uint v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.AID); w.WriteVlqU32(v); }
    private static void WriteUDInt(S7Writer w, uint v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(v); }
}
