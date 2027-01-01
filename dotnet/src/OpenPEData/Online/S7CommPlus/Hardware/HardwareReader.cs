using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Builds the hardware configuration from the objects the CPU returns for the hardware tree, the connections and the
/// routing tables.
/// </summary>
internal sealed class HardwareReader
{
    readonly Dictionary<uint, string> _interfaceNames = [];      // relation id of a CPU interface -> position
    readonly Dictionary<string, string> _subnetNames = [];       // subnet id -> name
    readonly Dictionary<uint, (string Name, string Id)> _subnetOfInterface = [];
    readonly Dictionary<string, string> _stations = new(StringComparer.OrdinalIgnoreCase); // PROFINET device name -> name
    readonly Dictionary<int, (string Port, string Station)> _partners = []; // hardware identifier of a port with one partner -> port and device name of the partner
    readonly List<(string Station, string Port, string PartnerName, string PartnerPort)> _links = [];
    readonly List<(int Port, string Station, string Position, string PartnerPort, string PartnerName)> _named = []; // ports that only have the entered name of the partner
    readonly HashSet<uint> _forMultipleUse = [];                  // relation id of a CPU interface whose IO system is for multiple use
    readonly Dictionary<uint, (string Ti, string To)> _enteredTimes = []; // relation id of a PROFINET interface -> the times entered for its IO system
    readonly Dictionary<uint, ProfibusTiming> _timings = [];      // relation id of a PROFIBUS interface -> the times of its bus
    readonly HashSet<PObject> _withPorts = new(ReferenceEqualityComparer.Instance); // PROFINET interfaces
    readonly Dictionary<uint, (PObject Device, PObject System)> _ioDevices = []; // relation id of an interface that is an IO device itself -> its object and the system it is in
    readonly GsdCatalog _gsd;

    HardwareReader(GsdCatalog? gsd) => _gsd = gsd ?? GsdCatalog.Empty;

    /// <param name="hardware">The objects of the hardware tree.</param>
    /// <param name="connections">The objects of the connection table.</param>
    /// <param name="routing">The objects of the routing tables.</param>
    /// <param name="gsd">Device descriptions for the parameters of devices of other vendors.</param>
    /// <param name="notDelivered">What could not be read before.</param>
    /// <param name="certificate">The certificate of the CPU for the secure communication, DER encoded.</param>
    public static HardwareConfiguration Read(IReadOnlyList<PObject> hardware, IReadOnlyList<PObject> connections, IReadOnlyList<PObject> routing,
        GsdCatalog? gsd = null, IEnumerable<string>? notDelivered = null, byte[]? certificate = null) =>
        new HardwareReader(gsd).Build(hardware, connections, routing, [.. notDelivered ?? []], certificate);

    HardwareConfiguration Build(IReadOnlyList<PObject> hardware, IReadOnlyList<PObject> connections, IReadOnlyList<PObject> routing, List<string> missing, byte[]? certificate)
    {
        var all = hardware.SelectMany(Descendants).ToList();
        var root = hardware.FirstOrDefault() ?? new PObject();
        var station = all.FirstOrDefault(o => o.ClassId == Ids.CentralDevice) ?? new PObject();
        CentralPositions.Complete(station);

        foreach (var o in all.Where(o => o.ClassId == Ids.Interface))
        {
            _interfaceNames[o.RelationId] = PositionText(o);
            if (SettingRecords.IsForMultipleUse(o)) _forMultipleUse.Add(o.RelationId);
            if (ProfibusTiming.Of(o) is { } timing) _timings[o.RelationId] = timing;
            if (SettingRecords.EnteredTimes(o) is { } times) _enteredTimes[o.RelationId] = times;
        }
        foreach (var parent in all)
            foreach (var o in parent.Children.Where(c => c.ClassId == Ids.Interface && parent.Children.Any(p => p.ClassId == Ids.Port && (SubSlot(p) & 0xFF00) == SubSlot(c))))
                _withPorts.Add(o);
        var subnets = ReadSubnets(all);
        foreach (var system in all.Where(o => o.ClassId == Ids.IoSystem))
            if (system.Children.FirstOrDefault(c => c.ClassId == Ids.IoDevice) is { } device) _ioDevices[system.Relations.GetValueOrDefault(Ids.InterfaceOfIoSystem)] = (device, system);

        var modules = station.Children.Where(o => o.ClassId is Ids.Cpu or Ids.Module or Ids.CommunicationProcessor).Select(o => ReadModule(o, station.Text(Ids.Name), null))
            .OrderBy(m => m.Rack).ThenBy(m => m.Slot).ToList();
        if (certificate is not null && SettingRecords.Certificate(certificate) is { } shown && modules.FindIndex(m => m.Name == CpuName(modules)) is >= 0 and var cpu)
            modules[cpu] = modules[cpu] with { Parameters = [.. modules[cpu].Parameters, shown] };
        for (int i = 0; i < modules.Count; i++) modules[i] = CertificateStores.WithUsage(modules[i]);
        if (all.FirstOrDefault(o => o.ClassId == Ids.Station)?.Number(Ids.SendClockSource) is { } source)
            for (int i = 0; i < modules.Count; i++) modules[i] = SettingRecords.WithSendClockSource(modules[i], source != 0);
        foreach (var name in modules.SelectMany(m => m.WithSubmodules()).Select(m => m.Network?.DeviceName).OfType<string>())
            if (name.Length > 0) _stations[name] = CpuName(modules);
        var systems = root.Children.Where(o => o.ClassId == Ids.IoSystem && !IsVirtual(o)).Select(ReadIoSystem).OrderBy(s => s.Kind == ProfinetIo ? 0 : 1).ThenBy(s => s.Number).ToList();

        if (all.Any(o => o.ClassId is Ids.IoSubmodule or Ids.Submodule or Ids.Interface) && all.All(o => o.Number(Ids.HardwareId) is null))
            missing.Insert(0, "The access level of the session withholds hardware identifiers, addresses, network settings, subnets, parameters and connections: log in with a password for read access.");
        // without a check of the partner, e.g. as the interface has no name in the project or the port of the partner is off, the partner is there under the name entered for it, not the stored one
        foreach (var (id, own, position, port, entered) in _named)
        {
            string name = _stations.Keys.FirstOrDefault(k => string.Equals(NetworkRecords.EnteredDeviceName(k), entered, StringComparison.OrdinalIgnoreCase)) ?? entered;
            _partners[id] = (port, name);
            _links.Add((own, position, name, port));
        }
        AddTypeNames(modules, systems);
        return PortDelays.WithCables(new HardwareConfiguration
        {
            StationName = station.Text(Ids.Name),
            StationType = station.Text(Ids.TypeName),
            Comment = station.Comment(),
            Racks = [.. station.Children.Where(o => o.ClassId == Ids.Rack).Select(o => new HardwareRack
            {
                Name = o.Text(Ids.Name),
                OrderNumber = station.Text(Ids.TypeName).Replace("S7-", "S7", StringComparison.Ordinal).Contains("S71500", StringComparison.Ordinal) ? RailOrderNumber : "", // up to V16: S71500
                HardwareId = (int)(o.RelationId & 0xFFFF),
            })],
            Modules = modules,
            IoSystems = systems,
            Subnets = subnets,
            Topology = ReadTopology(CpuName(modules)),
            Connections = [.. connections.SelectMany(Descendants).Where(o => o.ClassId is Ids.Connection or Ids.GatewayConnection && o.Text(Ids.Name) != RuntimeCopy).Select(o => ReadConnection(o, modules))],
            Routes = [.. routing.SelectMany(Descendants).Where(o => o.ClassId == Ids.RoutingTable).SelectMany(o => ReadRoutes(o, modules))],
            NotDelivered = missing,
        }, _partners, _named.Select(n => n.Port).ToHashSet());
    }

