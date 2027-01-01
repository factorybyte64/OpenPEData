using System.Globalization;
using System.Windows;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>The hardware configuration a CPU holds: tables of the station, of a device and of a module.</summary>
internal static partial class OnlineViews
{
    static string Number(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "";

    static Dictionary<string, string?> ConfigurationRow(string station, HardwareModule m) => new()
    {
        ["Station"] = station,
        ["Slot"] = m.Position,
        ["Module"] = m.Name,
        ["Type"] = m.TypeName,
        ["Article number"] = m.OrderNumber,
        ["Firmware"] = m.Firmware,
        ["I address"] = m.Inputs?.ToString() ?? "",
        ["Q address"] = m.Outputs?.ToString() ?? "",
        ["HW identifier"] = Number(m.HardwareId),
        ["Comment"] = m.Comment,
    };

    static Dictionary<string, string?> ConfigurationRow(string station, HardwareRack r) => ConfigurationRow(station,
        new HardwareModule { Name = r.Name, TypeName = "Rack", OrderNumber = r.OrderNumber, HardwareId = r.HardwareId });

    /// <summary>The racks and modules of the central station, then those of the devices.</summary>
    internal static List<Dictionary<string, string?>> ConfigurationModuleRows(HardwareConfiguration c) =>
        [.. c.Racks.Select(r => ConfigurationRow(c.StationName, r)), .. ConfigurationModuleRows(c.StationName, c.Modules),
            .. c.IoSystems.SelectMany(s => s.Devices).SelectMany(d => (IEnumerable<Dictionary<string, string?>>)
                [.. d.Rack is { } rack ? [ConfigurationRow(d.Name, rack)] : Array.Empty<Dictionary<string, string?>>(), .. ConfigurationModuleRows(d.Name, d.Modules)])];

    internal static List<Dictionary<string, string?>> ConfigurationModuleRows(string station, IEnumerable<HardwareModule> modules) =>
        [.. modules.SelectMany(m => m.WithSubmodules()).Select(m => ConfigurationRow(station, m))];

    internal static List<Dictionary<string, string?>> ConfigurationDeviceRows(IEnumerable<HardwareIoSystem> systems) =>
        [.. systems.SelectMany(s => s.Devices.Select(d => new Dictionary<string, string?>
        {
            ["IO system"] = s.Name,
            ["Bus"] = s.Kind,
            ["Number"] = Number(d.Number),
            ["Device"] = d.Name,
            ["Type"] = d.TypeName,
            ["Address"] = d.Network.ProfibusAddress is { } a ? Number(a) : d.Network.IpAddress,
            ["Subnet mask"] = d.Network.SubnetMask,
            ["Router"] = d.Network.Router,
            ["PROFINET device name"] = d.Network.DeviceName,
            ["Device description"] = d.GsdFile,
            ["HW identifier"] = Number(d.HardwareId),
            ["Comment"] = d.Comment,
        }))];

    internal static List<Dictionary<string, string?>> ConfigurationInterfaceRows(HardwareConfiguration c) =>
        [.. c.Modules.SelectMany(m => m.WithSubmodules()).Where(m => m.Network is not null).Select(m => new Dictionary<string, string?>
        {
            ["Position"] = m.Position,
            ["Interface"] = m.Name,
            ["Bus"] = m.Network!.Kind,
            ["Address"] = m.Network.ProfibusAddress is { } a ? Number(a) : m.Network.IpAddress,
            ["Subnet mask"] = m.Network.SubnetMask,
            ["Router"] = m.Network.Router,
            ["PROFINET device name"] = m.Network.DeviceName,
            ["Subnet"] = m.Network.Subnet,
            ["Subnet ID"] = c.Subnets.FirstOrDefault(s => s.Name == m.Network.Subnet)?.SubnetId ?? "",
        })];

    /// <summary>The subnets with their parameters: a row for each parameter, one row for a subnet without parameters.</summary>
    internal static List<Dictionary<string, string?>> ConfigurationSubnetRows(HardwareConfiguration c) =>
        [.. c.Subnets.SelectMany(s => s.Parameters.Count == 0 ? [Row(s, null)] : s.Parameters.Select(p => Row(s, p)))];

    static Dictionary<string, string?> Row(HardwareSubnet s, HardwareParameter? p) => new()
    {
        ["Subnet"] = s.Name, ["Type"] = s.Kind, ["Subnet ID"] = s.SubnetId, ["Interface"] = s.Interface,
        ["Parameter"] = p?.Name, ["Value"] = p is null ? null : p.Value + (p.Unit.Length > 0 ? " " + p.Unit : ""),
    };

    internal static List<Dictionary<string, string?>> ConfigurationTopologyRows(HardwareConfiguration c) =>
        [.. c.Topology.Select(l => new Dictionary<string, string?>
        {
            ["Station"] = l.Station, ["Port"] = l.Port, ["Partner station"] = l.PartnerStation, ["Partner port"] = l.PartnerPort,
        })];

    internal static List<Dictionary<string, string?>> ConfigurationConnectionRows(HardwareConfiguration c) =>
        [.. c.Connections.Select(x => new Dictionary<string, string?>
        {
            ["Connection"] = x.Name,
            ["Type"] = x.Kind,
            ["Local ID"] = x.LocalId is { } id ? "16#" + id.ToString("X", CultureInfo.InvariantCulture) : "",
            ["Active connection establishment"] = x.Active is { } active ? active ? "Yes" : "No" : "",
            ["Local interface"] = x.LocalInterface,
            ["Local address"] = x.LocalAddress,
            ["Local port or TSAP"] = x.LocalPort,
            ["Partner address"] = x.PartnerAddress,
            ["Partner port or TSAP"] = x.PartnerPort,
            ["Router"] = x.Gateway,
            ["Partner subnet ID"] = x.PartnerSubnetId,
            ["Subnet ID"] = x.SubnetId,
        })];

    internal static List<Dictionary<string, string?>> ConfigurationRouteRows(HardwareConfiguration c) =>
        [.. c.Routes.Select(r => new Dictionary<string, string?>
        {
            ["Module"] = r.Module, ["Subnet ID"] = r.SubnetId, ["Subnet"] = r.Subnet, ["Interface"] = r.Interface, ["Router"] = r.Gateway.Length > 0 ? r.Gateway : "connected directly",
        })];

    internal static List<Dictionary<string, string?>> ConfigurationTechnologyRows(IEnumerable<HardwareTechnologyObject> objects) =>
        [.. objects.Select(o => new Dictionary<string, string?>
        {
            ["Name"] = o.Name, ["Type"] = o.TypeName, ["Data block"] = "DB" + Number(o.Number), ["Assigned objects"] = string.Join(", ", o.AssignedObjects),
        })];

    /// <summary>The settings in the order of the text output: each group once, at the place of its first setting.</summary>
    internal static List<Dictionary<string, string?>> ConfigurationParameterRows(IEnumerable<HardwareParameter> parameters) =>
        [.. parameters.GroupBy(p => (p.Group, p.LayoutVersion)).SelectMany(g => g).Select(p => new Dictionary<string, string?>
        {
            ["Group"] = p.Group, ["Parameter"] = p.Name, ["Value"] = p.Value + (p.Unit.Length > 0 ? " " + p.Unit : "") + (p.LayoutVersion.Length > 0 ? " (not certain)" : ""),
        })];

    /// <summary>The records whose meaning is not or only partly known, with their bytes.</summary>
    internal static List<Dictionary<string, string?>> ConfigurationRecordRows(IEnumerable<HardwareRecord> records) =>
        [.. records.Where(r => r.State != HardwareRecordState.Decoded || r.LayoutVersion.Length > 0).Select(r => new Dictionary<string, string?>
        {
            ["Record"] = Number(r.Number),
            ["State"] = r.LayoutVersion.Length > 0 ? "layout of firmware " + r.LayoutVersion : r.State switch { HardwareRecordState.Partly => "partly in plain text", HardwareRecordState.Encrypted => "encrypted, not in plain text", _ => "not in plain text" },
            ["Length"] = r.Data.Length.ToString(CultureInfo.InvariantCulture) + " bytes",
            ["Bytes"] = r.ToHex(),
        })];

    /// <summary>The general properties of a module, an interface or a device.</summary>
    internal static List<Dictionary<string, string?>> ConfigurationPropertyRows(object item)
    {
        var rows = new List<Dictionary<string, string?>>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) rows.Add(new() { ["Property"] = name, ["Value"] = value });
        }
        void Network(HardwareNetworkSettings? n)
        {
            if (n is null) return;
            Add("Subnet", n.Subnet);
            Add("PROFIBUS address", Number(n.ProfibusAddress));
            Add("IP address", n.IpAddress);
            Add("Subnet mask", n.SubnetMask);
            Add("Router", n.Router);
            Add("PROFINET device name", n.DeviceName);
        }
        switch (item)
        {
            case HardwareModule m:
                Add("Name", m.Name);
                Add("Type", m.TypeName);
                Add("Article number", m.OrderNumber);
                Add("Firmware", m.Firmware);
                Add("Slot", m.Position);
                Add("I address", m.Inputs?.ToString());
                Add("Q address", m.Outputs?.ToString());
                Network(m.Network);
                Add("HW identifier", Number(m.HardwareId));
                Add("Comment", m.Comment);
                break;
            case HardwareDevice d:
                Add("Name", d.Name);
                Add("Station", d.StationName);
                Add("Type", d.TypeName);
                Add("Device number", d.Network.ProfibusAddress is null ? Number(d.Number) : "");
                Network(d.Network);
                Add("Vendor ID", d.VendorId is { } v ? "16#" + v.ToString("X4", CultureInfo.InvariantCulture) : "");
                Add(d.VendorId is null ? "Ident number" : "Device ID", d.DeviceId is { } i ? "16#" + i.ToString("X4", CultureInfo.InvariantCulture) : "");
                Add("Device description", d.GsdFile);
                Add("HW identifier", Number(d.HardwareId));
                Add("Comment", d.Comment);
                Add("Rack", d.Rack is { } r ? r.OrderNumber.Length > 0 ? $"{r.Name}, {r.OrderNumber}" : r.Name : "");
                break;
        }
        return rows;
    }

    /// <summary>The lists of a hardware configuration that have entries, in the order of the tabs.</summary>
    internal static IEnumerable<(string Header, List<Dictionary<string, string?>> Rows)> ConfigurationLists(HardwareConfiguration c) =>
        new (string Header, List<Dictionary<string, string?>> Rows)[]
        {
            ("Modules", ConfigurationModuleRows(c)), ("Devices", ConfigurationDeviceRows(c.IoSystems)), ("Interfaces", ConfigurationInterfaceRows(c)),
            ("Subnets", ConfigurationSubnetRows(c)), ("Connections", ConfigurationConnectionRows(c)), ("Topology", ConfigurationTopologyRows(c)),
            ("Routing", ConfigurationRouteRows(c)), ("Technology objects", ConfigurationTechnologyRows(c.TechnologyObjects)),
        }.Where(l => l.Rows.Count > 0);

    /// <summary>A table of the compiled configuration of the project, with the time it was compiled.</summary>
    public static UIElement CompiledTable(List<Dictionary<string, string?>> rows, string empty, HardwareLoadData? data)
    {
        var table = Table(rows, empty);
        if (data?.CompiledUtc is not { } time) return table;
        var note = Message($"Compiled {time.ToLocalTime():yyyy-MM-dd HH:mm}. Later changes of the hardware configuration are not included."
            + (data.ChangedModules.Count > 0 ? $" Changed since then: {string.Join(", ", data.ChangedModules)}." : ""));
        ((FrameworkElement)note).Margin = new Thickness(8, 6, 8, 6);
        var panel = new System.Windows.Controls.DockPanel();
        System.Windows.Controls.DockPanel.SetDock(note, System.Windows.Controls.Dock.Top);
        panel.Children.Add(note);
        panel.Children.Add(table);
        return panel;
    }

    public static UIElement ConfigurationTable(List<Dictionary<string, string?>> rows, string empty, Action refresh, DateTime read) =>
        WithBar(Table(rows, empty), refresh, $"read {read:HH:mm:ss}");
}
