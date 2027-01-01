using System.Globalization;
using OpenPEData.Online.S7CommPlus.Hardware;
using System.Text.Json.Nodes;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>
/// The hardware configuration an S7-1200 or S7-1500 CPU holds, read from the CPU alone without a project or from the load data
/// of a compiled project: the central
/// station, the PROFINET IO and DP master systems with their devices and modules, the subnets, the connections and the
/// routes. What the access level of the session does not deliver is listed in <see cref="NotDelivered"/>.
/// </summary>
public sealed record HardwareConfiguration
{
    /// <summary>The name of the station.</summary>
    public string StationName { get; init; } = "";

    /// <summary>The type of the station, e.g. S7-1500/ET200MP station.</summary>
    public string StationType { get; init; } = "";

    /// <summary>The comment of the station.</summary>
    public string Comment { get; init; } = "";

    /// <summary>The racks or rails of the central station.</summary>
    public IReadOnlyList<HardwareRack> Racks { get; init; } = [];

    /// <summary>The modules of the central station in the order of their slots; interfaces and ports are submodules.</summary>
    public IReadOnlyList<HardwareModule> Modules { get; init; } = [];

    /// <summary>The PROFINET IO systems and DP master systems.</summary>
    public IReadOnlyList<HardwareIoSystem> IoSystems { get; init; } = [];

    /// <summary>The subnets the interfaces of the CPU are connected to.</summary>
    public IReadOnlyList<HardwareSubnet> Subnets { get; init; } = [];

    /// <summary>The configured port interconnections (topology).</summary>
    public IReadOnlyList<HardwarePortLink> Topology { get; init; } = [];

    /// <summary>The configured connections.</summary>
    public IReadOnlyList<HardwareConnection> Connections { get; init; } = [];

    /// <summary>The routes to other subnets.</summary>
    public IReadOnlyList<HardwareRoute> Routes { get; init; } = [];

    /// <summary>The technology objects of the program with their settings: axes, encoders, cams, measuring inputs and PID controllers.</summary>
    public IReadOnlyList<HardwareTechnologyObject> TechnologyObjects { get; init; } = [];

    /// <summary>What the CPU did not deliver, with the reason.</summary>
    public IReadOnlyList<string> NotDelivered { get; init; } = [];

    /// <summary>What the CPU delivered but cannot be given in plain text: encrypted records, records of unknown content and settings of
    /// modules and technology objects that were not compared with TIA Portal.</summary>
    public IReadOnlyList<string> NotInPlainText => PlainTextGaps.Of(this);

    /// <summary>All modules and submodules, of the central station and of the devices.</summary>
    public IEnumerable<HardwareModule> AllModules() =>
        Modules.Concat(IoSystems.SelectMany(s => s.Devices).SelectMany(d => d.Modules)).SelectMany(m => m.WithSubmodules());

    /// <summary>The configuration from the load data of a compiled TIA Portal project (<c>TiaProject.GetHardwareLoadData</c>): the same as
    /// the CPU delivers after it was loaded.</summary>
    /// <param name="data">The load data of one CPU.</param>
    /// <param name="descriptions">A folder with further device descriptions (GSDML, GSD); null for those in the project.</param>
    /// <exception cref="InvalidOperationException">The hardware of the CPU was not compiled (<see cref="HardwareLoadData.IsCompiled"/>).</exception>
    /// <exception cref="InvalidDataException">The load data cannot be decoded.</exception>
    public static HardwareConfiguration FromLoadData(HardwareLoadData data, string? descriptions = null) => LoadDataReader.Read(data, descriptions);

    /// <summary>The configuration as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["stationName"] = StationName,
        ["stationType"] = StationType,
        ["comment"] = Comment,
        ["racks"] = Json.Array(Racks, r => r.ToJson()),
        ["modules"] = Json.Array(Modules, m => m.ToJson()),
        ["ioSystems"] = Json.Array(IoSystems, s => s.ToJson()),
        ["subnets"] = Json.Array(Subnets, s => s.ToJson()),
        ["topology"] = Json.Array(Topology, l => l.ToJson()),
        ["connections"] = Json.Array(Connections, c => c.ToJson()),
        ["routes"] = Json.Array(Routes, r => r.ToJson()),
        ["technologyObjects"] = Json.Array(TechnologyObjects, o => o.ToJson()),
        ["notDelivered"] = Json.Array(NotDelivered, n => JsonValue.Create(n)),
        ["notInPlainText"] = Json.Array(NotInPlainText, n => JsonValue.Create(n)),
    };

    /// <summary>The configuration as an indented text.</summary>
    /// <param name="parameters">Also list the parameters and the records that are not decoded.</param>
    public string ToText(bool parameters = true) => HardwareText.Write(this, parameters);
}