    /// <summary>Subslot of the interface the CPU uses to communicate over a communication processor.</summary>
    const int VirtualInterface = 0x8800;

    /// <summary>The mounting rail of S7-1500 and ET 200MP; the CPU does not hold its length, neither does the project.</summary>
    const string RailOrderNumber = "6ES7 590-1***0-0AA0";

    /// <summary>The mounting rail of the SIPLUS series.</summary>
    const string SiplusRailOrderNumber = "6AG1 590-0AA0-7AA0";

    /// <summary>The own name of the submodule that stands for its module.</summary>
    const string SubmoduleNameId = "SubmoduleName";

    /// <summary>Record of a PROFIBUS interface with its address and bus parameters.</summary>
    const int ProfibusSettings = 0x2100;

    const string ProfinetIo = "PROFINET IO", ProfibusDp = "PROFIBUS DP", RuntimeCopy = "Actual";

    static string CpuName(List<HardwareModule> modules) => modules.FirstOrDefault(m => m.Submodules.Any(s => s.Network is not null))?.Name ?? "";

    /// <summary>The CPU holds no type name of a module it has no access to: it is taken from another module with the same article number.</summary>
    internal static void AddTypeNames(List<HardwareModule> modules, List<HardwareIoSystem> systems)
    {
        var names = modules.Concat(systems.SelectMany(s => s.Devices).SelectMany(d => d.Modules)).Where(m => m.TypeName.Length > 0 && m.OrderNumber.Length > 0)
            .GroupBy(m => m.OrderNumber, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().TypeName, StringComparer.Ordinal);
        for (int s = 0; s < systems.Count; s++)
            if (systems[s].Devices.Any(d => d.Modules.Any(Missing)))
                systems[s] = systems[s] with { Devices = [.. systems[s].Devices.Select(d => d with { Modules = [.. d.Modules.Select(m => Missing(m) ? m with { TypeName = names[m.OrderNumber] } : m)] })] };

        bool Missing(HardwareModule m) => m.TypeName.Length == 0 && names.ContainsKey(m.OrderNumber);
    }

    static IEnumerable<PObject> Descendants(PObject o) => o.Children.SelectMany(Descendants).Prepend(o);

    // ---- modules ---------------------------------------------------------------------------------

