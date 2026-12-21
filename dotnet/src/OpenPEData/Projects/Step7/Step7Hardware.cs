using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Step7;

/// <summary>The hardware configuration of a project: its stations with racks, modules and the DP master systems and
/// PROFINET IO systems.</summary>
public sealed class Step7Hardware
{
    internal Step7Hardware() { }

    public IReadOnlyList<Step7Station> Stations { get; internal init; } = [];

    public JsonObject ToJson() => new() { ["stations"] = new JsonArray([.. Stations.Select(s => s.ToJson())]) };

    /// <summary>The hardware as an indented text tree.</summary>
    public string ToText()
    {
        var text = new System.Text.StringBuilder();
        foreach (var station in Stations)
        {
            text.Append(station.Name).Append("  ").Append(station.Type).Append('\n');
            foreach (var rack in station.Racks)
            {
                text.Append("  Rack ").Append(rack.Number).Append("  ").Append(rack.Name);
                Type(text, rack.OrderNumber, rack.TypeId, "");
                text.Append('\n');
                foreach (var module in rack.Modules)
                    Module(text, module, "    ");
            }
            foreach (var system in station.Subsystems)
            {
                text.Append("  ").Append(system.Name).Append('\n');
                foreach (var device in system.Devices)
                {
                    text.Append("    ").Append(device.Address?.ToString(CultureInfo.InvariantCulture) ?? "-").Append("  ").Append(device.Name);
                    Type(text, device.OrderNumber, device.TypeId, device.GsdFile);
                    if (device.FailSafe)
                        text.Append("  fail-safe");
                    if (device.DiagnosticAddress is { } d)
                        text.Append("  diagnostics ").Append(d);
                    text.Append('\n');
                    foreach (var module in device.Modules)
                        Module(text, module, "      ");
                }
            }
        }
        return text.ToString();
    }

    /// <summary>The order number, the GSD file, or the type number when the project does not describe the type.</summary>
    private static void Type(System.Text.StringBuilder text, string orderNumber, int typeId, string gsdFile)
    {
        if (orderNumber.Length > 0)
            text.Append("  ").Append(orderNumber);
        else if (gsdFile.Length > 0)
            text.Append("  ").Append(gsdFile);
        else if (typeId != 0)
            text.Append("  type ").Append(typeId.ToString(CultureInfo.InvariantCulture));
    }

    private static void Module(System.Text.StringBuilder text, Step7Module module, string indent)
    {
        text.Append(indent).Append(module.Position).Append("  ").Append(module.Name);
        Type(text, module.OrderNumber, module.TypeId, module.GsdFile);
        if (module.Firmware.Length > 0)
            text.Append(' ').Append(module.Firmware);
        if (module.FailSafe)
            text.Append("  fail-safe");
        if (module.Inputs.Count > 0)
            text.Append("  I ").Append(string.Join(", ", module.Inputs));
        if (module.Outputs.Count > 0)
            text.Append("  Q ").Append(string.Join(", ", module.Outputs));
        if (module.DiagnosticAddress is { } d)
            text.Append("  diagnostics ").Append(d);
        foreach (var i in module.Interfaces)
            text.Append("  ").Append(i);
        if (module.Program.Length > 0)
            text.Append("  program ").Append(module.Program);
        foreach (var partner in module.PartnerPorts)
            text.Append("  wired to ").Append(partner);
        text.Append('\n');
        foreach (var sub in module.Submodules)
            Module(text, sub, indent + "  ");
    }
}

/// <summary>A station: SIMATIC 300, SIMATIC 400, SIMATIC H station, PC station or another one.</summary>
public sealed class Step7Station
{
    internal Step7Station() { }

    public string Name { get; internal init; } = "";
    /// <summary>The kind of station as the catalog names it, e.g. SIMATIC 300.</summary>
    public string Type { get; internal init; } = "";
    public string Comment { get; internal init; } = "";
    /// <summary>Central rack first, then the expansion racks.</summary>
    public IReadOnlyList<Step7Rack> Racks { get; internal init; } = [];
    /// <summary>The DP master systems and PROFINET IO systems of the station.</summary>
    public IReadOnlyList<Step7Subsystem> Subsystems { get; internal init; } = [];

    /// <summary>All modules of the racks and the distributed I/O, submodules included.</summary>
    public IEnumerable<Step7Module> AllModules()
    {
        static IEnumerable<Step7Module> Walk(Step7Module m) => [m, .. m.Submodules.SelectMany(Walk)];
        return Racks.SelectMany(r => r.Modules).Concat(Subsystems.SelectMany(s => s.Devices).SelectMany(d => d.Modules)).SelectMany(Walk);
    }

