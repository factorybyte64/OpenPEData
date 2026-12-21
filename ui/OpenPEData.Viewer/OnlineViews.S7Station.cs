using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OpenPEData.Graphics;
using OpenPEData.Online.S7Comm;

namespace OpenPEData.Viewer;

/// <summary>The station of an S7-300/400 CPU as the CPU tells it, without a project: hardware and network drawings,
/// modules, interfaces, properties and system data blocks.</summary>
internal static partial class OnlineViews
{
    /// <summary>A drawing at its size, scrollable, with the refresh bar.</summary>
    public static UIElement S7StationPicture(SceneDrawing? drawing, string empty, Action refresh)
    {
        if (drawing is null) return WithBar(Message(empty), refresh);
        var picture = ScenePainter.Element(drawing);
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        picture.VerticalAlignment = VerticalAlignment.Top;
        picture.Margin = new Thickness(12);
        return WithBar(new ScrollViewer
        {
            Content = picture, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, refresh, $"read {DateTime.Now:HH:mm:ss}");
    }

    static string Hex(int? code) => code is { } c ? "16#" + c.ToString("X4", CultureInfo.InvariantCulture) : "";

    static Dictionary<string, string?> ModuleRow(string where, S7CommStationModule m) => new()
    {
        ["Rack / station"] = where,
        ["Slot"] = m.Position,
        ["Module"] = m.Kind,
        ["Type"] = Hex(m.TypeCode),
        ["Actual type"] = Hex(m.ActualTypeCode),
        ["I address"] = m.Inputs?.ToString() ?? "",
        ["Q address"] = m.Outputs?.ToString() ?? "",
        ["Diagnostics"] = m.DiagnosticAddress?.ToString(CultureInfo.InvariantCulture) ?? "",
        ["State"] = m.State,
        ["Source"] = m.Source,
    };

    /// <summary>All modules: racks first, then the stations of the DP master systems and PROFINET IO systems.</summary>
    internal static List<Dictionary<string, string?>> S7StationModuleRows(S7CommStation station)
    {
        var rows = new List<Dictionary<string, string?>>();
        foreach (var rack in station.Racks)
            rows.AddRange(rack.Modules.Select(m => ModuleRow($"Rack {rack.Number}", m)));
        foreach (var system in station.Subsystems)
            foreach (var d in system.Stations)
            {
                rows.Add(new Dictionary<string, string?>
                {
                    ["Rack / station"] = $"{system.Name}: {d.Number}" + (d.Name.Length > 0 ? " " + d.Name : ""),
                    ["Slot"] = "",
                    ["Module"] = (system.Kind == "PROFINET IO" ? "IO device" : "DP slave") + (d.IpAddress.Length > 0 ? $", {d.IpAddress}" : ""),
                    ["Type"] = "",
                    ["Actual type"] = "",
                    ["I address"] = "",
                    ["Q address"] = "",
                    ["Diagnostics"] = d.DiagnosticAddress?.ToString(CultureInfo.InvariantCulture) ?? "",
                    ["State"] = d.State,
                    ["Source"] = d.Source,
                });
                rows.AddRange(d.Modules.Select(m => ModuleRow($"{system.Name}: {d.Number}", m)));
            }
        return rows;
    }

    internal static List<Dictionary<string, string?>> S7StationInterfaceRows(S7CommStation station) =>
        station.Interfaces.Select(i => new Dictionary<string, string?>
        {
            ["Interface"] = i.Position,
            ["Kind"] = i.Kind,
            ["Address"] = i.Address?.ToString(CultureInfo.InvariantCulture) ?? i.IpAddress,
            ["Transmission rate"] = i.BaudRate,
            ["Highest address"] = i.HighestAddress?.ToString(CultureInfo.InvariantCulture) ?? "",
            ["Subnet mask"] = i.SubnetMask,
            ["Router"] = i.Router,
            ["Device name"] = i.DeviceName,
            ["Source"] = i.Source,
        }).ToList();

    internal static List<Dictionary<string, string?>> S7StationPropertyRows(S7CommStation station) =>
        station.Properties.Select(p => new Dictionary<string, string?>
        {
            ["Group"] = p.Group, ["Property"] = p.Name, ["Value"] = p.Value, ["Source"] = p.Source,
        }).ToList();

    internal static List<Dictionary<string, string?>> S7StationSystemDataRows(S7CommStation station) =>
        station.SystemData.Select(b => new Dictionary<string, string?>
        {
            ["Block"] = "SDB " + b.Number.ToString(CultureInfo.InvariantCulture),
            ["Length"] = b.Length.ToString(CultureInfo.InvariantCulture) + " bytes",
            ["Content read"] = b.Content,
        }).Concat(station.NotDelivered.Select(n => new Dictionary<string, string?>
        {
            ["Block"] = "not delivered", ["Length"] = "", ["Content read"] = n,
        })).ToList();

    public static UIElement S7StationTable(List<Dictionary<string, string?>> rows, string empty, Action refresh) =>
        WithBar(Table(rows, empty), refresh, $"read {DateTime.Now:HH:mm:ss}");
}