    /// <summary>A module object holds the name, its first submodule the identification of the module itself.</summary>
    HardwareModule ReadModule(PObject o, string station, HardwareDevice? device, GsdDevice? description = null, ModuleIdents? idents = null)
    {
        var parts = o.Children.Where(c => !IsPlaceholder(c)).Where(c => c.ClassId is Ids.CpuSubmodule or Ids.CpuCommon or Ids.CpuExecution or Ids.CardReader or Ids.WebServer or Ids.OpcUa or Ids.Interface
            or Ids.Port or Ids.Submodule or Ids.IoSubmodule or Ids.HeadSubmodule or Ids.OnboardIo or Ids.OnboardTechnology || c.Attributes.ContainsKey(Ids.Position)).ToList();
        var main = parts.FirstOrDefault(c => c.ClassId is Ids.CpuSubmodule or Ids.CpSubmodule)
            ?? parts.FirstOrDefault(c => SubSlot(c) == 1 && c.ClassId != Ids.HeadSubmodule)
            ?? parts.FirstOrDefault(c => c.ClassId != Ids.HeadSubmodule) ?? parts.FirstOrDefault() ?? o;
        // a head module of another vendor whose first submodule has a name of its own: the head submodule stands for the module
        var head = parts.FirstOrDefault(c => c.ClassId == Ids.HeadSubmodule);
        if (head is not null && head != main && main.Text(Ids.Name).Trim() is { Length: > 0 } own && own != o.Text(Ids.Name).Trim() && own != head.Text(Ids.Name).Trim())
            main = head;
        var ident = main.Identification();
        if (ident.OrderNumber.Length == 0 && parts.Select(p => p.Identification()).FirstOrDefault(i => i.OrderNumber.Length > 0) is { OrderNumber: not null } other)
            ident = other;
        if (ident.Firmware.Length == 0) ident.Firmware = ModuleVersions.Find(ident.OrderNumber, HardwareObject.Properties(o.Bytes(Ids.ModuleProperties)));
        var context = new ParameterContext(ident.OrderNumber, ident.Firmware, main.Text(Ids.TypeName), device, description, idents ?? ModuleIdents.None)
        {
            ModuleProperty = HardwareObject.Properties(o.Bytes(Ids.ModuleProperties)).GetValueOrDefault(HardwareParameters.ModuleProperty, ""),
        };
        ParameterContext Of(PObject part) => (IsOnboard(part) ? Onboard(part, context) : context) with { Part = PartNumber(part), Outputs = part.Member(Ids.Addresses, Ids.OutputLength) > 0 };
        var module = ReadSubmodule(main, station, Of(main)) with
        {
            Name = o.Text(Ids.Name) is { Length: > 0 } name ? name : main.Text(Ids.Name).Trim(),
            OrderNumber = ident.OrderNumber,
            Firmware = ident.Firmware,
            Position = HasPosition(main) ? Slot(main).ToString(CultureInfo.InvariantCulture) : "",
            Comment = main.Comment() is { Length: > 0 } comment ? comment : head?.Comment() ?? "",
        };

        var submodules = new List<HardwareModule>();
        HardwareModule? network = null;
        PObject? networkObject = null;
        var ports = new List<HardwareModule>();
        var parameters = module.Parameters.ToList();
        if (o.ClassId != Ids.Cpu && main != o && main.ClassId is Ids.IoSubmodule or Ids.Submodule && main.Text(Ids.Name).Trim() is { Length: > 0 } submodule && submodule != module.Name)
            parameters.Insert(0, new("Module", ParameterTexts.Name(SubmoduleNameId), submodule, "", SubmoduleNameId, submodule)); // the submodule that stands for the module
        if (o.ClassId == Ids.Cpu)
        {
            SettingRecords.Cpu(o, parameters);
            if (parameters.All(p => p.Id != SettingRecords.NetworkFaultsId) && SettingRecords.NetworkFaultsFromInterfaces(parts, ident.Firmware) is { } faults) parameters.Add(faults);
            if (o.Children.FirstOrDefault(c => c.ClassId == Ids.CentralController)?.Number(Ids.ConfigurationControl) is { } control)
                parameters.Add(ParameterTexts.Create("Configuration control", "ConfigurationControl", control != 0 ? "True" : "False"));
        }
        else SettingRecords.HeadModule(o, parts, parameters);
        if (parameters.All(p => p.Id != SettingRecords.PresetComparisonId)) SettingRecords.Comparison(o.Bytes(Ids.ModuleProperties), parameters);
        SettingRecords.Potential(HardwareObject.Properties(o.Bytes(Ids.ModuleProperties)), parameters);
        SettingRecords.CounterModes(HardwareObject.Properties(o.Bytes(Ids.ModuleProperties)), parameters);
        var split = parts.Select(p => HardwareParameters.Parts(p.Records(), Of(p)).OfType<SplitModules.Part>().FirstOrDefault()).OfType<SplitModules.Part>().ToList();
        if (split.Count(p => p.Channels > 0) > 1)
        {
            parameters.Add(ParameterTexts.Divided(SplitModules.Distribution(context.OrderNumber, split)));
            foreach (string counting in ParameterLayouts.CountingSettings(context.OrderNumber, ident.Firmware)) // only a module in one piece can count
                parameters.Add(ParameterTexts.Create("Module", counting, "False"));
            // the submodules have more input bytes than the values of their channels need when the value status is on
            parameters.Add(ParameterTexts.Create("Module", "EnableValueStatus", parts.Any(p => HardwareParameters.Parts(p.Records(), Of(p)).OfType<SplitModules.Part>().FirstOrDefault() is { Channels: > 0 } part
                && (p.Member(Ids.Addresses, Ids.InputLength) ?? 0) > SplitModules.InputBytes(context.OrderNumber, part)) ? "True" : "False"));
        }
        if (parts.Count(SplitModules.IsCopy) is > 0 and var copies)
        {
            parameters.Add(ParameterTexts.Create("Shared device", "SharedDeviceCopyOfModule", copies.ToString(CultureInfo.InvariantCulture)));
            if (parameters.All(p => p.Id != "EnableValueStatus")) parameters.Add(ParameterTexts.Create("Module", "EnableValueStatus", "True")); // always on with copies
        }
        var records = module.Records.ToList();
        var constants = new List<HardwareParameter>();
        var counters = parts.Where(p => p.ClassId == Ids.OnboardTechnology && p.Text(Ids.TypeName) == SettingRecords.CounterType).OrderBy(SubSlot).ToList();
        foreach (var part in parts.Where(p => p != main).OrderBy(SubSlot))
        {
            foreach (var (constant, value) in HardwareObject.SystemConstants(HardwareObject.Properties(part.Bytes(Ids.SubmoduleProperties))))
                if (part.ClassId is not (Ids.Interface or Ids.Port or Ids.Submodule or Ids.IoSubmodule or Ids.OnboardIo or Ids.OnboardTechnology)) constants.Add(new("System constants", constant, value));
            if (part.ClassId == Ids.HeadSubmodule) continue;
            bool assigned = part.ClassId == Ids.Port && parts.Any(i => i.ClassId == Ids.Interface && SubSlot(i) == (SubSlot(part) & 0xFF00) && SettingRecords.IsAssignedByController(i));
            var sub = ReadSubmodule(part, station, Of(part) with { AssignedByController = assigned });
            if (part.ClassId == Ids.OnboardIo && part.Identification().OrderNumber is { Length: > 0 } board) sub = sub with { OrderNumber = board };
            if (counters.IndexOf(part) is >= 0 and var counter && SettingRecords.CounterMode(HardwareObject.Properties(o.Bytes(Ids.ModuleProperties)), counter) is { } mode)
                sub = sub with { Parameters = [mode, .. sub.Parameters.Where(p => p.Id != mode.Id)] };
            if (part.ClassId == Ids.CpCommon || o.ClassId == Ids.Cpu && part.ClassId is not (Ids.Interface or Ids.Port or Ids.CardReader or Ids.OpcUa or Ids.Submodule or Ids.IoSubmodule or Ids.OnboardIo or Ids.OnboardTechnology))
            {
                // parts of the CPU or a communication processor that TIA Portal does not show as modules: their settings belong to the CPU
                parameters.RemoveAll(p => p.Group == "SNMP" && sub.Parameters.Any(s => s.Id == p.Id)); // the names can be engineering properties as well, the record counts
                parameters.AddRange(sub.Parameters);
                records.AddRange(sub.Records);
                continue;
            }
            if (sub.SubSlot >= 0x8000 && (sub.SubSlot & 0xFF) != 0 && network is not null && (sub.SubSlot & 0xFF00) == (network.SubSlot & 0xFF00))
            {
                ports.Add(SettingRecords.RingPort(sub, network));
                continue;
            }
            Close();
            if (sub.SubSlot >= 0x8000 && (sub.SubSlot & 0xFF) == 0) (network, networkObject) = (sub, part);
            else submodules.Add(sub);
        }
        Close();
        if (o.ClassId == Ids.Cpu) SettingRecords.TimeSynchronization(submodules, parameters);
        if (o.ClassId == Ids.Cpu) SettingRecords.CentralIsochronousMode(o.Bytes(Ids.ModuleProperties), parameters, ident.OrderNumber, ident.Firmware);
        if (o.ClassId == Ids.Cpu) SettingRecords.FrontConnectors(o.Bytes(Ids.ModuleProperties), parameters, ident.OrderNumber);
        if (o.ClassId == Ids.Cpu)
        {
            // a setting of the CPU, in the records of every interface
            if (submodules.SelectMany(m => m.Parameters).FirstOrDefault(p => p.Id == SettingRecords.IpForwardingId) is { } forwarding) parameters.Add(forwarding);
            // while the web server is off, the CPU does not hold through which interfaces it can be reached
            bool off = parameters.Any(p => p.Id == "WebserverActivate" && p.RawValue == "False");
            submodules = [.. submodules.Select(m => m with { Parameters = [.. m.Parameters.Where(p => p.Id != SettingRecords.IpForwardingId && !(off && p.Id == SettingRecords.WebServerAccessId))] })];
        }
        return module with { Submodules = submodules, Parameters = [.. parameters, .. constants], Records = records };

        void Close()
        {
            if (network is not null && networkObject is not null
                && BusAdapters.Find(networkObject, parts.Where(p => p != networkObject && (SubSlot(p) & 0xFF00) == (SubSlot(networkObject) & 0xFF00)), ports) is { Count: > 0 } adapters)
                submodules.AddRange([network, .. adapters]);
            else if (network is not null) submodules.Add(network with { Submodules = [.. ports, .. network.Submodules] });
            network = null;
            ports.Clear();
        }
    }

