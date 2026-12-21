using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenPEData.Online.S7Comm;

/// <summary>Everything an S7-300/400 CPU tells about its station, read from the CPU alone without a project: status and
/// identification, the modules of the racks, the DP master systems and PROFINET IO systems with their stations, the
/// interfaces with their addresses, properties and the system data blocks. Every module, interface and property names the
/// source it comes from (a system status list or a system data block); <see cref="NotDelivered"/> lists what the CPU did
/// not answer.</summary>
public sealed record S7CommStation
{
    /// <summary>Status and identification of the CPU.</summary>
    public S7CommStatus Status { get; init; } = new();

    /// <summary>The racks with their modules, central rack first.</summary>
    public IReadOnlyList<S7CommStationRack> Racks { get; init; } = [];

    /// <summary>DP master systems and PROFINET IO systems.</summary>
    public IReadOnlyList<S7CommStationSubsystem> Subsystems { get; init; } = [];

    /// <summary>The interfaces of the CPU with their addresses.</summary>
    public IReadOnlyList<S7CommStationInterface> Interfaces { get; init; } = [];

    /// <summary>Further properties of the CPU: system areas, block types, communication, startup.</summary>
    public IReadOnlyList<S7CommStationProperty> Properties { get; init; } = [];

    /// <summary>The system data blocks in the CPU with their length.</summary>
    public IReadOnlyList<S7CommSystemDataBlock> SystemData { get; init; } = [];

    /// <summary>System status lists and blocks the CPU did not deliver, with the reason.</summary>
    public IReadOnlyList<string> NotDelivered { get; init; } = [];

    /// <summary>The station as JSON.</summary>
    public JsonObject ToJson()
    {
        var s = Status;
        return new JsonObject
        {
            ["cpu"] = new JsonObject
            {
                ["orderNumber"] = s.OrderNumber,
                ["hardwareVersion"] = s.HardwareVersion,
                ["firmware"] = s.Firmware,
                ["stationName"] = s.StationName,
                ["moduleName"] = s.ModuleName,
                ["moduleType"] = s.ModuleType,
                ["plantDesignation"] = s.PlantDesignation,
                ["location"] = s.Location,
                ["serialNumber"] = s.SerialNumber,
                ["operatingState"] = s.OperatingState,
                ["modeSelector"] = s.ModeSelector,
                ["protectionLevel"] = s.ProtectionLevel,
            },
            ["racks"] = new JsonArray([.. Racks.Select(r => r.ToJson())]),
            ["subsystems"] = new JsonArray([.. Subsystems.Select(x => x.ToJson())]),
            ["interfaces"] = new JsonArray([.. Interfaces.Select(i => i.ToJson())]),
            ["properties"] = new JsonArray([.. Properties.Select(p => p.ToJson())]),
            ["systemData"] = new JsonArray([.. SystemData.Select(b => b.ToJson())]),
            ["notDelivered"] = new JsonArray([.. NotDelivered.Select(n => (JsonNode?)n)]),
        };
    }

    /// <summary>The station as an indented text.</summary>
    public string ToText()
    {
        var t = new StringBuilder();
        var s = Status;
        t.Append(s.StationName ?? "Station").Append("  ").Append(s.ModuleName ?? "").Append("  ").Append(s.OrderNumber ?? "")
            .Append(s.Firmware is null ? "" : " " + s.Firmware).Append('\n');
        foreach (var rack in Racks)
        {
            t.Append("  Rack ").Append(rack.Number).Append('\n');
            foreach (var m in rack.Modules)
                Module(t, m, "    ");
        }
        foreach (var system in Subsystems)
        {
            t.Append("  ").Append(system.Name).Append(system.Master.Length > 0 ? "  master " + system.Master : "").Append('\n');
            foreach (var d in system.Stations)
            {
                t.Append("    ").Append(d.Number).Append(d.Name.Length > 0 ? "  " + d.Name : "")
                    .Append(d.IpAddress.Length > 0 ? "  " + d.IpAddress : "")
                    .Append(d.DiagnosticAddress is { } a ? $"  diagnostics {a}" : "")
                    .Append(d.State.Length > 0 ? "  " + d.State : "").Append('\n');
                foreach (var m in d.Modules)
                    Module(t, m, "      ");
            }
        }
        if (Interfaces.Count > 0)
        {
            t.Append("  Interfaces\n");
            foreach (var i in Interfaces)
                t.Append("    ").Append(i).Append('\n');
        }
        if (Properties.Count > 0)
        {
            t.Append("  Properties\n");
            foreach (var group in Properties.GroupBy(p => p.Group))
            {
                t.Append("    ").Append(group.Key).Append('\n');
                foreach (var p in group)
                    t.Append("      ").Append(p.Name).Append(": ").Append(p.Value).Append('\n');
            }
        }
        if (SystemData.Count > 0)
            t.Append("  System data: ").Append(string.Join(", ", SystemData.Select(b => $"SDB {b.Number} ({b.Length} bytes)"))).Append('\n');
        foreach (var n in NotDelivered)
            t.Append("  not delivered: ").Append(n).Append('\n');
        return t.ToString();
    }

