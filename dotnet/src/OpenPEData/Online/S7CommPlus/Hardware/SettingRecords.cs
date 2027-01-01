using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>Settings of the display, of interfaces and of ports out of their parameter records, with the attribute names of TIA Portal Openness.</summary>
internal static class SettingRecords
{
    /// <summary>Type name of a high-speed counter of a compact CPU.</summary>
    public const string CounterType = "HSC";

    /// <summary>
    /// The operating mode of a high-speed counter of a compact CPU. A property of the CPU holds one byte for each counter; the record of
    /// the counter has the settings of the mode but not the mode itself.
    /// </summary>
    public static HardwareParameter? CounterMode(Dictionary<ulong, string> cpu, int counter)
    {
        const ulong CounterModes = 50;
        if (!cpu.TryGetValue(CounterModes, out string? text)) return null;
        byte[] modes = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, modes, out int length) || counter >= length) return null;
        string? mode = modes[counter] switch { 0 => "277", 1 => "269", 2 => "278", _ => null };
        return mode is null ? null : ParameterTexts.Create("Channel 0", ParameterLayouts.ModeId, mode);
    }

    // records
    const int DisplayTimes = 10, DisplayLanguage = 11, DisplayPassword = 12, DisplayInterval = 22, DisplayLogOff = 23, DisplayLogo = 24, DisplayAccess = 29, WebServerAccess = 0x1101, SendClock = 0x10000, FastStartup = 0x8090, PlannedLinks = 0x17081, KeepAlive = 0x3008, LoadLimit = 0x10003,
        ModuleTimes = 0x6100, ReservedAccessPoints = 0x2107, BusTime = 0x3005, GeneralCommunication = 0x6042, CpuCommunication = 0x6020, CommunicationTime = 0x6026, Iec104Settings = 0x6037, Dnp3Settings = 0x6036, TelecontrolConnections = 0x6021, IpForwarding = 0x23020, NameServers = 0x3014, FormerNameServers = 0x23014, HostName = 0x401D, DomainName = 0x401E, RemoteSettings = 0x401F, RingChecks = 0x8051, RingSettings = 0x8052, RingPortSettings = 0x8053, SynchronizationSettings = 0x802D, NetworkManagement = 0xB071, IsoProtocol = 0x3009, DhcpIdentification = 0x3002, CommunicationServiceList = 0x1102, SlotList = 0x3017, InterfaceAssignment = 0x3010;

    /// <summary>The record of a communication processor without access to the web server; the length in it is larger than the record.</summary>
    static readonly byte[] NoWebServerAccess = [0x11, 0x01, 0x00, 0x06, 0x01, 0x00, 0x00, 0x00];

    static readonly byte[] IdentifiedByMac = [0x30, 0x08, 0x00, 0x0A, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00];

    // blocks in the records of a port
    const ushort FiberOptic = 0x0222;
    const ushort DomainBoundary = 0x0209, LinkState = 0x021B, PeerBoundary = 0x0224, LinkStateCheck = 0x021C, TransmissionCheck = 0x020C, FixedTransmission = 0x020E, EndOfDetection = 0x0225;

    /// <summary>Block of the network parameters with the NTP servers, and the block in it with their addresses.</summary>
    const ushort AddressOrigin = 0x3006, NameOrigin = 0x3009, DhcpMode = 0x3008, TimeServers = 0x8000, TimeServerSettings = 0x1001, TimeServerAddresses = 0x1002;

    /// <summary>The interface sends the time of day to the subnet.</summary>
    const int TimeMaster = 1;

    /// <summary>MAU type of 100 Mbps full duplex, twisted pair (IEEE 802.3).</summary>
    const int Tp100FullDuplex = 16;

    /// <summary>Engineering properties of an interface, a port and a module.</summary>
    const ulong DeviceReplacement = 1046, SyncDomain = 1036, Domains = 1033, AlternativePartners = 1079, ManualUpdateTime = 1031, LldpMode = 1065, OverwriteNames = 1070, Distributor = 1099, PortMonitoring = 1062,
        RouterOfController = 1082, UseRouter = 1083, GeneratedDeviceName = 1049, SystemNameExtension = 1039, PresetComparison = 28, SupplyVoltageState = 1069, NetworkFaults = 5026, FixedAlarmIds = 5027, KeptDiagnosticAlarms = 5028, LoadVoltageFailure = 5029, SystemPowerSupply = 35, OpcUaLicense = 55, EnergyLicenses5 = 54, EnergyLicenses10 = 59, SnmpSynchronize = 1092, ModuleOptions = 14, ExternalControllers = 1061, BaseUnitOptions = 52, PlaceOfDiagnostics = 1100, DelaySelection = 1073, CableDelay = 1059, StandardSubnet = 1050,
        SnmpReadName = 1096, SnmpWriteName = 1097, DcpReadOnlyDefault = 1086, SnmpDefault = 1087, SnmpReadOnlyDefault = 1088, SnmpReadNameDefault = 1089, SnmpWriteNameDefault = 1090,
        FailsafeMonitoringTime = 2202, FailsafeCapability = 2203, FailsafeDestinationLow = 2204, FailsafeDestinationHigh = 2205, FailsafeSource = 2206, FailsafeBaseIdDelayed = 2207, FailsafeBaseIdByHand = 2208, FailsafeBaseId = 2209, FailsafeDataBlock = 2103;

    /// <summary>The errors an interface suppresses when it does not report communication errors.</summary>
    const long CommunicationErrors = 0x01620610;

    public const string IpForwardingId = "IPv4ForwardingActive", WebServerAccessId = "UseWebServerForInterface";

    public const string AssignmentId = "ParameterAssignmentOfPnInterfaceByHigherLevelIoController";

    /// <summary>True when the interface gets its settings from the controller whose IO device it is.</summary>
    public static bool IsAssignedByController(PObject o) => NetworkRecords.Blocks(o.Records().FirstOrDefault(r => r.Number == InterfaceAssignment).Data ?? []).FirstOrDefault().Content is { Length: >= 4 } c && c[3] != 0;

    public const string NetworkFaultsId = "NetworkFaultsAsMaintenance";
    public const string PresetComparisonId = "StartupComparisonPresetToActualModule";

    /// <summary>Records of interfaces and ports of which only some settings are known.</summary>
    public static bool IsUsed(int number, int subSlot) =>
        subSlot >= 0x8000 && number is NetworkRecords.PortDataCheck or NetworkRecords.PortDataAdjust
            or NetworkRecords.BusParameterSet or NetworkRecords.MasterParameterSet or FastStartup or RingSettings or SynchronizationSettings
        || number == CommunicationServiceList;

    /// <summary>
    /// A communication processor of an ET 200SP has two times for its TCP connections, the second one is zero in all other modules. For
    /// such a module the CPU holds neither the keep-alive interval of the interface nor its diagnostics of communication errors.
    /// </summary>
    static bool HasOwnTimes(byte[] content) => content.Length >= 6 && BinaryPrimitives.ReadUInt16BigEndian(content.AsSpan(4)) != 0;

    /// <summary>The slots whose interfaces route IPv4 through the backplane bus: padding, highest slot, a byte for each slot from 1.</summary>
    static bool IsSlotList(byte[] c) => c.Length >= 3 && c.Length == 2 + Padded(1 + c[2]) && !c.AsSpan(3).ContainsAnyExceptInRange((byte)0, (byte)1);

    /// <summary>
    /// The time of day within the station. One module sets it for the others: the CPU, or a communication processor with NTP servers.
    /// Null when it is not such a setting.
    /// </summary>
    public static HardwareParameter? StationTime(byte[] data)
    {
        const int Role = 18, Interval = 20, Sets = 1, Takes = 2; // the interval is the one of the NTP servers and shown there
        byte[] known = [0x80, 0x00, 0x00, 0x14, 0x01, 0x00, 0x00, 0x00, 0x10, 0x01, 0x00, 0x0C, 0x01, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0A];
        if (data.Length != known.Length || data[Role] is not (Sets or Takes)) return null;
        known[Role] = data[Role];
        data.AsSpan(Interval, 4).CopyTo(known.AsSpan(Interval));
        return data.AsSpan().SequenceEqual(known)
            ? new("Time synchronization", "Time of day in the station", data[Role] == Sets ? "Sets the time of the other modules" : "Takes the time from another module", "") : null;
    }

    static int Padded(int length) => (length + 3) & ~3;

    /// <summary>The record without the check value of the password of the display.</summary>
    public static byte[] WithoutPassword(int number, byte[] data)
    {
        if (number != DisplayPassword || data is not [0, DisplayPassword, ..] || data.Length <= 10) return data;
        byte[] result = [.. data];
        result.AsSpan(10).Clear();
        return result;
    }

    /// <summary>Decodes a record; false when it is none of these.</summary>
    public static bool Decode(int number, byte[] data, bool profibus, List<HardwareParameter> parameters)
    {
        byte[] c = NetworkRecords.Blocks(data).FirstOrDefault().Content ?? [];
        void Add(string group, string id, long value) => parameters.Add(ParameterTexts.Create(group, id, value.ToString(CultureInfo.InvariantCulture)));
        long U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(at));
        switch (number)
        {
            case DisplayTimes when c.Length >= 10:
                Add("Display", "DisplayTimeToStandbyMode", U32(2));
                Add("Display", "DisplayTimeToEnergySavingMode", U32(6));
                return true;
            case DisplayLanguage when c.Length >= 3:
                Add("Display", "DisplayDefaultLanguage", c[2]);
                return true;
            case DisplayPassword when c.Length >= 4: // the check value of the password, empty without one
                parameters.Add(ParameterTexts.Create("Display", "DisplayProtection", c.AsSpan(2).ContainsAnyExcept((byte)0) ? "True" : "False"));
                return true;
            case DisplayInterval when c.Length >= 6:
                Add("Display", "DisplayUpdateInterval", U32(2));
                return true;
            case DisplayLogOff when c.Length >= 6:
                Add("Display", "DisplayAutoLogOffTime", U32(2));
                return true;
            case DisplayLogo when c.Length >= 2 && !c.AsSpan().ContainsAnyExcept((byte)0): // also when a logo is switched on without an image
                parameters.Add(ParameterTexts.Create("Display", "UserDefinedLogoActivated", "False") with { Value = "No image" });
                return true;
            case DisplayLogo when c.Length >= 42 && U32(2) is > 0 and <= 4096 and var width && U32(6) is > 0 and <= 4096 and var height: // the finished image: fitting it to the display only changes its pixels
                parameters.Add(ParameterTexts.Create("Display", "UserDefinedLogoActivated", "True") with { Value = $"Image, {width} × {height} pixels" });
                return true;
            case DisplayAccess when c.Length >= 3:
                parameters.Add(ParameterTexts.Create("Display", "DisplayWriteAccess", c.Any(x => x != 0) ? "False" : "True"));
                return true;
            case WebServerAccess when c.Length >= 2 || data.AsSpan().SequenceEqual(NoWebServerAccess):
                parameters.Add(ParameterTexts.Create("Web server", WebServerAccessId, c.Length > 2 ? "True" : "False"));
                return true;
            case KeepAlive when c.Length >= 4:
                Add("Interface options", HasOwnTimes(c) ? "TCPConnectionMonitoringTime" : "KeepAlivesInterval", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(2)));
                if (HasOwnTimes(c)) Add("Interface options", "TCPKeepAliveTimeout", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(4)));
                return true;
            // the length of the outer block is larger than the record of some firmware versions, so the settings are read behind its header
            case BusTime when profibus && NetworkRecords.Blocks(data.Length > 8 ? data[8..] : []).FirstOrDefault(b => b.Type == 0x1001).Content is { Length: >= 5 } time:
                Add("Time of day", "TimeOfDayTypeOfSynchronizationOnDp", time[4]);
                if (time[4] == TimeMaster) Add("Time of day", "TimeOfDayTimeIntervalOnDp", time[3]);
                return true;
            case IpForwarding when c.Length >= 4: // the setting of the CPU, in the record of every interface
                parameters.Add(ParameterTexts.Create("IP forwarding", IpForwardingId, U32(0) != 0 ? "True" : "False"));
                return true;
            case NameServers or FormerNameServers when c.Length >= 2:
                var servers = new List<string>();
                for (int p = 2; p + 8 <= c.Length; p += 8) servers.Add(NetworkRecords.Address(c.AsSpan(p + 4, 4))); // padding, length, address
                parameters.Add(new("DNS", ParameterTexts.Name("PnDnsConfiguration"), servers.Count > 0 ? string.Join(", ", servers) : "None", "", "PnDnsConfiguration", string.Join(",", servers)));
                return true;
            case HostName or DomainName when c.Length >= 4 && c.Length >= 4 + c[3]: // padding, length, text
                string id = number == HostName ? "Hostname" : "Domain", name = System.Text.Encoding.ASCII.GetString(c, 4, c[3]);
                parameters.Add(new("Host name and domain", ParameterTexts.Name(id), name, "", id, name));
                return true;
            case IsoProtocol when c.Length >= 10 && c[8] <= 1: // padding, MAC address, protocol used, padding
                parameters.Add(ParameterTexts.Create("Addresses", "UseIsoProtocol", c[8] != 0 ? "True" : "False"));
                string mac = Convert.ToHexString(c, 2, 6);
                if (c[8] != 0) parameters.Add(ParameterTexts.Create("Addresses", "MacAddress", string.Join("-", Enumerable.Range(0, 6).Select(i => mac.Substring(2 * i, 2)))));
                return true;
            // the length in the block is that of the whole record; behind it the way the module identifies itself: its MAC address
            case DhcpIdentification when data.AsSpan().SequenceEqual(IdentifiedByMac):
                parameters.Add(ParameterTexts.Create("Addresses", "DhcpSupportedMode", "MacAddress"));
                return true;
            case CommunicationServiceList when c.Length > 2:
                // up to firmware V2.2 the length of the record can lack the value of the last service
                return CommunicationServices.Decode(data.Length == 6 + c.Length + 2 && data.AsSpan().EndsWith((ReadOnlySpan<byte>)[4, 0, 0, 2, 0, 0]) ? data[6..] : c, parameters);
            case GeneralCommunication when c.Length > 2:
                return CommunicationServices.DecodeGeneral(c, parameters);
            case CpuCommunication when c.Length > 2:
                return CommunicationServices.DecodeCpuCommunication(data[5], c, parameters);
            case TelecontrolConnections:
                return CommunicationServices.DecodeConnections(c, parameters);
            case Dnp3Settings:
                return CommunicationServices.DecodeDnp3(c, parameters);
            case Iec104Settings:
                return CommunicationServices.DecodeIec104(c, parameters);
            case CommunicationTime:
                return CommunicationServices.DecodeTime(c, parameters);
            case InterfaceAssignment when c.Length == 6 && c[3] <= 1 && c.AsSpan(0, 3).IndexOfAnyExcept((byte)0) < 0 && c.AsSpan(4).IndexOfAnyExcept((byte)0) < 0: // padding, setting, padding
                if (c[3] != 0) parameters.Add(ParameterTexts.Create("IO device", AssignmentId, "True"));
                return true;
            case SlotList when IsSlotList(c): // the setting of each interface is shown with it
                return true;
            case BusTime when !profibus && StationTime(data) is { } time:
                parameters.Add(time);
                return true;
            // padding, address, origin of the address, padding; the address is shown with the interface
            case NetworkRecords.ProfibusStation when profibus && c.Length == 6 && c[4] <= 1 && c[5] == 0 && c.AsSpan(0, 3).IndexOfAnyExcept((byte)0) < 0:
                if (c[4] != 0) parameters.Add(ParameterTexts.Create("Addresses", "PbAddressFromProgram", "True"));
                return true;
            case ModuleTimes when data.AsSpan().SequenceEqual(FixedModuleTimes): // two times of 60 s, the same in all of these modules
                return true;
            case NetworkRecords.SlaveIdent when profibus && NetworkRecords.IsSlaveIdent(c):
                return true;
            // padding, 2, number of the reserved access points and their numbers; without a reservation there is no record
            case ReservedAccessPoints when profibus && c.Length > 4 && c[0] == 0 && c[1] == 0 && c[2] == 2 && c.Length == 4 + c[3]:
                parameters.Add(new("Interface options", ParameterTexts.Name("ReservedLsaps"), string.Join(", ", c[4..]), "", "ReservedLsaps", string.Join(",", c[4..])));
                return true;
            case NetworkManagement when c.Length >= 6 && Padded(c[4]) is var first && c.Length >= 6 + first + c[5]: // options, lengths, names
                void Snmp(string id, string value) => parameters.Add(ParameterTexts.Create("SNMP", id, value));
                Snmp("SNMPActive", (U32(0) & 1) != 0 ? "True" : "False");
                Snmp("SNMPReadOnlyActive", (U32(0) & 2) == 0 ? "True" : "False");
                Snmp("SNMPReadOnlyCommunityName", System.Text.Encoding.ASCII.GetString(c, 6, c[4]));
                Snmp("SNMPReadWriteCommunityName", System.Text.Encoding.ASCII.GetString(c, 6 + first, c[5]));
                return true;
            case RemoteSettings when c.Length >= 4: // record number and origin of the setting for each of the records
                var origins = new Dictionary<long, long>();
                for (int p = 6; p + 8 <= c.Length; p += 8) origins[U32(p)] = U32(p + 4);
                bool named = origins.GetValueOrDefault(HostName) != 0 || origins.GetValueOrDefault(DomainName) != 0;
                parameters.Add(ParameterTexts.Create("Host name and domain", "HostAndDomainnameActive", named ? "True" : "False"));
                if (named && Origin(origins.GetValueOrDefault(HostName)) is { } host) parameters.Add(ParameterTexts.Create("Host name and domain", "HostnameConfiguration", host));
                if (named && Origin(origins.GetValueOrDefault(DomainName)) is { } domain) parameters.Add(ParameterTexts.Create("Host name and domain", "DomainConfiguration", domain));
                if (origins.GetValueOrDefault(NetworkManagement) switch { 1 => "0", 8 => "1", _ => null } is { } management) parameters.Add(ParameterTexts.Create("SNMP", "SNMPConfigurationSource", management));
                if (origins.TryGetValue(NameServers, out long resolve)) parameters.Add(ParameterTexts.Create("DNS", "PnDnsConfigNameResolve", resolve switch { 0 => "Deactivated", 1 => "Project", 2 => "Remotely", 4 => "Device", var other => Invariant(other) }));
                return true;
            case LoadLimit when c.Length >= 4 && c[2] <= 1 && c[3] <= 1: // padding, limited, not adjustable in this CPU
                parameters.Add(ParameterTexts.Create("Interface options", "LoadLimitation", c[2] != 0 ? "True" : "False"));
                return true;
            case SendClock when c.Length >= 2:
                double clock = BinaryPrimitives.ReadUInt16BigEndian(c) * 31.25; // units of 31.25 us
                parameters.Add(new("IO cycle", "Send clock", (clock / 1000).ToString("0.######", CultureInfo.InvariantCulture), "ms", "PnSendClock",
                    (clock * 1000).ToString("0", CultureInfo.InvariantCulture)));
                return true;
            default:
                return false;
        }
    }

    /// <summary>The role of a device in the synchronization of IRT: without the record it is not synchronized (block PDSyncData, IEC 61158).</summary>
    static void Synchronization(List<(int Number, byte[] Data)> records, List<HardwareParameter> parameters)
    {
        const int Role = 42, Name = 46; // behind padding, domain id, reserved interval, windows and factors; the name with its length
        byte[] c = records.Where(r => r.Number == SynchronizationSettings).SelectMany(r => NetworkRecords.Blocks(r.Data)).FirstOrDefault(b => b.Type == 0x0203).Content ?? [];
        int role = c.Length > Name ? BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(Role)) & 3 : 0;
        parameters.Add(ParameterTexts.Create("IO cycle", "SyncRole", role switch { 0 => "NotSynchronized", 1 => "SyncSlave", _ => "SyncMaster" }));
        if (role != 0 && c.Length >= Name + 1 + c[Name])
            parameters.Add(new("IO cycle", "Sync domain", System.Text.Encoding.ASCII.GetString(c, Name + 1, c[Name])));
    }

    /// <summary>The role in the MRP ring: domain id (16 bytes) and role; the settings of one ring or, behind a header, a block for each ring (IEC 61158).</summary>
    static void RingRole(List<(int Number, byte[] Data)> records, List<HardwareParameter> parameters)
    {
        const ushort Ring = 0x0211, RingInstance = 0x0231;
        foreach (var (type, content) in records.Where(r => r.Number == RingSettings).SelectMany(r => NetworkRecords.Blocks(r.Data)))
        {
            if (type != Ring) continue;
            byte[] c = content.Length > 2 && NetworkRecords.Blocks(content[2..]).FirstOrDefault(b => b.Type == RingInstance).Content is { } instance ? instance : content;
            if (c.Length < 20) continue;
            int role = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(18)); // padding, domain id, role
            parameters.Add(ParameterTexts.Create("Media redundancy", "MediaRedundancyRole", role switch { 0 => "NotInRing", 1 => "Client", 2 => "Manager", 3 => "ManagerAuto", _ => Invariant(role) }));
            // padding, domain id, then a bit each for the check of the manager and of the domain: one setting switches both
            byte[] check = records.Where(r => r.Number == RingChecks).SelectMany(r => NetworkRecords.Blocks(r.Data)).FirstOrDefault().Content ?? [];
            if (role != 0 && check.Length >= 4)
                parameters.Add(ParameterTexts.Create("Media redundancy", "MrpDiagnosticInterrupts", BinaryPrimitives.ReadUInt32BigEndian(check.AsSpan(check.Length - 4)) switch { 0 => "False", 3 => "True", var other => Invariant(other) }));
        }
    }

    /// <summary>A port of an interface in a ring with the setting whether it is one of the two ring ports: only these have the record.</summary>
    public static HardwareModule RingPort(HardwareModule port, HardwareModule network) =>
        network.Parameters.FirstOrDefault(p => p.Id == "MediaRedundancyRole") is null or { RawValue: "NotInRing" } ? port
        : port with { Parameters = [.. port.Parameters, ParameterTexts.Create("Media redundancy", "RingPort", port.Records.Any(r => r.Number == RingPortSettings) ? "True" : "False")] };

    /// <summary>Where a setting comes from, as TIA Portal numbers it: 0 none, 1 set at the device, 2 set in the project, 3 set remotely.</summary>
    static string? Origin(long code) => code switch { 0 => "0", 1 => "2", 2 => "3", 4 => "1", _ => null };

    static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    const string TimeServersId = "TimeSynchronizationNtp", TimeIntervalId = "TimeSynchronizationUpdateInterval", TimeAddressesId = "TimeSynchronizationServers", TimeOriginId = "TimeSynchronizationNtpV2";

    /// <summary>The origin of the NTP servers, a setting of the CPU that shows in the network parameters of its interfaces.</summary>
    public static void TimeSynchronization(IEnumerable<HardwareModule> interfaces, List<HardwareParameter> parameters)
    {
        var settings = interfaces.SelectMany(i => i.Parameters).Where(p => p.Id is TimeServersId or TimeOriginId).ToList();
        string? origin = settings.FirstOrDefault(p => p.Id == TimeOriginId)?.RawValue;
        if (origin is null && settings.Any(p => p.RawValue == "True")) return; // servers without a stated origin
        if (settings.Count > 0) parameters.Add(ParameterTexts.Create("Time synchronization", TimeOriginId, origin ?? "0"));
    }

    static byte[] Block(IEnumerable<byte[]> data, ushort type) => data.SelectMany(NetworkRecords.Blocks).FirstOrDefault(b => b.Type == type).Content ?? [];

    /// <summary>The network parameters of an interface: an object of its own for the CPU, records for a communication module; null when it has none or they are withheld.</summary>
    static List<byte[]>? NetworkSettings(PObject o)
    {
        if (o.Number(Ids.HardwareId) is null) return null;
        if (o.Children.FirstOrDefault(n => n.ClassId == Ids.NetworkParameters) is { } network) return [.. network.SparseBytes(Ids.NetworkSettings).Select(s => s.Data)];
        List<byte[]> records = [.. o.Records().Select(r => r.Data)];
        return records.Any(NetworkRecords.IsAddress) ? records : null;
    }

    /// <summary>A DNS record without servers is only known for the CPU itself, not for the interface of a communication processor.</summary>
    public static bool IsUnknown(int number, byte[] data, int subSlot) => number == NameServers && subSlot >= 0x8000 && NetworkRecords.IsEmpty(data);

    /// <summary>What a communication processor of newer firmware has without NTP: only the settings, without the addresses that the header still counts.</summary>
    static readonly byte[] NoTimeServers = Convert.FromHexString("80000040010100001001000C010000000801000000000040");

    /// <summary>
    /// A record of a communication module that is decoded with the settings of its interface: addresses, their origin and the NTP servers.
    /// </summary>
    public static bool IsNetworkSetting(int number, byte[] data, bool profinet) => profinet && number == BusTime && data.AsSpan().SequenceEqual(NoTimeServers)
        || NetworkRecords.Blocks(data).ToList() is [var (type, content)] && (profinet && (NetworkRecords.IsAddress(data) || type is AddressOrigin or NameOrigin || number == BusTime && type == TimeServers));

    /// <summary>Origin of an IP address from a DHCP server whose client ID the program can change.</summary>
    const int DhcpAtRuntime = 2;

    /// <summary>How an interface of the CPU gets its IP address and its device name.</summary>
    public static void AddressSource(PObject o, List<HardwareParameter> parameters)
    {
        if (NetworkSettings(o) is not { } settings) return;
        if (Block(settings, AddressOrigin) is { Length: >= 4 } origin // padding, origin
            && BinaryPrimitives.ReadUInt16BigEndian(origin.AsSpan(2)) switch { 0 => "Project", 1 or DhcpAtRuntime => "Dhcp", 0xFFFF => "OtherPath", _ => null } is { } source)
            parameters.Add(ParameterTexts.Create("Addresses", "IpProtocolSelection", source));
        if (Block(settings, NameOrigin) is { Length: >= 4 } name && BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(2)) switch { 0 => "False", 0xFFFF => "True", _ => null } is { } direct)
            parameters.Add(ParameterTexts.Create("Addresses", "PnDeviceNameSetDirectly", direct));
        if (Block(settings, DhcpMode) is { Length: >= 4 } dhcp)
        {
            const int ByMac = 1, ByClient = 3; // padding, kind, length and text of the client ID
            if (dhcp[2] == ByMac) parameters.Add(ParameterTexts.Create("Addresses", "DhcpSupportedMode", "MacAddress"));
            else if (dhcp[2] == ByClient && 4 + dhcp[3] <= dhcp.Length)
            {
                parameters.Add(ParameterTexts.Create("Addresses", "DhcpSupportedMode", "ClientId"));
                parameters.Add(ParameterTexts.Create("Addresses", "DhcpClientId", Encoding.UTF8.GetString(dhcp, 4, dhcp[3])));
                parameters.Add(ParameterTexts.Create("Addresses", "DhcpClientIDModifiedAtRuntime",
                    Block(settings, AddressOrigin) is { Length: >= 4 } from && BinaryPrimitives.ReadUInt16BigEndian(from.AsSpan(2)) == DhcpAtRuntime ? "True" : "False"));
            }
        }
    }

    /// <summary>What a PROFINET interface can be: only an interface that can be an IO controller has the settings of one. Null when the properties are withheld.</summary>
    public static string? OperatingMode(PObject o, bool device) => HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)) is { Count: > 0 } properties
        ? (properties.ContainsKey(DeviceReplacement), device) switch
        {
            (true, true) => "IoController, IoDevice",
            (true, false) => "IoController",
            (false, true) => "IoDevice",
            _ => "None",
        }
        : null;

    /// <summary>The settings of an interface that is an IO device itself. The identification of the distributor stands behind the mark that it is in use.</summary>
    public static void IoDevice(PObject o, List<HardwareParameter> parameters)
    {
        if (parameters.All(p => p.Id != AssignmentId)) parameters.Add(ParameterTexts.Create("IO device", AssignmentId, "False"));
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties));
        string text = properties.GetValueOrDefault(Distributor) ?? "";
        parameters.Add(ParameterTexts.Create("IO device", "UseDistributorID", text.StartsWith('1') ? "True" : "False"));
        if (text.Length > 1) parameters.Add(new("IO device", ParameterTexts.Name("DistributorID"), text[1..], "", "DistributorID", text[1..]));
    }

    /// <summary>The properties of the interface of an IO device: the number of IO controllers outside the project that have access to it, and how its update time is set.</summary>
    public static void DeviceInterface(Dictionary<ulong, string> properties, List<HardwareParameter> parameters)
    {
        if (properties.TryGetValue(ManualUpdateTime, out string? manual)) // 0 automatic, 1 manual, 2 manual and adapted to the send clock
        {
            parameters.Add(ParameterTexts.Create("IO cycle", "PnUpdateTimeAutoCalculation", manual == "0" ? "True" : "False"));
            if (manual is "1" or "2") parameters.Add(ParameterTexts.Create("IO cycle", "PnUpdateTimeAdaption", manual == "2" ? "True" : "False"));
        }
        if (properties.TryGetValue(ExternalControllers, out string? count)) parameters.Add(ParameterTexts.Create("Shared device", "NumberOfExternalIoControllers", count));
    }

    /// <summary>How the times Ti and To of a device in isochronous mode are found. The CPU has the value for every device, also without this mode.</summary>
    public static HardwareParameter? IsochronousTimes(PObject o) => IsochronousTimes(o.Bytes(Ids.SubmoduleProperties));

    /// <summary>The send clock and the calculation of the times for central modules in isochronous mode. The CPU has the value for the calculation also without this mode.</summary>
    public static void CentralIsochronousMode(byte[] properties, List<HardwareParameter> parameters, string orderNumber, string firmware)
    {
        if (parameters.FindIndex(p => p is { Group: "Isochronous mode", Name: "Data cycle" }) is not (>= 0 and var cycle))
        {
            // in this mode the CPU always has the record of the times, so without it the mode is off
            if (HasCentralIsochronousMode(orderNumber, firmware)) parameters.Add(ParameterTexts.Create("Isochronous mode", "IsochronousMode", "False"));
            return;
        }
        parameters[cycle] = parameters[cycle] with { Name = "Send clock", Id = "SendClock", RawValue = parameters[cycle].Value };
        if (IsochronousTimes(properties) is { } times) parameters.Insert(cycle + 1, times);
    }

    /// <summary>What sets the send clock of the central modules in isochronous mode: the station refers to an IO system, or to nothing when the CPU has its own.</summary>
    public static HardwareModule WithSendClockSource(HardwareModule module, bool ofIoSystem)
    {
        var parameters = module.Parameters.ToList();
        int clock = parameters.FindIndex(p => p is { Group: "Isochronous mode", Id: "SendClock" });
        if (clock < 0) return module;
        parameters.Insert(clock, ParameterTexts.Create("Isochronous mode", "SourceCycleTime", ofIoSystem ? "1" : "0"));
        return module with { Parameters = parameters };
    }

    /// <summary>
    /// Whether the front connectors of a CPU 1512C are wired like the ones of a CPU 1511C: one byte for each of the six counters, then this setting.
    /// A CPU 1511C has the same property, but no such setting.
    /// </summary>
    public static void FrontConnectors(byte[] properties, List<HardwareParameter> parameters, string orderNumber)
    {
        const ulong CountersAndConnectors = 50;
        if (!orderNumber.Contains(" 512-1C", StringComparison.Ordinal) || !HardwareObject.Properties(properties).TryGetValue(CountersAndConnectors, out string? text)) return;
        var data = new byte[16];
        string? raw = Convert.TryFromBase64String(text, data, out int length) && length == 7 ? data[6] switch { 0 => "False", 1 => "True", _ => null } : null;
        parameters.Add(raw is null ? new("General", ParameterTexts.Name("ActivateFrontConnectorCompatibility"), PlainTextGaps.Mark, "", "", "") : ParameterTexts.Create("General", "ActivateFrontConnectorCompatibility", raw));
    }

    /// <summary>Whether the central modules of a CPU can work in isochronous mode: the rack mounted standard, fail-safe and technology CPUs, since firmware V2.6.</summary>
    static bool HasCentralIsochronousMode(string orderNumber, string firmware) =>
        ModuleNames.StandardType(orderNumber) is ['6', 'E', 'S', '7', ' ', '5', '1', _, '-', _, 'A' or 'F' or 'T' or 'U', ..]
        && Version.TryParse(firmware.TrimStart('V'), out var version) && version >= new Version(2, 6);

    /// <summary>The partner of a port in its settings: the device name as entered, the number of the port and the slot of the interface, separated by the character 1.</summary>
    public static (string Port, string Station)? NamedPartner(PObject o) =>
        HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)).GetValueOrDefault(1078ul)?.Split('\u0001') is [{ Length: > 0 } name, var port, _]
        && int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? ($"port-{number:000}", name) : null;

    /// <summary>The times Ti and To in milliseconds that are entered for the IO system of an interface, null when they are calculated.</summary>
    public static (string Ti, string To)? EnteredTimes(PObject o) =>
        HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)).GetValueOrDefault(1064ul)?.Split(',') is [var ti, var to]
        && decimal.TryParse(ti, NumberStyles.None, CultureInfo.InvariantCulture, out decimal first) && decimal.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out decimal second)
            ? (Milliseconds(first), Milliseconds(second)) : null;

    static string Milliseconds(decimal nanoseconds) => (nanoseconds / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>The times Ti and To of an IO system: those entered, or the calculated ones of the devices that take them from the organization block.</summary>
    public static IEnumerable<HardwareParameter> IsochronousTimes((string Ti, string To)? entered, IReadOnlyList<HardwareDevice> devices)
    {
        string? Time(string id) => devices.Where(d => Values(d, "IsochronousTiToCalculationMode").Contains("FromOB")).SelectMany(d => Values(d, id))
            .MaxBy(v => decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal time) ? time : 0); // head modules hold the shortest times possible
        if ((entered?.Ti ?? Time("IsochronousTi")) is not { } ti || (entered?.To ?? Time("IsochronousTo")) is not { } to) return [];
        return
        [
            ParameterTexts.Create("Isochronous mode", "IsochronousTiToAutoCalculation", entered is null ? "True" : "False"),
            ParameterTexts.Create("Isochronous mode", "IsochronousTi", ti), ParameterTexts.Create("Isochronous mode", "IsochronousTo", to),
        ];
        static IEnumerable<string> Values(HardwareDevice d, string id) => d.Modules.SelectMany(m => m.WithSubmodules()).SelectMany(m => m.Parameters).Where(p => p.Id == id).Select(p => p.RawValue);
    }

    static HardwareParameter? IsochronousTimes(byte[] properties) =>
        HardwareObject.Properties(properties).TryGetValue(1, out string? mode)
            ? ParameterTexts.Create("Isochronous mode", "IsochronousTiToCalculationMode", mode switch { "0" => "FromOB", "1" => "AutomaticMinimum", "2" => "Manual", _ => $"code {mode}" }) : null;

    /// <summary>The NTP servers of an interface out of its network parameters.</summary>
    public static void TimeSynchronization(PObject o, List<HardwareParameter> parameters)
    {
        if (NetworkSettings(o) is not { } settings) return;
        byte[] c = Block(settings, TimeServers);
        byte[] own = c.Length > 2 ? Block([c[2..]], TimeServerAddresses) : []; // a communication processor has the addresses behind the settings
        c = c.Length > 2 ? Block([c[2..]], TimeServerSettings) : []; // padding, then the settings
        if (c.Length < 10)
        {
            parameters.Add(ParameterTexts.Create("Time synchronization", TimeServersId, "False"));
            return;
        }
        const int Role = 4, AnyServer = 5, Off = 0, Takes = 2;
        if (own.Length > 0 && (c[Role] is not (Off or Takes) || c[AnyServer] > 1)) return;
        byte[] a = own.Length > 0 ? own : Block([c[10..]], TimeServerAddresses);
        if (a.Length < 6) return;
        if (own.Length > 0 && c[Role] == Off)
        {
            parameters.Add(ParameterTexts.Create("Time synchronization", TimeServersId, "False"));
            return;
        }
        int count = BinaryPrimitives.ReadUInt16BigEndian(a.AsSpan(2));
        // a CPU from firmware V4.1 on has the addresses behind the settings too, with the origin; a communication processor and an S7-1200 have 0 there
        if (Origin(BinaryPrimitives.ReadUInt16BigEndian(a.AsSpan(4))) is { } origin && (own.Length == 0 || origin != "0")) parameters.Add(ParameterTexts.Create("Time synchronization", TimeOriginId, origin));
        parameters.Add(ParameterTexts.Create("Time synchronization", TimeServersId, count > 0 ? "True" : "False"));
        for (int i = 0; own.Length > 0 && i < count && 6 + 8 * i + 8 <= a.Length; i++) // an entry left empty keeps its place here
        {
            string address = NetworkRecords.Address(a.AsSpan(6 + 8 * i + 4, 4));
            parameters.Add(new("Time synchronization", $"NTP server {i + 1}", address.Length > 0 ? address : "none", "", $"TimeSynchronizationServer{i + 1}", address.Length > 0 ? address : "0.0.0.0"));
        }
        if (own.Length > 0) parameters.Add(ParameterTexts.Create("Time synchronization", "TimeSynchronization_AcceptTimeFromNonSynchronizedNtpServers", c[AnyServer] != 0 ? "True" : "False"));
        var servers = new List<string>(); // in their order, without a gap for an entry left empty, so without the number of the entry
        for (int i = 0; own.Length == 0 && i < count && 6 + 8 * i + 8 <= a.Length; i++) servers.Add(NetworkRecords.Address(a.AsSpan(6 + 8 * i + 4, 4))); // length, padding, address
        if (servers.Count > 0)
            parameters.Add(new("Time synchronization", ParameterTexts.Name(TimeAddressesId), string.Join(", ", servers), "", TimeAddressesId, string.Join(",", servers)));
        parameters.Add(ParameterTexts.Create("Time synchronization", TimeIntervalId, Invariant(BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(6)))));
    }

    /// <summary>The settings of a port. A setting that differs from the default is a block in the records or a property; no block means the default.</summary>
    public static void Port(PObject o, List<(int Number, byte[] Data)> records, List<HardwareParameter> parameters)
    {
        if (o.Number(Ids.HardwareId) is null) return; // without read access the records are withheld, so nothing is known
        void Flag(string id, bool value) => parameters.Add(ParameterTexts.Create("Port options", id, value ? "True" : "False"));
        // padding, slot, subslot, then the settings
        List<(ushort Type, byte[] Content)> Settings(int number) => [.. records.Where(r => r.Number == number).SelectMany(r => NetworkRecords.Blocks(r.Data))
            .SelectMany(b => NetworkRecords.Blocks(b.Content.Length > 6 ? b.Content[6..] : []))];
        var blocks = Settings(NetworkRecords.PortDataAdjust);
        uint Value(ushort type, int length)
        {
            byte[] c = blocks.FirstOrDefault(b => b.Type == type).Content ?? [];
            return c.Length < 2 + length ? 0 : length == 2 ? BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(2)) : BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(2));
        }
        // only a port for fiber-optic cables has this record: type of the fiber and type of the cable
        byte[] fiber = records.Where(r => r.Number == NetworkRecords.PortFiberOptic).SelectMany(r => NetworkRecords.Blocks(r.Data)).FirstOrDefault(b => b.Type == FiberOptic).Content ?? [];
        parameters.Add(ParameterTexts.Create("Port options", "MediumAttachmentType", fiber.Length >= 10 ? "FiberOptic" : "Copper"));
        if (fiber.Length >= 10) parameters.Add(ParameterTexts.Create("Port options", "CableName", Invariant(BinaryPrimitives.ReadInt64BigEndian(fiber.AsSpan(2)))));
        bool active = Value(LinkState, 2) != 2;
        Flag("PortActivation", active);
        if (!active) return;
        var checks = Settings(NetworkRecords.PortDataCheck);
        byte[] rate = checks.FirstOrDefault(b => b.Type == TransmissionCheck).Content ?? [];
        int mau = rate.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(rate) : (int)Value(FixedTransmission, 2);
        parameters.Add(mau is 0 or Tp100FullDuplex
            ? ParameterTexts.Create("Port options", "TransmissionRateAndDuplex", mau == 0 ? "Automatic" : "TP100MbpsFullDuplex")
            : new("Port options", ParameterTexts.Name("TransmissionRateAndDuplex"), $"MAU type {mau}"));
        Flag("TransmissionRateAutoNegotiation", !blocks.Any(b => b.Type == FixedTransmission));
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties));
        Flag("PortMonitoring", checks.Any(b => b.Type == LinkStateCheck) || properties.ContainsKey(PortMonitoring)); // a property while the port has no partner
        if (properties.TryGetValue(DelaySelection, out string? selection) && selection is "0" or "1") // only with a partner port
            parameters.Add(ParameterTexts.Create("Port options", "SignalDelaySelection", selection == "0" ? "CableLength" : "SignalDelayTime"));
        if (properties.TryGetValue(CableDelay, out string? delay) && PortDelays.Entered(selection, delay) is { } entered) parameters.Add(entered); // of a device without monitoring of the line delay
        Flag("AlternativePartnerPorts", properties.ContainsKey(AlternativePartners));
        Flag("EndOfTopologyDiscovery", (Value(PeerBoundary, 4) & 1) != 0);
        Flag("EndOfDetectionOfAccessibleDevices", (Value(EndOfDetection, 4) & 1) != 0);
        Flag("EndOfSyncDomain", (Value(DomainBoundary, 4) & 1) != 0);
    }

    /// <summary>The comparison of preset and actual module: a property of the submodule or, for server modules, of the module.</summary>
    public static void Comparison(byte[] properties, List<HardwareParameter> parameters) => Comparison(HardwareObject.Properties(properties), parameters);

    public static void Comparison(Dictionary<ulong, string> properties, List<HardwareParameter> parameters)
    {
        if (properties.TryGetValue(PresetComparison, out string? value)) parameters.Add(ParameterTexts.Create("Startup", PresetComparisonId, value));
    }

    /// <summary>Order numbers of the BaseUnits by their number in the property of the module.</summary>
    static readonly Dictionary<int, string> BaseUnits = new()
    {
        [0] = "6ES7 193-6BP00-0DA0", [1] = "6ES7 193-6BP00-0BA0", [2] = "6ES7 193-6BP20-0DA0", [3] = "6ES7 193-6BP20-0BA0", [4] = "6ES7 193-6BP00-0DA1", [5] = "6ES7 193-6BP00-0BA1",
        [6] = "6ES7 193-6BP40-0DA1", [7] = "6ES7 193-6BP40-0BA1", [12] = "6ES7 193-6BP20-0BB1", [114] = "6ES7 193-6BP00-0BD0", [124] = "6ES7 193-6BP00-0DU0", [125] = "6ES7 193-6BP00-0BU0", [265] = "6ES7 193-6BP20-0BB0", [275] = "6ES7 193-6BP20-0DC0", [19465] = "3RK1 908-0AP00-0CP0",
        [19464] = "3RK1 908-0AP00-0AP0", [19466] = "3RK1 908-0AP00-0BP0", [19467] = "3RK1 908-0AP00-0DP0", [19468] = "3RK1 908-0AP00-0EP0", [19469] = "3RK1 908-0AP00-0FP0", [19470] = "3RK1 908-0AP00-0GP0", [19471] = "3RK1 908-0AP00-0HP0", [19472] = "3RK1 908-0AP00-0JP0", [19473] = "3RK1 908-0AP00-0KP0",
    };

    /// <summary>
    /// The BaseUnit of an ET 200SP module and its potential group, which a head module does not get in every case with a record: both are in a
    /// property of the module. A selected BaseUnit fixes the potential group: the light ones (…-0D…) open a new one.
    /// </summary>
    public static void Potential(Dictionary<ulong, string> properties, List<HardwareParameter> parameters)
    {
        const int NewGroup = 0x400, Selected = 0x10000;
        if (!properties.TryGetValue(BaseUnitOptions, out string? text) || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int options)) return;
        string? unit = options >= Selected ? BaseUnits.GetValueOrDefault(options - Selected) : null;
        parameters.Add(new("Module", ParameterTexts.Name("BaseUnit"), options < Selected ? "not specified" : unit ?? $"unknown ({options - Selected})", "", "BaseUnit", unit ?? (options < Selected ? "" : text)));
        if (parameters.Any(p => p.Id == "PotentialGroup")) return;
        if (unit is not null && unit.StartsWith("6ES7", StringComparison.Ordinal)) parameters.Add(ParameterTexts.Create("Module", "PotentialGroup", unit.Contains("-0D", StringComparison.Ordinal) ? "1" : "0"));
        if ((options & ~1) is 0 or NewGroup && options != 1) parameters.Add(ParameterTexts.Create("Module", "PotentialGroup", (options & NewGroup) != 0 ? "1" : "0"));
    }

    /// <summary>
    /// The encoder of each channel that is the position input of a technology object, ten bytes for a channel: rotary encoder or linear scale,
    /// distance between two increments and the reference speed as it was entered. The record of the module has the speed of a linear scale in increments.
    /// </summary>
    public static void PositionInputs(byte[] property, List<HardwareParameter> parameters)
    {
        const int Size = 10;
        if (property.Length % Size != 0) return;
        for (int channel = 0; channel * Size < property.Length; channel++)
        {
            string group = $"Channel {channel}";
            if (!parameters.Any(p => p.Group == group && p is { Id: ParameterLayouts.ModeId, RawValue: "269" })) continue;
            var data = property.AsSpan(channel * Size, Size);
            bool linear = data[1] == 0;
            Set("EncoderType", linear ? "7" : "8");
            // the speed of a rotary encoder is right in the record, the property can be without it
            if (linear || !parameters.Any(p => p.Group == group && p.Id == "ReferenceSpeed"))
                Set("ReferenceSpeed", BinaryPrimitives.ReadSingleBigEndian(data[6..]).ToString("0.#######", CultureInfo.InvariantCulture), linear ? "m/min" : null);
            if (!linear) continue;
            string distance = BinaryPrimitives.ReadUInt32BigEndian(data[2..]).ToString(CultureInfo.InvariantCulture);
            Set("DistanceBetweenIncrements", distance);
            // the record has fixed values for what belongs to a turn: a linear scale has no revolutions
            parameters.RemoveAll(p => p.Group == group && p.Id is ("StepsPerRevolution" or "IncrementsPerRevolution" or "NumberOfRevolutions"));
            // the edges that are counted divide the distance: one, two or four for each increment
            int edges = parameters.Find(p => p.Group == group && p.Id == "SignalEvaluation")?.RawValue switch { "1" => 2, "2" => 4, _ => 1 };
            if (!parameters.Any(p => p.Group == group && p is { Id: "SignalType", RawValue: "5" }))
                Set("FineResolutionIncrementDistance", (BinaryPrimitives.ReadUInt32BigEndian(data[2..]) / (decimal)edges).ToString("0.##", CultureInfo.InvariantCulture));

            void Set(string id, string raw, string? unit = null)
            {
                int at = parameters.FindIndex(p => p.Group == group && p.Id == id);
                var value = ParameterTexts.Create(group, id, raw);
                if (unit is not null) value = value with { Unit = unit };
                if (at >= 0) parameters[at] = value with { LayoutVersion = parameters[at].LayoutVersion };
                else parameters.Add(value);
            }
        }
    }

    /// <summary>
    /// The operating mode of the counters whose record is the same for a technology object and for manual operation: a property of the module
    /// has one byte for each counter. A technology object brings its own settings for counting and measuring: the ones in the record of the
    /// module have no effect then and are not given out.
    /// </summary>
    public static void CounterModes(Dictionary<ulong, string> properties, List<HardwareParameter> parameters)
    {
        const string Counter = "Channel ";
        if (!properties.TryGetValue(ModuleOptions, out string? text)) return;
        byte[] options = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, options, out int length)) return;
        var objects = new HashSet<string>();
        for (int i = 0; i < parameters.Count; i++)
            if (parameters[i] is { RawValue: "", Id: "" } p && p.Name == ParameterTexts.Name(ParameterLayouts.ModeId) && p.Group.StartsWith(Counter, StringComparison.Ordinal)
                && int.TryParse(p.Group.AsSpan(Counter.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int channel) && channel < length && options[channel] is 0 or 2)
            {
                parameters[i] = ParameterTexts.Create(p.Group, ParameterLayouts.ModeId, options[channel] == 0 ? "277" : "278") with { LayoutVersion = p.LayoutVersion };
                if (options[channel] == 0) objects.Add(p.Group);
            }
        parameters.RemoveAll(p => objects.Contains(p.Group) && !(p.Id is ParameterLayouts.ModeId or "ReactionToCpuStop"
            || p.Id.StartsWith("Diagnostics", StringComparison.Ordinal) || p.Id.StartsWith("HardwareInterrupt", StringComparison.Ordinal) || p.Id.StartsWith("SubstituteValue", StringComparison.Ordinal)));
    }

    /// <summary>The settings of a PROFINET subnet that are engineering properties.</summary>
    public static List<HardwareParameter> EthernetSubnet(PObject o)
    {
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubnetProperties));
        var result = new List<HardwareParameter>();
        if (properties.TryGetValue(StandardSubnet, out string? value)) result.Add(ParameterTexts.Create("Network settings", "DefaultSubnet", value));
        if (properties.TryGetValue(Domains, out string? domains)) SubnetDomains(domains, result);
        return result;
    }

    /// <summary>
    /// The sync domains and MRP domains of a subnet in one text: the sync domains, the redundancy managers, the MRP domains. A domain is a list of fields.
    /// A sync domain has its name, high performance, a number, the sync master and fast forwarding, an MRP domain its name, the places of its managers
    /// in the list and whether there is a manager outside of the project.
    /// </summary>
    static void SubnetDomains(string text, List<HardwareParameter> result)
    {
        const char Field = '\u0003', Domain = '\0', Managers = '\u0001', MrpDomains = '\u0086';
        int ring = text.IndexOf(MrpDomains), managers = ring < 0 ? -1 : text.LastIndexOf(Managers, ring);
        if (managers < 0) { result.Add(new("Network settings", "Sync domains and MRP domains", PlainTextGaps.Mark, "", "Domains", text)); return; }
        void Decode(string part, string kind, string id, int fields, params (int Field, string Id)[] settings)
        {
            foreach (string[] f in part.Split(Domain, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Split(Field)))
                foreach (var (at, setting) in settings)
                {
                    bool known = f.Length == fields && f[at] is "True" or "False";
                    string raw = f.Length > at ? f[at] : "";
                    var p = ParameterTexts.Create($"{kind} {f[0]}", setting, raw) with { Id = $"{id}[{f[0]}].{setting}" };
                    result.Add(known ? p : p with { Value = PlainTextGaps.Mark });
                }
        }
        Decode(text[..managers], "Sync domain", "SyncDomain", 5, (1, "HighPerformanceActive"), (4, "FastForwardingActive"));
        Decode(text[(ring + 1)..], "MRP domain", "MrpDomain", 3, (2, "ManagerOutsideOfProjectActive"));
    }

    /// <summary>Types of the optical link modules in a ring, a bit each.</summary>
    static readonly string[] OpticalLinkModules = ["PbOlmP12", "PbOlmG12", "PbOlmG12Eec", "PbOlmG121300"];

    /// <summary>The settings of a PROFIBUS subnet that are engineering properties.</summary>
    public static List<HardwareParameter> ProfibusSubnet(PObject o, bool isochronous = false)
    {
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubnetProperties));
        var result = new List<HardwareParameter>();
        void Add(ulong property, string id)
        {
            if (properties.TryGetValue(property, out string? value)) result.Add(ParameterTexts.Create("Network settings", id, value));
        }
        Add(1010, "PbCyclicDistribution");
        Add(1017, "PbCableConfiguration");
        if (properties.GetValueOrDefault(1017ul) == "True")
        {
            Add(1005, "PbRepeaterCount");
            Add(1006, "PbCopperCableLength");
            Add(1007, "PbOpticalComponentCount");
            Add(1008, "PbOpticalCableLength");
            Add(1018, "PbOpticalRing");
            if (properties.GetValueOrDefault(1018ul) == "True" && int.TryParse(properties.GetValueOrDefault(1009ul), NumberStyles.None, CultureInfo.InvariantCulture, out int types))
                for (int i = 0; i < OpticalLinkModules.Length; i++)
                    result.Add(ParameterTexts.Create("Network settings", OpticalLinkModules[i], (types >> i & 1) != 0 ? "True" : "False"));
        }
        Add(1011, "PbTslotInit"); // user-defined profile only
        Add(1016, "PbAdditionalNetworkDevices");
        if (isochronous)
        {
            Add(1013, "DpCycleMinTimeAutoCalculation");
            Add(1014, "IsochronousTiToAutoCalculation");
            Add(1015, "PbAdditionalPassivDeviceForIsochronousMode");
        }
        if (properties.GetValueOrDefault(1016ul) != "True") return result;
        Add(1001, "PbAdditionalDpMaster");
        Add(1002, "PbAdditionalPassiveDevice");
        Add(1003, "PbAdditionalActiveDevice");
        if (properties.GetValueOrDefault(1004ul) switch { "0" => "Low", "1" => "Medium", "2" => "High", _ => null } is { } load) result.Add(ParameterTexts.Create("Network settings", "PbAdditionalCommunicationLoad", load));
        return result;
    }

    /// <summary>Record of the interface of an IO device with the settings of SNMP (IEC 61158).</summary>
    const int DeviceNetworkManagement = 0x8200;

    /// <summary>The access by SNMP to an IO device: 0 none, 1 reading, 2 reading and writing; null when the record is none of these.</summary>
    public static int? DeviceSnmp(int number, byte[] data)
    {
        if (number != DeviceNetworkManagement || NetworkRecords.Blocks(data).ToList() is not [(0x0300, var c)] || c.Length < 4) return null;
        int read = c[2], at = 3 + read;
        if (at >= c.Length || at + 1 + c[at] > c.Length || c.Length != 2 + Padded(2 + read + c[at])) return null;
        return BinaryPrimitives.ReadUInt16BigEndian(c) is var access and <= 2 ? access : null;
    }

    /// <summary>The settings of SNMP of a head module: the access is in a record of its interface, the names are engineering properties.</summary>
    public static void HeadModule(PObject o, IEnumerable<PObject> parts, List<HardwareParameter> parameters)
    {
        var properties = HardwareObject.Properties(o.Bytes(Ids.ModuleProperties));
        if (!properties.TryGetValue(SnmpSynchronize, out string? synchronize)) return;
        parameters.Add(ParameterTexts.Create("SNMP", "SNMPSynchronizeActive", synchronize));
        if (parts.SelectMany(p => p.Records()).Select(r => DeviceSnmp(r.Number, r.Data)).FirstOrDefault(a => a is not null) is { } access)
        {
            parameters.Add(ParameterTexts.Create("SNMP", "SNMPActive", access != 0 ? "True" : "False"));
            parameters.Add(ParameterTexts.Create("SNMP", "SNMPReadOnlyActive", access == 1 ? "True" : "False"));
        }
        if (properties.TryGetValue(SnmpReadName, out string? read)) parameters.Add(ParameterTexts.Create("SNMP", "SNMPReadOnlyCommunityName", read));
        if (properties.TryGetValue(SnmpWriteName, out string? write)) parameters.Add(ParameterTexts.Create("SNMP", "SNMPReadWriteCommunityName", write));
    }

    /// <summary>Whether a PROFINET head module of the ET 200MP or ET 200SP can work in isochronous mode.</summary>
    public static bool HasIsochronousMode(string orderNumber, string firmware)
    {
        if (orderNumber.IndexOf(" 155-", StringComparison.Ordinal) is not (> 0 and var at) || orderNumber.Length < at + 14) return false;
        string family = orderNumber.Substring(at + 5, 3), variant = orderNumber.Substring(at + 11, 2); // 6ES7 155-6AU01-0CN0: 6AU and 0C
        return family switch
        {
            "5AA" => orderNumber[at + 13] != 'A', // 0AA0 is the basic type
            "5MU" => Version.TryParse(firmware.TrimStart('V'), out var version) && version >= new Version(5, 2),
            "6AU" or "6MU" => variant[1] is 'C' or 'D',
            _ => false,
        };
    }

    /// <summary>The setting how network faults are reported, from the alarm classes of the interfaces: for configurations of a TIA Portal that does not load it as a property.</summary>
    public static HardwareParameter? NetworkFaultsFromInterfaces(IEnumerable<PObject> parts, string firmware)
    {
        if (!Version.TryParse(firmware.TrimStart('V'), out var version) || version < FirstWithNetworkFaults) return null;
        var classes = parts.Where(p => p.ClassId == Ids.Interface).Select(p => p.Bytes(Ids.AlarmClasses)).Where(b => b.Length >= 4 && b.Length == 2 + 2 * BinaryPrimitives.ReadUInt16BigEndian(b))
            .Select(b => (int)BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(b.Length - 2))).Distinct().ToList();
        return classes is [FaultClass or MaintenanceClass] ? ParameterTexts.Create("System diagnostics", NetworkFaultsId, classes[0] == MaintenanceClass ? "True" : "False") : null;
    }

    static readonly Version FirstWithNetworkFaults = new(2, 5);
    const int FaultClass = 0x50, MaintenanceClass = 0x51;

    /// <summary>The settings of the CPU that are engineering properties of the module.</summary>
    public static void Cpu(PObject o, List<HardwareParameter> parameters)
    {
        var properties = HardwareObject.Properties(o.Bytes(Ids.ModuleProperties));
        if (properties.TryGetValue(NetworkFaults, out string? faults)) parameters.Add(ParameterTexts.Create("System diagnostics", NetworkFaultsId, faults));
        if (properties.TryGetValue(FixedAlarmIds, out string? ids)) parameters.Add(ParameterTexts.Create("System diagnostics", "UseFixedSystemDiagnosticsAlarmIds", ids));
        if (properties.TryGetValue(KeptDiagnosticAlarms, out string? kept)) parameters.Add(ParameterTexts.Create("System diagnostics", "SuppressDeactivatingSystemDiagnosticsAlarms", kept));
        if (properties.TryGetValue(LoadVoltageFailure, out string? load)) parameters.Add(ParameterTexts.Create("System diagnostics", "DetectLoadVoltageFailure", load));
        if (properties.TryGetValue(SystemPowerSupply, out string? supply)) parameters.Add(ParameterTexts.Create("System power supply", "SystemPowerSupplyExternal", supply));
        if (properties.TryGetValue(SnmpSynchronize, out string? synchronize)) parameters.Add(ParameterTexts.Create("SNMP", "SNMPSynchronizeActive", synchronize));
        // only held here while the settings come from the IO controller
        if (properties.TryGetValue(SnmpReadName, out string? read)) parameters.Add(ParameterTexts.Create("SNMP", "SNMPReadOnlyCommunityName", read));
        if (properties.TryGetValue(SnmpWriteName, out string? write)) parameters.Add(ParameterTexts.Create("SNMP", "SNMPReadWriteCommunityName", write));
        if (properties.TryGetValue(OpcUaLicense, out string? license)) parameters.Add(ParameterTexts.Create("Runtime licenses", "OpcUaPurchasedLicense", license));
        if (properties.TryGetValue(EnergyLicenses5, out string? five)) parameters.Add(ParameterTexts.Create("Runtime licenses", "EnergySuitePurchasedLicense5", five));
        if (properties.TryGetValue(EnergyLicenses10, out string? ten)) parameters.Add(ParameterTexts.Create("Runtime licenses", "EnergySuitePurchasedLicense10", ten));
        if (properties.TryGetValue(FailsafeCapability, out string? capability)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_FCapabilityActivated", capability == "1" ? "True" : "False"));
        if (properties.TryGetValue(FailsafeBaseIdByHand, out string? byHand)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_BaseIdManualAssignmentActive", byHand));
        if (properties.TryGetValue(FailsafeBaseId, out string? baseId)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_BaseId", baseId));
        if (properties.TryGetValue(FailsafeBaseIdDelayed, out string? delayed)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_BaseIdDelayedTransferActive", delayed));
        if (properties.TryGetValue(FailsafeSource, out string? source)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_CentralFSourceAddress", source));
        if (properties.TryGetValue(FailsafeMonitoringTime, out string? time)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_DefaultFmonitoringTimeCentral", time));
        if (properties.TryGetValue(FailsafeDestinationLow, out string? low)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_LowerBoundForFDestinationAddresses", low));
        if (properties.TryGetValue(FailsafeDestinationHigh, out string? high)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_UpperBoundForFDestinationAddresses", high));
    }

    /// <summary>The module with the certificates of its web server and its OPC UA server.</summary>
    public static HardwareModule WithCertificates(HardwareModule module, byte[]? web, byte[]? opcUa)
    {
        List<HardwareParameter> parameters = [.. module.Parameters];
        Add("WebserverActivate", web, "Web server", "WebserverCertificate");
        Add("OpcUaServer", opcUa, "OPC UA server", "OpcUaServerCertificate");
        return module with { Parameters = parameters, Submodules = [.. module.Submodules.Select(s => WithCertificates(s, web, opcUa))] };

        void Add(string switchId, byte[]? encoded, string group, string id)
        {
            if (encoded is not null && parameters.Any(p => p.Id == switchId && p.RawValue == "True") && Certificate(encoded, group, id) is { } shown)
                parameters.Insert(parameters.FindLastIndex(p => p.Group == group) + 1, shown);
        }
    }

    /// <summary>A certificate: the common name and the end of its validity; null when it cannot be read.</summary>
    public static HardwareParameter? Certificate(byte[] encoded, string group = "Protection", string id = "PlcCommunicationCertificate")
    {
        try
        {
            if (new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(encoded) is not { } certificate) return null;
            string name = certificate.SubjectDN.GetValueList(Org.BouncyCastle.Asn1.X509.X509Name.CN).FirstOrDefault() ?? certificate.SubjectDN.ToString();
            return ParameterTexts.Create(group, id,
                $"{name}, valid until {certificate.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)} UTC");
        }
        catch (Exception ex) when (ex is Org.BouncyCastle.Security.GeneralSecurityException or IOException or ArgumentException) { return null; }
    }

    /// <summary>The settings of an IO system that are engineering properties.</summary>
    public static List<HardwareParameter> IoSystem(PObject o) => HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)).TryGetValue(SystemNameExtension, out string? extension)
        ? [ParameterTexts.Create("General", "UseIoSystemNameAsDeviceNameExtension", extension)] : [];

    /// <summary>The settings of a module that are engineering properties.</summary>
    public static void Module(PObject o, List<HardwareParameter> parameters)
    {
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties));
        Comparison(o.Bytes(Ids.SubmoduleProperties), parameters);
        Identification(o, parameters);
        if (properties.TryGetValue(SupplyVoltageState, out string? voltage))
            parameters.Add(o.Member(Ids.Position, Ids.PositionSlot) == 0 // the same property has two names: at the head module and at the server module
                ? ParameterTexts.Create("General", "StatusBytes", voltage == "0" ? "False" : "True") : ParameterTexts.Create("General", "VoltageState", voltage));
        if (properties.TryGetValue(PlaceOfDiagnostics, out string? place)) parameters.Add(ParameterTexts.Create("Diagnostics", "DisplayAsiModuleDiagnostics", place));
        if (properties.TryGetValue(FailsafeDataBlock, out string? block)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_FIODBNumber", block));
    }

    static readonly byte[] FixedModuleTimes = Convert.FromHexString("6100001201000000000000000000EA60000000000000EA60");

    /// <summary>A DP master: the groups that take part in SYNC and FREEZE, and their comments.</summary>
    public static void Groups(PObject o, List<HardwareParameter> parameters)
    {
        const ulong Freeze = 11, Sync = 12, FirstComment = 39;
        const int Count = 8;
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties));
        Add(Sync, "DpSyncGroups");
        Add(Freeze, "DpFreezeGroups");
        for (int i = 0; i < Count; i++)
            if (properties.TryGetValue(FirstComment + (ulong)i, out string? comment) && comment.Length > 0)
                parameters.Add(new("Interface options", $"Comment of SYNC/FREEZE group {i + 1}", comment, "", $"DpGroupComment{i + 1}", comment));

        void Add(ulong number, string id)
        {
            if (!properties.TryGetValue(number, out string? text) || !byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out byte groups)) return;
            string list = string.Join(", ", Enumerable.Range(0, Count).Where(i => (groups >> i & 1) != 0).Select(i => i + 1));
            parameters.Add(new("Interface options", ParameterTexts.Name(id), list.Length > 0 ? list : "none", "", id, text));
        }
    }

    /// <summary>A PROFIBUS module that is a DP slave: whether programming devices reach the CPU over it.</summary>
    public static void OwnSlave(PObject o, List<HardwareParameter> parameters)
    {
        const int ActiveOnBus = 808;
        if (HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)).TryGetValue(ActiveOnBus, out string? active) && active is "0" or "1")
            parameters.Add(ParameterTexts.Create("Interface options", "DpSlaveCommissioningAndRouting", active == "1" ? "True" : "False"));
    }

    /// <summary>What the program reads from the inputs of a digital input module that has failed.</summary>
    public static void InputsOnError(PObject o, string orderNumber, List<HardwareParameter> parameters)
    {
        const long KeepLastValue = 0x04;
        string[] digitalInputs = [" 131-6", " 133-6BH", " 521-", " 523-"];
        if (o.Number(Ids.SubmoduleOptions) is { } options && digitalInputs.Any(t => orderNumber.Contains(t, StringComparison.Ordinal)))
            parameters.Add(ParameterTexts.Create("Inputs", "ReactionToError", (options & KeepLastValue) != 0 ? "1" : "2"));
    }

    /// <summary>The identification data I&amp;M 1 to 3 (IEC 61158): plant designation and location identifier, installation date, additional information.</summary>
    public static void Identification(PObject o, List<HardwareParameter> parameters)
    {
        const uint FirstKey = 0xAFF2; // record 0xAFF1 is I&M 1
        foreach (var (key, data) in o.SparseBytes(Ids.IdentificationRecords))
        {
            byte[] c = NetworkRecords.Blocks(data).FirstOrDefault().Content ?? [];
            if (key == FirstKey && c.Length >= 54)
            {
                Add("PlantDesignation", c[..32]);
                Add("LocationIdentifier", c[32..54]);
            }
            else if (key == FirstKey + 1) Add("InstallationDate", c);
            else if (key == FirstKey + 2) Add("AdditionalInformation", c);
        }

        void Add(string id, byte[] text)
        {
            if (System.Text.Encoding.Latin1.GetString(text).TrimEnd(' ', '\0') is { Length: > 0 } value)
                parameters.Add(new("Identification", ParameterTexts.Name(id), value, "", id, value));
        }
    }

    static byte[]? LinksOf(IEnumerable<(int Number, byte[] Data)> records) =>
        NetworkRecords.Blocks(records.FirstOrDefault(r => r.Number == PlannedLinks).Data ?? []).FirstOrDefault().Content;

    /// <summary>Whether the IO system an interface belongs to is for multiple use: the machine it is loaded into gets its addresses and names on site.</summary>
    public static bool IsForMultipleUse(PObject o) => ConnectionRecords.IsForMultipleUse(LinksOf(o.Records()));

    /// <summary>The settings of an interface that are engineering properties or known by the presence of a record.</summary>
    /// <param name="device">The interface belongs to an IO device.</param>
    /// <param name="errorsUnknown">The interface belongs to a communications processor or to an S7-1200; the CPU does not hold whether it reports communication errors.</param>
    public static void Interface(PObject o, List<(int Number, byte[] Data)> records, bool device, bool errorsUnknown, List<HardwareParameter> parameters)
    {
        if (device && o.Number(Ids.HardwareId) is not null)
        {
            parameters.Add(ParameterTexts.Create("Interface options", "PrioritizedStartup", records.Any(r => r.Number == FastStartup) ? "True" : "False"));
            // without optional devices and multiple use no interface has the record
            parameters.Add(ParameterTexts.Create("Interface options", "OptionalIoDevice", ConnectionRecords.IsOptional(LinksOf(records)) ? "True" : "False"));
        }
        AddressSource(o, parameters);
        TimeSynchronization(o, parameters);
        if (records.FirstOrDefault(r => r.Number == SlotList).Data is { } list && NetworkRecords.Blocks(list).FirstOrDefault().Content is { } slots && IsSlotList(slots)
            && o.Member(Ids.Position, Ids.PositionSlot) is { } slot && slot >= 1 && slot <= slots[2])
            parameters.Add(ParameterTexts.Create("Interface options", "IPBackPaneRoutingActive", slots[2 + slot] != 0 ? "True" : "False"));
        RingRole(records, parameters);
        if (device && o.Number(Ids.HardwareId) is not null) Synchronization(records, parameters);
        var properties = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties));
        bool own = records.Any(r => r.Number == KeepAlive && HasOwnTimes(NetworkRecords.Blocks(r.Data).FirstOrDefault().Content ?? []));
        if (!own && !errorsUnknown && o.ClassId == Ids.Interface && properties.ContainsKey(LldpMode) && o.Number(Ids.SuppressedInterfaceErrors) is 0 or CommunicationErrors) // only PROFINET interfaces have the LLDP mode
            parameters.Add(ParameterTexts.Create("Interface options", "DiagnosticsCommunicationError", o.Number(Ids.SuppressedInterfaceErrors) == 0 ? "True" : "False"));
        if (device) DeviceInterface(properties, parameters);
        // the CPU as IO device: the CPU never holds less than 1, TIA Portal can show 0 controllers outside the project
        else if (properties.TryGetValue(ExternalControllers, out string? controllers)) parameters.Add(ParameterTexts.Create("IO device", "NumberOfIoControllers", controllers));
        if (properties.TryGetValue(FailsafeMonitoringTime, out string? time)) parameters.Add(ParameterTexts.Create("Fail-safe", "Failsafe_DefaultFmonitoringTimeDecentral", time));
        if (properties.TryGetValue(LldpMode, out string? lldp)) parameters.Add(ParameterTexts.Create("Interface options", "IECV22LLDPMode", lldp));
        if (properties.TryGetValue(SyncDomain, out string? domain) && domain.Length > 0) parameters.Add(new("Interface options", ParameterTexts.Name("SyncDomainName"), domain, "", "SyncDomainName", domain));
        if (!device && properties.TryGetValue(OverwriteNames, out string? overwrite)) parameters.Add(ParameterTexts.Create("Interface options", "OverwriteDeviceNames", overwrite));
        Node(UseRouter, "UseRouter");
        Node(RouterOfController, "SyncRouterSettingsWithIoController");
        Node(GeneratedDeviceName, "PnDeviceNameAutoGeneration");
        Default(DcpReadOnlyDefault, "DCPReadOnlyDefaultSettingActive");
        Default(SnmpDefault, "SNMPDefaultSettingActive");
        Default(SnmpReadOnlyDefault, "SNMPReadOnlyDefaultSettingActive");
        Default(SnmpReadNameDefault, "SNMPReadOnlyCommunityNameDefaultSetting");
        Default(SnmpWriteNameDefault, "SNMPReadWriteCommunityNameDefaultSetting");
        if (properties.TryGetValue(DeviceReplacement, out string? value))
            parameters.Add(ParameterTexts.Create("Interface options", "DeviceReplacementWithoutExchangeableMedium", value == "0" ? "False" : "True"));

        // the settings the IO devices of the interface take over
        void Default(ulong property, string id)
        {
            if (properties.TryGetValue(property, out string? text)) parameters.Add(ParameterTexts.Create("Defaults for the IO devices", id, text));
        }

        // the value of a node: number of the node and value
        void Node(ulong property, string id)
        {
            if (properties.TryGetValue(property, out string? text) && text.Split(':') is [_, "True" or "False"] parts)
                parameters.Add(ParameterTexts.Create("Interface options", id, parts[1]));
        }
    }
}
