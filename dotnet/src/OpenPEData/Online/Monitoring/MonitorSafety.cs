using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenPEData.Online.Monitoring;

/// <summary>
/// Allowlist for program status monitoring: only what was verified on a real CPU (or a simulation of the same
/// firmware) without a STOP may be used. Anything else is refused.
/// </summary>
internal static class MonitorSafety
{
    /// <summary>The oldest firmware the program status supports: V2.5.</summary>
    public static readonly Version MinimumFirmware = new(2, 5);

    /// <summary>True for firmware <see cref="MinimumFirmware"/> and later; false when the version cannot be read.</summary>
    public static bool IsSupportedFirmware(string? firmware) =>
        FirmwareKey(firmware) is { } k && Version.Parse(k) >= MinimumFirmware;

    /// <summary>Firmware (major.minor) on which every allowed kind below ran without a STOP, with the CPU it was checked on.</summary>
    public static readonly IReadOnlyDictionary<string, string> VerifiedFirmware = new Dictionary<string, string>
    {
        ["2.5"] = "CPU 1511-1 PN V2.5.0",
        ["2.9"] = "CPU 1511-1 PN V2.9.9",
        ["4.1"] = "CPU 1512SP-1 PN V4.1",
    };

    /// <summary>
    /// Trigger kinds that may be used (see <see cref="BlockMonitor.CodePointKinds"/>). Not in the list and therefore
    /// refused: <c>scl-call</c> and <c>before-fc-call</c> (the point right before the call of an FC without
    /// parameters: STOP 16#2576 on V2.9) and every kind the model does not know.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedTriggerKinds = new HashSet<string>
    {
        "entry", "network-start", "lad-point", "stl-point", "block-end", "graph-entry",
        "scl-start", "scl-cond", "scl-elsif", "scl-jump", "scl-init", "scl-end", "scl-return", "scl-store",
    };

    /// <summary>
    /// Set for firmware V2.x (and any firmware whose version cannot be read): a block that calls an FC without
    /// parameters is refused completely (no probing, no monitoring), see <see cref="BlockMonitor.PrepareAsync"/>.
    /// Fail-closed: <c>true</c> until a caller has read the firmware and clears it (<see cref="HasBeforeCallStop"/>).
    /// </summary>
    public static bool RefuseParameterlessFcCalls { get; set; } = true;

    /// <summary>
    /// Set for firmware V2.x (and unknown firmware): no code point probing at all. Probing has to request
    /// addresses that are not debug points; in the simulated 1511 V2.9 such a request after a job at a block call's
    /// code point crashed the CPU reproducibly, independent of pacing, and the first STOPs
    /// of the real V2.9 CPU happened during probing. Only code points already cached for the exact
    /// block version are used, a block without them is refused.
    /// Fail-closed: <c>true</c> until a caller has read the firmware and clears it (<see cref="HasBeforeCallStop"/>).
    /// </summary>
    public static bool RefuseProbing { get; set; } = true;

    /// <summary>True when the firmware has the known STOP at a before-call point (V2.x) or is unknown.</summary>
    public static bool HasBeforeCallStop(string? firmware) =>
        FirmwareKey(firmware) is not { } k || int.Parse(k.Split('.')[0]) < 3;

    /// <summary>Set by the caller for simulations only (PLCSIM Advanced): allows firmware not in <see cref="VerifiedFirmware"/>.
    /// Default false.</summary>
    public static bool AllowUnverifiedFirmware { get; set; }

    /// <summary>
    /// True only for a literal address on the S7-PLCSIM Advanced virtual Ethernet adapter (IPv4 link-local,
    /// 169.254.0.0/16). Tools that provoke a STOP on purpose refuse every other host, so a typo
    /// or a host name can never reach a real CPU. A real CPU configured with a link-local address is not told
    /// apart: never attach one to the simulator's adapter network.
    /// </summary>
    public static bool IsSimulatorHost(string? host) =>
        System.Net.IPAddress.TryParse(host, out var ip) &&
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
        ip.GetAddressBytes() is [169, 254, _, _];

