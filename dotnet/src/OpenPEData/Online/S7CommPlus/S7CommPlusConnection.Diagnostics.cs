using OpenPEData.Online.S7CommPlus.Diagnostics;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>A pending alarm of the CPU.</summary>
/// <param name="AlarmId">Identification of the alarm.</param>
/// <param name="ComingUtc">When it came (UTC); null when unknown.</param>
/// <param name="Text">Alarm text of the CPU.</param>
/// <param name="Source">The module or object the alarm is about.</param>
/// <param name="Info">Additional text; empty when there is none.</param>
/// <param name="EventId">Event number; null when the alarm has none.</param>
/// <param name="Priority">Priority; null when unknown.</param>
public sealed record OnlineAlarm(ulong AlarmId, DateTime? ComingUtc, string Text, string Source, string Info, int? EventId, int? Priority);

/// <summary>A module or other object of the hardware configuration in the CPU, with its state.</summary>
/// <param name="Name">Name.</param>
/// <param name="HardwareId">Hardware identifier; null when the object has none.</param>
/// <param name="HasFault">The object reports a problem of its own.</param>
/// <param name="State">State as text; empty when the object reports none.</param>
/// <param name="OrderNumber">Order number; null when unknown.</param>
/// <param name="SerialNumber">Serial number; null when unknown.</param>
/// <param name="Firmware">Firmware version; null when unknown.</param>
/// <param name="Children">The objects below it.</param>
public sealed record OnlineModule(string Name, int? HardwareId, bool HasFault, string State, string? OrderNumber, string? SerialNumber,
    string? Firmware, IReadOnlyList<OnlineModule> Children);

/// <summary>A port of the PROFINET interface.</summary>
/// <param name="Name">Port name.</param>
/// <param name="LinkUp">The link is up.</param>
/// <param name="Medium">Medium and speed as text.</param>
/// <param name="Neighbours">Neighbouring devices and ports.</param>
public sealed record OnlinePort(string Name, bool LinkUp, string Medium, IReadOnlyList<string> Neighbours);

/// <summary>The PROFINET interface of the CPU.</summary>
/// <param name="StationName">PROFINET device name.</param>
/// <param name="MacAddress">MAC address.</param>
/// <param name="IpAddress">IP address.</param>
/// <param name="SubnetMask">Subnet mask.</param>
/// <param name="Router">Router address.</param>
/// <param name="Ports">The ports.</param>
public sealed record OnlineProfinetInterface(string? StationName, string? MacAddress, string? IpAddress, string? SubnetMask, string? Router,
    IReadOnlyList<OnlinePort> Ports);

public sealed partial class S7CommPlusConnection
{
    /// <summary>Reads the pending alarms with the texts of the CPU.</summary>
    /// <param name="german">German texts in place of English ones, where the CPU has them.</param>
    public Task<IReadOnlyList<OnlineAlarm>> ReadAlarmsAsync(bool german = false, CancellationToken cancellationToken = default) =>
        RunAsync("read the alarms", async ct =>
        {
            int lcid = Lcid(TextLanguage) ?? (german ? 0x0407 : 0x0409);
            var alarms = await _client.ReadActiveAlarmsAsync(ct).ConfigureAwait(false);
            return (IReadOnlyList<OnlineAlarm>)alarms.Select(a =>
            {
                var lines = (a.FormattedText(2, lcid) ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
                return new OnlineAlarm(a.AlarmId, a.ComingUtc, lines.FirstOrDefault() ?? "", lines.Skip(1).FirstOrDefault(l => l.Length > 0) ?? "",
                    a.FormattedText(1, lcid) ?? "", a.EventId, a.Priority);
            }).ToList();
        }, cancellationToken);

    /// <summary>Reads the hardware configuration in the CPU as a tree, with the state and identification of every module.</summary>
    public Task<OnlineModule> ReadHardwareAsync(CancellationToken cancellationToken = default) =>
        RunAsync("read the hardware", async ct =>
        {
            static OnlineModule Convert(HwNode n) => new(n.Name, n.HardwareId is > 0 ? n.HardwareId : null, n.HasFault,
                n.State is { } s ? (n.HasFault ? $"{s.MaintenanceText}; IO state: {s.IoStateText}" : "ok") : "",
                n.Ident is { OrderNumber.Length: > 0 } i ? i.OrderNumber : null, n.Ident is { SerialNumber.Length: > 0 } j ? j.SerialNumber : null,
                n.Ident?.Firmware is { Length: > 0 } fw ? fw : null, [.. n.Children.Select(Convert)]);
            return Convert(await _client.ReadHardwareTreeAsync(true, ct).ConfigureAwait(false));
        }, cancellationToken);

    /// <summary>Reads the PROFINET interface of the CPU with its ports and their neighbours; null when the CPU does not report it.</summary>
    public Task<OnlineProfinetInterface?> ReadProfinetInterfaceAsync(CancellationToken cancellationToken = default) =>
        RunAsync("read the PROFINET interface", async ct =>
        {
            var pn = await _client.ReadPnInterfaceAsync(ct: ct).ConfigureAwait(false);
            return pn is null ? null : new OnlineProfinetInterface(pn.StationName, pn.Mac, pn.Ip, pn.Mask, pn.Gateway,
                [.. pn.Ports.Select(p => new OnlinePort(p.Name, p.LinkUp, p.MauText, [.. p.Peers]))]);
        }, cancellationToken);
}
