using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

/// <summary>A module as the system status list 16#0091 of the CPU names it.</summary>
/// <param name="Address">Rack and slot as text, e.g. "rack 0 slot 4", or subsystem, station and slot.</param>
/// <param name="LogicalAddress">First logical address.</param>
/// <param name="ConfiguredType">Type identifier of the configured module.</param>
/// <param name="ActualType">Type identifier of the inserted module.</param>
/// <param name="State">The state word as the CPU returns it.</param>
public sealed record S7CommModuleState(string Address, int LogicalAddress, int ConfiguredType, int ActualType, int State);

/// <summary>A message of the CPU that a block raised with ALARM_S, ALARM_SQ, ALARM_D or ALARM_DQ (SFC 17, 18, 107, 108),
/// as the CPU keeps it. The texts are not in the CPU: they belong to the message configuration of the project.</summary>
/// <param name="EventId">Message number (EV_ID), e.g. 16#60000001.</param>
/// <param name="IsActive">State of the signal at the last change: true while the message is coming.</param>
/// <param name="IsAcknowledged">True if the last coming of a message that needs acknowledgement was acknowledged;
/// messages without acknowledgement are reported as acknowledged.</param>
/// <param name="Coming">Time stamp of the last coming (local time of the CPU); null if none.</param>
/// <param name="ComingValue">Associated value at the last coming (SD) as hex, as the CPU returns it; empty if none.</param>
/// <param name="Going">Time stamp of the last going; null if none.</param>
/// <param name="GoingValue">Associated value at the last going as hex.</param>
public sealed record S7CommAlarm(long EventId, bool IsActive, bool IsAcknowledged, DateTime? Coming, string ComingValue,
    DateTime? Going, string GoingValue)
{
    /// <summary>One line: "16#60000001 coming 2026-12-20 18:12:11.492 value 16#0060".</summary>
    public override string ToString() =>
        $"16#{EventId:X8} {(IsActive ? "coming" : "going")}{(IsAcknowledged ? "" : " not acknowledged")}" +
        (IsActive ? Stamp(Coming, ComingValue) : Stamp(Going, GoingValue));

    static string Stamp(DateTime? t, string v) =>
        (t is { } x ? " " + x.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) : "") +
        (v.Length > 0 ? " value 16#" + v : "");
}

public sealed partial class S7CommConnection
{
    /// <summary>Reads the messages of type ALARM_S (SFC 17, 18, 107, 108) that the CPU keeps, with state, acknowledgement,
    /// time stamps and associated values.</summary>
    public async Task<IReadOnlyList<S7CommAlarm>> GetAlarmsAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Diagnostics, "the messages");
        // Function 0, one item: variable specification 16#12, length 8, syntax ID 16#1A (alarm query),
        // query by type (1), all alarms of type ALARM_S (4).
        byte[] request = [0x00, 0x01, 0x12, 0x08, 0x1A, 0x00, 0x01, 0x34, 0x00, 0x00, 0x00, 0x04];
        var p = await UserDataAsync(S7UserData.GroupSzl, 0x13, request, cancellationToken).ConfigureAwait(false);
        return ParseAlarms(p);
    }

    internal static IReadOnlyList<S7CommAlarm> ParseAlarms(byte[] p)
    {
        var list = new List<S7CommAlarm>();
        // function(1) items(1), then one data item: return code, transport size, length(2), alarms.
        if (p.Length < 6 || p[2] != 0xFF) return list;
        int end = Math.Min(p.Length, 6 + S7Read.U16(p, 4)), o = 6;
        while (o + 1 + 11 <= end)
        {
            int next = o + 1 + p[o] + 1;
            int a = o + 1;
            long id = (uint)(p[a + 3] << 24 | p[a + 4] << 16 | p[a + 5] << 8 | p[a + 6]);
            bool active = (p[a + 8] & 1) != 0;
            bool acknowledged = (p[a + 10] & 1) != 0;
            a += 11;
            var coming = Stamp(p, ref a, end, out var comingValue);
            var going = Stamp(p, ref a, end, out var goingValue);
            list.Add(new S7CommAlarm(id, active, acknowledged, coming, comingValue, going, goingValue));
            o = Math.Max(next, a);
        }
        return list;
    }

    static DateTime? Stamp(byte[] p, ref int o, int end, out string value)
    {
        value = "";
        if (o + 8 > end) return null;
        var t = S7Bcd.DateAndTime(p.AsSpan(o, 8));
        o += 8;
        if (o + 4 > end) return t;
        byte code = p[o], transport = p[o + 1];
        int length = S7Read.U16(p, o + 2);
        if (transport is 3 or 4 or 5) length = (length + 7) / 8;
        o += 4;
        if (code == 0xFF && o + length <= end)
        {
            value = Convert.ToHexString(p, o, length);
            o += length;
        }
        return t;
    }

    /// <summary>Reads the diagnostic buffer (newest entry first) with a short text for known events.</summary>
    public async Task<IReadOnlyList<S7CommDiagnosticEntry>> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Diagnostics, "the diagnostic buffer");
        var szl = await ReadSzlAsync(0x00A0, 0, cancellationToken).ConfigureAwait(false);
        var list = new List<S7CommDiagnosticEntry>();
        int i = 0;
        foreach (var r in szl.Records.Where(r => r.Length >= 20))
        {
            int id = S7Read.U16(r, 0);
            list.Add(new S7CommDiagnosticEntry(++i, id, S7Bcd.DateAndTime(r.AsSpan(12, 8)), S7CommEvents.Text(id),
                S7CommEvents.Incoming(id), Convert.ToHexString(r, 2, 10)));
        }
        return list;
    }

    /// <summary>The modules the CPU lists in the system status list 16#0091 (index 0), with configured and actual type and
    /// the state word. A CPU without this list throws <see cref="PlcConnectionException"/>.</summary>
    public async Task<IReadOnlyList<S7CommModuleState>> GetModuleStatesAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Diagnostics, "the module states");
        var szl = await ReadSzlAsync(0x0091, 0, cancellationToken).ConfigureAwait(false);
        var list = new List<S7CommModuleState>();
        foreach (var r in szl.Records.Where(r => r.Length >= 16))
        {
            int adr1 = S7Read.U16(r, 0), adr2 = S7Read.U16(r, 2), logical = S7Read.U16(r, 4);
            int state = S7Read.U16(r, 12);
            string where = (adr1 & 0xFF00) == 0
                ? $"rack {adr1 & 0xFF} slot {adr2 >> 8}"
                : $"subsystem {adr1 >> 8} station {adr1 & 0xFF} slot {adr2 >> 8}";
            list.Add(new S7CommModuleState(where, logical, S7Read.U16(r, 6), S7Read.U16(r, 8), state));
        }
        return list;
    }
}