/// <summary>A rack or rail that holds modules.</summary>
public sealed record HardwareRack
{
    /// <summary>The name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The article number; empty when the rack has none.</summary>
    public string OrderNumber { get; init; } = "";

    /// <summary>The hardware identifier; null when it is not delivered.</summary>
    public int? HardwareId { get; init; }

    /// <summary>The rack as JSON.</summary>
    public JsonObject ToJson() => new() { ["name"] = Name, ["orderNumber"] = OrderNumber, ["hardwareId"] = HardwareId };
}

/// <summary>A technology object: a data block of the program whose start values are the configuration of an axis, a cam or a controller.</summary>
public sealed record HardwareTechnologyObject
{
    /// <summary>The number of the data block.</summary>
    public int Number { get; init; }

    /// <summary>The name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The type, e.g. TO_PositioningAxis or PID_Compact.</summary>
    public string TypeName { get; init; } = "";

    /// <summary>The names of the assigned objects: the output cams of an axis, the axis of an output cam.</summary>
    public IReadOnlyList<string> AssignedObjects { get; init; } = [];

    /// <summary>The settings.</summary>
    public IReadOnlyList<HardwareParameter> Parameters { get; init; } = [];

    /// <summary>The settings with neighbouring array elements of the same content written once, e.g. Point[11..1000].x.</summary>
    public IReadOnlyList<HardwareParameter> CompactParameters() => Hardware.TechnologyObjects.Folded(Parameters);

    /// <summary>The technology object as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["name"] = Name,
        ["typeName"] = TypeName,
        ["assignedObjects"] = Json.Array(AssignedObjects, a => JsonValue.Create(a)),
        ["parameters"] = Json.Array(Parameters, p => p.ToJson()),
    };
}

/// <summary>An address area in bytes.</summary>
/// <param name="Start">The first byte.</param>
/// <param name="Length">The number of bytes.</param>
public sealed record HardwareAddressRange(int Start, int Length)
{
    /// <inheritdoc/>
    public override string ToString() => Length > 1 ? $"{Start}..{Start + Length - 1}" : Start.ToString(CultureInfo.InvariantCulture);

    /// <summary>The range as JSON.</summary>
    public JsonObject ToJson() => new() { ["start"] = Start, ["length"] = Length };
}

/// <summary>A module, a submodule, an interface or a port.</summary>
public sealed record HardwareModule
{
    /// <summary>The name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The type, e.g. AI 8xU/I/RTD/TC ST.</summary>
    public string TypeName { get; init; } = "";

    /// <summary>The order number; empty when the CPU holds none (parts of a module, devices of other vendors).</summary>
    public string OrderNumber { get; init; } = "";

    /// <summary>The configured firmware version, e.g. V2.9.</summary>
    public string Firmware { get; init; } = "";

    /// <summary>The rack; 0 except for a central station with several racks.</summary>
    public int Rack { get; init; }

    /// <summary>The slot.</summary>
    public int Slot { get; init; }

    /// <summary>The subslot; 32768 and above are interfaces and ports.</summary>
    public int SubSlot { get; init; }

    /// <summary>Slot, interface and port as TIA Portal writes them, e.g. 1, 1 X1 or 1 X1 P2.</summary>
    public string Position { get; init; } = "";

    /// <summary>The hardware identifier; null when it is not delivered.</summary>
    public int? HardwareId { get; init; }

    /// <summary>The input area.</summary>
    public HardwareAddressRange? Inputs { get; init; }

    /// <summary>The output area.</summary>
    public HardwareAddressRange? Outputs { get; init; }

    /// <summary>The comment.</summary>
    public string Comment { get; init; } = "";

    /// <summary>The network settings of an interface; null for all other modules.</summary>
    public HardwareNetworkSettings? Network { get; init; }

