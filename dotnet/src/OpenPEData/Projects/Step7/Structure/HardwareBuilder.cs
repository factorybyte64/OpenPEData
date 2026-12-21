using System.Globalization;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Builds the typed hardware configuration from the hardware tables, the network file and the catalog.</summary>
internal sealed partial class HardwareBuilder
{
    public const int DpSubsystem = 1314971;
    /// <summary>The number of a DP master or IO system is stored with this offset.</summary>
    private const int SubsystemOffset = 21;
    /// <summary>The CPU's own address area without meaning (32767).</summary>
    private const int VirtualAddress = 0x7FFF;

    private readonly HardwareTables _tables;
    private readonly ModuleCatalog _catalog;
    private readonly Dictionary<HwRef, NetObject> _nodes;
    private readonly Dictionary<HwRef, NetObject> _subnets;
    /// <summary>Subnets by their number in the project (Netz-Id), as a node names its subnet.</summary>
    private readonly Dictionary<int, NetObject> _subnetsByNumber;
    private readonly ILookup<HwRef, HwRef> _subnetsOfModule;
    /// <summary>The module or submodule each node belongs to.</summary>
    private readonly Dictionary<HwRef, HwObject> _owners;
    private readonly Dictionary<int, string> _programs;
    /// <summary>The modules built so far by their object, for the port interconnections.</summary>
    private readonly Dictionary<HwRef, Step7Module> _built = [];
    /// <summary>The relation from a port to the port of the partner it is wired to (Topology tab of the port).</summary>
    private const int PartnerPortRelation = 1315886;
    private readonly ILookup<HwRef, HwAddress> _addresses;
    private readonly ILookup<HwRef, HwObject> _plugged;
    /// <summary>The link of a submodule to the module it is plugged into.</summary>
    private const int PluggedRelation = 1315831;
    /// <summary>Types of racks, modules and slaves the project keeps no description of.</summary>
    private readonly SortedSet<int> _unknown = [];

