namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>Object ids, class ids and attribute ids of the hardware configuration in the CPU.</summary>
internal static class HardwareIds
{
    // roots
    public const uint HardwareRoot = 0x02, ConnectionRoot = 0x0C, RoutingRoot = 0x23;

    // classes
    public const uint Station = 2137, CentralDevice = 2131, Cpu = 2166, CentralController = 2136, CpuSubmodule = 3417, CpuCommon = 2436, CpuExecution = 2179,
        CardReader = 2121, WebServer = 2126, OpcUa = 8240, Interface = 2285, Port = 2386, NetworkParameters = 3589, Module = 2369, Submodule = 2394,
        IoSubmodule = 2998, HeadSubmodule = 3328, IoSystem = 2400, Device = 2395, IoDevice = 2286, Subnet = 4585, Rack = 2399, Connection = 3964, GatewayConnection = 7666, GatewayAddress = 7672,
        S7Address = 3974, IpAddress = 3970, RoutingTable = 4622, HardwareInterrupt = 2051,
        OnboardIo = 2380, OnboardTechnology = 2402, // in a compact CPU: inputs and outputs, counters and pulse generators
        CommunicationProcessor = 2235, CpSubmodule = 4077, CpCommon = 2236;

    // attributes
    public const uint AlarmClasses = 2265;
    public const uint Name = 233, TypeName = 2256, HardwareId = 2266, Position = 4014, Identification = 4114, Comment = 4288,
        Addresses = 2316, InputProcessImage = 4012, OutputProcessImage = 4075, Records = 2370, ModuleIdent = 2360, NetworkSettings = 3587, IoSystemRecords = 4081, DeviceRecords = 4086,
        DeviceIdent = 4573, NetworkType = 4132, SubnetId = 4115, SubmoduleProperties = 4168, ModuleProperties = 4550, SubnetProperties = 4589,
        IdentificationRecords = 4690, StartupMode = 2168, MaximumCycle = 2171, MinimumCycle = 2172, TimeZone = 2422,
        CommunicationLoad = 2407, ConfigurationTimeout = 4277, PresetComparison = 4570, ModulePresetComparison = 2194, SubmoduleOptions = 7824, SecurityEventUnit = 8027, AccessLevel = 3451, SecurityEventInterval = 8028, CertificateExpiryLimit = 8510,
        ClockMemoryByte = 2434, SystemMemoryByte = 2435, CardAgingThreshold = 8183, StationTime = 4558, SendClockSource = 8418, WebServerOff = 4120, WebServerUpdateInterval = 4135,
        WebServerHttpsOnly = 4134, WebServerApiOnly = 8503, CommunicationOptions = 7837, SuppressedInterfaceErrors = 4106, WebServerAutomaticUpdate = 4133, WebServerStartPage = 8024, WebServerUser = 8079, WebServerUserName = 8082, WebServerUserRights = 8083, CentralAlarmManagement = 8059,
        OpcUaServer = 8244, OpcUaPort = 8245, OpcUaPublishing = 8246, OpcUaSampling = 8239, OpcUaApplication = 8238, OpcUaApplicationUri = 8651, OpcUaSettings = 8127, ConfigurationControl = 8063, InterruptPriority = 2033, InterruptKind = 4070, InterruptChannel = 4071;

    // members of Position and Addresses
    public const uint PositionSystem = 4056, PositionStation = 4057, PositionRack = 4058, PositionSlot = 4059, PositionSubSlot = 4061,
        InputStart = 3496, InputLength = 3497, OutputStart = 3498, OutputLength = 3499;

    // connections
    public const uint LocalId = 4003, ActivePartner = 4001, LocalInterface = 4191, ConnectionSubnet = 4144, LocalTsap = 3975, PartnerTsap = 3978,
        LocalAddress = 3979, PartnerAddress = 3977, LocalPort = 3971, PartnerIp = 3972, PartnerPort = 3973, AddressBytes = 4200,
        TransportType = 3968, RoutingData = 4627, AddressType = 4198, PartnerSubnet = 3976, AssociationEnd = 3959, GatewayParameters = 7668;

    // relations
    public const uint IoSystemOfInterface = 2381, InterfaceOfIoSystem = 2382, InterfaceOfSubnet = 4591, SubnetOfInterface = 4590;
}
