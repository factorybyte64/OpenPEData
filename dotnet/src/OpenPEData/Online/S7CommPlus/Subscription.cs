using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>One notification of a subscription (opcode 0x33).</summary>
/// <param name="Values">Changed values by item reference (1-based, order of the subscribed items).</param>
/// <param name="Errors">Item references with an access error (return code).</param>
internal sealed record SubscriptionNotification(uint SubscriptionObjectId, byte CreditTick, uint Sequence,
    DateTime? PlcTimestampUtc, Dictionary<uint, PValue> Values, Dictionary<uint, byte> Errors);

/// <summary>
/// Monitoring of variables (TIA "Monitor") via a subscription object: CreateObject of class 1001
/// (ClassSubscription) with a reference list of item addresses and a cycle time; the CPU then sends
/// Notification PDUs (opcode 0x33) unsolicited. RouteMode 0x14 + CreditLimit -1: all values on
/// create, then changed values and an empty notification each cycle, unlimited.
/// </summary>
internal static class SubscriptionCodec
{
    public const uint ClassSubscription = 1001;
    private const uint ObjectVariableTypeName = 233, MissedSendings = 1002, SubsystemError = 1003,
        RouteMode = 1040, Active = 1041, ReferenceList = 1048, CycleTime = 1049, Disabled = 1051,
        Count = 1052, CreditLimit = 1053, Ticks = 1054, FunctionClassId = 1082;

    /// <summary>Serialize the subscription object (PObject 0xA1 … 0xA2).</summary>
    public static void WriteSubscriptionObject(S7Writer w, uint relationId, IReadOnlyList<ItemAddress> items,
        uint cycleMs, byte changeCounter)
    {
        w.WriteByte(0xA1);
        w.WriteUInt32(relationId);
        w.WriteVlqU32(ClassSubscription);
        w.WriteVlqU32(0);            // class flags
        w.WriteVlqU32(0);            // attribute id
        Attr(w, ObjectVariableTypeName); WString(w, "Subscription_" + relationId);
        Attr(w, FunctionClassId); USInt(w, 0);
        Attr(w, MissedSendings); UInt(w, 0);
        Attr(w, SubsystemError); w.WriteByte(0); w.WriteByte((byte)S7Datatype.LInt); w.WriteByte(0);
        Attr(w, RouteMode); USInt(w, 0x14);   // 0x14: changed values + an empty notification every cycle (keeps the reader alive)
        Attr(w, Active); w.WriteByte(0); w.WriteByte((byte)S7Datatype.Bool); w.WriteByte(1);
        Attr(w, ReferenceList); ReferenceArray(w, items, changeCounter);
        Attr(w, CycleTime); w.WriteByte(0); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(cycleMs);
        Attr(w, Disabled); USInt(w, 0);
        Attr(w, Count); USInt(w, 0);
        Attr(w, CreditLimit); w.WriteByte(0); w.WriteByte((byte)S7Datatype.Int); w.WriteUInt16(0xFFFF); // -1 = unlimited
        Attr(w, Ticks); UInt(w, 65535);
        Attr(w, 1055); USInt(w, 0);
        w.WriteByte(0xA2);
    }

    private static void Attr(S7Writer w, uint id) { w.WriteByte(0xA3); w.WriteVlqU32(id); }
    private static void USInt(S7Writer w, byte v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.USInt); w.WriteByte(v); }
    private static void UInt(S7Writer w, ushort v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.UInt); w.WriteUInt16(v); }
    private static void WString(S7Writer w, string s)
    {
        byte[] b = System.Text.Encoding.UTF8.GetBytes(s);
        w.WriteByte(0); w.WriteByte((byte)S7Datatype.WString); w.WriteVlqU32((uint)b.Length); w.WriteBytes(b);
    }

    /// <summary>Reference list: UDInt address array (flags 0x20).</summary>
    private static void ReferenceArray(S7Writer w, IReadOnlyList<ItemAddress> items, byte changeCounter)
    {
        var la = new List<uint>
        {
            0x80000000u | ((uint)changeCounter << 16),   // flag "create new" + change counter
            0,                                          // items to unsubscribe
            (uint)items.Count,                          // items to subscribe
        };
        uint refId = 1;
        foreach (var it in items)
        {
            la.Add(0x80040000u | (uint)(1 + it.Lid.Count));
            la.Add(refId++);
            la.Add(0);
            la.Add(it.AccessArea);
            la.Add(it.SymbolCrc);
            la.Add(it.AccessSubArea);
            la.AddRange(it.Lid);
        }
        w.WriteByte(0x20); w.WriteByte((byte)S7Datatype.UDInt);
        w.WriteVlqU32((uint)la.Count);
        foreach (uint v in la) w.WriteVlqU32(v);
    }

    /// <summary>Parse a notification PDU (data part starting with opcode 0x33).</summary>
    public static SubscriptionNotification ParseNotification(byte[] pdu)
    {
        var r = new S7Reader(pdu);
        r.ReadByte();                          // opcode 0x33
        uint objId = r.ReadUInt32();
        r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16();
        byte credit = r.ReadByte();
        uint seq = r.ReadVlqU32();
        DateTime? ts = null;
        if (r.PeekByte() == 0)
        {
            // newer S7-1500: 8-byte UTC timestamp (µs since 1970) + change counter
            ulong us = r.ReadUInt64();
            ts = DateTime.UnixEpoch.AddTicks((long)(us * 10));
            r.ReadByte();
        }
        else r.ReadByte();                     // change counter
        var values = new Dictionary<uint, PValue>();
        var errors = new Dictionary<uint, byte>();
        while (r.Remaining > 0)
        {
            byte rc = r.ReadByte();
            if (rc == 0x00) break;
            switch (rc)
            {
                case 0x92: values[r.ReadUInt32()] = PValue.Deserialize(r); break;
                case 0x9B: values[r.ReadVlqU32()] = PValue.Deserialize(r); break;
                case 0x9C: r.ReadUInt32(); break;
                case 0x03 or 0x13: errors[r.ReadUInt32()] = rc; break;
                default: throw new NotSupportedException($"notification item return code 0x{rc:X2}");
            }
        }
        return new SubscriptionNotification(objId, credit, seq, ts, values, errors);
    }
}