    static bool IsOnboard(PObject o) => o.ClassId is Ids.OnboardIo or Ids.OnboardTechnology;

    /// <summary>A signal board has an article number of its own. The inputs and outputs of an S7-1200 have the same record in all CPUs, some without a type name.</summary>
    static ParameterContext Onboard(PObject part, ParameterContext cpu) => part.Identification().OrderNumber is { Length: > 0 } board
        ? cpu with { OrderNumber = board, Firmware = "" }
        : cpu with { OrderNumber = OnboardType + (part.ClassId == Ids.OnboardIo && CentralPositions.IsS71200(cpu.OrderNumber) ? "S7-1200" : part.Text(Ids.TypeName).Replace(' ', '_')) };

    /// <summary>In front of the type name of a part of a compact CPU, which has no article number of its own.</summary>
    const string OnboardType = "onboard ";

    /// <summary>The number of a submodule that has a part of the channels of its module, from 1; 0 for any other.</summary>
    static int PartNumber(PObject o) => o.ClassId is Ids.IoSubmodule or Ids.Submodule && SubSlot(o) is > 0 and < 0x8000 and var number ? number : 0;

    /// <summary>An empty submodule without a type and with the hardware identifier 0 is no part of the configuration.</summary>
    static bool IsPlaceholder(PObject o) => o.ClassId == Ids.Submodule && o.Number(Ids.HardwareId) == 0 && o.Text(Ids.TypeName).Length == 0 && !o.Records().Any();

    /// <summary>The CPU has such a system when it is only an IO device; TIA Portal has none then.</summary>
    static bool IsVirtual(PObject system) =>
        HardwareObject.Properties(system.Bytes(Ids.SubmoduleProperties)).GetValueOrDefault(HardwareObject.Extended | 1)?.StartsWith("Virtual\\", StringComparison.Ordinal) == true;

    HardwareModule ReadSubmodule(PObject o, string station, ParameterContext context)
    {
        var records = o.Records().ToList();
        var decoded = HardwareParameters.Decode(o, records, context);
        decoded.Parameters.AddRange(ProcessImages(o));
        var network = o.ClassId == Ids.Interface ? ReadNetwork(o) : null;
        // the name of a device is stored with the device, not with its interface
        string storedName = network is { DeviceName.Length: > 0 } ? network.DeviceName : SubSlot(o) is >= 0x8000 and < 0x8800 and var i && (i & 0xFF) == 0 ? context.Device?.Network.DeviceName ?? "" : "";
        if (NetworkRecords.EnteredDeviceName(storedName) is { } enteredName) decoded.Parameters.Add(ParameterTexts.Create("General", "PnDeviceName", enteredName));
        // the CPU assigns the IP address of a device only when it is set in the project
        if (o.ClassId is Ids.Interface or Ids.Submodule && context.Device?.Network is { Kind: "PROFINET", DeviceName.Length: > 0 } assigned && SubSlot(o) == 0x8000)
            decoded.Parameters.Add(ParameterTexts.Create("Addresses", "IpProtocolSelection",
                SettingRecords.IsForMultipleUse(o) ? "ViaIoController" : assigned.IpAddress.Length > 0 ? "Project" : "OtherPath"));
        var (ioDevice, ioSystem) = o.ClassId == Ids.Interface ? _ioDevices.GetValueOrDefault(o.RelationId) : default;
        if (o.ClassId == Ids.Interface && _withPorts.Contains(o) && context.Device is null)
        {
            decoded.Parameters.Add(ParameterTexts.Create("IO device", "IsIoDevice", ioDevice is not null ? "True" : "False"));
            if (SettingRecords.OperatingMode(o, ioDevice is not null) is { } mode) decoded.Parameters.Add(ParameterTexts.Create("Interface options", "InterfaceOperatingMode", mode));
        }
        if (context.Device is { } owner && SubSlot(o) == 0x8000 && ConnectionRecords.IsSingle(owner.Parameters))
            decoded.Parameters.Add(ParameterTexts.Create("Interface options", "RedundancyMode", "S1"));
        else if (context.Device is null && o.ClassId == Ids.Interface && !_withPorts.Contains(o) && (SubSlot(o) & 0xFF00) != VirtualInterface && o.Records().Any(r => r.Number == ProfibusSettings)) // a DP slave always belongs to a master, there is no other mode
            decoded.Parameters.Add(new("Interface options", ParameterTexts.Name("InterfaceOperatingMode"), ioDevice is null ? "DP master" : "DP slave", "", "InterfaceOperatingMode", ioDevice is null ? "IoController" : "IoDevice"));
        if (context.Device is null && o.ClassId == Ids.Interface && !_withPorts.Contains(o))
        {
            if (ioDevice is null) SettingRecords.Groups(o, decoded.Parameters);
            else SettingRecords.OwnSlave(o, decoded.Parameters);
        }
        Dictionary<(int Slot, int SubSlot), bool> energy = [];
        if (ioDevice is not null)
        {
            energy = ConnectionRecords.Energy(ioDevice.SparseBytes(Ids.DeviceRecords).FirstOrDefault(r => r.Key == ConnectionRecords.OwnModules).Data ?? []);
            var own = NetworkRecords.Device([.. ioDevice.SparseBytes(Ids.DeviceRecords)]);
            decoded.Parameters.AddRange(own.Parameters.Where(p => p.Group != ConnectionRecords.IdentityGroup)); // the same as of the interface
            decoded.Records.AddRange(own.Records);
            SettingRecords.IoDevice(o, decoded.Parameters);
            if (IsVirtual(ioSystem)) decoded.Parameters.AddRange(NetworkRecords.IoSystem(ioSystem.SparseBytes(Ids.IoSystemRecords)).Parameters);
        }
        if (records.FirstOrDefault(r => r.Number == NetworkRecords.PortDataCheck).Data is { } check && NetworkRecords.PortPartners(check).ToList() is { Count: > 0 } partners)
        {
            foreach (var (port, partner) in partners) _links.Add((station, PositionText(o, context.OrderNumber), partner, port));
            if (partners is [var single]) _partners[(int)(o.RelationId & 0xFFFF)] = single;
        }
        else if (SettingRecords.NamedPartner(o) is { } named) _named.Add(((int)(o.RelationId & 0xFFFF), station, PositionText(o, context.OrderNumber), named.Port, named.Station));
        return new HardwareModule
        {
            Name = o.Text(Ids.Name).Trim(),
            TypeName = ModuleNames.Find(o.Text(Ids.TypeName), context.OrderNumber),
            Rack = (int)(o.Member(Ids.Position, Ids.PositionRack) ?? 0),
            Slot = Slot(o),
            SubSlot = SubSlot(o),
            Position = PositionText(o, context.OrderNumber),
            HardwareId = (int?)o.Number(Ids.HardwareId),
            Inputs = Range(o, Ids.InputStart, Ids.InputLength),
            Outputs = Range(o, Ids.OutputStart, Ids.OutputLength),
            Comment = o.Comment(),
            Network = network,
            Parameters = decoded.Parameters,
            Records = decoded.Records,
            Submodules = ioDevice is null ? [] : [.. ioDevice.Children.SelectMany(Descendants).Where(a => a.ClassId == Ids.IoSubmodule).OrderBy(Slot).ThenBy(SubSlot).Select(a => TransferArea(a, energy))],
        };
    }