    public override string ToString() => Name;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["type"] = Type,
        ["comment"] = Comment,
        ["racks"] = new JsonArray([.. Racks.Select(r => r.ToJson())]),
        ["subsystems"] = new JsonArray([.. Subsystems.Select(s => s.ToJson())]),
    };
}

/// <summary>A rack of a station.</summary>
public sealed class Step7Rack
{
    internal Step7Rack() { }

    public int Number { get; internal init; }
    public string Name { get; internal init; } = "";
    /// <summary>The object type number of the hardware catalog; order number and type name come from the type
    /// descriptions the project keeps and are empty when the project has none for this type.</summary>
    public int TypeId { get; internal init; }
    public string OrderNumber { get; internal init; } = "";
    /// <summary>The modules in the order of their slot.</summary>
    public IReadOnlyList<Step7Module> Modules { get; internal init; } = [];

    public override string ToString() => $"{Number} {Name}";

    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["name"] = Name,
        ["typeId"] = TypeId,
        ["orderNumber"] = OrderNumber,
        ["modules"] = new JsonArray([.. Modules.Select(m => m.ToJson())]),
    };
}

/// <summary>A module in a rack or in a DP slave or IO device, or a submodule (interface, port) of a module.</summary>
public sealed class Step7Module
{
    internal Step7Module() { }

    public int Slot { get; internal init; }
    /// <summary>0 for a module, the number of the submodule otherwise.</summary>
    public int SubSlot { get; internal init; }
    /// <summary>Slot and submodule as HW Config shows them, e.g. 2 or X2.</summary>
    public string Position { get; internal init; } = "";
    public string Name { get; internal init; } = "";
    /// <summary>The object type number of the hardware catalog; order number and type name come from the type
    /// descriptions the project keeps and are empty when the project has none for this type.</summary>
    public int TypeId { get; internal init; }
    /// <summary>The short name of the catalog, e.g. CPU 315-2 DP.</summary>
    public string TypeName { get; internal init; } = "";
    public string OrderNumber { get; internal init; } = "";
    /// <summary>Firmware version, e.g. V2.6; empty for modules without firmware.</summary>
    public string Firmware { get; internal init; } = "";
    /// <summary>The type is fail-safe (F-CPU, F-module, fail-safe slave), as the type descriptions of the project say.</summary>
    public bool FailSafe { get; internal init; }
    /// <summary>The GSD file of a device or module from a GSD file; empty otherwise.</summary>
    public string GsdFile { get; internal init; } = "";
    /// <summary>The id of the entry in the GSD file.</summary>
    public string GsdId { get; internal init; } = "";
    public string Comment { get; internal init; } = "";
    /// <summary>The kind of module: CPU, CP, FM, IM, PS, SM, interface, port or empty.</summary>
    public string Kind { get; internal init; } = "";
    /// <summary>Input areas (byte addresses).</summary>
    public IReadOnlyList<Step7AddressRange> Inputs { get; internal init; } = [];
    public IReadOnlyList<Step7AddressRange> Outputs { get; internal init; } = [];
    /// <summary>The diagnostic address of a module that has one (DP master, slave, interface); not an I/O area.</summary>
    public int? DiagnosticAddress { get; internal init; }
    /// <summary>The connections of the module's interfaces to subnets (MPI, PROFIBUS, Industrial Ethernet).</summary>
    public IReadOnlyList<Step7Interface> Interfaces { get; internal init; } = [];
    /// <summary>The S7 program of a CPU.</summary>
    public string Program { get; internal init; } = "";
    /// <summary>For a port: the ports of the partners it is wired to (station / module or device / port), as the
    /// Topology tab of the port sets them; empty when the partner is any partner.</summary>
    public IReadOnlyList<string> PartnerPorts { get; internal set; } = [];
    /// <summary>The id of the S7 program in the project; 0 for none.</summary>
    internal int ProgramId { get; init; }
    public IReadOnlyList<Step7Module> Submodules { get; internal init; } = [];

    public override string ToString() => $"{Position} {Name}";

    public JsonObject ToJson() => new()
    {
        ["slot"] = Slot,
        ["subSlot"] = SubSlot,
        ["position"] = Position,
        ["name"] = Name,
        ["kind"] = Kind,
        ["typeId"] = TypeId,
        ["typeName"] = TypeName,
        ["orderNumber"] = OrderNumber,
        ["firmware"] = Firmware,
        ["failSafe"] = FailSafe,
        ["gsdFile"] = GsdFile,
        ["gsdId"] = GsdId,
        ["comment"] = Comment,
        ["inputs"] = new JsonArray([.. Inputs.Select(a => a.ToJson())]),
        ["outputs"] = new JsonArray([.. Outputs.Select(a => a.ToJson())]),
        ["diagnosticAddress"] = DiagnosticAddress,
        ["interfaces"] = new JsonArray([.. Interfaces.Select(i => i.ToJson())]),
        ["program"] = Program,
        ["partnerPorts"] = new JsonArray([.. PartnerPorts.Select(p => (JsonNode?)p)]),
        ["submodules"] = new JsonArray([.. Submodules.Select(m => m.ToJson())]),
    };
}