    public HardwareBuilder(HardwareTables tables, ModuleCatalog catalog, NetworkFile? network, Dictionary<int, string> programs)
    {
        _tables = tables;
        _catalog = catalog;
        _programs = programs;
        _nodes = network?.Objects.Where(o => NetworkFile.IsNode(o.Ref.Type)).GroupBy(o => o.Ref).ToDictionary(g => g.Key, g => g.First()) ?? [];
        _subnets = network?.Objects.Where(o => NetworkFile.IsSubnet(o.Ref.Type)).GroupBy(o => o.Ref).ToDictionary(g => g.Key, g => g.First()) ?? [];
        _subnetsByNumber = _subnets.Values.Where(s => s.Int("Netz-Id") is > 0).GroupBy(s => s.Int("Netz-Id")!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        _subnetsOfModule = (network?.Links ?? []).ToLookup(l => l.Module, l => l.Subnet);
        _owners = tables.Objects.Values.SelectMany(o => o.Relations.Where(r => NetworkFile.IsNode(r.Target.Type)).Select(r => (r.Target, o)))
            .GroupBy(p => p.Target).ToDictionary(g => g.Key, g => g.Select(p => p.o).OrderBy(o => o.Level is > 0 and < 5 ? o.Level : 9).First());
        _addresses = tables.Addresses.ToLookup(a => a.Module);
        // submodules kept apart from their module that point to it (the synchronization modules of an H CPU)
        _plugged = tables.Objects.Values.Where(o => o.Level == 1 && tables.Get(o.Unit) is null)
            .SelectMany(o => o.Relations.Where(r => r.Relation == PluggedRelation).Select(r => (r.Target, o)))
            .ToLookup(p => p.Target, p => p.o);
    }

    public static bool IsStation(HwObject o) => o.Level == 5 && o.Unit.Type == ObjectType.Project;

    /// <param name="issue">Reports the types the project does not describe.</param>
    public Step7Hardware Build(Action<string, string> issue)
    {
        var stations = _tables.Objects.Values.Where(IsStation)
            .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(o => o.Ref.Id)
            .Select(Station).ToList();
        foreach (var (port, module) in _built)
            if (_tables.Get(port) is { } o)
                module.PartnerPorts = [.. o.Relations.Where(r => r.Relation == PartnerPortRelation).Select(r => PortPath(r.Target)).Where(p => p.Length > 0)];
        if (_unknown.Count > 0)
            issue("hOmSave7", "The project keeps no description of the hardware types " +
                string.Join(", ", _unknown.Select(t => t.ToString(CultureInfo.InvariantCulture))) + "; their order numbers are not known.");
        return new Step7Hardware { Stations = stations };
    }

    /// <summary>A port as HW Config names it in the Topology tab: station, module or device, port; empty when the port
    /// is not in the project.</summary>
    private string PortPath(HwRef port)
    {
        if (!_built.TryGetValue(port, out var portModule) || _tables.Get(port) is not { } o)
            return "";
        var owner = "";
        for (var unit = _tables.Get(o.Unit); unit is not null && owner.Length == 0; unit = _tables.Get(unit.Unit))
            if (unit.Level >= 2 && _built.TryGetValue(unit.Ref, out var m))
                owner = m.Name;
        return string.Join(" / ", new[] { StationOf(o)?.Name ?? "", owner, portModule.Name }.Where(t => t.Length > 0));
    }

    /// <summary>The catalog entry of a type; a type without one, or a module type without an order number, is
    /// noted.</summary>
    private CatalogEntry? Entry(HwObject o)
    {
        var entry = _catalog.Get(o.Ref.Type);
        // an object from a GSD file is described by the file; an interface or port has no order number
        if ((entry is null || entry.OrderNumber.Length == 0 && o.Level >= 2) &&
            !o.Memos.ContainsKey(GsdInfoAttribute) && o.ExternalType.Length == 0)
            _unknown.Add(o.Ref.Type);
        return entry;
    }

    private Step7Station Station(HwObject s)
    {
        var children = _tables.Children(s.Ref).ToList();
        var rackObjects = children.Where(c => c.Level == 3).ToList();
        // a module belongs to the rack its number names; the unit it is stored under can be another rack of the station
        var modules = rackObjects.SelectMany(r => _tables.Children(r.Ref)).Where(m => m.Level == 2).ToLookup(m => m.SubStation);
        var racks = rackObjects.OrderBy(c => c.SubStation).ThenBy(c => c.Ref.Id).Select(r => Rack(r, modules[r.SubStation])).ToList();
        var systems = children.Where(c => c.Ref.Type == DpSubsystem || c.Level == 4).OrderBy(c => c.Subsystem).Select(Subsystem).ToList();
        return new Step7Station
        {
            Name = s.Name,
            Type = _catalog.Get(s.Ref.Type)?.ShortName ?? "",
            Comment = s.Texts.GetValueOrDefault(HardwareTables.CommentAttribute) ?? "",
            Racks = racks,
            Subsystems = systems,
        };
    }

    private Step7Rack Rack(HwObject r, IEnumerable<HwObject> modules)
    {
        var entry = Entry(r);
        return new Step7Rack
        {
            Number = Math.Max(0, r.SubStation),
            Name = r.Name,
            TypeId = r.Ref.Type,
            OrderNumber = entry?.OrderNumber ?? "",
            Modules = [.. modules.OrderBy(m => m.Slot).ThenBy(m => m.Ref.Id).Select(m => Module(m, 0))],
        };
    }

    private Step7Subsystem Subsystem(HwObject d)
    {
        var profinet = d.Ref.Type == IoSubsystem;
        // DP master systems 1, 2, ... are stored as 22, 23, ..., PROFINET IO systems 100, 101, ... as 54, 55, ...
        var number = d.Subsystem <= 0 ? 0 : profinet ? d.Subsystem + IoSubsystemOffset : d.Subsystem - SubsystemOffset;
        // the master: the module or interface the subsystem points to
        var masterRef = d.Relations.Where(r => r.Relation is MasterRelation or ControllerRelation).Select(r => r.Target)
            .Concat(d.Relations.Select(r => r.Target)).FirstOrDefault(t => _tables.Get(t) is { Level: 1 or 2 });
        var master = _tables.Get(masterRef);
        var subnet = master is null ? "" : Nodes(master).Select(n => SubnetName(n)).FirstOrDefault(n => n.Length > 0) ?? "";
        var devices = _tables.Children(d.Ref).Where(c => c.Level == 3).OrderBy(c => c.SubStation)
            .Select(c => profinet ? IoDevice(c) : Device(c)).ToList();
        var name = (profinet ? "PROFINET IO system (" : "DP master system (") + number.ToString(CultureInfo.InvariantCulture) + ")";
        return new Step7Subsystem
        {
            Kind = profinet ? "PROFINET IO" : "PROFIBUS DP",
            Number = number,
            Name = (subnet.Length > 0 ? subnet + ": " : "") + name,
            Master = master?.Name ?? "",
            Devices = devices,
        };
    }

    public const int IoSubsystem = 1316787;
    private const int IoSubsystemOffset = 46;
    /// <summary>The link of a PROFINET IO system to its controller.</summary>
    private const int ControllerRelation = 1315878;
    /// <summary>The name of an IO device (ANSI text).</summary>
    private const int DeviceNameAttribute = 111386;
    /// <summary>The device number of an IO device: a count and the number.</summary>
    private const int DeviceNumberAttribute = 111396;
    /// <summary>The GSD file of a device or module from a GSD file (UTF-16 XML: file, gsdid).</summary>
    private const int GsdInfoAttribute = 111418;

    /// <summary>An IO device: its head module (slot 0) carries the interface and the ports.</summary>
    private Step7Device IoDevice(HwObject device)
    {
        var entry = Entry(device);
        var modules = _tables.Children(device.Ref).Where(m => m.Level == 2).ToList();
        var first = modules.Count > 0 ? modules.Min(m => m.Slot) : 0;
        var head = modules.FirstOrDefault(m => m.Slot == first);
        int? number = device.Memos.TryGetValue(DeviceNumberAttribute, out var n) && n.Length >= 8
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(n.AsSpan(4)) : null;
        var name = device.Memos.TryGetValue(DeviceNameAttribute, out var text) ? Text(text) : "";
        var (gsd, gsdId) = Gsd(device);
        return new Step7Device
        {
            Address = number,
            Name = name.Length > 0 ? name : IsPlaceholder(device.Name) ? head?.Name ?? "" : device.Name,
            TypeId = device.Ref.Type,
            TypeName = entry?.ShortName is { Length: > 0 } shortName ? shortName : head is null ? "" : _catalog.Get(head.Ref.Type)?.ShortName ?? "",
            OrderNumber = entry?.OrderNumber ?? "",
            FailSafe = entry?.FailSafe ?? false,
            Firmware = entry?.Firmware ?? "",
            GsdFile = gsd,
            GsdId = gsdId,
            DiagnosticAddress = head is null ? null : Diagnostic(head),
            // HW Config names the head module (slot 0) after the device
            Modules = [.. modules.Select(m => Module(m, 0, -first, m == head && name.Length > 0 ? name : null))],
        };
    }

    /// <summary>A text attribute kept as a memo: ANSI, ended by a zero byte.</summary>
    private static string Text(byte[] memo) => Ansi.Default.GetString(memo).Split('\0')[0];

    private int? Diagnostic(HwObject m) =>
        _addresses[m.Ref].Where(a => a.Length == 0 && a.Start != VirtualAddress).Select(a => (int?)a.Start).Max();

    /// <summary>The GSD file and the id of the entry in it, for a device or module from a GSD file.</summary>
    private static (string File, string Id) Gsd(HwObject o)
    {
        if (!o.Memos.TryGetValue(GsdInfoAttribute, out var memo))
        {
            // a DP slave: file and entry as a path, e.g. META\SI0001AX.200\16DI or DA02040A.GSG\4AX
            var parts = o.ExternalType.Split('\\');
            var file = Array.FindIndex(parts, p => p.Contains('.', StringComparison.Ordinal));
            return file < 0 ? ("", "") : (string.Join('\\', parts[..(file + 1)]), string.Join('\\', parts[(file + 1)..]));
        }
        var xml = System.Text.Encoding.Unicode.GetString(memo).TrimEnd('\0');
        return (XmlValue(xml, "file"), XmlValue(xml, "gsdid"));
    }

    private static string XmlValue(string xml, string element)
    {
        var start = xml.IndexOf("<" + element + " value=\"", StringComparison.Ordinal);
        if (start < 0)
            return "";
        start += element.Length + 9;
        var end = xml.IndexOf('"', start);
        return end < 0 ? "" : System.Net.WebUtility.HtmlDecode(xml[start..end]);
    }

    /// <summary>The offset of the slot numbers of a slave: a slave from a GSD file counts its modules from slot 4 in the
    /// tables, HW Config from 0 or 1.</summary>
    private const int SlotOffsetAttribute = 110968;
    /// <summary>The link of an intelligent slave in the master system to the interface of its own station.</summary>
    private const int IntelligentSlaveRelation = 1315842;
    /// <summary>The link of a DP master system to its master.</summary>
    private const int MasterRelation = 1315834;

    private Step7Device Device(HwObject slave)
    {
        var entry = Entry(slave);
        var offset = slave.Numbers.GetValueOrDefault(SlotOffsetAttribute);
        var modules = _tables.Children(slave.Ref).Where(m => m.Level == 2).ToList();
        // a slave with a head module in slot 2 (one from a GSD file, an ET 200S): the head stands for the slave itself,
        // HW Config counts the modules after it from 1
        var head = modules.FirstOrDefault(m => m.Slot == 2 &&
            (offset < 0 || m.Texts.GetValueOrDefault(HardwareTables.ClassAttribute, "").Contains("_ETER", StringComparison.Ordinal)));
        if (head is not null && offset == 0)
            offset = -3;
        int? address = null;
        int? diagnostic = null;
        var candidates = modules.Prepend(slave).ToList();
        candidates.AddRange(candidates.SelectMany(o => o.Relations).Where(r => r.Relation == IntelligentSlaveRelation)
            .Select(r => _tables.Get(r.Target)).OfType<HwObject>().ToList());
        foreach (var o in candidates)
            if (Nodes(o).FirstOrDefault(n => n.Ref.Type == NetworkFile.ProfibusNode) is { } node && node.Byte("TS_ADR") is { } a)
            {
                address = a;
                break;
            }
        // the diagnostic address of the slave is the one of its interface module in slot 2
        if ((head ?? modules.FirstOrDefault(m => m.Slot == 2 && _addresses[m.Ref].All(a => a.Length == 0))) is { } im)
            diagnostic = Diagnostic(im);
        return new Step7Device
        {
            Address = address,
            Name = slave.Name,
            TypeId = slave.Ref.Type,
            TypeName = entry?.ShortName ?? "",
            OrderNumber = entry?.OrderNumber ?? "",
            FailSafe = entry?.FailSafe ?? false,
            Firmware = entry?.Firmware ?? "",
            GsdFile = Gsd(slave).File,
            GsdId = Gsd(slave).Id,
            DiagnosticAddress = diagnostic,
            Modules = [.. modules.Where(m => m != head).Select(m => Module(m, 0, offset))],
        };
    }

    /// <summary>A name the tables keep in place of one given by the user: the class name of the object.</summary>
    private static bool IsPlaceholder(string name) => name.StartsWith("_S7H_", StringComparison.Ordinal);

    private Step7Module Module(HwObject m, int depth, int slotOffset = 0, string? placeholder = null)
    {
        var entry = Entry(m);
        var inputs = new List<Step7AddressRange>();
        var outputs = new List<Step7AddressRange>();
        int? diagnostic = null;
        foreach (var a in _addresses[m.Ref])
        {
            if (a.Start == VirtualAddress)
                continue;
            if (a.Length == 0)
                // an interface with a second one for its DP master or IO system: HW Config gives the higher first
                diagnostic = Math.Max(diagnostic ?? a.Start, a.Start);
            else if (!(a.Output ? outputs : inputs).Contains(new Step7AddressRange(a.Start, a.Length)))
                // a module on two buses (a CP) has its area once for each
                (a.Output ? outputs : inputs).Add(new Step7AddressRange(a.Start, a.Length));
        }
        var program = "";
        var programId = 0;
        foreach (var r in m.Relations.Where(r => r.Target.Type == ObjectType.S7Program))
            if (_programs.TryGetValue(r.Target.Id, out var name))
                (program, programId) = (name, r.Target.Id);
        var gsd = Gsd(m);
        var nodes = Nodes(m).Distinct().ToList();
        var subs = depth < 3
            ? _tables.Children(m.Ref).Where(c => c.Level < m.Level && c.Level > 0).Concat(_plugged[m.Ref])
                .OrderBy(c => c.SubSlot).ThenBy(c => c.Ref.Id).Select(c => Module(c, depth + 1)).ToList()
            : [];
        var built = new Step7Module
        {
            Slot = m.Slot + slotOffset,
            SubSlot = m.Level == 1 ? m.SubSlot : 0,
            Position = m.Level == 1 ? "X" + m.SubSlot.ToString(CultureInfo.InvariantCulture) : (m.Slot + slotOffset).ToString(CultureInfo.InvariantCulture),
            Name = placeholder ?? (m.Level == 1 && m.Memos.TryGetValue(DeviceNameAttribute, out var own) && Text(own) is { Length: > 0 } ownName
                ? ownName : IsPlaceholder(m.Name) ? entry?.ShortName ?? "" : m.Name),
            TypeId = m.Ref.Type,
            TypeName = entry?.ShortName ?? "",
            OrderNumber = entry?.OrderNumber ?? "",
            FailSafe = entry?.FailSafe ?? false,
            Firmware = entry?.Firmware ?? "",
            GsdFile = gsd.File,
            GsdId = gsd.Id,
            Comment = m.Texts.GetValueOrDefault(HardwareTables.CommentAttribute) ?? "",
            Kind = Kind(m, entry),
            Inputs = [.. inputs.OrderBy(a => a.Start)],
            Outputs = [.. outputs.OrderBy(a => a.Start)],
            DiagnosticAddress = diagnostic,
            Interfaces = [.. nodes.Select(Interface)],
            Program = program,
            ProgramId = programId,
            Submodules = subs,
        };
        _built[m.Ref] = built;
        return built;
    }

    private static string Kind(HwObject m, CatalogEntry? entry)
    {
        if (m.Level == 1)
            return "interface";
        var order = entry?.OrderNumber ?? "";
        var name = (entry?.ShortName ?? m.Name).ToUpperInvariant();
        if (name.StartsWith("CPU", StringComparison.Ordinal))
            return "CPU";
        if (name.StartsWith("CP", StringComparison.Ordinal) || order.StartsWith("6GK7", StringComparison.Ordinal))
            return "CP";
        if (name.StartsWith("PS", StringComparison.Ordinal))
            return "PS";
        if (name.StartsWith("IM", StringComparison.Ordinal) || name.Contains(" IM", StringComparison.Ordinal))
            return "IM";
        if (name.StartsWith("FM", StringComparison.Ordinal))
            return "FM";
        if (name.StartsWith("DI", StringComparison.Ordinal) || name.StartsWith("DO", StringComparison.Ordinal) ||
            name.StartsWith("AI", StringComparison.Ordinal) || name.StartsWith("AO", StringComparison.Ordinal) ||
            name.StartsWith("SM", StringComparison.Ordinal))
            return "SM";
        return "";
    }

    private IEnumerable<NetObject> Nodes(HwObject m)
    {
        foreach (var r in m.Relations)
            if (NetworkFile.IsNode(r.Target.Type) && _nodes.TryGetValue(r.Target, out var node))
                yield return node;
    }

    private string SubnetName(NetObject node) => Subnet(node)?.Text("ObjName") ?? "";

    /// <summary>The subnet a node is connected to: from the link file, else by the subnet number the node keeps
    /// (LOC_SUBNET_NB, its last eight hex digits); null when the interface is not networked.</summary>
    private NetObject? Subnet(NetObject node)
    {
        var kind = node.Ref.Type - (NetworkFile.MpiNode - NetworkFile.MpiSubnet);
        var text = node.Text("LOC_SUBNET_NB");
        var byNumber = text.Length >= 8 && int.TryParse(text[^8..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number) &&
            _subnetsByNumber.TryGetValue(number, out var n) && n.Ref.Type == kind ? n : null;
        if (_owners.TryGetValue(node.Ref, out var owner))
            foreach (var module in new[] { owner.Ref, owner.Unit })
            {
                var linked = _subnetsOfModule[module].Where(s => s.Type == kind && _subnets.ContainsKey(s)).Select(s => _subnets[s]).ToList();
                // a module on two subnets of one kind (the redundant interface module of an H system): the node's own
                if (linked.Count > 1 && byNumber is not null && linked.Contains(byNumber))
                    return byNumber;
                if (linked.Count > 0)
                    return linked[0];
            }
        return byNumber;
    }

    public static string KindOfNode(int type) => type switch
    {
        NetworkFile.MpiNode => "MPI",
        NetworkFile.ProfibusNode => "PROFIBUS",
        NetworkFile.EthernetNode => "Industrial Ethernet",
        _ => "",
    };

    private Step7Interface Interface(NetObject node)
    {
        var kind = KindOfNode(node.Ref.Type);
        var ethernet = node.Ref.Type == NetworkFile.EthernetNode;
        return new Step7Interface
        {
            Kind = kind,
            Subnet = SubnetName(node),
            Address = ethernet ? null : node.Byte("TS_ADR"),
            IpAddress = ethernet && node.Int("IP-Aktiv Flag") is not 0 ? Ip(node.Text("IP-Adresse")) : "",
            SubnetMask = ethernet && node.Int("IP-Aktiv Flag") is not 0 ? Ip(node.Text("IP-Subnetzmaske")) : "",
            // the router is used only when the interface is set to use one
            Router = ethernet && node.Int("IP-Aktiv Flag") is not 0 && node.Int("IP-Router Unterstuetzung") is not (0 or null)
                ? Ip(node.Text("IP-Defaultrouter")) : "",
            MacAddress = ethernet ? Mac(node.Text("H1 Adresse")) : "",
        };
    }

    /// <summary>An IP address stored as eight hex digits, e.g. 8C500001 = 140.80.0.1.</summary>
    internal static string Ip(string hex)
    {
        if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return "";
        return string.Join('.', (v >> 24) & 0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
    }

    /// <summary>A MAC address stored as twelve hex digits.</summary>
    internal static string Mac(string hex)
    {
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit) || hex.All(c => c == '0'))
            return "";
        return string.Join('-', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()));
    }

    /// <summary>The names of the S7 programs by their id (hrs\S7RESOFF.DBF).</summary>
    public static Dictionary<int, string> Programs(DbfTable? table)
    {
        var result = new Dictionary<int, string>();
        foreach (var r in table?.Records.Where(r => !r.Deleted) ?? [])
            result.TryAdd(r.Int("ID"), r.Text("NAME"));
        return result;
    }
}