    /// <summary>A transfer area over which the CPU as IO device exchanges data with its IO controller.</summary>
    static HardwareModule TransferArea(PObject o, Dictionary<(int Slot, int SubSlot), bool> energy)
    {
        var inputs = Range(o, Ids.InputStart, Ids.InputLength);
        var outputs = Range(o, Ids.OutputStart, Ids.OutputLength);
        return new HardwareModule
        {
            Name = o.Text(Ids.Name),
            TypeName = "Transfer area",
            Slot = Slot(o),
            SubSlot = SubSlot(o),
            Position = PositionText(o),
            HardwareId = (int?)o.Number(Ids.HardwareId),
            Inputs = inputs,
            Outputs = outputs,
            Comment = o.Comment(),
            Parameters = [.. ProcessImages(o), .. Direction(inputs is not null, outputs is not null) is { } direction ? [ParameterTexts.Create("IO device", "Direction", direction)] : Array.Empty<HardwareParameter>(),
                .. energy.TryGetValue((Slot(o), SubSlot(o)), out bool enabled) ? [ParameterTexts.Create("IO device", "ProfiEnergyEnabled", enabled ? "True" : "False")] : Array.Empty<HardwareParameter>()],
        };

        static string? Direction(bool input, bool output) => input && output ? "Bidirectional" : input ? "PartnerToLocal" : output ? "LocalToPartner" : null;
    }

    /// <summary>The process images that the addresses of a module belong to.</summary>
    static IEnumerable<HardwareParameter> ProcessImages(PObject o)
    {
        if (Range(o, Ids.InputStart, Ids.InputLength) is not null && o.Number(Ids.InputProcessImage) is { } input)
            yield return ParameterTexts.Create("Addresses", "InputProcessImage", input.ToString(CultureInfo.InvariantCulture));
        if (Range(o, Ids.OutputStart, Ids.OutputLength) is not null && o.Number(Ids.OutputProcessImage) is { } output)
            yield return ParameterTexts.Create("Addresses", "OutputProcessImage", output.ToString(CultureInfo.InvariantCulture));
    }

    static HardwareAddressRange? Range(PObject o, uint start, uint length) =>
        o.Member(Ids.Addresses, length) is > 0 and var n && o.Member(Ids.Addresses, start) is { } s ? new HardwareAddressRange((int)s, (int)n) : null;

    static int Slot(PObject o) => (int)(o.Member(Ids.Position, Ids.PositionSlot) ?? 0);

    static int SubSlot(PObject o) => (int)(o.Member(Ids.Position, Ids.PositionSubSlot) ?? 0);

    /// <summary>False where the slot is neither stored nor derived.</summary>
    static bool HasPosition(PObject o) => o.Attributes.ContainsKey(Ids.Position);

    static string PositionText(PObject o, string orderNumber = "") => !HasPosition(o) ? "" : PositionText(Slot(o), SubSlot(o), orderNumber);

    /// <summary>The servo drives with the only interface X150; the CPU holds no label of an interface, just its number.</summary>
    const string DrivesWithX150 = "6SL3210-5F";

    internal static string PositionText(int slot, int sub, string orderNumber = "")
    {
        if ((sub & 0xFF00) == VirtualInterface) return $"{slot} W1{((sub & 0xFF) != 0 ? $" P{sub & 0xFF}" : "")}";
        if (sub < 0x8000) return sub > 1 ? $"{slot}.{sub}" : $"{slot}";
        int first = orderNumber.Replace(" ", "", StringComparison.Ordinal).StartsWith(DrivesWithX150, StringComparison.Ordinal) ? 150 : 1;
        return $"{slot} X{((sub >> 8) & 0x7F) + first}{((sub & 0xFF) != 0 ? $" P{sub & 0xFF}" : "")}";
    }

    const long ProfibusNetwork = 2;

    HardwareNetworkSettings ReadNetwork(PObject o)
    {
        string subnet = _subnetOfInterface.TryGetValue(o.RelationId, out var s) ? s.Name : "";
        var settings = o.Children.FirstOrDefault(c => c.ClassId == Ids.NetworkParameters);
        return settings is null && !_withPorts.Contains(o) && o.Number(Ids.NetworkType) == ProfibusNetwork
            ? new HardwareNetworkSettings { Kind = "PROFIBUS", ProfibusAddress = NetworkRecords.ProfibusAddress(o.Records().FirstOrDefault(r => r.Number == NetworkRecords.ProfibusStation).Data), Subnet = subnet }
            : (settings is null ? NetworkRecords.Network(o.Records().Select(r => r.Data)) : NetworkRecords.Network(settings)) with { Subnet = subnet };
    }

    // ---- IO systems ------------------------------------------------------------------------------