    /// <summary>The decoded parameters.</summary>
    public IReadOnlyList<HardwareParameter> Parameters { get; init; } = [];

    /// <summary>The parameter records as the CPU holds them, with the information how far they are decoded.</summary>
    public IReadOnlyList<HardwareRecord> Records { get; init; } = [];

    /// <summary>Interfaces, ports and further parts of the module.</summary>
    public IReadOnlyList<HardwareModule> Submodules { get; init; } = [];

    /// <summary>The module itself followed by all its submodules.</summary>
    public IEnumerable<HardwareModule> WithSubmodules() => Submodules.SelectMany(s => s.WithSubmodules()).Prepend(this);

    /// <summary>The module as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["typeName"] = TypeName,
        ["orderNumber"] = OrderNumber,
        ["firmware"] = Firmware,
        ["rack"] = Rack,
        ["slot"] = Slot,
        ["subSlot"] = SubSlot,
        ["position"] = Position,
        ["hardwareId"] = HardwareId,
        ["inputs"] = Inputs?.ToJson(),
        ["outputs"] = Outputs?.ToJson(),
        ["comment"] = Comment,
        ["network"] = Network?.ToJson(),
        ["parameters"] = Json.Array(Parameters, p => p.ToJson()),
        ["records"] = Json.Array(Records, r => r.ToJson()),
        ["submodules"] = Json.Array(Submodules, s => s.ToJson()),
    };
}

/// <summary>The network settings of an interface.</summary>
public sealed record HardwareNetworkSettings
{
    /// <summary>PROFINET or PROFIBUS.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The IP address; empty when it is not set in the project.</summary>
    public string IpAddress { get; init; } = "";

    /// <summary>The subnet mask.</summary>
    public string SubnetMask { get; init; } = "";

    /// <summary>The router; empty when no router is used.</summary>
    public string Router { get; init; } = "";

    /// <summary>The PROFINET device name as it is used on the network.</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>The PROFIBUS address.</summary>
    public int? ProfibusAddress { get; init; }

    /// <summary>The name of the subnet; empty when the interface is not connected.</summary>
    public string Subnet { get; init; } = "";

    /// <summary>The settings as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["ipAddress"] = IpAddress,
        ["subnetMask"] = SubnetMask,
        ["router"] = Router,
        ["deviceName"] = DeviceName,
        ["profibusAddress"] = ProfibusAddress,
        ["subnet"] = Subnet,
    };
}

/// <summary>A PROFINET IO system or a DP master system.</summary>
public sealed record HardwareIoSystem
{
    /// <summary>PROFINET IO or PROFIBUS DP.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The number of the IO system or DP master system.</summary>
    public int Number { get; init; }

    /// <summary>The interface that controls it, e.g. 1 X1.</summary>
    public string Controller { get; init; } = "";

    /// <summary>The hardware identifier; null when it is not delivered.</summary>
    public int? HardwareId { get; init; }

    /// <summary>The comment.</summary>
    public string Comment { get; init; } = "";

    /// <summary>The decoded parameters of the IO system.</summary>
    public IReadOnlyList<HardwareParameter> Parameters { get; init; } = [];

    /// <summary>The parameter records of the IO system, with the information how far they are decoded.</summary>
    public IReadOnlyList<HardwareRecord> Records { get; init; } = [];

    /// <summary>The IO devices or DP slaves in the order of their numbers.</summary>
    public IReadOnlyList<HardwareDevice> Devices { get; init; } = [];

    /// <summary>The IO system as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["name"] = Name,
        ["number"] = Number,
        ["controller"] = Controller,
        ["hardwareId"] = HardwareId,
        ["comment"] = Comment,
        ["parameters"] = Json.Array(Parameters, p => p.ToJson()),
        ["records"] = Json.Array(Records, r => r.ToJson()),
        ["devices"] = Json.Array(Devices, d => d.ToJson()),
    };
}

/// <summary>An IO device or DP slave.</summary>
public sealed record HardwareDevice
{
    /// <summary>The name of the head module.</summary>
    public string Name { get; init; } = "";

    /// <summary>The name of the station the project shows for the device.</summary>
    public string StationName { get; init; } = "";

    /// <summary>The type.</summary>
    public string TypeName { get; init; } = "";

