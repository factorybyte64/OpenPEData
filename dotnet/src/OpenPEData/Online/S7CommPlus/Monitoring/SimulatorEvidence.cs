using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>
/// What the device itself says about being S7-PLCSIM Advanced rather than real hardware. Writing to a fail-safe CPU and
/// the program status of an unverified one are for the simulator only and must never reach a real CPU: the address alone
/// (<see cref="MonitorSafety.IsSimulatorHost"/>) is not enough, because a real CPU can be given a link-local
/// address. Every marker below has to agree:
/// <list type="bullet">
/// <item>the host is a literal address on the PLCSIM virtual adapter range 169.254.0.0/16;</item>
/// <item>the CPU reports hardware version 0;</item>
/// <item>the load memory has a total size of 0 (no memory card; real CPUs report the card size);</item>
/// <item>the PROFINET MAC address is locally administered (bit 0x02 of the first octet: simulated 02-A9-FE-…;
///   a real CPU has a burnt-in Siemens address, e.g. EC-1C-5D-…, which never has the bit set).</item>
/// </list>
/// A marker that cannot be read counts as "real CPU" (fail closed).
/// </summary>
internal sealed record SimulatorEvidence(string? Host, int? HardwareVersion, long? LoadMemoryTotal, string? Mac)
{
    /// <summary>True only when every marker says "simulator".</summary>
    public bool IsSimulated =>
        MonitorSafety.IsSimulatorHost(Host) && HardwareVersion == 0 && LoadMemoryTotal == 0 && IsLocallyAdministered(Mac);

    /// <summary>A short text for logs and refusals.</summary>
    public string Describe() =>
        $"host {Host ?? "?"}, hardware version {HardwareVersion?.ToString(CultureInfo.InvariantCulture) ?? "?"}, " +
        $"load memory {LoadMemoryTotal?.ToString(CultureInfo.InvariantCulture) ?? "?"} bytes, MAC {Mac ?? "?"} => " +
        (IsSimulated ? "S7-PLCSIM Advanced" : "real CPU (or not provably simulated)");

    /// <summary>True for a MAC address like "02-A9-FE-00-00-10" whose first octet has the locally administered bit.</summary>
    public static bool IsLocallyAdministered(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return false;
        var parts = mac.Trim().Split('-', ':');
        if (parts.Length != 6) return false;
        foreach (var p in parts)
            if (p.Length != 2 || !byte.TryParse(p, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) return false;
        return (byte.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 0x02) != 0;
    }

    /// <summary>The markers to pass to <see cref="MonitorSafety.CheckCpu"/>: read only for a fail-safe CPU, null otherwise.</summary>
    public static async Task<SimulatorEvidence?> ForCheckAsync(S7CommPlusClient client, string host, CpuStatus cpu,
        CancellationToken ct = default) =>
        MonitorSafety.IsFailSafeCpu(cpu.OrderNumber) ? await ReadAsync(client, host, cpu, ct).ConfigureAwait(false) : null;

    /// <summary>
    /// Read the markers (read-only: CPU status, load memory size, PROFINET interface record). A read that fails leaves
    /// its marker unknown, which makes <see cref="IsSimulated"/> false.
    /// </summary>
    public static async Task<SimulatorEvidence> ReadAsync(S7CommPlusClient client, string host, CpuStatus? status = null,
        CancellationToken ct = default)
    {
        int? hw = null;
        long? load = null;
        string? mac = null;
        try { hw = (status ?? await client.ReadCpuStatusAsync(ct).ConfigureAwait(false)).HardwareVersion; } catch (Exception) when (!ct.IsCancellationRequested) { }
        try { var d = await client.ReadCpuDiagInfoAsync(ct).ConfigureAwait(false); load = d.LoadMemory.Total < 0 ? null : d.LoadMemory.Total; }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        try { mac = (await client.ReadPnInterfaceAsync(ct: ct).ConfigureAwait(false))?.Mac; } catch (Exception) when (!ct.IsCancellationRequested) { }
        return new SimulatorEvidence(host, hw, load, mac);
    }
}