    HardwareIoSystem ReadIoSystem(PObject o)
    {
        uint controller = o.Relations.GetValueOrDefault(Ids.InterfaceOfIoSystem);
        // records and identifications tell the bus; without read access only the ports of the devices do, and only for PROFINET
        bool profibus = o.SparseBytes(Ids.IoSystemRecords).Any(r => r.Key is 0x2201 or 0x2203)
            || o.Children.Any(d => d.ClassId == Ids.Device && d.Bytes(Ids.DeviceIdent) is { Length: 8 });
        bool profinet = !profibus && (o.SparseBytes(Ids.IoSystemRecords).Any() || o.Children.Any(d => d.ClassId == Ids.Device && d.Bytes(Ids.DeviceIdent) is { Length: > 8 })
            || o.Children.SelectMany(Descendants).Any(c => SubSlot(c) > 0x8000 && (SubSlot(c) & 0xFF) != 0));
        string subnet = _subnetOfInterface.TryGetValue(controller, out var s) ? s.Name : "";
        var bus = NetworkRecords.IoSystem(o.SparseBytes(Ids.IoSystemRecords), _timings.GetValueOrDefault(controller));
        List<HardwareDevice> devices = [.. o.Children.Where(d => d.ClassId == Ids.Device).Select(d => ReadDevice(d, profibus, subnet)).OrderBy(d => d.Number)];
        return new HardwareIoSystem
        {
            Kind = profibus ? ProfibusDp : profinet ? ProfinetIo : "",
            Name = o.Text(Ids.Name),
            Number = (int)(o.Member(Ids.Position, Ids.PositionSystem) ?? 0),
            Controller = _interfaceNames.GetValueOrDefault(controller) ?? "",
            HardwareId = (int?)o.Number(Ids.HardwareId),
            Comment = o.Comment(),
            Parameters = [.. SettingRecords.IoSystem(o), .. MultipleUse(),
                .. profibus ? [] : SettingRecords.IsochronousTimes(_enteredTimes.TryGetValue(controller, out var entered) ? entered : null, devices), .. bus.Parameters],
            Records = bus.Records,
            Devices = devices,
        };

        HardwareParameter[] MultipleUse() => profinet && o.SparseBytes(Ids.IoSystemRecords).Any()
            ? [ParameterTexts.Create("General", "MultipleUseIoSystem", _forMultipleUse.Contains(controller) ? "True" : "False")] : [];
    }