/// <summary>Short texts of diagnostic events of S7-300/400 CPUs (own neutral wording) and of module states.</summary>
internal static class S7CommEvents
{
    static readonly Dictionary<int, string> Texts = new()
    {
        [0x1381] = "Request for manual warm restart",
        [0x1382] = "Request for automatic warm restart",
        [0x1383] = "Request for manual hot restart",
        [0x1384] = "Request for automatic hot restart",
        [0x1385] = "Request for manual cold restart",
        [0x1386] = "Request for automatic cold restart",
        [0x2521] = "BCD conversion error",
        [0x2522] = "Area length error when reading",
        [0x2523] = "Area length error when writing",
        [0x2524] = "Area error when reading",
        [0x2525] = "Area error when writing",
        [0x2526] = "Timer number error",
        [0x2527] = "Counter number error",
        [0x2528] = "Alignment error when reading",
        [0x2529] = "Alignment error when writing",
        [0x2530] = "Write error when accessing the DB",
        [0x2531] = "Write error when accessing the instance DB",
        [0x2532] = "Block number error when opening a DB",
        [0x2533] = "Block number error when opening an instance DB",
        [0x2534] = "Block number error when calling an FC",
        [0x2535] = "Block number error when calling an FB",
        [0x253A] = "DB not loaded",
        [0x253C] = "FC not loaded",
        [0x253D] = "SFC not loaded",
        [0x253E] = "FB not loaded",
        [0x253F] = "SFB not loaded",
        [0x2942] = "I/O access error when reading",
        [0x2943] = "I/O access error when writing",
        [0x3501] = "Cycle time exceeded",
        [0x3502] = "Request error of an organization block",
        [0x3505] = "Time-of-day interrupt skipped",
        [0x3507] = "Interrupt requests lost (buffer overflow)",
        [0x3921] = "Battery fault (incoming)",
        [0x3922] = "Backup voltage failure",
        [0x3861] = "Module inserted (matches configuration)",
        [0x3961] = "Module removed or not reachable",
        [0x4300] = "Power on with backup",
        [0x4301] = "Mode change STOP to STARTUP",
        [0x4302] = "Mode change STARTUP to RUN",
        [0x4303] = "STOP by mode selector",
        [0x4304] = "STOP by programming device or SFB 20",
        [0x4305] = "HOLD: breakpoint reached",
        [0x4306] = "HOLD: breakpoint left",
        [0x4307] = "Memory reset started by programming device",
        [0x4308] = "Memory reset started by mode selector",
        [0x4309] = "Memory reset started automatically (power on without backup)",
        [0x430A] = "HOLD left, change to STOP",
        [0x430E] = "Memory reset executed",
        [0x4541] = "STOP by the priority class system",
        [0x4542] = "STOP by the object management system",
        [0x4543] = "STOP by test functions",
        [0x4544] = "STOP by the diagnostic system",
        [0x4545] = "STOP by the communication system",
        [0x4546] = "STOP by the memory management of the CPU",
        [0x4547] = "STOP by the process image management",
        [0x4548] = "STOP by the I/O management",
        [0x4549] = "STOP by the configuration: an OB is missing",
        [0x4555] = "No restart possible, monitoring time elapsed",
        [0x4556] = "STOP: memory reset requested by communication",
        [0x4562] = "STOP by programming error (OB not loaded or not possible)",
        [0x4563] = "STOP by I/O access error (OB not loaded or not possible)",
        [0x4567] = "STOP by H event",
        [0x4568] = "STOP by time error (OB not loaded or not possible)",
        [0x456A] = "STOP by diagnostic interrupt (OB not loaded or not possible)",
        [0x49A0] = "STOP by parameter assignment error",
        [0x530D] = "New startup information in STOP",
    };

    public static string Text(int id) => Texts.TryGetValue(id, out var t) ? t : $"Event 16#{id:X4}";

    /// <summary>Bit 8 of the event ID marks an incoming event for the classes that have a direction (asynchronous errors,
    /// diagnostic events, user and H/F events); null for the others.</summary>
    public static bool? Incoming(int id) => (id >> 12) switch
    {
        3 or 8 or 9 or 0xA or 0xB or 0xE or 0xF => (id & 0x0100) != 0,
        _ => null,
    };
}