    /// <summary>The device number of an IO device or the PROFIBUS address of a DP slave.</summary>
    public int Number { get; init; }

    /// <summary>The PROFINET vendor identification.</summary>
    public int? VendorId { get; init; }

    /// <summary>The PROFINET device identification or the PROFIBUS ident number.</summary>
    public int? DeviceId { get; init; }

    /// <summary>The GSD file the device was configured with; empty for devices of the hardware catalog.</summary>
    public string GsdFile { get; init; } = "";

    /// <summary>The hardware identifier; null when it is not delivered.</summary>
    public int? HardwareId { get; init; }

    /// <summary>The comment.</summary>
    public string Comment { get; init; } = "";

    /// <summary>Addresses and device name.</summary>
    public HardwareNetworkSettings Network { get; init; } = new();

    /// <summary>The decoded parameters of the device: update time, watchdog time and other bus parameters.</summary>
    public IReadOnlyList<HardwareParameter> Parameters { get; init; } = [];

    /// <summary>The parameter records of the device, with the information how far they are decoded.</summary>
    public IReadOnlyList<HardwareRecord> Records { get; init; } = [];

    /// <summary>The rack or rail of the device; null when it is not delivered.</summary>
    public HardwareRack? Rack { get; init; }

    /// <summary>The modules in the order of their slots.</summary>
    public IReadOnlyList<HardwareModule> Modules { get; init; } = [];

    /// <summary>The device as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["stationName"] = StationName,
        ["typeName"] = TypeName,
        ["number"] = Number,
        ["vendorId"] = VendorId,
        ["deviceId"] = DeviceId,
        ["gsdFile"] = GsdFile,
        ["hardwareId"] = HardwareId,
        ["comment"] = Comment,
        ["network"] = Network.ToJson(),
        ["parameters"] = Json.Array(Parameters, p => p.ToJson()),
        ["records"] = Json.Array(Records, r => r.ToJson()),
        ["rack"] = Rack?.ToJson(),
        ["modules"] = Json.Array(Modules, m => m.ToJson()),
    };
}

/// <summary>A decoded parameter.</summary>
/// <param name="Group">What the parameter belongs to, e.g. Module, Input 0, Cycle.</param>
/// <param name="Name">The name in plain words.</param>
/// <param name="Value">The value in plain words.</param>
/// <param name="Unit">The unit; empty when it has none.</param>
/// <param name="Id">The attribute name of the parameter in TIA Portal Openness; empty when there is none.</param>
/// <param name="RawValue">The value as a number, or the attribute value TIA Portal Openness uses.</param>
public sealed record HardwareParameter(string Group, string Name, string Value, string Unit = "", string Id = "", string RawValue = "")
{
    /// <summary>
    /// The firmware version whose record layout was used, when there is none for the version of the module; else empty. The value is
    /// then not certain.
    /// </summary>
    public string LayoutVersion { get; init; } = "";

    /// <inheritdoc/>
    public override string ToString() => $"{Name}: {Value}{(Unit.Length > 0 ? " " + Unit : "")}";

    /// <summary>The parameter as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["group"] = Group,
        ["name"] = Name,
        ["value"] = Value,
        ["unit"] = Unit,
        ["id"] = Id,
        ["layoutVersion"] = LayoutVersion,
        ["rawValue"] = RawValue,
    };
}

/// <summary>How far a parameter record is decoded.</summary>
public enum HardwareRecordState
{
    /// <summary>Not decoded: only the bytes are known.</summary>
    Raw,

    /// <summary>Some of the parameters in the record are decoded.</summary>
    Partly,

    /// <summary>Every parameter in the record is decoded.</summary>
    Decoded,

    /// <summary>The CPU holds the record encrypted, so its parameters cannot be read.</summary>
    Encrypted,
}

/// <summary>A parameter record of a module as the CPU holds it.</summary>
/// <param name="Number">The number of the record.</param>
/// <param name="Data">The bytes of the record.</param>
/// <param name="State">How far the record is decoded.</param>
public sealed record HardwareRecord(int Number, ReadOnlyMemory<byte> Data, HardwareRecordState State)
{
    /// <summary>The firmware version whose layout was used, when there is none for the version of the module; else empty.</summary>
    public string LayoutVersion { get; init; } = "";