    /// <summary>
    /// Whether the measuring point POSITIONS of a block may be trusted: the block version
    /// is one of the verified block versions (<see cref="VerifiedBlocks"/>), or every construct of the block is in
    /// the verified vocabulary (<see cref="PositionCoverage"/>) and the model predicts the CPU's code point count
    /// exactly. Fail-closed: anything else is unverified.
    /// </summary>
    public static (bool Verified, string Reason) CheckPositions(BlockSource source, BlockMonitor monitor, string? firmware = null)
    {
        if (VerifiedBlocks.Contains(source.Info.Type, source.Info.Number, monitor.CodePoints))
            return (true, "verified block version");
        // The vocabulary rules hold for the firmware in VocabularyEvidenceFirmware: V2.9, and V4.1, for which the
        // compiler emits identical code. On any other firmware only the verified block versions are accepted (fail
        // closed). Offline callers pass no firmware.
        if (firmware is not null && (FirmwareKey(firmware) is not { } key || !VocabularyEvidenceFirmware.Contains(key)))
            return (false, $"the construct vocabulary is verified only on code compiled for V{string.Join(", V", VocabularyEvidenceFirmware)}, " +
                           $"not for firmware {firmware}; only the verified block versions are accepted there");
        // some classes were checked for V2.9 only: on V4.1 only the classes checked there count
        return CheckVocabulary(source, monitor, firmwareKey: firmware is null ? null : FirmwareKey(firmware));
    }

    /// <summary>Firmware the vocabulary rules hold for: V2.9 and V4.1 (identical compiled code).</summary>
    public static readonly IReadOnlySet<string> VocabularyEvidenceFirmware = new HashSet<string>(StringComparer.Ordinal) { "2.9", "4.1" };

    /// <summary>The vocabulary part of <see cref="CheckPositions"/> (without the list of verified block versions).</summary>
    /// <param name="unlocked">Construct classes to accept besides <see cref="PositionCoverage.Unlocked"/> (tests
    /// evaluate a class with it before the class is unlocked; the monitor never passes it).</param>
    /// <param name="firmwareKey">"2.9", "4.1" … : only the classes checked for that firmware
    /// (<see cref="PositionCoverage.UnlockedFor"/>); null: all unlocked classes (offline).</param>
    public static (bool Verified, string Reason) CheckVocabulary(BlockSource source, BlockMonitor monitor, IReadOnlySet<string>? unlocked = null,
                                                                 string? firmwareKey = null)
    {
        var baseSet = PositionCoverage.UnlockedFor(firmwareKey);
        var gaps = PositionCoverage.Uncovered(source, unlocked is null ? baseSet
            : new HashSet<string>(baseSet.Concat(unlocked), StringComparer.Ordinal));
        if (gaps.Count > 0)
            return (false, $"{gaps.Count} construct(s) outside the verified vocabulary, first: {gaps[0]}");
        if (!monitor.MappingExact)
            return (false, "all constructs are covered, but the code point count differs from the model (" + monitor.MappingInfo + ")");
        // An FB starts network 1 at code point 0, unless the compiler puts an entry prologue in front of it. On
        // every FB checked, the prologue is there when the block accesses a global DB (DB parameters of a call are
        // the exception, outside the vocabulary). The model can only
        // infer a prologue from a count one higher than expected, which an unmodelled extra point would also
        // explain: a covered FB is accepted only when the assumed entry matches this rule.
        // Whole UDT / Struct arguments of a global DB open no prologue (PositionCoverage.ExpectsEntryPrologue). Where the
        // entry is assumed, it must be at least as long as the shortest known prologue: an unmodelled extra point taken for the entry
        // sits elsewhere
        if (source.Info.Type == "FB" && monitor.EntryPointAssumed != PositionCoverage.ExpectsEntryPrologue(source))
            return (false, "all constructs are covered, but the entry point " + (monitor.EntryPointAssumed ? "assumed by the count" : "missing") +
                           " does not match the FB's global DB accesses (ambiguous)");
        if (source.Info.Type == "FB" && monitor.EntryPointAssumed &&
            (monitor.CodePoints.Count < 2 || monitor.CodePoints.OrderBy(c => c).ElementAt(1) < PositionCoverage.MinPrologueEnd))
            return (false, "all constructs are covered, but the assumed entry prologue is shorter than any known one (ambiguous)");
        if (source.Info.Type != "FB" && !monitor.EntryPointAssumed)
            return (false, "all constructs are covered, but the block has no separate entry point 0 (unexpected for an FC/OB)");
        return (true, "every construct is in the verified vocabulary and the code point count is exact");
    }