    static void Module(StringBuilder t, S7CommStationModule m, string indent)
    {
        t.Append(indent).Append(m.Position).Append("  ").Append(m.Kind);
        if (m.TypeCode is { } code)
            t.Append("  type 16#").Append(code.ToString("X4", CultureInfo.InvariantCulture));
        if (m.Inputs is { } i)
            t.Append("  I ").Append(i);
        if (m.Outputs is { } q)
            t.Append("  Q ").Append(q);
        if (m.DiagnosticAddress is { } d)
            t.Append("  diagnostics ").Append(d);
        if (m.State.Length > 0)
            t.Append("  ").Append(m.State);
        t.Append('\n');
    }
}

/// <summary>A rack of the station with the modules the CPU knows.</summary>
public sealed record S7CommStationRack(int Number, IReadOnlyList<S7CommStationModule> Modules)
{
    /// <summary>The rack as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["modules"] = new JsonArray([.. Modules.Select(m => m.ToJson())]),
    };
}

/// <summary>An address area in bytes.</summary>
public sealed record S7CommAddressRange(int Start, int? Length)
{
    /// <inheritdoc/>
    public override string ToString() => Length is > 1 ? $"{Start}..{Start + Length - 1}" : Start.ToString(CultureInfo.InvariantCulture);

    /// <summary>The range as JSON.</summary>
    public JsonObject ToJson() => new() { ["start"] = Start, ["length"] = Length };
}

/// <summary>A module, an interface or a port as the CPU lists it.</summary>
public sealed record S7CommStationModule
{
    /// <summary>The slot.</summary>
    public int Slot { get; init; }

    /// <summary>The submodule (interface or port); 0 for the module itself.</summary>
    public int SubSlot { get; init; }

    /// <summary>Slot and submodule as HW Config shows them, e.g. 4, X1 or X2 P1.</summary>
    public string Position { get; init; } = "";

    /// <summary>What the module is, as far as the CPU tells: CPU, input module, output module, interface, power supply.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The type code the CPU reports for the module (the configured type).</summary>
    public int? TypeCode { get; init; }

    /// <summary>The type code of the module actually present, when it differs from the configured one.</summary>
    public int? ActualTypeCode { get; init; }

    /// <summary>The input area.</summary>
    public S7CommAddressRange? Inputs { get; init; }

    /// <summary>The output area.</summary>
    public S7CommAddressRange? Outputs { get; init; }

    /// <summary>The diagnostic address of a module or interface without an input or output area.</summary>
    public int? DiagnosticAddress { get; init; }

    /// <summary>The state: OK, fault, not present, disabled; empty when unknown.</summary>
    public string State { get; init; } = "";

    /// <summary>Where the information comes from, e.g. SZL 16#0D91 and SDB 1.</summary>
    public string Source { get; init; } = "";

    /// <summary>The module as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["slot"] = Slot,
        ["subSlot"] = SubSlot,
        ["position"] = Position,
        ["kind"] = Kind,
        ["typeCode"] = TypeCode,
        ["actualTypeCode"] = ActualTypeCode,
        ["inputs"] = Inputs?.ToJson(),
        ["outputs"] = Outputs?.ToJson(),
        ["diagnosticAddress"] = DiagnosticAddress,
        ["state"] = State,
        ["source"] = Source,
    };
}

/// <summary>A DP master system or PROFINET IO system with its stations.</summary>
public sealed record S7CommStationSubsystem
{
    /// <summary>PROFIBUS DP or PROFINET IO.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The number of the master system or IO system.</summary>
    public int Number { get; init; }

    /// <summary>The name, e.g. DP master system (1).</summary>
    public string Name => Kind == "PROFINET IO" ? $"PROFINET IO system ({Number})" : $"DP master system ({Number})";

    /// <summary>The position of the master interface, e.g. 2 X1.</summary>
    public string Master { get; init; } = "";