    /// <summary>The bytes as hexadecimal text.</summary>
    public string ToHex() => Convert.ToHexString(Data.Span);

    /// <summary>The record as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["state"] = State.ToString().ToLowerInvariant(),
        ["layoutVersion"] = LayoutVersion,
        ["data"] = ToHex(),
    };
}

/// <summary>A subnet.</summary>
/// <param name="Name">The name.</param>
/// <param name="Kind">PROFINET or PROFIBUS.</param>
/// <param name="SubnetId">The S7 subnet ID, e.g. 6A58-1; empty when the CPU does not hold it.</param>
/// <param name="Interface">The interface of the CPU, e.g. 1 X1.</param>
/// <param name="Parameters">The decoded parameters: transmission rate, bus times.</param>
public sealed record HardwareSubnet(string Name, string Kind, string SubnetId, string Interface, IReadOnlyList<HardwareParameter> Parameters)
{
    /// <summary>The subnet as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["kind"] = Kind,
        ["subnetId"] = SubnetId,
        ["interface"] = Interface,
        ["parameters"] = Json.Array(Parameters, p => p.ToJson()),
    };
}

/// <summary>A configured connection between two ports.</summary>
/// <param name="Station">The device with the port.</param>
/// <param name="Port">The port, e.g. X1 P1.</param>
/// <param name="PartnerStation">The partner device; its PROFINET device name when it is not part of the configuration.</param>
/// <param name="PartnerPort">The partner port.</param>
public sealed record HardwarePortLink(string Station, string Port, string PartnerStation, string PartnerPort)
{
    /// <summary>The connection as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["station"] = Station,
        ["port"] = Port,
        ["partnerStation"] = PartnerStation,
        ["partnerPort"] = PartnerPort,
    };
}

/// <summary>A configured connection of the CPU.</summary>
public sealed record HardwareConnection
{
    /// <summary>The name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The type: S7 connection, TCP connection, ISO-on-TCP connection, UDP connection.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The local ID.</summary>
    public int? LocalId { get; init; }

    /// <summary>The CPU establishes the connection; null when it is not known or the type has no such setting (UDP, FDL).</summary>
    public bool? Active { get; init; }

    /// <summary>The local interface, e.g. 1 X1.</summary>
    public string LocalInterface { get; init; } = "";

    /// <summary>The local address.</summary>
    public string LocalAddress { get; init; } = "";

    /// <summary>The local TSAP or port.</summary>
    public string LocalPort { get; init; } = "";

    /// <summary>The partner address.</summary>
    public string PartnerAddress { get; init; } = "";

    /// <summary>The partner TSAP or port.</summary>
    public string PartnerPort { get; init; } = "";

    /// <summary>The router on the way to a partner in another subnet; empty when there is none.</summary>
    public string Gateway { get; init; } = "";

    /// <summary>The S7 subnet ID of the partner when it is in another subnet.</summary>
    public string PartnerSubnetId { get; init; } = "";

    /// <summary>The S7 subnet ID the connection uses.</summary>
    public string SubnetId { get; init; } = "";

    /// <summary>The connection as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["kind"] = Kind,
        ["localId"] = LocalId,
        ["active"] = Active,
        ["localInterface"] = LocalInterface,
        ["localAddress"] = LocalAddress,
        ["localPort"] = LocalPort,
        ["partnerAddress"] = PartnerAddress,
        ["partnerPort"] = PartnerPort,
        ["subnetId"] = SubnetId,
    };
}

/// <summary>A route: the way to a subnet.</summary>
/// <param name="SubnetId">The S7 subnet ID of the destination.</param>
/// <param name="Subnet">The name of the destination subnet; empty when the CPU does not hold it.</param>
/// <param name="Interface">The interface of the CPU the subnet is reached through.</param>
/// <param name="Gateway">The address of the next router; empty when the subnet is connected directly.</param>
public sealed record HardwareRoute(string Module, string SubnetId, string Subnet, string Interface, string Gateway)
{
    /// <summary>The route as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["module"] = Module,
        ["subnetId"] = SubnetId,
        ["subnet"] = Subnet,
        ["interface"] = Interface,
        ["gateway"] = Gateway,
    };
}

file static class Json
{
    public static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> convert) => new([.. items.Select(convert)]);
}