    /// <summary>"V2.9.9" → "2.9"; null when the version cannot be read.</summary>
    public static string? FirmwareKey(string? firmware) =>
        firmware is not null && Regex.Match(firmware.Trim(), @"^V?(\d+)\.(\d+)(\.\d+)*$") is { Success: true } m ? $"{m.Groups[1].Value}.{m.Groups[2].Value}" : null;

    /// <summary>
    /// Release policy: a release is <b>per firmware</b> (major.minor), not per CPU
    /// type, because not every type can be tested. A firmware tested on one S7-1500 standard CPU is valid for every
    /// S7-1500 <b>standard</b> CPU. Fail-safe CPUs are excluded until they are tested explicitly; they would get a
    /// list of their own. The standard CPU lines are recognised by the letter after the dash of the order number
    /// (6ES7 51x-nL…), an allowlist, so an unknown line is refused:
    /// A standard (1511-1 PN 511-1AK02 tested), C compact (1511C/1512C), D ET 200SP (1512SP-1 PN 512-1DM03 tested),
    /// P ET 200pro, T technology.
    /// Refused: F, S, G, U, J (fail-safe: S7-1500F, ET 200SP F, ET 200pro F, TF, HF), R, H (redundant), any other letter. An S7-1200 (6ES7 21x), a software controller or a
    /// device whose order number cannot be read is not in the family: the same firmware number on another family
    /// is different firmware.
    /// </summary>
    public static bool IsVerifiedCpuFamily(string? orderNumber) =>
        orderNumber is not null && Regex.IsMatch(orderNumber.Trim(), @"^6ES7\s?51\d-\d[ACDPT]", RegexOptions.CultureInvariant);

    /// <summary>True for an S7-1500 fail-safe CPU (6ES7 51x-nF…, -nS… ET 200SP F, -nG… ET 200pro F, -nU… TF,
    /// -nJ… HF).</summary>
    public static bool IsFailSafeCpu(string? orderNumber) =>
        orderNumber is not null && Regex.IsMatch(orderNumber.Trim(), @"^6ES7\s?51\d-\d[FSGUJ]", RegexOptions.CultureInvariant);

    /// <summary>The line letter after the dash of an S7-1500 order number (6ES7 51x-n<b>L</b>…), or null.</summary>
    public static char? CpuLine(string? orderNumber) =>
        orderNumber is not null && Regex.Match(orderNumber.Trim(), @"^6ES7\s?51\d-\d([A-Z])", RegexOptions.CultureInvariant) is { Success: true } m
            ? m.Groups[1].Value[0] : null;

    /// <summary>
    /// Fail-safe CPU lines and firmware (major.minor) qualified <b>in S7-PLCSIM Advanced only</b>. Key
    /// "line letter + firmware", e.g. "F4.1" (S7-1500F) or "U4.1" (TF). Such a CPU is accepted only when
    /// <see cref="SimulatorEvidence.IsSimulated"/> proves the simulator; a real fail-safe CPU stays refused whatever
    /// this list says, and <see cref="AllowUnverifiedFirmware"/> does not change that.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> SimQualifiedFailSafe = new Dictionary<string, string>
    {
        // S7-PLCSIM Advanced V8.0
        ["F4.1"] = "CPU 1511F-1 PN V4.1",
        ["U4.1"] = "CPU 1511TF-1 PN V4.1",
    };

