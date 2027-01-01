using System.Text;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The hardware configuration as an indented text.</summary>
internal static class HardwareText
{
    public static string Write(HardwareConfiguration c, bool parameters)
    {
        var t = new StringBuilder();
        Line(t, 0, c.StationName.Length > 0 ? c.StationName : "Station", c.StationType, Quote(c.Comment));
        foreach (var r in c.Racks) Rack(t, 1, r);
        foreach (var m in c.Modules) Module(t, 1, m, parameters);
        foreach (var s in c.IoSystems)
        {
            Line(t, 1, $"{(s.Kind.Length > 0 ? s.Kind + " system" : "IO system (bus type not delivered)")} {s.Name} ({s.Number})", s.Controller.Length > 0 ? "controller " + s.Controller : "", Id(s.HardwareId), Quote(s.Comment));
            if (parameters) Details(t, 2, s.Parameters, s.Records);
            foreach (var d in s.Devices)
            {
                Line(t, 2, $"{d.Number}  {d.Name}", d.TypeName, Network(d.Network), d.VendorId is { } v && d.DeviceId is { } i ? $"vendor 0x{v:X4} device 0x{i:X4}"
                    : d.DeviceId is { } n ? $"ident 0x{n:X4}" : "", d.GsdFile, Id(d.HardwareId), Quote(d.Comment));
                if (parameters) Details(t, 3, d.Parameters, d.Records);
                if (d.Rack is { } rack) Rack(t, 3, rack);
                foreach (var m in d.Modules) Module(t, 3, m, parameters);
            }
        }
        Section(t, "Subnets", c.Subnets, s =>
        {
            Line(t, 2, s.Name, s.Kind, s.SubnetId, s.Interface);
            if (parameters) Details(t, 3, s.Parameters, []);
        });
        Section(t, "Topology", c.Topology, l => Line(t, 2, $"{l.Station} {l.Port} - {l.PartnerStation} {l.PartnerPort}"));
        Section(t, "Connections", c.Connections, x => Line(t, 2, x.Name, x.Kind, x.LocalId is { } id ? $"ID 16#{id:X}" : "",
            string.Join(" - ", new[] { Join(x.LocalInterface, x.LocalAddress, x.LocalPort), Join(x.PartnerAddress, x.PartnerPort, x.PartnerSubnetId.Length > 0 ? $"in subnet {x.PartnerSubnetId} over router {x.Gateway}" : "") }.Where(s => s.Length > 0)), x.Active is { } a ? a ? "active" : "passive" : ""));
        Section(t, "Routes", c.Routes, r => Line(t, 2, r.Module, Join(r.SubnetId, r.Subnet), "over " + r.Interface, r.Gateway.Length > 0 ? "router " + r.Gateway : "connected directly"));
        Section(t, "Technology objects", c.TechnologyObjects, o =>
        {
            Line(t, 2, $"DB{o.Number}  {o.Name}", o.TypeName, o.AssignedObjects.Count > 0 ? "assigned: " + string.Join(", ", o.AssignedObjects) : "");
            if (parameters) Details(t, 3, o.CompactParameters(), []);
        });
        Section(t, "Not delivered", c.NotDelivered, n => Line(t, 2, n));
        if (parameters) Section(t, "Not in plain text", c.NotInPlainText, n => Line(t, 2, n));
        return t.ToString();
    }

    static void Rack(StringBuilder t, int level, HardwareRack r) => Line(t, level, $"rack {r.Name}", r.OrderNumber, Id(r.HardwareId));

    static void Module(StringBuilder t, int level, HardwareModule m, bool parameters)
    {
        Line(t, level, m.Position.Length > 0 ? $"{m.Position}  {m.Name}" : m.Name, m.TypeName, Join(m.OrderNumber, m.Firmware), m.Inputs is { } i ? $"I {i}" : "", m.Outputs is { } q ? $"Q {q}" : "",
            m.Network is { } n ? Network(n) : "", Id(m.HardwareId), Quote(m.Comment));
        if (parameters) Details(t, level + 1, m.Parameters, m.Records);
        foreach (var s in m.Submodules) Module(t, level + 1, s, parameters);
    }

    static void Details(StringBuilder t, int level, IReadOnlyList<HardwareParameter> parameters, IReadOnlyList<HardwareRecord> records)
    {
        foreach (var group in parameters.GroupBy(p => (p.Group, p.LayoutVersion)))
        {
            Line(t, level, group.Key.Group + (group.Key.LayoutVersion.Length > 0 ? $" (not certain: read with the layout of firmware {group.Key.LayoutVersion})" : ""));
            foreach (var p in group) Line(t, level + 1, p.ToString());
        }
        foreach (var r in records.Where(r => r.State != HardwareRecordState.Decoded || r.LayoutVersion.Length > 0))
            Line(t, level, $"record {r.Number} ({r.Data.Length} byte{(r.Data.Length == 1 ? "" : "s")}, {State(r)}): {r.ToHex()}");
    }

    static string Network(HardwareNetworkSettings n) => n.ProfibusAddress is { } a ? $"PROFIBUS address {a}"
        : string.Join("  ", new[] { n.IpAddress, n.SubnetMask.Length > 0 ? "mask " + n.SubnetMask : "", n.Router.Length > 0 ? "router " + n.Router : "", n.DeviceName }.Where(s => s.Length > 0));

    /// <summary>How far a record is decoded, in words.</summary>
    public static string State(HardwareRecord r) => r.LayoutVersion.Length > 0 ? "read with the layout of firmware " + r.LayoutVersion
        : r.State switch { HardwareRecordState.Raw => "not in plain text", HardwareRecordState.Partly => "partly in plain text", HardwareRecordState.Encrypted => "encrypted, not in plain text", _ => "decoded" };

    static string Id(int? id) => id is { } i ? $"HW-ID {i}" : "";

    static string Quote(string s) => s.Length > 0 ? $"\"{s}\"" : "";

    static string Join(params string[] parts) => string.Join(" ", parts.Where(p => p.Length > 0));

    static void Section<T>(StringBuilder t, string title, IReadOnlyList<T> items, Action<T> write)
    {
        if (items.Count == 0) return;
        Line(t, 1, title);
        foreach (var i in items) write(i);
    }

    static void Line(StringBuilder t, int level, params string[] parts) =>
        t.Append(' ', level * 2).AppendJoin("  ", parts.Where(p => p.Length > 0)).Append('\n');
}