    /// <summary>The DP slaves or IO devices.</summary>
    public IReadOnlyList<S7CommStationDevice> Stations { get; init; } = [];

    /// <summary>Where the information comes from.</summary>
    public string Source { get; init; } = "";

    /// <summary>The subsystem as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["number"] = Number,
        ["name"] = Name,
        ["master"] = Master,
        ["stations"] = new JsonArray([.. Stations.Select(d => d.ToJson())]),
        ["source"] = Source,
    };
}

/// <summary>A DP slave or PROFINET IO device.</summary>
public sealed record S7CommStationDevice
{
    /// <summary>PROFIBUS address or device number.</summary>
    public int Number { get; init; }

    /// <summary>The device name of an IO device; empty for DP slaves.</summary>
    public string Name { get; init; } = "";

    /// <summary>The IP address of an IO device.</summary>
    public string IpAddress { get; init; } = "";

    /// <summary>The diagnostic address of the station.</summary>
    public int? DiagnosticAddress { get; init; }

    /// <summary>OK, failed, fault or empty when unknown.</summary>
    public string State { get; init; } = "";

    /// <summary>The modules of the station that the CPU lists.</summary>
    public IReadOnlyList<S7CommStationModule> Modules { get; init; } = [];

    /// <summary>Where the information comes from.</summary>
    public string Source { get; init; } = "";

    /// <summary>The station as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["name"] = Name,
        ["ipAddress"] = IpAddress,
        ["diagnosticAddress"] = DiagnosticAddress,
        ["state"] = State,
        ["modules"] = new JsonArray([.. Modules.Select(m => m.ToJson())]),
        ["source"] = Source,
    };
}

/// <summary>An interface of the CPU with its addresses.</summary>
public sealed record S7CommStationInterface
{
    /// <summary>Position of the interface, e.g. 2 X2.</summary>
    public string Position { get; init; } = "";

    /// <summary>PROFIBUS, MPI or Industrial Ethernet.</summary>
    public string Kind { get; init; } = "";

    /// <summary>PROFIBUS or MPI address.</summary>
    public int? Address { get; init; }

    /// <summary>Transmission rate of PROFIBUS or MPI.</summary>
    public string BaudRate { get; init; } = "";

    /// <summary>Highest station address of PROFIBUS or MPI.</summary>
    public int? HighestAddress { get; init; }

    /// <summary>IP address.</summary>
    public string IpAddress { get; init; } = "";

    /// <summary>Subnet mask.</summary>
    public string SubnetMask { get; init; } = "";

    /// <summary>Router (default gateway).</summary>
    public string Router { get; init; } = "";

    /// <summary>PROFINET device name.</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>Where the information comes from.</summary>
    public string Source { get; init; } = "";

    /// <inheritdoc/>
    public override string ToString()
    {
        var t = new StringBuilder(Position).Append("  ").Append(Kind);
        if (Address is { } a) t.Append(' ').Append(a);
        if (BaudRate.Length > 0) t.Append("  ").Append(BaudRate);
        if (HighestAddress is { } h) t.Append("  highest address ").Append(h);
        if (IpAddress.Length > 0) t.Append(' ').Append(IpAddress);
        if (SubnetMask.Length > 0) t.Append("  mask ").Append(SubnetMask);
        if (Router.Length > 0) t.Append("  router ").Append(Router);
        if (DeviceName.Length > 0) t.Append("  name ").Append(DeviceName);
        return t.ToString();
    }

    /// <summary>The interface as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["position"] = Position,
        ["kind"] = Kind,
        ["address"] = Address,
        ["baudRate"] = BaudRate,
        ["highestAddress"] = HighestAddress,
        ["ipAddress"] = IpAddress,
        ["subnetMask"] = SubnetMask,
        ["router"] = Router,
        ["deviceName"] = DeviceName,
        ["source"] = Source,
    };
}

/// <summary>A property of the CPU with the list it comes from.</summary>
public sealed record S7CommStationProperty(string Group, string Name, string Value, string Source)
{
    /// <summary>The property as JSON.</summary>
    public JsonObject ToJson() => new() { ["group"] = Group, ["name"] = Name, ["value"] = Value, ["source"] = Source };
}

/// <summary>A system data block in the CPU, and whether its content was read.</summary>
public sealed record S7CommSystemDataBlock(int Number, int Length, string Content)
{
    /// <summary>The block as JSON.</summary>
    public JsonObject ToJson() => new() { ["number"] = Number, ["length"] = Length, ["content"] = Content };
}