    /// <summary>Throws when monitoring on this CPU family and firmware has not been verified.</summary>
    /// <param name="sim">The simulator markers of the connected device; only needed for fail-safe CPUs, which are
    /// accepted solely in a proven simulation (<see cref="SimQualifiedFailSafe"/>).</param>
    public static void CheckCpu(string? orderNumber, string? firmware, SimulatorEvidence? sim = null)
    {
        if (IsFailSafeCpu(orderNumber))
        {
            bool simulated = sim?.IsSimulated == true;
            if (!simulated)
                throw new MonitorSafetyException(
                    $"CPU type {orderNumber} is a fail-safe CPU. Fail-safe CPUs are qualified in S7-PLCSIM Advanced only and stay " +
                    "refused on real hardware" + (sim is null ? "" : $" ({sim.Describe()})") +
                    ". Refused to protect the CPU.");
            var key = $"{CpuLine(orderNumber)}{FirmwareKey(firmware)}";
            if (!SimQualifiedFailSafe.ContainsKey(key) && !AllowUnverifiedFirmware)
                throw new MonitorSafetyException(
                    $"Simulated fail-safe CPU {orderNumber} firmware {firmware ?? "unknown"} is not qualified yet (qualified: " +
                    (SimQualifiedFailSafe.Count == 0 ? "none" : string.Join(", ", SimQualifiedFailSafe.Keys)) +
                    "). Refused.");
            return;
        }
        if (!IsVerifiedCpuFamily(orderNumber) && !AllowUnverifiedFirmware)
            throw new MonitorSafetyException(
                $"CPU type {orderNumber ?? "unknown"} is not verified for program status monitoring (verified: S7-1500 standard " +
                "CPUs, order number 6ES7 51x-nA/C/D/P/T). Refused to protect the CPU.");
        CheckFirmware(firmware);
    }

    /// <summary>Throws when the firmware is older than <see cref="MinimumFirmware"/> or cannot be read (use
    /// <see cref="CheckCpu"/>, which also checks the CPU family).</summary>
    public static void CheckFirmware(string? firmware)
    {
        if (IsSupportedFirmware(firmware)) return;
        if (AllowUnverifiedFirmware) return;
        throw new MonitorSafetyException(
            $"Firmware {firmware ?? "unknown"} is not supported for program status monitoring (supported: V" +
            $"{MinimumFirmware} and later). Refused to protect the CPU.");
    }

    /// <summary>Set by the caller to request probing with started jobs. Default false.</summary>
    public static bool AllowFastProbe { get; set; }

    /// <summary>Probing with started jobs (faster) is only allowed on request and only on verified firmware V3 or later.</summary>
    public static bool FastProbeAllowed(string? firmware) =>
        AllowFastProbe &&
        FirmwareKey(firmware) is { } k && VerifiedFirmware.ContainsKey(k) && int.Parse(k.Split('.')[0]) >= 3;

    /// <summary>
    /// Validates every address of a watch job before it is sent: each trigger must be a code point the CPU itself
    /// confirmed for this block (probing) and of an allowed kind; each operand address must be one of the forms
    /// seen in TIA traffic. Nothing computed or guessed is ever sent.
    /// </summary>
    public static void CheckLayout(BlockMonitor mon, WatchJobLayout layout)
    {
        var confirmed = mon.CodePoints.ToHashSet();
        foreach (var t in layout.Triggers)
            if (!confirmed.Contains(t.CodePoint))
                throw new MonitorSafetyException($"Code point 0x{t.CodePoint:X} was not confirmed by the CPU for this block. Refused.");
        CheckJob(mon, layout.Triggers.Select(t => t.CodePoint));
        foreach (var o in layout.Operands)
            if (!IsKnownOperandForm(o.Address.Bytes) && !(AllowCapturedForms && IsCapturedTiaForm(o.Address.Bytes)))
                throw new MonitorSafetyException($"Operand address {Convert.ToHexString(o.Address.Bytes)} ({o.Address.Text}) " +
                                                 "is not a verified address form. Refused.");
    }

    /// <summary>The operand address forms the model generates (and TIA uses): I/Q/M bit or byte, global DB, own instance.</summary>
    public static bool IsKnownOperandForm(byte[] a)
    {
        if (a.Length < 2) return false;
        int tag = a[0] & 0xFC, len = (a[0] & 0x03) + 1;
        if (tag is 0x64 or 0x68 or 0x6C or 0x84 or 0x88 or 0x8C) return a.Length == 1 + len;        // I/Q/M
        if ((a[0] & 0xF0) == 0xD0)                                                                   // global DB
        {
            int dl = ((a[0] >> 2) & 0x03) + 1, ol = (a[0] & 0x03) + 1;
            return a.Length == 1 + dl + ol && (a[dl] & 0x03) == 0x02;                              // DB field = n<<2 | 2
        }
        if (tag == 0xF8) return a.Length == 2 + len && a[1] == 0x27;                                 // own instance
        return false;
    }

    /// <summary>
    /// Set only for a simulator host (<see cref="IsSimulatorHost"/>): also accept the further operand forms TIA uses
    /// (<see cref="IsCapturedTiaForm"/>). Fail closed: false.
    /// </summary>
    public static bool AllowCapturedForms { get; set; }

