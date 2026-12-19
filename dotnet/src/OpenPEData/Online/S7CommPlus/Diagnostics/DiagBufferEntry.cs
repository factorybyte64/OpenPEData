using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenPEData.Online.S7CommPlus.Diagnostics;

/// <summary>
/// One entry of the CPU diagnostic buffer (object ASLog, RID 9, attribute 2447 = Blob[3200], newest
/// first). Each blob is a 32-byte (0x20) or 52-byte (0x34) record:
/// <code>
///  0     record length (0x20 / 0x34)
///  1     1 = incoming event, 0 = outgoing event
///  2     0
///  3     event class: 0x03 HW/IO diagnostic, 0x05 IO device diagnostic (e.g. 16#39CB device failure), 0x0F CPU info, 0x10 CPU error, 0x13 temporary CPU error, 0x5F security
///  4..11 timestamp, ns since 1970-01-01 UTC (big-endian u64)
///  12..13 event id (TIA shows "16#02:xxxx")
///  14..19 event specific (security: 18..19 / 16..17 = session id)
///  20..21 info flags (bit 0x0080 = summary message)
///  22..23 source object: low 16 bits of the hardware object RID (e.g. 0x32 CPU, 0x0101 → 0x88E10101)
///  24..25 0x0002
///  28..29 old/new operating mode, or summary interval in s
///  30..31 summary occurrence count
///  32..51 (0x34 records only) extended info; security events: 32..33 = 0xF009, 40..43 = client IPv4
/// </code>
/// Verified against TIA's "Save as…" export of the same buffer (562 entries, byte-identical "Coding").
/// </summary>
internal sealed class DiagBufferEntry
{
    public int Index { get; init; }
    public byte[] Raw { get; init; } = Array.Empty<byte>();
    public bool Incoming => Raw.Length > 1 && Raw[1] == 1;
    public byte EventClass => Raw.Length > 3 ? Raw[3] : (byte)0;
    public ushort EventId => (ushort)((Raw[12] << 8) | Raw[13]);
    public DateTime TimestampUtc { get; init; }
    public ushort InfoFlags => (ushort)((Raw[20] << 8) | Raw[21]);
    public ushort SourceObject => (ushort)((Raw[22] << 8) | Raw[23]);

    public static DiagBufferEntry? Decode(int index, byte[] raw)
    {
        if (raw.Length < 32) return null;
        ulong ns = 0;
        for (int i = 4; i < 12; i++) ns = (ns << 8) | raw[i];
        return new DiagBufferEntry
        {
            Index = index,
            Raw = raw,
            TimestampUtc = DateTime.UnixEpoch.AddTicks((long)(ns / 100)),
        };
    }

    public string ClassText => EventClass switch
    {
        0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 => Incoming ? "Error" : "OK (going)",
        0x0F => "Info",
        0x10 => "CPU error",
        0x13 => "Temporary CPU error",
        0x5E or 0x5F => "Security",
        var c => $"class 0x{c:X2}",
    };

    /// <summary>Event text: built-in table of known event ids (texts as TIA shows them), else the id.</summary>
    public string Text => EventTexts.TryGetValue(EventId, out var t) ? t : $"Event 16#{EventId:X4}";

    /// <summary>Decoded event parameters (operating mode change, session, client IP, summary).</summary>
    public IEnumerable<string> Details()
    {
        var r = Raw;
        if (ModeEvents.Contains(EventId))
        {
            byte from = r[28], to = r[29];
            if (!IsMode(to)) yield return $"Current CPU operating mode: {ModeText(from)}";
            else yield return $"CPU changes from {ModeText(from)} to {ModeText(to)} mode";
        }
        if (EventClass == 0x5F && (EventId & 0xFFF0) == 0x4420)   // session events
            yield return $"SessionID {(r[16] << 8) | r[17]}-{(r[18] << 8) | r[19]}";
        if ((InfoFlags & 0x0080) != 0)
            yield return $"Summary message for {(r[30] << 8) | r[31]} occurrences during the last {(r[28] << 8) | r[29]} second(s)";
        if (r.Length >= 44 && r[32] == 0xF0 && r[33] == 0x09)
            yield return $"Client IP {r[40]}.{r[41]}.{r[42]}.{r[43]}";
    }

    private static string Hex(byte[] b, int o, int n) => Convert.ToHexString(b, o, n);

    /// <summary>Operating mode codes used in diagnostic buffer events (same as CPUexecUnit state).</summary>
    public static string ModeText(byte m) => m switch
    {
        3 => "STOP (initialization)",
        4 => "STOP",
        5 => "STARTUP",
        6 => "STARTUP",
        7 => "HALT",
        8 => "RUN",
        0x0F => "OFF",
        _ => $"mode {m}",
    };

    private static bool IsMode(byte m) => m is >= 3 and <= 8 or 0x0F;

    private static readonly HashSet<ushort> ModeEvents = new() { 0x4001, 0x4002, 0x4009, 0x400C, 0x400D, 0x400E, 0x4172, 0x4175 };

    /// <summary>Known event texts (first line of TIA's English description).</summary>
    public static readonly Dictionary<ushort, string> EventTexts = new()
    {
        [0x3955] = "Hardware component not available due to type mismatch",
        [0x4001] = "CPU info: Boot up",
        [0x4002] = "CPU info: Shut down",
        [0x4009] = "CPU error: Retentive data warning: Retentive data lost",
        [0x400C] = "CPU info: Follow-on operating mode change",
        [0x400D] = "CPU info: Panel or switch initiated request: Reset to factory settings",
        [0x400E] = "CPU info: Communication initiated request: WARM RESTART",
        [0x401A] = "Temporary CPU error: Serious firmware exception (CPU changes to DEFECTIVE mode)",
        [0x4171] = "CPU info: Memory card removed",
        [0x4172] = "CPU info: Memory card evaluation: Empty memory card set up as program card",
        [0x4175] = "CPU error: Memory card evaluation error: Memory card not accepted or cannot be mounted",
        [0x4176] = "CPU info: Card reader/writer command: SIMATIC memory card formatted",
        [0x418A] = "CPU info: Technology package loaded",
        [0x4252] = "CPU info: OPC UA Server: State changed to Running",
        [0x4253] = "CPU info: OPC UA Server: Activated lowest security policy",
        [0x4403] = "Security information: Session legitimization password for read/write access changed",
        [0x4427] = "Security information: System initiated session termination",
        [0x4428] = "Security information: Session authentication successful",
        [0x4441] = "Security information: CPU access protection configuration changed",
        [0x4446] = "Security information: Memory card exchanged during power off",
        [0x4466] = "Security information: PLC project changed",
        [0x4468] = "Security information: ES/HMI communication: Transition from provisioning mode to secure mode",
    };

    /// <summary>Decode the 2447 blob array; empty slots are skipped, order is newest first.</summary>
    public static List<DiagBufferEntry> DecodeAll(IEnumerable<object?> blobs)
    {
        var list = new List<DiagBufferEntry>();
        int i = 0;
        foreach (var o in blobs)
        {
            i++;
            if (o is byte[] b && b.Length > 0 && Decode(i, b) is { } e) list.Add(e);
        }
        return list;
    }
}