/// <summary>An address area of a module in bytes.</summary>
public sealed record Step7AddressRange(int Start, int Length)
{
    public int End => Start + Length - 1;

    public override string ToString() => Length > 1 ? $"{Start}..{End}" : Start.ToString(CultureInfo.InvariantCulture);

    public JsonObject ToJson() => new() { ["start"] = Start, ["length"] = Length };
}

/// <summary>The connection of a module's interface to a subnet.</summary>
public sealed class Step7Interface
{
    internal Step7Interface() { }

    /// <summary>MPI, PROFIBUS or Industrial Ethernet.</summary>
    public string Kind { get; internal init; } = "";
    /// <summary>The subnet the interface is connected to; empty when it is not networked.</summary>
    public string Subnet { get; internal init; } = "";
    /// <summary>MPI or PROFIBUS address.</summary>
    public int? Address { get; internal init; }
    public string IpAddress { get; internal init; } = "";
    public string SubnetMask { get; internal init; } = "";
    public string Router { get; internal init; } = "";
    /// <summary>MAC address, e.g. 08-00-06-01-00-00.</summary>
    public string MacAddress { get; internal init; } = "";

    public override string ToString()
    {
        var address = Address?.ToString(CultureInfo.InvariantCulture) ?? (IpAddress.Length > 0 ? IpAddress : MacAddress);
        return $"{Kind} {address}" + (Subnet.Length > 0 ? $" ({Subnet})" : "");
    }

    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["subnet"] = Subnet,
        ["address"] = Address,
        ["ipAddress"] = IpAddress,
        ["subnetMask"] = SubnetMask,
        ["router"] = Router,
        ["macAddress"] = MacAddress,
    };
}

/// <summary>A DP master system or PROFINET IO system with its slaves or devices.</summary>
public sealed class Step7Subsystem
{
    internal Step7Subsystem() { }

    /// <summary>PROFIBUS DP or PROFINET IO.</summary>
    public string Kind { get; internal init; } = "";
    public int Number { get; internal init; }
    /// <summary>The name HW Config shows, e.g. PROFIBUS(1): DP master system (1).</summary>
    public string Name { get; internal init; } = "";
    /// <summary>The module or submodule that is the master or controller.</summary>
    public string Master { get; internal init; } = "";
    public IReadOnlyList<Step7Device> Devices { get; internal init; } = [];

    public override string ToString() => Name;

    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["number"] = Number,
        ["name"] = Name,
        ["master"] = Master,
        ["devices"] = new JsonArray([.. Devices.Select(d => d.ToJson())]),
    };
}

/// <summary>A DP slave or IO device with its modules.</summary>
public sealed class Step7Device
{
    internal Step7Device() { }

    /// <summary>PROFIBUS address of a DP slave, device number of an IO device.</summary>
    public int? Address { get; internal init; }
    public string Name { get; internal init; } = "";
    /// <summary>The object type number of the hardware catalog; order number and type name come from the type
    /// descriptions the project keeps and are empty when the project has none for this type.</summary>
    public int TypeId { get; internal init; }
    public string TypeName { get; internal init; } = "";
    public string OrderNumber { get; internal init; } = "";
    public string Firmware { get; internal init; } = "";
    /// <summary>The type is a fail-safe slave or device, as the type descriptions of the project say.</summary>
    public bool FailSafe { get; internal init; }
    /// <summary>The GSD file of a device or module from a GSD file; empty otherwise.</summary>
    public string GsdFile { get; internal init; } = "";
    /// <summary>The id of the entry in the GSD file.</summary>
    public string GsdId { get; internal init; } = "";
    /// <summary>The diagnostic address of the slave or device.</summary>
    public int? DiagnosticAddress { get; internal init; }
    public IReadOnlyList<Step7Module> Modules { get; internal init; } = [];

    public override string ToString() => $"{Address} {Name}";

    public JsonObject ToJson() => new()
    {
        ["address"] = Address,
        ["name"] = Name,
        ["typeId"] = TypeId,
        ["typeName"] = TypeName,
        ["orderNumber"] = OrderNumber,
        ["firmware"] = Firmware,
        ["failSafe"] = FailSafe,
        ["gsdFile"] = GsdFile,
        ["gsdId"] = GsdId,
        ["diagnosticAddress"] = DiagnosticAddress,
        ["modules"] = new JsonArray([.. Modules.Select(m => m.ToJson())]),
    };
}