    /// <summary>
    /// The operand address forms TIA Portal V21 sends for the locations of the compiler debug information: Native registers, pointers (offset 0,
    /// byte offset, bit address, slot index), DB volatile/retain/classic (including offset 0), I/Q/M/PI, Local/TsL bytes, S5 timers
    /// and counters. Only the exact byte layouts of <see cref="OperandAddress.FromDebugLocation"/> pass.
    /// </summary>
    public static bool IsCapturedTiaForm(byte[] a)
    {
        if (a.Length < 2) return false;
        int len = (a[0] & 0x03) + 1;
        switch (a[0] & 0xFC)
        {
            case 0x40 or 0x44 or 0x48 or 0x4C or 0x50 or 0x54 or 0x58:                  // Native <kind> <4n + scope>
                return a.Length == 1 + len && (BigEndian(a, 1, len) & 3) is 1 or 2 or 3;
            case 0x64 or 0x68 or 0x6C or 0x70 or 0x84 or 0x88 or 0x8C or 0x90 or 0x98 or 0x9C: // I/Q/M/PI bit or byte, L/TsL byte
                return a.Length == 1 + len;
            case 0xE8:                                                                   // pointer, offset 0
                return a[0] == 0xE8 && a.Length == 2 && IsPointerByte(a[1]);
            case 0xF8:                                                                   // pointer + byte offset
            case 0xF0:                                                                   // pointer + bit address (Bool)
                return a.Length == 2 + len && IsPointerByte(a[1]);
            case 0xE0:                                                                   // pointer [slot register]
                return a[0] == 0xE0 && a.Length == 3 && IsPointerByte(a[1]) && (a[2] & 3) is 1 or 2 or 3;
            case 0xA8:                                                                   // DB, offset 0
                return a.Length == 1 + len && (a[len] & 3) is 0 or 1 or 2;
            case 0xD0 or 0xD4 or 0xD8 or 0xDC:                                           // DB + byte offset
            case 0xC0 or 0xC4 or 0xC8 or 0xCC:                                           // DB + bit address (Bool)
            {
                int dl = ((a[0] >> 2) & 0x03) + 1;
                return a.Length == 1 + dl + len && (a[dl] & 3) is 0 or 1 or 2;
            }
            case 0x1C when a[0] is 0x1E or 0x1F:                                         // S5 timer / counter number
                return (a[1] & 0xFC) == 0x20 && a.Length == 2 + (a[1] & 3) + 1;
        }
        return false;
        static bool IsPointerByte(byte p) => (p & 3) is 2 or 3;
        static uint BigEndian(byte[] x, int at, int n) { uint v = 0; for (int i = 0; i < n; i++) v = (v << 8) | x[at + i]; return v; }
    }

    /// <summary>GRAPH job: one trigger at code point 0 (as TIA does), operands only in verified forms.</summary>
    public static void CheckGraphLayout(WatchJobLayout layout)
    {
        if (layout.Triggers.Any(t => t.CodePoint != 0))
            throw new MonitorSafetyException("A GRAPH job may only use code point 0. Refused.");
        foreach (var o in layout.Operands)
            if (!IsKnownOperandForm(o.Address.Bytes))
                throw new MonitorSafetyException($"Operand address {Convert.ToHexString(o.Address.Bytes)} is not a verified address form. Refused.");
    }

    /// <summary>Throws when a job would use a trigger that is not allowed, or when the mapping is not exact.</summary>
    public static void CheckJob(BlockMonitor mon, IEnumerable<uint> triggers)
    {
        if (!mon.MappingExact)
            throw new MonitorSafetyException("The code point model of this block is not exact, so the kind of each " +
                                             "code point is not known. Refused to protect the CPU.");
        foreach (var cp in triggers)
        {
            string kind = mon.CodePointKinds.TryGetValue(cp, out var k) ? k : "unknown";
            if (!AllowedTriggerKinds.Contains(kind))
                throw new MonitorSafetyException($"Code point 0x{cp:X} is of kind '{kind}', which is not verified as safe " +
                                                 "for a watch job trigger. Refused to protect the CPU.");
        }
    }
}

/// <summary>A monitoring request was refused because it is not verified as safe for the CPU.</summary>
internal sealed class MonitorSafetyException(string message) : Exception(message);
