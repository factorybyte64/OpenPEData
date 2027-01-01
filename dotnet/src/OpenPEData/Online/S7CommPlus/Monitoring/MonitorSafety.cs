using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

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

    /// <summary>"V2.9.9" → "2.9"; null when the version cannot be read.</summary>
    public static string? FirmwareKey(string? firmware) =>
        firmware is not null && Regex.Match(firmware.Trim(), @"^V?(\d+)\.(\d+)(\.\d+)*$") is { Success: true } m ? $"{m.Groups[1].Value}.{m.Groups[2].Value}" : null;

    /// <summary>
    /// Release policy: a release is <b>per CPU line and firmware</b> (major.minor), not per CPU type, because not every type
    /// can be tested. The line is read from the order number (<see cref="CpuLine"/>). A firmware tested on one S7-1500
    /// standard CPU is valid for every S7-1500 <b>standard</b> CPU, listed here by line, an allowlist, so an unknown line is
    /// refused: A standard, C compact, D ET 200SP, P ET 200pro, T technology, V ET 200SP technology (1514SP T).
    /// Fail-safe CPUs and software controllers have a list of their own (<see cref="Qualified"/>). Not released: R, H
    /// (redundant), the virtual CPUs 1511V and 1517V (S7-PLCSIM Advanced cannot simulate them) and any
    /// other letter. An S7-1200 (6ES7 21x) or a device whose order number cannot be read is not in the family: the same
    /// firmware number on another family is different firmware.
    /// </summary>
    public static bool IsVerifiedCpuFamily(string? orderNumber) => CpuLine(orderNumber) is "A" or "C" or "D" or "P" or "T" or "V";

    /// <summary>True for a fail-safe CPU. S7-1500 family: lines F, S (ET 200SP F), G (ET 200pro F), U (TF),
    /// W (ET 200SP TF), J (HF), VF (1511VF, 1517VF), DF (drive controller), PCF and PCU (software controller F and TF); and for
    /// an S7-1200 fail-safe CPU (1212FC, 1214FC, 1215FC), whose second letter after the dash is F (6ES7 21x-nxF…).</summary>
    public static bool IsFailSafeCpu(string? orderNumber) =>
        CpuLine(orderNumber) is "F" or "S" or "G" or "U" or "W" or "J" or "VF" or "DF" or "PCF" or "PCU" ||
        (orderNumber is not null && Regex.IsMatch(orderNumber.Trim(), @"^6(?:ES7|AG1|AG2)\s?21\d-\d[A-Z]F", RegexOptions.CultureInvariant));

    /// <summary>
    /// The CPU line of an order number of the S7-1500 family, or null: the letter after the dash (6ES7 51x-n<b>L</b>…), with
    /// "V" in front for the virtual CPUs (6ES7 58x); "DF" for the drive controllers (6ES7 615), which are all fail-safe;
    /// "PC" for the software controllers (6ES7 672, 677), "PCF" for F and "PCU" for TF. The SIPLUS types
    /// (6AG1, 6AG2) belong to the line of the type they are derived from.
    /// </summary>
    public static string? CpuLine(string? orderNumber)
    {
        if (orderNumber is null || Regex.Match(orderNumber.Trim(), @"^6(?:ES7|AG1|AG2)\s?(51\d|58\d|615|672|677)-\d([A-Z])", RegexOptions.CultureInvariant) is not { Success: true } m) return null;
        string letter = m.Groups[2].Value;
        return m.Groups[1].Value switch
        {
            "615" => "DF",
            "672" or "677" => letter switch { "F" or "S" => "PCF", "U" or "W" => "PCU", _ => "PC" },
            ['5', '8', _] => "V" + letter,
            _ => letter,
        };
    }

    /// <summary>
    /// Fail-safe CPUs and software controllers: lines and firmware (major.minor) whose program status was tested in
    /// S7-PLCSIM Advanced. Key "line + firmware" (<see cref="CpuLine"/>), e.g. "F4.1" (S7-1500F) or "U4.1" (TF). A release is
    /// valid for the simulation and for real CPUs of that line and firmware; everything else of these lines is refused. It
    /// covers the program status only: writing to a real fail-safe CPU stays refused
    /// (<see cref="S7CommPlusConnection.WriteValuesAsync"/>). The HF CPU was tested as a single CPU: the simulation has no
    /// redundant operation.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Qualified = new Dictionary<string, string>
    {
        // F4.1 and U4.1: S7-PLCSIM Advanced V8.0; all others: V9.0
        ["F2.5"] = "CPU 1511F-1 PN V2.5 (S7-PLCSIM Advanced)",
        ["F2.6"] = "CPU 1511F-1 PN V2.6 (S7-PLCSIM Advanced)",
        ["F2.8"] = "CPU 1511F-1 PN V2.8 (S7-PLCSIM Advanced)",
        ["F2.9"] = "CPU 1511F-1 PN V2.9 (S7-PLCSIM Advanced)",
        ["F3.0"] = "CPU 1511F-1 PN V3.0 (S7-PLCSIM Advanced)",
        ["F3.1"] = "CPU 1511F-1 PN V3.1 (S7-PLCSIM Advanced)",
        ["F4.0"] = "CPU 1511F-1 PN V4.0 (S7-PLCSIM Advanced)",
        ["F4.1"] = "CPU 1511F-1 PN V4.1 (S7-PLCSIM Advanced)",
        ["F4.2"] = "CPU 1511F-1 PN V4.2 (S7-PLCSIM Advanced)",
        ["U2.5"] = "CPU 1511TF-1 PN V2.5 (S7-PLCSIM Advanced)",
        ["U2.6"] = "CPU 1511TF-1 PN V2.6 (S7-PLCSIM Advanced)",
        ["U2.8"] = "CPU 1511TF-1 PN V2.8 (S7-PLCSIM Advanced)",
        ["U2.9"] = "CPU 1511TF-1 PN V2.9 (S7-PLCSIM Advanced)",
        ["U3.0"] = "CPU 1511TF-1 PN V3.0 (S7-PLCSIM Advanced)",
        ["U3.1"] = "CPU 1511TF-1 PN V3.1 (S7-PLCSIM Advanced)",
        ["U4.0"] = "CPU 1511TF-1 PN V4.0 (S7-PLCSIM Advanced)",
        ["U4.1"] = "CPU 1511TF-1 PN V4.1 (S7-PLCSIM Advanced)",
        ["U4.2"] = "CPU 1511TF-1 PN V4.2 (S7-PLCSIM Advanced)",
        ["S2.5"] = "CPU 1512SP F-1 PN V2.5 (S7-PLCSIM Advanced)",
        ["S2.6"] = "CPU 1512SP F-1 PN V2.6 (S7-PLCSIM Advanced)",
        ["S2.8"] = "CPU 1512SP F-1 PN V2.8 (S7-PLCSIM Advanced)",
        ["S2.9"] = "CPU 1512SP F-1 PN V2.9 (S7-PLCSIM Advanced)",
        ["S3.0"] = "CPU 1512SP F-1 PN V3.0 (S7-PLCSIM Advanced)",
        ["S3.1"] = "CPU 1512SP F-1 PN V3.1 (S7-PLCSIM Advanced)",
        ["S4.0"] = "CPU 1512SP F-1 PN V4.0 (S7-PLCSIM Advanced)",
        ["S4.1"] = "CPU 1512SP F-1 PN V4.1 (S7-PLCSIM Advanced)",
        ["S4.2"] = "CPU 1512SP F-1 PN V4.2 (S7-PLCSIM Advanced)",
        ["G2.5"] = "CPU 1516pro F-2 PN V2.5 (S7-PLCSIM Advanced)",
        ["G2.6"] = "CPU 1516pro F-2 PN V2.6 (S7-PLCSIM Advanced)",
        ["G2.8"] = "CPU 1513pro F-2 PN V2.8 (S7-PLCSIM Advanced)",
        ["G2.9"] = "CPU 1513pro F-2 PN V2.9 (S7-PLCSIM Advanced)",
        ["G3.1"] = "CPU 1513pro F-2 PN V3.1 (S7-PLCSIM Advanced)",
        ["G4.0"] = "CPU 1513pro F-2 PN V4.0 (S7-PLCSIM Advanced)",
        ["G4.1"] = "CPU 1513pro F-2 PN V4.1 (S7-PLCSIM Advanced)",
        ["G4.2"] = "CPU 1513pro F-2 PN V4.2 (S7-PLCSIM Advanced)",
        ["J2.9"] = "CPU 1518HF-4 PN V2.9 (S7-PLCSIM Advanced)",
        ["J3.0"] = "CPU 1518HF-4 PN V3.0 (S7-PLCSIM Advanced)",
        ["J3.1"] = "CPU 1518HF-4 PN V3.1 (S7-PLCSIM Advanced)",
        ["J4.0"] = "CPU 1518HF-4 PN V4.0 (S7-PLCSIM Advanced)",
        ["J4.1"] = "CPU 1518HF-4 PN V4.1 (S7-PLCSIM Advanced)",
        ["J4.2"] = "CPU 1518HF-4 PN V4.2 (S7-PLCSIM Advanced)",
        ["W3.0"] = "CPU 1514SP TF-2 PN V3.0 (S7-PLCSIM Advanced)",
        ["W3.1"] = "CPU 1514SP TF-2 PN V3.1 (S7-PLCSIM Advanced)",
        ["W4.0"] = "CPU 1514SP TF-2 PN V4.0 (S7-PLCSIM Advanced)",
        ["W4.1"] = "CPU 1514SP TF-2 PN V4.1 (S7-PLCSIM Advanced)",
        ["W4.2"] = "CPU 1514SP TF-2 PN V4.2 (S7-PLCSIM Advanced)",
        ["DF2.8"] = "CPU 1504D TF V2.8 (S7-PLCSIM Advanced)",
        ["DF2.9"] = "CPU 1504D TF V2.9 (S7-PLCSIM Advanced)",
        ["DF3.0"] = "CPU 1504D TF V3.0 (S7-PLCSIM Advanced)",
        ["DF3.1"] = "CPU 1504D TF V3.1 (S7-PLCSIM Advanced)",
        ["DF4.2"] = "CPU 1504D TF V4.2 (S7-PLCSIM Advanced)",
        ["PC30.0"] = "CPU 1507S V30.0 (S7-PLCSIM Advanced)",
        ["PC30.1"] = "CPU 1507S V30.1 (S7-PLCSIM Advanced)",
        ["PC31.1"] = "CPU 1507S V31.1 (S7-PLCSIM Advanced)",
        ["PC40.0"] = "CPU 1507S V40.0 (S7-PLCSIM Advanced)",
        ["PC40.1"] = "CPU 1507S V40.1 (S7-PLCSIM Advanced)",
        ["PC40.2"] = "CPU 1507S V40.2 (S7-PLCSIM Advanced)",
        ["PCF30.0"] = "CPU 1507S F V30.0 (S7-PLCSIM Advanced)",
        ["PCF30.1"] = "CPU 1507S F V30.1 (S7-PLCSIM Advanced)",
        ["PCF31.1"] = "CPU 1507S F V31.1 (S7-PLCSIM Advanced)",
        ["PCF40.0"] = "CPU 1507S F V40.0 (S7-PLCSIM Advanced)",
        ["PCF40.1"] = "CPU 1507S F V40.1 (S7-PLCSIM Advanced)",
        ["PCF40.2"] = "CPU 1507S F V40.2 (S7-PLCSIM Advanced)",
        ["PCU30.0"] = "CPU 1508S TF V30.0 (S7-PLCSIM Advanced)",
        ["PCU30.1"] = "CPU 1508S TF V30.1 (S7-PLCSIM Advanced)",
        ["PCU31.1"] = "CPU 1508S TF V31.1 (S7-PLCSIM Advanced)",
        ["PCU40.1"] = "CPU 1508S TF V40.1 (S7-PLCSIM Advanced)",
        ["PCU40.2"] = "CPU 1508S TF V40.2 (S7-PLCSIM Advanced)",
    };

    /// <summary>The entry of <see cref="Qualified"/> for a fail-safe CPU or a software controller; null for every other CPU.</summary>
    public static string? QualifiedEvidence(string? orderNumber, string? firmware) =>
        Qualified.TryGetValue($"{CpuLine(orderNumber)}{FirmwareKey(firmware)}", out var e) ? e : null;

    /// <summary>Throws when monitoring on this CPU family and firmware has not been verified.</summary>
    /// <param name="sim">The simulator markers of the connected device; only needed for a fail-safe CPU that is not in
    /// <see cref="Qualified"/>: <see cref="AllowUnverifiedFirmware"/> applies to it in a proven simulation only.</param>
    public static void CheckCpu(string? orderNumber, string? firmware, SimulatorEvidence? sim = null)
    {
        if (IsFailSafeCpu(orderNumber))
        {
            if (QualifiedEvidence(orderNumber, firmware) is not null || (AllowUnverifiedFirmware && sim?.IsSimulated == true)) return;
            throw new MonitorSafetyException(
                $"Fail-safe CPU {orderNumber} with firmware {firmware ?? "unknown"} is not verified for program status monitoring " +
                $"(verified for this CPU line: {VerifiedFirmwareOf(CpuLine(orderNumber))}). Refused to protect the CPU.");
        }
        if (CpuLine(orderNumber) == "PC")
        {
            if (QualifiedEvidence(orderNumber, firmware) is not null || AllowUnverifiedFirmware) return;
            throw new MonitorSafetyException(
                $"Software controller {orderNumber} with firmware {firmware ?? "unknown"} is not verified for program status " +
                $"monitoring (verified: {VerifiedFirmwareOf("PC")}). Refused to protect the CPU.");
        }
        if (!IsVerifiedCpuFamily(orderNumber) && !AllowUnverifiedFirmware)
            throw new MonitorSafetyException(
                $"CPU type {orderNumber ?? "unknown"} is not verified for program status monitoring (verified: S7-1500 standard " +
                "CPUs, order number 6ES7 51x-nA/C/D/P/T/V). Refused to protect the CPU.");
        CheckFirmware(firmware);
    }

    /// <summary>The firmware versions of a line in <see cref="Qualified"/>, "none" when there are none.</summary>
    static string VerifiedFirmwareOf(string? line)
    {
        var versions = Qualified.Keys.Where(k => k.StartsWith(line ?? "?", StringComparison.Ordinal) && char.IsDigit(k[line!.Length]))
            .Select(k => "V" + k[line!.Length..]).ToList();
        return versions.Count == 0 ? "none" : string.Join(", ", versions);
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

}

/// <summary>A monitoring request was refused because it is not verified as safe for the CPU.</summary>
internal sealed class MonitorSafetyException(string message) : Exception(message);