    HardwareDevice ReadDevice(PObject o, bool profibus, string subnet)
    {
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties));
        string rackType = properties.GetValueOrDefault(HardwareObject.Extended | 2) ?? "";
        var ident = o.Bytes(Ids.DeviceIdent);
        int number = (int)(o.Member(Ids.Position, Ids.PositionStation) ?? 0);
        int? vendor = null, deviceId = null;
        if (profibus && ident.Length >= 8) deviceId = BinaryPrimitives.ReadUInt16BigEndian(ident.AsSpan(6));
        else if (!profibus && ident.Length >= 10)
        {
            deviceId = BinaryPrimitives.ReadUInt16BigEndian(ident.AsSpan(6));
            vendor = BinaryPrimitives.ReadUInt16BigEndian(ident.AsSpan(8));
        }
        var network = profibus
            ? new HardwareNetworkSettings { Kind = "PROFIBUS", ProfibusAddress = number, Subnet = subnet }
            : NetworkRecords.Network(o.Children.FirstOrDefault(c => c.ClassId == Ids.NetworkParameters)) with { Subnet = subnet };
        string name = o.Text(Ids.Name);
        if (network.DeviceName.Length > 0) _stations[network.DeviceName] = name;
        var records = o.SparseBytes(Ids.DeviceRecords).ToList();
        var bus = NetworkRecords.Device(records);
        var device = new HardwareDevice
        {
            Name = name,
            StationName = properties.GetValueOrDefault(HardwareObject.Extended | 5) ?? "",
            TypeName = o.Text(Ids.TypeName),
            Number = number,
            VendorId = vendor,
            DeviceId = deviceId,
            GsdFile = rackType.Split('\\') is ["GSD", var file, ..] ? file : "",
            HardwareId = (int?)o.Number(Ids.HardwareId),
            Comment = o.Comment(),
            Network = network,
            Parameters = bus.Parameters,
            Records = bus.Records,
        };
        var description = profibus ? null : _gsd.Find(device.GsdFile, vendor ?? 0, deviceId ?? 0);
        var idents = NetworkRecords.ExpectedModules(records);
        var modules = o.Children.Where(c => c.ClassId == Ids.Module).Select(m => ReadModule(m, name, device, description, idents))
            .OrderBy(m => m.Rack).ThenBy(m => m.Slot).ToList();
        // the head modules of the SIPLUS series: the module has the general name, the device the full one
        if (modules.Count > 0 && modules[0].Slot <= 1 && modules[0].TypeName.Length > 0 && device.TypeName.Contains(" SIPLUS", StringComparison.Ordinal))
            modules[0] = modules[0] with { TypeName = device.TypeName };
        if (SharedModules.Read(properties) is { Count: > 0 } others)
            modules = [.. modules.Select(m => m with { Parameters = [.. m.Parameters, SharedModules.Access(true)] }).Concat(others).OrderBy(m => m.Rack).ThenBy(m => m.Slot)];
        if (modules.Count > 0 && modules[0].Submodules.All(m => (m.SubSlot & 0xFF00) != 0x8000) && SharedModules.Interface(properties, modules[0].Slot) is { } foreign)
            modules[0] = modules[0] with { Submodules = [foreign, .. modules[0].Submodules] };
        if (modules.Count > 0 && Descendants(o).ToList() is var parts && parts.Any(x => x.Records().Any(r => NetworkBlocks.IsIsochronous(r.Data)))
            && parts.FirstOrDefault(x => SubSlot(x) == 0x8000) is { } port && SettingRecords.IsochronousTimes(port) is { } times)
            modules[0] = modules[0] with { Submodules = [.. modules[0].Submodules.Select(m => m.SubSlot == 0x8000 ? m with { Parameters = [.. m.Parameters, times] } : m)] };
        if (!profibus && modules.FindIndex(m => m.Submodules.Any(x => x.SubSlot == 0x8000)) is >= 0 and var at && SettingRecords.HasIsochronousMode(modules[at].OrderNumber, modules[at].Firmware))
        {
            // the device works in isochronous mode when one of its modules does
            var mode = ParameterTexts.Create("Isochronous mode", "IsochronousMode", Descendants(o).Any(x => x.Records().Any(r => NetworkBlocks.IsIsochronous(r.Data))) ? "True" : "False");
            modules[at] = modules[at] with { Submodules = [.. modules[at].Submodules.Select(m => m.SubSlot == 0x8000 ? m with { Parameters = [.. m.Parameters, mode] } : m)] };
        }
        var rack = Rack(properties, rackType);
        if (rack?.HardwareId is { } rail) modules.RemoveAll(m => m.HardwareId == rail); // some DP slaves also have the rail as a module
        device = device with { Modules = modules, Rack = rack };
        return profibus && _gsd.FindSlave(deviceId ?? 0) is { } slave ? WithUserParameters(device, slave, records) : device;
    }

    static HardwareRack? Rack(Dictionary<ulong, string> properties, string type) => properties.GetValueOrDefault(HardwareObject.Extended | 9) is not { Length: > 0 } name ? null : new()
    {
        Name = name,
        OrderNumber = type.Contains("MDD_6ES5xx-xxxxx-xxxx", StringComparison.Ordinal) ? RailOrderNumber
            : type.Contains("MDD_6AG1xx-xxxxx-xxxx", StringComparison.Ordinal) ? SiplusRailOrderNumber : "",
        HardwareId = int.TryParse(properties.GetValueOrDefault(HardwareObject.Extended | 3), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : null,
    };

    /// <summary>The user parameters of a DP slave out of its parameter assignment, with the names of the GSD file.</summary>
    static HardwareDevice WithUserParameters(HardwareDevice device, GsdSlave slave, List<(uint Key, byte[] Data)> records)
    {
        var slots = device.Modules.Where(m => m.Slot > 0).ToList();
        if (NetworkRecords.UserParameters(records) is not { } user || slave.Decode(user, [.. slots.Select(m => m.TypeName)]) is not { } decoded) return device;
        var byModule = slots.Zip(decoded.Modules).ToDictionary(x => x.First, x => x.Second, (IEqualityComparer<HardwareModule>)ReferenceEqualityComparer.Instance);
        return device with
        {
            Parameters = [.. device.Parameters, .. decoded.Device],
            Modules = [.. device.Modules.Select(m => byModule.TryGetValue(m, out var p) && p.Count > 0 ? m with { Parameters = [.. m.Parameters, .. p] } : m)],
        };
    }

    // ---- networks --------------------------------------------------------------------------------

    List<HardwareSubnet> ReadSubnets(List<PObject> all)
    {
        var result = new List<HardwareSubnet>();
        foreach (var o in all.Where(o => o.ClassId == Ids.Subnet))
        {
            // the interfaces name their subnet; the subnet names only one of them
            uint main = o.Relations.GetValueOrDefault(Ids.InterfaceOfSubnet);
            var ports = all.Where(i => i.ClassId == Ids.Interface && (i.RelationId == main || o.RelationId != 0 && i.Relations.GetValueOrDefault(Ids.SubnetOfInterface) == o.RelationId))
                .OrderBy(Slot).ThenBy(SubSlot).ToList();
            string id = ports.Select(i => NetworkRecords.SubnetId(i.Bytes(Ids.SubnetId))).FirstOrDefault(x => x.Length > 0) ?? "";
            string name = o.Text(Ids.Name);
            bool profibus = ports.Count > 0 && !ports.Any(_withPorts.Contains);
            foreach (var i in ports) _subnetOfInterface[i.RelationId] = (name, id);
            if (id.Length > 0) _subnetNames[id] = name;
            var settings = profibus ? SettingRecords.ProfibusSubnet(o, ports.Any(p => ProfibusTiming.Of(p) is { IsIsochronous: true })) : SettingRecords.EthernetSubnet(o);
            if (profibus)
            {
                var bus = ports.Select(NetworkRecords.BusParameters).FirstOrDefault(x => x.Count > 0) ?? [];
                // these modules have an initial slot time of their own in the standard profiles
                if (settings.Any(p => p is { Id: "PbOlmG121300", RawValue: "True" }) && bus.FindIndex(p => p.Id == "PbTslotInit") is >= 0 and var slot)
                {
                    if (bus.Find(p => p.Id == "BusProfile")?.RawValue is "Dp" or "Standard" && NetworkRecords.InitialSlotTimeWithLongFibers(bus.Find(p => p.Id == "TransmissionSpeed")?.RawValue) is { } time)
                        bus[slot] = ParameterTexts.Create("Network settings", "PbTslotInit", time);
                    else bus.RemoveAt(slot);
                }
                settings = [.. bus, .. TypicalRotation(ports, all), .. settings];
            }
            result.Add(new HardwareSubnet(name, profibus ? "PROFIBUS" : "PROFINET", id, string.Join(", ", ports.Select(p => PositionText(p))), settings));
        }
        return result;
    }

    /// <summary>The typical rotation time of the bus of these interfaces, calculated with the first one that has the bus parameters.</summary>
    IEnumerable<HardwareParameter> TypicalRotation(List<PObject> ports, List<PObject> all)
    {
        if (ports.FirstOrDefault(p => _timings.ContainsKey(p.RelationId)) is not { } port) return [];
        var systems = all.Where(o => o.ClassId == Ids.IoSystem && o.Relations.GetValueOrDefault(Ids.InterfaceOfIoSystem) == port.RelationId);
        int? cycles = systems.SelectMany(o => o.SparseBytes(Ids.IoSystemRecords)).Select(r => NetworkRecords.AnswerCycles(r.Data)).FirstOrDefault(n => n is not null);
        return [_timings[port.RelationId].Typical(cycles)];
    }

    List<HardwarePortLink> ReadTopology(string cpu)
    {
        var result = new List<HardwarePortLink>();
        var seen = new HashSet<string>();
        foreach (var (station, port, partnerName, partnerPort) in _links)
        {
            string own = station.Length > 0 && _stations.ContainsValue(station) ? station : cpu;
            string partner = _stations.GetValueOrDefault(partnerName) ?? partnerName;
            string a = $"{own}|{PortNumber(port)}", b = $"{partner}|{PortNumber(partnerPort)}";
            if (!seen.Add(string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a)) continue;
            result.Add(new HardwarePortLink(own, port[(port.IndexOf(' ') + 1)..], partner, partnerPort));
        }
        return result;
        static string PortNumber(string port) => new([.. port.Reverse().TakeWhile(char.IsAsciiDigit).Reverse().SkipWhile(c => c == '0')]);
    }

    // ---- connections and routes ------------------------------------------------------------------

    HardwareConnection ReadConnection(PObject o, List<HardwareModule> modules)
    {
        if (o.ClassId == Ids.GatewayConnection) return ReadGatewayConnection(o);
        var address = o.Children.FirstOrDefault(c => c.ClassId is Ids.S7Address or Ids.IpAddress && c.Text(Ids.Name) != RuntimeCopy) ?? new PObject();
        uint at = (uint)(address.Number(Ids.LocalInterface) ?? 0);
        bool s7 = address.ClassId == Ids.S7Address;
        string partnerSubnet = NetworkRecords.SubnetId(address.Bytes(Ids.PartnerSubnet));
        string local = _interfaceNames.GetValueOrDefault(at) ?? "";
        // the address of the CPU itself is only in its interface; what the connection names is the next hop when the partner is in another subnet
        var own = modules.SelectMany(m => m.WithSubmodules()).FirstOrDefault(m => m.Network is not null && m.Position == local)?.Network;
        string hop = address.Member(Ids.LocalAddress, Ids.AddressType) == SlotAddress ? "" : NetworkRecords.Address(address.MemberBytes(Ids.LocalAddress, Ids.AddressBytes));
        string kind = ConnectionKind(o, address);
        return new HardwareConnection
        {
            Name = o.Text(Ids.Name),
            Kind = kind,
            LocalId = (int?)o.Number(Ids.LocalId),
            Active = kind != "UDP connection" && o.Number(Ids.ActivePartner) is { } a ? a != 0 : null,
            LocalInterface = local,
            LocalAddress = partnerSubnet.Length == 0 && hop.Length > 0 ? hop : own is null ? "" : own.ProfibusAddress?.ToString(CultureInfo.InvariantCulture) ?? own.IpAddress,
            Gateway = partnerSubnet.Length > 0 ? hop : "",
            PartnerSubnetId = partnerSubnet,
            LocalPort = s7 ? NetworkRecords.Tsap(address.Bytes(Ids.LocalTsap)) : address.Number(Ids.LocalPort)?.ToString(CultureInfo.InvariantCulture) ?? "",
            PartnerAddress = NetworkRecords.Address(address.MemberBytes(s7 ? Ids.PartnerAddress : Ids.PartnerIp, Ids.AddressBytes)),
            PartnerPort = s7 ? NetworkRecords.Tsap(address.Bytes(Ids.PartnerTsap)) : address.Number(Ids.PartnerPort)?.ToString(CultureInfo.InvariantCulture) ?? "",
            SubnetId = NetworkRecords.SubnetId(address.Bytes(Ids.ConnectionSubnet)),
        };
    }

    /// <summary>A connection of a communication processor; its parameters are a block for the processor.</summary>
    HardwareConnection ReadGatewayConnection(PObject o)
    {
        var address = o.Children.FirstOrDefault(c => c.ClassId == Ids.GatewayAddress && c.Text(Ids.Name) != RuntimeCopy) ?? new PObject();
        var connection = new HardwareConnection
        {
            Name = o.Text(Ids.Name),
            LocalId = (int?)o.Number(Ids.LocalId),
            Active = o.Number(Ids.ActivePartner) is { } a ? a != 0 : null,
            LocalInterface = _interfaceNames.GetValueOrDefault((uint)(address.Number(Ids.LocalInterface) ?? 0)) ?? "",
        };
        // version, type, length, 8 bytes, then partner and local address, partner and local access point
        byte[] b = address.Bytes(Ids.GatewayParameters);
        int type = b.Length >= 4 ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(2)) : 0;
        return (type, b.Length) switch
        {
            (0x0212, >= 20) => connection with
            {
                Kind = "FDL connection", Active = null, PartnerAddress = $"{b[16]}", LocalAddress = $"{b[17]}", PartnerPort = $"{b[18]}", LocalPort = $"{b[19]}",
            },
            (0x0213, >= 96) => connection with
            {
                Kind = "ISO connection", PartnerAddress = Mac(16), LocalAddress = Mac(22), PartnerPort = Tsap(28), LocalPort = Tsap(62),
            },
            _ => connection with { Kind = $"Connection of a communication processor (type 0x{type:X4})" },
        };

        string Mac(int at) => string.Join('-', b.Skip(at).Take(6).Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));

        string Tsap(int at) => NetworkRecords.Tsap([.. b.Skip(at + 2).Take(Math.Min(32, (int)BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at))))]);
    }

    /// <summary>Type of an address that is a slot in the rack: the next hop is another module of the station.</summary>
    const int SlotAddress = 6;

    static string ConnectionKind(PObject o, PObject address) => (address.ClassId, address.Number(Ids.TransportType)) switch
    {
        // only an S7 connection has an end of the application layer
        (Ids.S7Address, _) when o.Children.Any(c => c.ClassId == Ids.AssociationEnd) => "S7 connection",
        (Ids.S7Address, 3) => "ISO-on-TCP connection",
        (Ids.IpAddress, 1) => "TCP connection",
        (Ids.IpAddress, 2) => "UDP connection",
        (_, var transport) => $"Connection (type {transport})",
    };

    /// <summary>
    /// Routing table: header of 8 bytes, then entries: length, 0A (connected directly) or 0B (over a router), 2 bytes, subnet id,
    /// and address elements (length, type; type 8 is the next hop, type 3 the interface).
    /// </summary>
    IEnumerable<HardwareRoute> ReadRoutes(PObject table, List<HardwareModule> modules)
    {
        byte[] data = table.Bytes(Ids.RoutingData);
        string owner = table.Text(Ids.Name) is var name && name.StartsWith(RoutingTableName, StringComparison.Ordinal) ? name[RoutingTableName.Length..] : name;
        for (int p = 8; p < data.Length && data[p] > 0 && p + data[p] <= data.Length; p += data[p])
        {
            byte[] e = data[p..(p + data[p])];
            if (e.Length < 14) continue;
            byte[] hop = [];
            int port = 0;
            for (int i = 10; i + 2 < e.Length && e[i] >= 3 && i + e[i] <= e.Length; i += e[i] + 1 & ~1)
                if (e[i + 1] == 8) hop = e[(i + 2)..(i + e[i])];
                else if (e[i + 1] == 3) port = e[i + 2];
            string id = NetworkRecords.SubnetId(e[4..10]);
            // interface 0 is the backplane bus: the next hop is a slot of the station
            string gateway = port == 0 && hop.Length == 1 ? modules.FirstOrDefault(m => m.Slot == hop[0])?.Name ?? $"slot {hop[0]}" : NetworkRecords.Address(hop);
            yield return new HardwareRoute(owner, id, _subnetNames.GetValueOrDefault(id) ?? "", port == 0 ? "backplane bus" : $"X{port}", gateway);
        }
    }

    const string RoutingTableName = "RoutingTable ";
}
