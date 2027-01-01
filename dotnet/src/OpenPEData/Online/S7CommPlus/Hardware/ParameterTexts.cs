using System.Globalization;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>Names, units and value texts of parameters by their attribute names in TIA Portal Openness.</summary>
internal static class ParameterTexts
{
    /// <summary>Names that do not follow from the attribute name.</summary>
    static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["ReactionToCpuStop"] = "Reaction to CPU STOP",
        ["OperatingType"] = "Measurement or output type",
        ["OperatingRange"] = "Measuring or output range",
        ["OperatingTypeInput"] = "Measurement type",
        ["OperatingRangeInput"] = "Measuring range",
        ["OperatingTypeOutput"] = "Output type",
        ["OperatingRangeOutput"] = "Output range",
        ["DiagnosticsNoSupplyVoltage"] = "Diagnostics: no supply voltage L+",
        ["DiagnosticsWireBreak"] = "Diagnostics: wire break",
        ["DiagnosticsShortCircuitToGround"] = "Diagnostics: short-circuit to ground",
        ["DiagnosticsShortCircuitToLplus"] = "Diagnostics: short-circuit to L+",
        ["SyslogActive"] = "Transfer of messages to a syslog server", ["SyslogServerAddress"] = "Syslog server", ["SyslogServerPort"] = "Port of the syslog server", ["SyslogTransport"] = "Transport protocol", ["SyslogClientAuthentication"] = "Client authentication", ["SysLogClientCertificateId"] = "Client certificate", ["SysLogTrustedCertificateIds"] = "Trusted server certificates",
        ["StartSequence1"] = "Start sequence 1 (hex)", ["StartSequence2"] = "Start sequence 2 (hex)", ["StartSequence3"] = "Start sequence 3 (hex)", ["StartSequence4"] = "Start sequence 4 (hex)", ["EndSequence"] = "End sequence (hex)",
        ["NumberOfSequences"] = "Number of start sequences",
        ["ActivateFrontConnectorCompatibility"] = "Front connectors wired like a CPU 1511C", ["ActivateHighSpeedCounter"] = "High-speed counter", ["HscDI0"] = "Input DI0", ["DriveReadyInput"] = "Input for ready drive", ["MeasuringInput"] = "Measuring input", ["ReferenceSwitchInput"] = "Input for reference switch", ["DriveEnableOutput"] = "Output for drive enable", ["OutputA"] = "Pulse output A", ["OutputB"] = "Pulse output B", ["AxisMaximumSpeed"] = "Maximum speed", ["QuickStopTime"] = "Quick stop time", ["HscDI1"] = "Input DI1", ["HscDQ1"] = "Output DQ1",
        ["PulseOutput"] = "Output of the pulses", ["PwmOutputFormat"] = "Unit of the output value", ["HighSpeedOutput"] = "High-speed output (0.1 A)", ["MinimumPulseDuration"] = "Shortest pulse", ["PwmTimePeriod"] = "Period",
        ["DiagnosticsOverflow"] = "Diagnostics: overflow",
        ["DiagnosticsUnderflow"] = "Diagnostics: underflow",
        ["DiagnosticsCommonModeError"] = "Diagnostics: common mode error",
        ["DiagnosticsInterrupt"] = "Enable diagnostic interrupt",
        ["UmcServerAddress"] = "Server of the central user management", ["UmcConnectionState"] = "Check of this server", ["UmcServerId"] = "ID of this server", ["UmcTrustedCertificateIds"] = "Trusted certificates of this server",
        ["PlcAccessControlConfiguration"] = "Access control", ["EnableLockUserAccountAtRunTime"] = "Lock an account after failed logins", ["LockAccountForDuration"] = "Time of the lock",
        ["NumberOfFailedLoginAttempts"] = "Failed logins until the lock", ["LoginRetryInterval"] = "Time in which failed logins are counted",
        ["DiagnosticsWireBreakLimit"] = "Current limit for wire break diagnostics",
        ["EnableValueStatus"] = "Value status",
        ["HartTag"] = "HART variables in the input data",
        ["HartGate"] = "HART communication",
        ["Failsafe_HartGate"] = "HART communication",
        ["PerformanceModeActive"] = "Performance mode",
        ["InputOrOutputType"] = "Bytes of input and output data",
        ["HardwareInterruptRisingEdgeActive"] = "Hardware interrupt: rising edge",
        ["HardwareInterruptFallingEdgeActive"] = "Hardware interrupt: falling edge",
        ["HardwareInterruptLowLimit1Active"] = "Hardware interrupt: low limit 1",
        ["HardwareInterruptLowLimit2Active"] = "Hardware interrupt: low limit 2",
        ["HardwareInterruptHighLimit1Active"] = "Hardware interrupt: high limit 1",
        ["HardwareInterruptHighLimit2Active"] = "Hardware interrupt: high limit 2",
        ["HardwareInterruptLowLimit1Value"] = "Low limit 1",
        ["HardwareInterruptLowLimit2Value"] = "Low limit 2",
        ["HardwareInterruptHighLimit1Value"] = "High limit 1",
        ["HardwareInterruptHighLimit2Value"] = "High limit 2",
        ["StartupComparisonPresetToActualModule"] = "Comparison preset to actual module",
        ["StartupIfPresetConfigurationDoesNotMatchActualConfiguration"] = "Startup if preset and actual configuration do not match",
        ["CycleMaximumCycleTime"] = "Maximum cycle time",
        ["CycleMinimumCycleTime"] = "Minimum cycle time",
        ["CycleEnableMinimumCycleTime"] = "Enable minimum cycle time",
        ["CycleCommunicationLoad"] = "Cycle load due to communication",
        ["ClockMemoryByte"] = "Clock memory byte",
        ["ClockMemoryByteAddress"] = "Address of the clock memory byte (MBx)",
        ["SystemMemoryByte"] = "System memory byte",
        ["SystemMemoryByteAddress"] = "Address of the system memory byte (MBx)",
        ["PlcCommunicationCertificate"] = "PLC communication certificate", ["WebserverCertificate"] = "Server certificate", ["OpcUaServerCertificate"] = "Server certificate",
        ["WebserverActivate"] = "Activate web server on this module",
        ["WebserverUpdateInterval"] = "Update interval of automatic updates",
        ["CommunicationMode"] = "PG/PC and HMI communication", ["PlcProtectionAccessLevel"] = "Access level",
        ["NetworkFaultsAsMaintenance"] = "Report network faults as maintenance",
        ["UseFixedSystemDiagnosticsAlarmIds"] = "Fixed alarm IDs of the system diagnostics",
        ["WebserverEntryPage"] = "Entry page",
        ["WebserverApplicationName"] = "Application name of the user-defined pages",
        ["WebserverDefaultHTMLPage"] = "Start page of the user-defined pages",
        ["WebserverDataAccessViaWebApiOnly"] = "Access to data only over the Web API",
        ["WebserverHttpsOnly"] = "Permit access only with HTTPS",
        ["OpcUaExportArrayMembers"] = "Array elements as OPC UA nodes",
        ["DiagnosticsCommunicationError"] = "Diagnostics of communication errors",
        ["UseWebServerForInterface"] = "Access to web server through this interface",
        ["DisplayTimeToStandbyMode"] = "Time to standby mode",
        ["DisplayTimeToEnergySavingMode"] = "Time to energy-saving mode",
        ["DisplayUpdateInterval"] = "Time until update",
        ["DisplayDefaultLanguage"] = "Default language of the display",
        ["DiagnosticsAgingSimaticMemoryCard"] = "Aging of the SIMATIC memory card",
        ["DiagnosticsAgingSimaticMemoryCardThreshold"] = "Threshold of the memory card aging",
        ["PortActivation"] = "Activate this port",
        ["BusProfile"] = "Profile",
        ["PbCyclicDistribution"] = "Cyclic distribution of the bus parameters",
        ["PbAdditionalCommunicationLoad"] = "Communication load by further devices", ["PbCableConfiguration"] = "Take cable configuration into account",
        ["DpCycleMinTimeAutoCalculation"] = "Calculate minimum DP cycle time automatically", ["IsochronousTiToAutoCalculation"] = "Calculate Ti and To automatically", ["IsochronousTi"] = "Time Ti (reading the inputs)", ["IsochronousTo"] = "Time To (writing the outputs)",
        ["PbAdditionalPassivDeviceForIsochronousMode"] = "Additional passive devices in isochronous mode", ["PbTotalPassivDeviceForIsochronousMode"] = "Operator panels and other passive devices in isochronous mode", ["PbAdditionalPassiveDevice"] = "Additional passive devices", ["DpCycleTime"] = "DP cycle time", ["PbRepeaterCount"] = "Repeaters", ["PbCopperCableLength"] = "Length of the copper cable", ["PbOpticalComponentCount"] = "Optical components (OLM, OBT)", ["PbOpticalCableLength"] = "Length of the fiber-optic cable", ["PbOpticalRing"] = "Optical ring", ["PbOlmP12"] = "OLM/P12 in the optical ring", ["PbOlmG12"] = "OLM/G12 in the optical ring", ["PbOlmG12Eec"] = "OLM/G12-EEC in the optical ring", ["PbOlmG121300"] = "OLM/G12-1300 in the optical ring", ["PbTslotInit"] = "Initial Tslot",
        ["PbAdditionalNetworkDevices"] = "Take additional network devices into account",
        ["PbAdditionalDpMaster"] = "Additional DP masters",
        ["PbAdditionalActiveDevice"] = "Additional active devices",
        ["KeepAlivesInterval"] = "Keep-alive interval",
        ["TCPConnectionMonitoringTime"] = "TCP connection monitoring time",
        ["TCPKeepAliveTimeout"] = "TCP keep-alive timeout",
        ["LoadLimitation"] = "Limit data infeed into the network",
        ["SyncRouterSettingsWithIoController"] = "Synchronize router settings with IO controller",
        ["UseIoSystemNameAsDeviceNameExtension"] = "Use name of the IO system as extension of the PROFINET device name",
        ["PrioritizedStartup"] = "Prioritized startup", ["RedundancyMode"] = "Redundancy of the connection",
        ["VoltageState"] = "Supply voltage",
        ["TransmissionRateAndDuplex"] = "Transmission rate / duplex",
        ["PortMonitoring"] = "Monitoring of the port",
        ["AlternativePartnerPorts"] = "Alternative partner ports",
        ["EndOfDetectionOfAccessibleDevices"] = "End of detection of accessible devices",
        ["TransmissionRateAutoNegotiation"] = "Autonegotiation",
        ["CentralAlarmManagement"] = "Central alarm management in the PLC",
        ["WebserverAutomaticUpdate"] = "Automatic update",
        ["SystemPowerSupplyExternal"] = "System power supply",
        ["TimeOfDayTypeOfSynchronizationOnDp"] = "Time synchronization on the PROFIBUS subnet",
        ["TimeOfDayTimeIntervalOnDp"] = "Interval of the time synchronization",
        ["EndOfTopologyDiscovery"] = "End of topology discovery",
        ["SyncDomainName"] = "Sync domain", ["HighPerformanceActive"] = "High performance", ["FastForwardingActive"] = "Fast forwarding",
        ["ManagerOutsideOfProjectActive"] = "Redundancy manager outside of the project", ["EndOfSyncDomain"] = "End of the sync domain",
        ["DeviceReplacementWithoutExchangeableMedium"] = "Device replacement without exchangeable medium",
        ["StartupActionAfterPowerOn"] = "Startup after POWER ON",
        ["StartupConfigurationTimeout"] = "Parameter assignment time for central and distributed I/O",
        ["CertificateUsage"] = "Certificates of the services", ["CertificateExpirationEventActivated"] = "Diagnostic event before a certificate expires", ["RemainingCertificateLifetime"] = "Event at a remaining validity of",
        ["ProtectionIntervalForSummarizeOfSecurityEvents"] = "Interval for summarizing security events",
        ["ProtectionUnitForSummarizeOfSecurityEvents"] = "Unit of the interval",
        ["ProtectionSummarizeSecurityEventsOnHighLoad"] = "Summarize security events in case of high message volume",
        ["TimeOfDayLocalTimeZone"] = "Time zone",
        ["TimeOfDayActivateDaylightSavingTime"] = "Daylight saving time",
        ["TimeOfDayDaylightSavingTimeOffset"] = "Difference between standard and daylight saving time",
        ["TimeOfDayDaylightSavingTimeStartWeek"] = "Start of daylight saving time: week",
        ["TimeOfDayDaylightSavingTimeStartWeekday"] = "Start of daylight saving time: weekday",
        ["TimeOfDayDaylightSavingTimeStartMonth"] = "Start of daylight saving time: month",
        ["TimeOfDayDaylightSavingTimeStartHour"] = "Start of daylight saving time: hour",
        ["TimeOfDayStandardTimeStartWeek"] = "Start of standard time: week",
        ["TimeOfDayStandardTimeStartWeekday"] = "Start of standard time: weekday",
        ["TimeOfDayStandardTimeStartMonth"] = "Start of standard time: month",
        ["TimeOfDayStandardTimeStartHour"] = "Start of standard time: hour",
        ["Failsafe_FParameterSignatureIndividualParameters"] = "F-parameter signature (individual parameters)",
        ["Failsafe_FParameterSignatureWithAddresses"] = "F-parameter signature (with addresses)",
        ["Failsafe_FParameterSignatureWithoutAddresses"] = "F-parameter signature (without addresses)",
        ["ProtectionEnablePutGetCommunication"] = "Permit access with PUT/GET communication",
        ["IPv4ForwardingActive"] = "IPv4 forwarding",
        ["IECV22LLDPMode"] = "LLDP mode IEC V2.2",
        ["PnSendClock"] = "Send clock", ["SourceCycleTime"] = "Source of the send clock",
        ["PnUpdateTime"] = "Update time",
        ["PnUpdateTimeAutoCalculation"] = "Calculate update time automatically", ["PnUpdateTimeAdaption"] = "Adapt update time to the send clock",
        ["PnWatchdogFactor"] = "Accepted update cycles without IO data",
        ["PnWatchdogTime"] = "Watchdog time",
        ["PnDeviceName"] = "PROFINET device name",
        ["PnDeviceNameAutoGeneration"] = "Generate PROFINET device name automatically",
        ["PnDeviceNameSetDirectly"] = "PROFINET device name is set directly at the device",
        ["RtClass"] = "RT class",
        ["SyncRole"] = "Synchronization role",
        ["TimeSynchronizationNtp"] = "NTP servers set in the project",
        ["TimeSynchronizationNtpV2"] = "Time synchronization with NTP",
        ["TimeSynchronizationServers"] = "NTP servers",
        ["TimeSynchronization_AcceptTimeFromNonSynchronizedNtpServers"] = "Time of NTP servers that are not synchronized",
        ["TimeSynchronizationUpdateInterval"] = "Update interval of the time synchronization",
        ["PnDnsConfiguration"] = "DNS servers",
        ["PnDnsConfigNameResolve"] = "Name resolution with DNS",
        ["SNMPActive"] = "SNMP", ["SNMPReadOnlyActive"] = "Read access only",
        ["DCPReadOnlyDefaultSettingActive"] = "Read-only DCP", ["SNMPDefaultSettingActive"] = "SNMP", ["SNMPReadOnlyDefaultSettingActive"] = "SNMP: read access only",
        ["SNMPReadOnlyCommunityNameDefaultSetting"] = "SNMP: community name for reading", ["SNMPReadWriteCommunityNameDefaultSetting"] = "SNMP: community name for reading and writing",
        ["SNMPReadOnlyCommunityName"] = "Community name for reading", ["SNMPReadWriteCommunityName"] = "Community name for reading and writing",
        ["OpcUaServer"] = "OPC UA server",
        ["LengthOfIORange"] = "Bytes of inputs and outputs", ["StatusInfoActivate"] = "Status of the AS-i network in the inputs",
        ["StatusInfoStartAddressByte"] = "Status, input byte", ["StatusInfoStartAddressBit"] = "Status, first bit",
        ["StatusInfoDIAG"] = "Status bit: diagnostics", ["StatusInfoCFGOK"] = "Status bit: configuration correct",
        ["StatusInfoCM"] = "Status bit: protected operation", ["StatusInfoEFD"] = "Status bit: ground fault",
        ["UserDataMappingActive"] = "User data put together freely", ["RecordingActive"] = "Recording of measured values",
        ["RecordingInterval"] = "Interval", ["RecordingMode"] = "Mode", ["StartTrigger"] = "Started by", ["StopTrigger"] = "Stopped by", ["HardwareInterruptMeasuredValueRecordingActive"] = "Hardware interrupt",
        ["LimitMonitoringActive"] = "Monitoring", ["MeasurementID"] = "Measured variable", ["LimitValueType"] = "Violated when", ["LimitValue"] = "Limit",
        ["HysteresisForLimitMonitoring"] = "Hysteresis", ["DelayTimeForLimitMonitoring"] = "Delay", ["LimitMonitoringGateActive"] = "Gate for the monitoring",
        ["HardwareInterruptLimitActive"] = "Hardware interrupt",
        ["OpcUaClient"] = "OPC UA client",
        ["OpcUaPurchasedLicense"] = "Purchased OPC UA license", ["EnergySuitePurchasedLicense5"] = "Purchased Energy Suite licenses for 5 energy objects", ["EnergySuitePurchasedLicense10"] = "Purchased Energy Suite licenses for 10 energy objects",
        ["OpcUaPort"] = "Port",
        ["OpcUaApplicationName"] = "Application name of the server",
        ["ActivateFtpServer"] = "FTP server",
        ["ActivateSecurityFeatures"] = "Security functions",
        ["TelecontrolCommunicationActive"] = "Telecontrol communication",
        ["ProtocolType"] = "Telecontrol protocol",
        ["ListenerPort"] = "Listener port", ["SecureListenerPort"] = "Listener port for secure communication", ["MtuSize"] = "Largest packet (MTU)",
        ["IecMaximumCommandAge"] = "Maximum age of a command", ["IecActTerm"] = "End of a command is reported (ACTTERM)", ["IecSelectOperateTime"] = "Longest time between select and execute",
        ["IecT0"] = "Monitoring time for the connection setup (t0)", ["IecT1"] = "Monitoring time for sent frames (t1)", ["IecT2"] = "Monitoring time for acknowledgments (t2)",
        ["IecT3"] = "Idle time before a test frame (t3)", ["IecK"] = "Largest difference of the sequence numbers (k)", ["IecW"] = "Frames without acknowledgment (w)",
        ["St7SubscriberNumber"] = "Subscriber number (ST7)", ["St7CpuSubscriberNumber"] = "Subscriber number of the CPU (ST7)",
        ["ConnectionPartner"] = "Station address of the partner", ["ConnectionAddress"] = "IP address or name of the partner", ["ConnectionPort"] = "Port of the partner",
        ["ConnectionTcpMonitoring"] = "Monitoring of the TCP connection", ["ConnectionTcpMonitoringTime"] = "Monitoring time of the TCP connection", ["ConnectionKeepAliveTimeout"] = "Time to wait for a keep-alive reply",
        ["ConnectionPartnerMonitoringTime"] = "Monitoring time of the partner",
        ["TelecontrolPartners"] = "Station addresses of the partners", ["Dnp3Address"] = "Station address (DNP3)", ["Dnp3CheckPartnerAddress"] = "IP address of the partner is checked", ["Dnp3ReactionToStop"] = "Reaction to STOP of the CPU",
        ["Dnp3ConnectionMonitoringTime"] = "Monitoring time of the connection", ["Dnp3LinkRetries"] = "Repetitions in the data link layer",
        ["Dnp3LinkConfirmation"] = "Confirmation in the data link layer", ["Dnp3LinkConfirmationTime"] = "Waiting time for the confirmation in the data link layer",
        ["Dnp3ImageEventClass"] = "Event class of the image memory", ["Dnp3UnsolicitedRetries"] = "Repetitions of an unsolicited transfer",
        ["Dnp3UnsolicitedConfirmationTime"] = "Waiting time for the confirmation of an unsolicited transfer",
        ["IecPollingInterval"] = "Interval of the polling", ["IecEventsPerCall"] = "Events for each call", ["IecSequentialTransfer"] = "Events are sent in sequence",
        ["ASDUAddressValue"] = "Station address (ASDU)",
        ["StructuredASDUAddressValue"] = "Station address (ASDU) in two parts",
        ["UseUTCActivate"] = "Time stamps in UTC",
        ["FetchWriteActive"] = "Access with FETCH/WRITE",
        ["S7CommunicationToCpuActive"] = "S7 communication to the CPU",
        ["ActivateSnmp"] = "SNMP",
        ["CpuCycleIdleTime"] = "Pause between two cycles", ["CpuWriteJobs"] = "Write jobs at a time", ["CpuReadJobs"] = "Read jobs at a time", ["FrameMemorySize"] = "Size of the frame memory",
        ["WatchdogMonitoringActive"] = "Sign of life in a tag", ["WatchdogMonitoringTag"] = "Tag for the sign of life",
        ["CpTimeToCpuActive"] = "Time of day in a tag", ["TimeTriggerTag"] = "Tag that requests the time of day", ["CpTimeTag"] = "Tag for the time of day",
        ["AdvancedCpDiagnosticsActive"] = "Diagnostics in tags", ["DiagnosticsTriggerTag"] = "Tag that requests the diagnostics", ["FrameMemoryOverflowWarningTag"] = "Tag for the warning of a full frame memory",
        ["FrameMemoryOccupationTag"] = "Tag for the number of stored frames", ["CurrentIpAddressTag"] = "Tag for the current IP address", ["SinemaRemoteConnectTag"] = "Tag for the connection to SINEMA Remote Connect",
        ["TimeOfDaySyncDaySource"] = "Source of the time of day", ["ReceiveTimeFromLocalStationActivate"] = "Take the time of day from the CPU of the station",
        ["OnlineFunctionsActive"] = "Online functions",
        ["StatusBytes"] = "Status bytes",
        ["DisableUdpFrameBufferingActive"] = "No buffering of UDP frames",
        ["InterfaceOperatingMode"] = "Operating mode", ["IsIoDevice"] = "Is an IO device of another controller", ["Direction"] = "Direction", ["ProfiEnergyEnabled"] = "PROFIenergy", ["SubmoduleName"] = "Name of the submodule",
        ["MediumAttachmentType"] = "Medium", ["CableName"] = "Fiber-optic cable",
        ["SignalDelaySelection"] = "Signal delay given by", ["CableLength"] = "Cable length", ["SignalDelayTime"] = "Signal delay", ["DisplayAutoLogOffTime"] = "Automatic logoff",
        ["BaseUnit"] = "BaseUnit",
        ["DisplayProtection"] = "Password protection", ["ModuleDistribution"] = "Division into submodules", ["SharedDeviceCopyOfModule"] = "Copies of the module (shared device)", ["BaseUnit"] = "BaseUnit",
        ["IsochronousTiToCalculationMode"] = "Times Ti and To", ["OptionalIoDevice"] = "Optional IO device", ["MultipleUseIoSystem"] = "Multiple use of the IO system",
        ["ParameterAssignmentOfPnInterfaceByHigherLevelIoController"] = "Settings of the interface and its ports come from the other controller",
        ["AssetManagementViaUserProgram"] = "Asset management data from the user program", ["UseDistributorID"] = "Use a distributor ID", ["DistributorID"] = "Distributor ID",
        ["DpSlaveCommissioningAndRouting"] = "Commissioning, test and routing over the DP slave interface",
        ["DpSyncGroups"] = "Groups with SYNC",
        ["DpFreezeGroups"] = "Groups with FREEZE",
        ["PbAddressFromProgram"] = "PROFIBUS address set by the user program",
        ["ReservedLsaps"] = "Service access points reserved for FDL",
        ["OverwriteDeviceNames"] = "Overwrite the device names of all assigned IO devices",
        ["OpcUaApplicationUri"] = "Application URI of the server",
        ["MaintainCommunicationDuringNetworkFaults"] = "Keep the communication up during network faults",
        ["SuppressDeactivatingSystemDiagnosticsAlarms"] = "Prevent the deactivation of system diagnostics alarms", ["DetectLoadVoltageFailure"] = "Detect failure of the load voltage",
        ["OpcUaMaxSessionTimeout"] = "Maximum timeout of sessions",
        ["OpcUaMaxSessions"] = "Maximum number of sessions",
        ["OpcUaMaxRegisteredNodes"] = "Maximum number of registered nodes",
        ["OpcUaMaxMonitoredItems"] = "Maximum number of monitored items",
        ["OpcUaMinimumSamplingInterval"] = "Minimum sampling interval",
        ["OpcUaMinimumPublishingInterval"] = "Minimum publishing interval",
        ["OpcUaStandardServerInterface"] = "Standard SIMATIC server interface",
        ["OpcUaSecurityPolicies"] = "Security policies",
        ["OpcUaGuestAuthentication"] = "Guest authentication",
        ["OpcUaServerCertificateSettings"] = "Source of the server certificate",
        ["OpcUaServerCertificatesGroupName"] = "Certificate group",
        ["OpcUaServerGDSPushActive"] = "Certificates by GDS push",
        ["OpcUaPasswordAuthentication"] = "Authentication with user name and password",
        ["OpcUaAutoAcceptAllClientCertificates"] = "Accept client certificates automatically",
        ["OpcUaAlarmsAndConditionsEnable"] = "Alarms and conditions",
        ["OpcUaAlarmsAndConditionsAcknowledgeActive"] = "Clients may acknowledge alarms",
        ["OpcUaDeprecatedTypeDictionary"] = "Type dictionaries (deprecated)",
        ["OpcUaDiagnosticsServerStatusChangedActive"] = "Diagnostics: status of the server",
        ["OpcUaDiagnosticsSessionStatusChangedActive"] = "Diagnostics: status of the sessions",
        ["OpcUaDiagnosticsSecurityChecksFailedActive"] = "Diagnostics: failed security checks",
        ["OpcUaDiagnosticsClientRequestsFailedActive"] = "Diagnostics: failed requests of clients",
        ["OpcUaDiagnosticsSubscriptionsStatusChangedActive"] = "Diagnostics: status of the subscriptions",
        ["OpcUaDiagnosticsSamplingTimeErrorActive"] = "Diagnostics: sampling time errors",
        ["OpcUaDiagnosticsSummarizeMessagesActive"] = "Summarize diagnostics in case of high message volume",
        ["OpcUaDiagnosticsSummarizeInterval"] = "Interval for summarizing diagnostics",
        ["ConfigurationControl"] = "Reconfiguring the device through the user program",
        ["UserDefinedLogoActivated"] = "Logo of its own", ["DisplayWriteAccess"] = "Write access through the display",
        ["UseRouter"] = "Use router",
        ["IPBackPaneRoutingActive"] = "IP routing through the backplane bus",
        ["InputProcessImage"] = "Process image of the inputs", ["OutputProcessImage"] = "Process image of the outputs",
        ["IpProtocolSelection"] = "Origin of the IP address",
        ["PnDeviceNameSetDirectly"] = "Device name is set directly at the device",
        ["DhcpSupportedMode"] = "DHCP mode", ["DhcpClientId"] = "DHCP client ID", ["DhcpClientIDModifiedAtRuntime"] = "DHCP client ID can be changed at runtime", ["UseIsoProtocol"] = "ISO protocol", ["MacAddress"] = "MAC address",
        ["HostAndDomainnameActive"] = "Host name and domain",
        ["HostnameConfiguration"] = "Origin of the host name",
        ["NumberOfIoControllers"] = "Number of IO controllers (at least 1)", ["NumberOfExternalIoControllers"] = "IO controllers outside the project", ["SharedDeviceAccessConfigured"] = "Access by this PLC", ["DefaultSubnet"] = "Default subnet", ["DisplayAsiModuleDiagnostics"] = "Diagnostics of the AS-i modules shown", ["SNMPSynchronizeActive"] = "SNMP: synchronization",
        ["SNMPConfigurationSource"] = "Origin of the SNMP settings",
        ["Hostname"] = "Host name", ["FullName"] = "Full name",
        ["DomainConfiguration"] = "Origin of the domain",
        ["OptionHandling"] = "Option handling",
        ["DiagnosticsUnderflowVoltage"] = "Diagnostics: supply voltage too low",
        ["SupplyVoltage"] = "Supply voltage L+ connected",
        ["MediaRedundancyRole"] = "Media redundancy role", ["MrpDiagnosticInterrupts"] = "Diagnostics of the media redundancy", ["RingPort"] = "Ring port",
        ["Failsafe_F_CRC_Length"] = "F-CRC length",
        ["Failsafe_FCheckiPar"] = "F-check iPar",
        ["Failsafe_FCheckSeqNr"] = "F-check sequence number",
        ["Failsafe_FCRCSeed"] = "F-CRC seed",
        ["Failsafe_FSIL"] = "F-SIL",
        ["Failsafe_FBlockID"] = "F-block ID",
        ["Failsafe_FParVersion"] = "F-parameter version",
        ["Failsafe_FSourceAddress"] = "F-source address",
        ["Failsafe_FDestinationAddress"] = "F-destination address",
        ["Failsafe_FMonitoringtime"] = "F-monitoring time",
        ["Failsafe_FPassivation"] = "F-passivation",
        ["Failsafe_BehaviorAfterChannelFault"] = "Reaction to a channel fault",
        ["Failsafe_ReintegrationAfterChannelFault"] = "Reintegration after a channel fault",
        ["Failsafe_ManualAssignmentFMonitoringtime"] = "F-monitoring time set by hand",
        ["Failsafe_ManualAssignmentFIODBNumber"] = "F-I/O DB number set by hand",
        ["Failsafe_DIPSwitchSetting"] = "Position of the address switches (9 to 0)",
        ["Failsafe_ChannelFailureAcknowledge"] = "Reintegration of the channel after a fault",
        ["Failsafe_SensorEvaluation"] = "Sensor evaluation",
        ["Failsafe_DiscrepancyTime"] = "Discrepancy time",
        ["AsiAutoAddressProgramming"] = "AS-i: automatic address programming", ["AsiAutoID1Assignment"] = "AS-i: automatic assignment of ID code 1", ["AsiDiagnosticsCableFault"] = "AS-i diagnostics: cable fault",
        ["AsiDiagnosticsConfigError"] = "AS-i diagnostics: configuration error", ["AsiGroundFaultDetection"] = "AS-i: ground fault detection", ["AsiMultipleAddressDetection"] = "AS-i: detection of double addresses",
        ["ConfigurationDQOrDIGroup0"] = "Configuration of channel group 0", ["ConfigurationDQOrDIGroup1"] = "Configuration of channel group 1", ["ConfigurationDQOrDIGroup2"] = "Configuration of channel group 2",
        ["ConfigurationDQOrDIGroup4"] = "Configuration of channel group 4", ["ConfigurationDQOrDIGroup6"] = "Configuration of channel group 6", ["ConfigurationDiGroup0"] = "Configuration of input group 0",
        ["ConfigurationDiGroup2"] = "Configuration of input group 2", ["ConfigurationDiGroup4"] = "Configuration of input group 4", ["ConfigurationDiGroup6"] = "Configuration of input group 6",
        ["CountDirectionInvertedDiGroup0"] = "Input group 0: inverted count direction", ["CountDirectionInvertedDiGroup2"] = "Input group 2: inverted count direction", ["CountDirectionInvertedDiGroup4"] = "Input group 4: inverted count direction",
        ["CountDirectionInvertedDiGroup6"] = "Input group 6: inverted count direction", ["CounterConfigurationOnChannel0ToChannel3Enabled"] = "Counters on channels 0 to 3", ["CountingConfigurationOnChannel0andChannel1"] = "Counters on channels 0 and 1",
        ["DebugModeActive"] = "Debug mode", ["DiagnosisInputVoltagealarm"] = "Diagnostics: input voltage", ["DiagnosticsChatterError"] = "Diagnostics: chatter error",
        ["DiagnosticsDQA"] = "Diagnostics: output DQA", ["DiagnosticsDQB"] = "Diagnostics: output DQB", ["DiagnosticsErrorAtDigitalOutputs"] = "Diagnostics: error at digital outputs",
        ["DiagnosticsGroup"] = "Diagnostics: group diagnostics", ["DiagnosticsGroupFault"] = "Diagnostics: group fault", ["DiagnosticsGroupWarning"] = "Diagnostics: group warning",
        ["DiagnosticsNoLoadVoltage"] = "Diagnostics: no load voltage", ["DiagnosticsOvertemperature"] = "Diagnostics: overtemperature", ["DiagnosticsReferenceJunction"] = "Diagnostics: reference junction",
        ["DiagnosticsShortCircuitToGroundForDO"] = "Diagnostics of the outputs: short-circuit to ground", ["DiagnosticsShortCircuitToLplusForDO"] = "Diagnostics of the outputs: short-circuit to L+", ["DiagnosticsSwitchPositionOff"] = "Diagnostics: switch position OFF",
        ["DiagnosticsWireBreakForDI"] = "Diagnostics of the inputs: wire break", ["DiagnosticsWireBreakForDO"] = "Diagnostics of the outputs: wire break", ["DpProtocolMode"] = "DP mode",
        ["EthernetPortActive"] = "Ethernet port", ["FtpClientActive"] = "FTP client", ["FunctionDI"] = "Function of the digital input",
        ["GigeVisionActive"] = "GigE Vision", ["HardwareInterruptDQCompareActive"] = "Hardware interrupt: comparison event of the output", ["HwEnable"] = "Hardware enable",
        ["IpAddress"] = "IP address", ["MaintenanceSwitchingCyclesActive"] = "Maintenance alarm after a number of switching cycles", ["SetOutputDO"] = "Set the output",
        ["SwitchingCycleCounterActive"] = "Switching cycle counter", ["Usb3Dot1PortActive"] = "USB 3.1 port", ["UsbCameraActive"] = "USB camera",
        ["UseDi0AsReferenceSwitchActive"] = "Use DI 0 as reference switch", ["UseDi1AsMeasuringInputActive"] = "Use DI 1 as measuring input", ["UseDriveEnableActive"] = "Use the drive enable",
        ["UseDriveReadyActive"] = "Use the drive ready signal", ["UseEDAsDriveEnableActive"] = "Use ED as drive enable", ["UseMIAsMeasuringInputActive"] = "Use MI as measuring input",
        ["UseRSAsReferenceSwitchActive"] = "Use RS as reference switch", ["UseRdyAsDriveReadyActive"] = "Use RDY as drive ready signal",
        ["Failsafe_DiscrepancyBehavior"] = "Value during a discrepancy",
        ["Failsafe_ReintegrationAfterDiscrepancyError"] = "Reintegration after a discrepancy error",
        ["Failsafe_InputDelay"] = "Input delay",
        ["Failsafe_PulseExtension"] = "Pulse extension",
        ["Failsafe_ChatterMonitoring"] = "Chatter monitoring",
        ["Failsafe_NumberOfSignalChanges"] = "Chatter monitoring: number of signal changes",
        ["Failsafe_MonitoringWindow"] = "Chatter monitoring: time window",
        ["Failsafe_SensorSupply"] = "Sensor supply",
        ["Failsafe_DiagnosisWireBreak"] = "Diagnostics: wire break",
        ["Failsafe_ActivatedLightTest"] = "Light test (switch-on test)",
        ["Failsafe_DisableDarkTestFor48Hours"] = "Dark test only every 48 hours",
        ["Failsafe_DisableDarkTestMaxSIL2_CAT3_PLd"] = "Without dark test (up to SIL 2, category 3, PL d)",
        ["Failsafe_EnableDynamicReadBack"] = "Dynamic readback",
        ["Failsafe_MaxReadbackTimeDarkTest"] = "Longest readback time, dark test",
        ["Failsafe_MaxReadbackTimeSwitchOnTest"] = "Longest readback time, switch-on test",
        ["Failsafe_MaxReadbackTimeLightTestAndDarkTest"] = "Longest readback time, light and dark test",
        ["Failsafe_MaximumTestPeriod"] = "Longest test interval",
        ["Failsafe_OutputType"] = "Output type",
        ["Failsafe_ControlOfOutput"] = "Output is controlled by",
        ["Failsafe_BehaviorAtLossOfCommunication"] = "Reaction to a loss of communication",
        ["Failsafe_ToleranceWindowAbsolute"] = "Tolerance window, absolute",
        ["Failsafe_ToleranceWindowRelative"] = "Tolerance window, relative",
        ["Failsafe_UnitValue"] = "Value given on with 1oo2",
        ["Failsafe_SignalMonitoring"] = "Monitoring of the encoder signals",
        ["Failsafe_EncoderSignalType"] = "Encoder: signal type",
        ["Failsafe_EncoderInvertDirection"] = "Encoder: inverted direction",
        ["Failsafe_EncoderPulsesPerRotation"] = "Encoder: pulses per revolution",
        ["Failsafe_EncoderReactionToSignalN"] = "Encoder: reaction to the zero mark",
        ["Failsafe_CounterHighCountingLimit"] = "Counter: high limit",
        ["Failsafe_CounterLowCountingLimit"] = "Counter: low limit",
        ["Failsafe_CounterStartValue"] = "Counter: start value",
        ["Failsafe_ReactionToCountingLimit"] = "Counter: reaction at a limit",
        ["Failsafe_ResetReactionAtCountingLimit"] = "Counter: value after a limit",
        ["Failsafe_CounterReactionToGate"] = "Counter: start of counting when the gate opens",
        ["Failsafe_ReactionToCpuStop"] = "Counter: reaction to CPU STOP",
        ["Failsafe_MeasuredValueMeasuredVariable"] = "Measured value",
        ["Failsafe_MeasuredValueUpdateTime"] = "Measured value: update time",
        ["Failsafe_MeasuredValueTimeBaseForVelocityMeasurement"] = "Measured value: time base of the velocity",
        ["Failsafe_MeasuredValueCountsPerUnit"] = "Measured value: increments per unit",
        ["Failsafe_SafetyLimitedSpeedActive"] = "Safely-limited speed (SLS)",
        ["Failsafe_SafetyLimitedSpeedMaximumSpeedLimit"] = "Safely-limited speed: limit (velocity × 1000)",
        ["Failsafe_SafeOperatingStopActive"] = "Safe operating stop (SOS)",
        ["Failsafe_SafeOperatingStopStandstillTolerance"] = "Safe operating stop: tolerance",
        ["Failsafe_SafeDirectionActive"] = "Safe direction (SDI)",
        ["Failsafe_SafeDirectionMonitoringTolerance"] = "Safe direction: tolerance",
        ["Failsafe_ShortCircuitTest_0"] = "Sensor supply 0: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_0"] = "Sensor supply 0: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_0"] = "Sensor supply 0: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_0"] = "Sensor supply 0: used by an active channel",
        ["Failsafe_SuppliedChannels_0"] = "Sensor supply 0: channels",
        ["Failsafe_ShortCircuitTest_1"] = "Sensor supply 1: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_1"] = "Sensor supply 1: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_1"] = "Sensor supply 1: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_1"] = "Sensor supply 1: used by an active channel",
        ["Failsafe_SuppliedChannels_1"] = "Sensor supply 1: channels",
        ["Failsafe_ShortCircuitTest_2"] = "Sensor supply 2: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_2"] = "Sensor supply 2: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_2"] = "Sensor supply 2: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_2"] = "Sensor supply 2: used by an active channel",
        ["Failsafe_SuppliedChannels_2"] = "Sensor supply 2: channels",
        ["Failsafe_ShortCircuitTest_3"] = "Sensor supply 3: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_3"] = "Sensor supply 3: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_3"] = "Sensor supply 3: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_3"] = "Sensor supply 3: used by an active channel",
        ["Failsafe_SuppliedChannels_3"] = "Sensor supply 3: channels",
        ["Failsafe_ShortCircuitTest_4"] = "Sensor supply 4: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_4"] = "Sensor supply 4: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_4"] = "Sensor supply 4: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_4"] = "Sensor supply 4: used by an active channel",
        ["Failsafe_ShortCircuitTest_5"] = "Sensor supply 5: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_5"] = "Sensor supply 5: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_5"] = "Sensor supply 5: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_5"] = "Sensor supply 5: used by an active channel",
        ["Failsafe_ShortCircuitTest_6"] = "Sensor supply 6: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_6"] = "Sensor supply 6: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_6"] = "Sensor supply 6: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_6"] = "Sensor supply 6: used by an active channel",
        ["Failsafe_ShortCircuitTest_7"] = "Sensor supply 7: short-circuit test",
        ["Failsafe_TimeForShortCircuitTest_7"] = "Sensor supply 7: duration of the short-circuit test",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_7"] = "Sensor supply 7: start-up time of the sensors after the test",
        ["Failsafe_SensorSupplyUsed_7"] = "Sensor supply 7: used by an active channel",
        ["Failsafe_FIODBNumber"] = "F-I/O DB number",
        ["Failsafe_FIODBName"] = "F-I/O DB name",
        ["Failsafe_FCapabilityActivated"] = "F-capability",
        ["Failsafe_CentralFSourceAddress"] = "Central F-source address",
        ["Failsafe_BaseId"] = "F-base ID",
        ["Failsafe_BaseIdManualAssignmentActive"] = "F-base ID set by hand",
        ["Failsafe_BaseIdDelayedTransferActive"] = "F-base ID transferred later",
        ["Failsafe_DefaultFmonitoringTimeCentral"] = "Default F-monitoring time for central F-I/O",
        ["Failsafe_DefaultFmonitoringTimeDecentral"] = "Default F-monitoring time for F-I/O of this interface",
        ["Failsafe_LowerBoundForFDestinationAddresses"] = "Low limit for F-destination addresses",
        ["Failsafe_UpperBoundForFDestinationAddresses"] = "High limit for F-destination addresses",
        ["CountingHighLimit"] = "High counting limit",
        ["CountingLowLimit"] = "Low counting limit",
        ["CountingStartValue"] = "Start value",
        ["ComparisonValue0Measuring"] = "Comparison value 0 (measured value)",
        ["ComparisonValue1Measuring"] = "Comparison value 1 (measured value)",
        ["ReactionToCountingLimit"] = "Reaction to violation of a counting limit",
        ["ResetWhenCountingLimitIsViolated"] = "Reset when counting limit is violated",
        ["ReactionToSignalN"] = "Reaction to signal N",
        ["FrequencyForCapture"] = "Frequency of capture function",
        ["SynchronizationFrequency"] = "Frequency of synchronization",
        ["CountDirectionForSynchronization"] = "Count direction for synchronization",
        ["TimeBaseForVelocityMeasurement"] = "Time base for velocity measurement",
        ["StepsPerRevolution"] = "Steps per revolution",
        ["RatedOperationalCurrentIe"] = "Rated operational current Ie",
        ["LowLimitCurrent"] = "Lower current limit",
        ["HighLimitCurrent"] = "Upper current limit",
        ["ExMotor"] = "Ex motor application",
        ["ResponseToSafetyRelatedSwitchOff"] = "Response to safety-related tripping",
        ["PrewarningLimitForMotorHeating"] = "Warning limit for motor heating",
        ["ParitySsi"] = "Parity",
        ["BitNumberLSBOfThePositionValue"] = "Bit number LSB of the position value",
        ["BitNumberMSBOfThePositionValue"] = "Bit number MSB of the position value",
        ["SignalSelectionForReferenceMark0"] = "Signal selection for reference mark 0",
        ["ConfigurationWithoutS7PCT"] = "Port configuration without S7-PCT",
        ["PortQualifierInformation"] = "Port qualifier information (PQI)",
        ["AlwaysActivateTmFastApplicationActive"] = "Always activate TM FAST application",
        ["LoadTmFastApplicationDuringStartupActive"] = "Load TM FAST application during startup",
        ["HardwareInterruptNewCaptureValueAvailableActive"] = "Hardware interrupt: new capture value available",
        ["HardwareInterruptDQ0CompareActive"] = "Hardware interrupt: comparison event for DQ0",
        ["HardwareInterruptDQ1CompareActive"] = "Hardware interrupt: comparison event for DQ1",
        ["HardwareInterruptDirectionReversalActive"] = "Hardware interrupt: direction reversal",
        ["HardwareInterruptUnderflowActive"] = "Hardware interrupt: underflow",
        ["HardwareInterruptOverflowActive"] = "Hardware interrupt: overflow",
        ["HardwareInterruptGateStartActive"] = "Hardware interrupt: gate start",
        ["HardwareInterruptGateStopActive"] = "Hardware interrupt: gate stop",
        ["HardwareInterruptSynchronizationActive"] = "Hardware interrupt: synchronization",
        ["HardwareInterruptZeroCrossingActive"] = "Hardware interrupt: zero crossing",
        ["BehaviorOfCounterValueAfterCaptureDI0"] = "DI0: counter value after capture",
        ["EdgeSelectionDI0"] = "DI0: edge selection",
        ["SelectLevelDI0"] = "DI0: select level",
        ["FunctionDI0"] = "DI0: function",
        ["BehaviorOfCounterValueAfterCaptureDI1"] = "DI1: counter value after capture",
        ["EdgeSelectionDI1"] = "DI1: edge selection",
        ["SelectLevelDI1"] = "DI1: select level",
        ["FunctionDI1"] = "DI1: function",
        ["BehaviorOfCounterValueAfterCaptureDI2"] = "DI2: counter value after capture",
        ["EdgeSelectionDI2"] = "DI2: edge selection",
        ["SelectLevelDI2"] = "DI2: select level",
        ["FunctionDI2"] = "DI2: function",
        ["SetOutputDQ0"] = "DQ0: set output",
        ["CountDirectionDQ0"] = "DQ0: count direction",
        ["PulseDurationDQ0"] = "DQ0: pulse duration",
        ["SubstituteValueDQ0"] = "DQ0: substitute value",
        ["SetOutputDQ1"] = "DQ1: set output",
        ["CountDirectionDQ1"] = "DQ1: count direction",
        ["PulseDurationDQ1"] = "DQ1: pulse duration",
        ["SubstituteValueDQ1"] = "DQ1: substitute value",
        ["PulseCatch"] = "Pulse catch",
        ["HscCountingType"] = "Type of counting", ["HscInitialDirection"] = "Initial counting direction", ["HscMeasuringPeriod"] = "Measuring period",
        ["HscInitialCount"] = "Initial counter value", ["HscInitialReference"] = "Initial reference value 1", ["HscInitialReference2"] = "Initial reference value 2",
        ["HscInitialHighLimit"] = "Initial high limit", ["HscInitialLowLimit"] = "Initial low limit", ["HscPhase"] = "Pulse inputs",
        ["HscEvaluation"] = "Evaluation", ["HscClockInput"] = "Input of the pulses", ["HscInputUp"] = "Input for counting up",
        ["HscInputDown"] = "Input for counting down", ["HscInputA"] = "Input of phase A", ["HscInputB"] = "Input of phase B",
        ["HscDirectionControl"] = "Counting direction from", ["HscDirectionInput"] = "Input of the direction", ["HscSyncSignal"] = "Synchronization input",
        ["HscSyncInput"] = "Input for the synchronization", ["HscGateSignal"] = "Gate input", ["HscGateInput"] = "Input for the gate",
        ["HscCaptureSignal"] = "Capture input", ["HscCaptureInput"] = "Input for the capture", ["HscCompareEvent"] = "Output pulse at",
        ["HscCompareOutput"] = "Output for the pulse", ["HscCompareCycleTime"] = "Cycle time of the output pulse", ["HscComparePulseWidth"] = "Width of the output pulse",
        ["ActivatePulseGenerator"] = "Pulse generator", ["PulseCycleTimeModifiable"] = "Cycle time can be changed by the program", ["PulseDurationFormat"] = "Format of the pulse duration",
        ["PulseTimeBase"] = "Time base", ["PulseCycleTime"] = "Cycle time", ["PulseInitialDuration"] = "Initial pulse duration",
        ["PulseGeneratorOutput"] = "Pulse output", ["PulseGeneratorDirection"] = "Direction output", ["PulseSignalType"] = "Signal type",
        ["InputDelayDI0"] = "DI0: input delay",
        ["InputDelayDI1"] = "DI1: input delay",
        ["InputDelayDI2"] = "DI2: input delay",
        ["InputDelayDI3"] = "DI3: input delay",
        ["InputDelayDI4"] = "DI4: input delay",
        ["InputDelayDI5"] = "DI5: input delay",
        ["InputDelayDI6"] = "DI6: input delay",
        ["InputDelayDI7"] = "DI7: input delay",
        ["InputDelayDI8"] = "DI8: input delay",
        ["InputDelayDI9"] = "DI9: input delay",
        ["InputDelayDI10"] = "DI10: input delay",
        ["InputDelayDI11"] = "DI11: input delay",
        ["InputDelayCH0"] = "Channel 0: input delay",
        ["InputDelayCH1"] = "Channel 1: input delay",
        ["InputDelayCH2"] = "Channel 2: input delay",
        ["InputDelayCH3"] = "Channel 3: input delay",
        ["InputDelayCH4"] = "Channel 4: input delay",
        ["InputDelayCH5"] = "Channel 5: input delay",
        ["InputDelayCH6"] = "Channel 6: input delay",
        ["InputDelayCH7"] = "Channel 7: input delay",
        ["BusTerminatingResistorCH0"] = "Channel 0: terminating resistor",
        ["BusTerminatingResistorCH1"] = "Channel 1: terminating resistor",
        ["BusTerminatingResistorCH4"] = "Channel 4: terminating resistor",
        ["DiagnosticsPort1"] = "Port 1: diagnostics",
        ["PortModePort1"] = "Port 1: operating mode",
        ["InputDataLengthPort1"] = "Port 1: input data length",
        ["OutputDataLengthPort1"] = "Port 1: output data length",
        ["VendorIdPort1"] = "Port 1: vendor ID",
        ["DeviceIdPort1"] = "Port 1: device ID",
        ["InspectionOrBackupLevelPort1"] = "Port 1: validation and backup",
        ["DiagnosticsPort2"] = "Port 2: diagnostics",
        ["PortModePort2"] = "Port 2: operating mode",
        ["InputDataLengthPort2"] = "Port 2: input data length",
        ["OutputDataLengthPort2"] = "Port 2: output data length",
        ["VendorIdPort2"] = "Port 2: vendor ID",
        ["DeviceIdPort2"] = "Port 2: device ID",
        ["InspectionOrBackupLevelPort2"] = "Port 2: validation and backup",
        ["DiagnosticsPort3"] = "Port 3: diagnostics",
        ["PortModePort3"] = "Port 3: operating mode",
        ["InputDataLengthPort3"] = "Port 3: input data length",
        ["OutputDataLengthPort3"] = "Port 3: output data length",
        ["VendorIdPort3"] = "Port 3: vendor ID",
        ["DeviceIdPort3"] = "Port 3: device ID",
        ["InspectionOrBackupLevelPort3"] = "Port 3: validation and backup",
        ["DiagnosticsPort4"] = "Port 4: diagnostics",
        ["PortModePort4"] = "Port 4: operating mode",
        ["InputDataLengthPort4"] = "Port 4: input data length",
        ["OutputDataLengthPort4"] = "Port 4: output data length",
        ["VendorIdPort4"] = "Port 4: vendor ID",
        ["DeviceIdPort4"] = "Port 4: device ID",
        ["InspectionOrBackupLevelPort4"] = "Port 4: validation and backup",
        ["DiagnosticsPort5"] = "Port 5: diagnostics",
        ["PortModePort5"] = "Port 5: operating mode",
        ["InputDataLengthPort5"] = "Port 5: input data length",
        ["OutputDataLengthPort5"] = "Port 5: output data length",
        ["VendorIdPort5"] = "Port 5: vendor ID",
        ["DeviceIdPort5"] = "Port 5: device ID",
        ["InspectionOrBackupLevelPort5"] = "Port 5: validation and backup",
        ["DiagnosticsPort6"] = "Port 6: diagnostics",
        ["PortModePort6"] = "Port 6: operating mode",
        ["InputDataLengthPort6"] = "Port 6: input data length",
        ["OutputDataLengthPort6"] = "Port 6: output data length",
        ["VendorIdPort6"] = "Port 6: vendor ID",
        ["DeviceIdPort6"] = "Port 6: device ID",
        ["InspectionOrBackupLevelPort6"] = "Port 6: validation and backup",
        ["DiagnosticsPort7"] = "Port 7: diagnostics",
        ["PortModePort7"] = "Port 7: operating mode",
        ["InputDataLengthPort7"] = "Port 7: input data length",
        ["OutputDataLengthPort7"] = "Port 7: output data length",
        ["VendorIdPort7"] = "Port 7: vendor ID",
        ["DeviceIdPort7"] = "Port 7: device ID",
        ["InspectionOrBackupLevelPort7"] = "Port 7: validation and backup",
        ["DiagnosticsPort8"] = "Port 8: diagnostics",
        ["PortModePort8"] = "Port 8: operating mode",
        ["InputDataLengthPort8"] = "Port 8: input data length",
        ["OutputDataLengthPort8"] = "Port 8: output data length",
        ["VendorIdPort8"] = "Port 8: vendor ID",
        ["DeviceIdPort8"] = "Port 8: device ID",
        ["InspectionOrBackupLevelPort8"] = "Port 8: validation and backup",
        // energy meters
        ["ConnectionType"] = "Wiring of the phases", ["GateControlActive"] = "Energy counters with gate", ["EndValueEnergyCounter"] = "End value of the energy counters", ["LineFrequency"] = "Mains frequency",
        ["LineVoltageTolerance"] = "Tolerance of the mains voltage", ["LineVoltageDiagnosticsActive"] = "Diagnostics: mains voltage", ["LowLimitCurrentMeasurement"] = "Lowest current that is measured",
        ["ModuleVariant"] = "Extent of the I/O data", ["ProcessDataVariant"] = "User data variant", ["CurrentMeasurement"] = "Current in the neutral conductor",
        ["MinimumAndMaximumValueCalculationActive"] = "Minimum and maximum values", ["MinimumAndMaximumValueCalculationGateActive"] = "Minimum and maximum values with gate",
        ["ResidualCurrentAnalysisActive"] = "Analysis of the residual current",
        ["PowerQualityAnalysisFunctionsActive"] = "Analysis of the power quality", ["VoltageDipLimitValue"] = "Limit for voltage dips", ["VoltageSwellLimitValue"] = "Limit for voltage swells",
        ["OvercurrentThresholdValue"] = "Limit for overcurrent", ["NumberOfCyclesForVoltageSwellAndDipAnalysis"] = "Mains periods for dips and swells", ["OvercurrentDetectionActive"] = "Detect overcurrent",
        ["HarmonicsAnalysisActive"] = "Analysis of the harmonics", ["DetectPeakValueVoltageActive"] = "Detect voltage peaks", ["DetectPeakValueCurrentActive"] = "Detect current peaks", ["DetectVoltageDipOrSwellActive"] = "Detect voltage dips and swells",
        ["CurrentTransformerForL1L2L3AndNeutralConductor"] = "Type of the current sensors", ["CurrentTransformerPrimaryCurrent"] = "Current transformer: primary current", ["CurrentTransformerSecondaryCurrent"] = "Current transformer: secondary current",
        ["CurrentTransformerSecondaryVoltage"] = "Current sensor: output voltage", ["CurrentTransformerPrimaryRatedCurrent"] = "Current sensor: rated current",
        ["NeutralConductorCurrentTransformerPrimaryCurrent"] = "Neutral conductor, current transformer: primary current", ["NeutralConductorCurrentTransformerSecondaryCurrent"] = "Neutral conductor, current transformer: secondary current",
        ["NeutralConductorCurrentTransformerSecondaryVoltage"] = "Neutral conductor, current sensor: output voltage", ["NeutralConductorCurrentTransformerPrimaryRatedCurrent"] = "Neutral conductor, current sensor: rated current",
        ["DiagnosticsOverflowVoltageActive"] = "Diagnostics: voltage above the range", ["DiagnosticsReachLimitVoltageActive"] = "Diagnostics: voltage at the limit",
        ["DiagnosticsOverflowCurrentActive"] = "Diagnostics: current above the range", ["DiagnosticsOverflowCumulativeValuesActive"] = "Diagnostics: calculated value above the range", ["DiagnosticsPowerQualityActive"] = "Diagnostics: power quality",
        ["ToleranceValueOvercurrent"] = "Tolerated secondary current", ["ToleranceFactorOvercurrent"] = "Tolerance factor of the overcurrent", ["ToleranceTimeOvercurrent"] = "Tolerance time of the overcurrent",
        ["ToleranceFactorOvervoltageUndervoltageRatio"] = "Tolerance factor of the voltage", ["NominalValueCurrent"] = "Rated current", ["NominalValueVoltage"] = "Rated voltage", ["ReverseCurrentDirection"] = "Current direction reversed",
        ["OperatingHoursCounterActive"] = "Operating hours counter", ["OperatingHoursCounterGateActive"] = "Operating hours counter with gate", ["TransformerPrimaryVoltage"] = "Voltage transformer: primary voltage", ["TransformerSecondaryVoltage"] = "Voltage transformer: secondary voltage",
        // weighing modules
        ["HardwareInterruptActive"] = "Hardware interrupt", ["HardwareInterrupt"] = "Enable hardware interrupts",
        ["OperatingRange@Mains"] = "Mains voltage between phase and neutral", ["DiagnosticsUnderflowVoltage@Mains"] = "Diagnostics: mains voltage too low",
        ["HardwareInterrupt1Active"] = "Hardware interrupt 1",
        ["HardwareInterrupt2Active"] = "Hardware interrupt 2",
        ["HardwareInterrupt3Active"] = "Hardware interrupt 3",
        ["HardwareInterrupt4Active"] = "Hardware interrupt 4",
        ["HardwareInterrupt5Active"] = "Hardware interrupt 5",
        ["HardwareInterrupt6Active"] = "Hardware interrupt 6",
        ["HardwareInterrupt7Active"] = "Hardware interrupt 7",
        ["HardwareInterrupt8Active"] = "Hardware interrupt 8",
        ["HardwareInterruptLowLimit1Percentage"] = "Low limit 1 in percent", ["HardwareInterruptLowLimit1Hysteresis"] = "Low limit 1: hysteresis", ["HardwareInterruptLowLimit1HysteresisPercentage"] = "Low limit 1: hysteresis in percent",
        ["HardwareInterruptLowLimit2Percentage"] = "Low limit 2 in percent", ["HardwareInterruptLowLimit2Hysteresis"] = "Low limit 2: hysteresis", ["HardwareInterruptLowLimit2HysteresisPercentage"] = "Low limit 2: hysteresis in percent",
        ["HardwareInterruptHighLimit1Percentage"] = "High limit 1 in percent", ["HardwareInterruptHighLimit1Hysteresis"] = "High limit 1: hysteresis", ["HardwareInterruptHighLimit1HysteresisPercentage"] = "High limit 1: hysteresis in percent",
        ["HardwareInterruptHighLimit2Percentage"] = "High limit 2 in percent", ["HardwareInterruptHighLimit2Hysteresis"] = "High limit 2: hysteresis", ["HardwareInterruptHighLimit2HysteresisPercentage"] = "High limit 2: hysteresis in percent",
        // DALI
        ["DisableBusVoltageAtCpuStopActive"] = "Bus voltage off at CPU STOP", ["DiagnosticsShortCircuitActive"] = "Diagnostics: short-circuit", ["BusPowerSupplyActive"] = "Bus power supply of the module",
        ["ApplicationControllerActive"] = "Module is the application controller",
        ["OperatingType@Bridge"] = "Measurement type", ["Smoothing@Bridge"] = "Suppression of the mains frequency", ["MovingAverageTime"] = "Moving average: time", ["LowPassFrequency"] = "Low-pass filter: limit frequency",
        ["LowPassOrder"] = "Low-pass filter: order", ["NotchFrequency"] = "Notch filter: frequency", ["NotchQuality"] = "Notch filter: quality",
        ["ChangeIpAtDevice"] = "IP address set at the device", ["MeasuringRange"] = "Sensitivity of the load cells", ["OversamplingInterval"] = "Interval of the measured values", ["PreFilteringModeB"] = "Averaging time of the prefilter, input lock B",
        ["IIRLowPassFilterActive"] = "Low-pass filter", ["NotchFilterActive"] = "Notch filter", ["FloatingMeanValueFilterActive"] = "Moving average",
        ["WebserverUser1"] = "Web server, user 1", ["WebserverUser1PasswordSet"] = "Web server, user 1: password",
        ["WebserverUser2"] = "Web server, user 2", ["WebserverUser2PasswordSet"] = "Web server, user 2: password",
        ["WebserverUser3"] = "Web server, user 3", ["WebserverUser3PasswordSet"] = "Web server, user 3: password",
        ["WebserverUser4"] = "Web server, user 4", ["WebserverUser4PasswordSet"] = "Web server, user 4: password",
        ["WebserverUser5"] = "Web server, user 5", ["WebserverUser5PasswordSet"] = "Web server, user 5: password",
        ["HardwareInterruptDischargingComingActive"] = "Hardware interrupt: discharging, coming", ["HardwareInterruptDischargingGoingActive"] = "Hardware interrupt: discharging, going",
        ["HardwareInterruptFineFlowComingActive"] = "Hardware interrupt: fine flow, coming", ["HardwareInterruptFineFlowGoingActive"] = "Hardware interrupt: fine flow, going",
        ["RtsOnDelay"] = "RTS on delay", ["RtsOffDelay"] = "RTS off delay", ["WaitForXonAfterXoff"] = "Longest wait for XON after XOFF",
        ["XonCharacterHex"] = "XON character", ["XoffCharacterHex"] = "XOFF character", ["MessageStartCharacterHex"] = "Start character",
        ["FirstEndDelimiterSender"] = "First end delimiter", ["SecondEndDelimiterSender"] = "Second end delimiter", ["NumberOfAppendedCharacters"] = "Characters appended when sending",
        ["SendBreakBeforeFrameStart"] = "Break before sending", ["BreakDuration"] = "Duration of the break before sending",
        ["TransmissionSendIdleLineAfterBreak"] = "Idle line before sending", ["TransmissionIdleLineTimeAfterBreak"] = "Duration of the idle line before sending",
        ["RecognizeStartWithLineBreak"] = "Message starts with a line break", ["RecognizeStartWithIdleLine"] = "Message starts after an idle line",
        ["RecognizeStartWithCharacter"] = "Message starts with a character", ["RecognizeStartWithSequence"] = "Message starts with a character sequence",
        ["ReceiveIdleLineTimeAfterBreak"] = "Duration of the idle line before a message",
        ["RecognizeEndWithMessageTimeout"] = "Message ends after its longest duration", ["EndMessageTimeout"] = "Longest duration of a message",
        ["RecognizeEndWithResponseTimeout"] = "Message ends without a response", ["EndResponseTimeout"] = "Longest wait for a response",
        ["RecognizeEndWithDelayTime"] = "Message ends after a pause between characters", ["CharacterDelayTime"] = "Longest pause between characters",
        ["RecognizeEndWithFixedLength"] = "Message ends at a fixed length", ["MessageEndFixLength"] = "Fixed message length",
        ["RecognizeEndWithMaximumLength"] = "Message ends at a maximum length", ["MessageEndMaxLength"] = "Maximum message length",
        ["RecognizeEndWithSequence"] = "Message ends with a character sequence", ["ReadLengthFromMessage"] = "Message contains its length",
        ["OffsetLengthField"] = "Offset of the length field", ["SizeLengthField"] = "Size of the length field", ["NumberOfCharactersNotCounted"] = "Characters not counted in the length field",
        ["MaximumBufferedReceivedFrames"] = "Messages in the receive buffer", ["StartDetectionOfAReceivedFrame"] = "Message starts with",
        ["CharacterDelayTime3964R"] = "3964(R): longest pause between characters", ["AcknowledgmentDelay"] = "3964(R): longest wait for the acknowledgment",
        ["ConnectionAttempts"] = "3964(R): connection attempts", ["TransmissionAttempts"] = "3964(R): transmission attempts",
        ["DitheringPeriodDuration"] = "Period of the dithering", ["InclineOfDitheringRampUp"] = "Dithering: ramp up", ["InclineOfDitheringRampDown"] = "Dithering: ramp down",
        ["ReferenceValueCurrent"] = "Highest current setpoint", ["DeadBandWidth"] = "Dead band", ["CurrentControlIntegrationTime"] = "Integral time",
        ["DerivativeActionTime"] = "Derivative time", ["DerivativeActionDelayTime"] = "Delay of the derivative action",
        ["ManipulatedValueHighLimit"] = "High limit of the output value", ["ManipulatedValueLowLimit"] = "Low limit of the output value",
        ["SubstituteValueDQA"] = "DQ.A: substitute value", ["SubstituteValueDQB"] = "DQ.B: substitute value", ["SubstituteValueAnalog"] = "Substitute value",
        ["HartNumberOfPreambleBytes"] = "HART: preamble bytes", ["HartRepetitions"] = "HART: repetitions", ["HartFunction"] = "HART function", ["DiagnosticsHart"] = "Diagnostics: HART",
        ["HardwareInterruptCoarseFlowComingActive"] = "Hardware interrupt: coarse flow, coming", ["HardwareInterruptCoarseFlowGoingActive"] = "Hardware interrupt: coarse flow, going",
    };

    static readonly Dictionary<string, string> Units = new(StringComparer.Ordinal)
    {
        ["CpuCycleIdleTime"] = "ms", ["FrameMemorySize"] = "frames",
        ["RtsOnDelay"] = "ms", ["RtsOffDelay"] = "ms", ["WaitForXonAfterXoff"] = "ms", ["EndMessageTimeout"] = "ms", ["EndResponseTimeout"] = "ms",
        ["CharacterDelayTime3964R"] = "ms", ["AcknowledgmentDelay"] = "ms", ["CharacterDelayTime"] = "bit times", ["BreakDuration"] = "bit times",
        ["TransmissionIdleLineTimeAfterBreak"] = "bit times", ["ReceiveIdleLineTimeAfterBreak"] = "bit times",
        ["MessageEndFixLength"] = "bytes", ["MessageEndMaxLength"] = "bytes", ["OffsetLengthField"] = "bytes", ["SizeLengthField"] = "bytes", ["NumberOfCharactersNotCounted"] = "bytes",
        ["Period"] = "µs", ["OnDelay"] = "µs", ["InclineOfDitheringRampUp"] = "ms", ["InclineOfDitheringRampDown"] = "ms", ["DitheringAmplitude"] = "%", ["SubstituteValueAnalog@Percent"] = "%",
        ["DitheringPeriodDuration"] = "µs", ["DitheringFrequency"] = "Hz", ["ReferenceValueCurrent"] = "mA", ["DeadBandWidth"] = "µA",
        ["CurrentControlIntegrationTime"] = "s", ["DerivativeActionTime"] = "s", ["DerivativeActionDelayTime"] = "s",
        ["HscCompareCycleTime"] = "ms", ["HscComparePulseWidth"] = "%", ["PulseCycleTime"] = "ms",
        ["DpCycleTime"] = "ms", ["IsochronousTi"] = "ms", ["IsochronousTo"] = "ms", ["PbTslotInit"] = "t_Bit", ["PbCopperCableLength"] = "km", ["PbOpticalCableLength"] = "km",
        ["RecordingInterval"] = "ms", ["HysteresisForLimitMonitoring"] = "%", ["DelayTimeForLimitMonitoring"] = "s", ["UpdateTime"] = "ms", ["MinimumPulseDuration"] = "µs", ["PwmTimePeriod"] = "µs", ["PulseDurationDQ0"] = "ms", ["PulseDurationDQ1"] = "ms", ["ReferenceSpeed"] = "rpm", ["AxisMaximumSpeed"] = "rpm", ["QuickStopTime"] = "ms", ["DistanceBetweenIncrements"] = "nm", ["FineResolutionIncrementDistance"] = "nm", ["AxisMaximumSpeed"] = "rpm", ["QuickStopTime"] = "ms", ["RampStopTime"] = "ms",
        ["Failsafe_MeasuredValueUpdateTime"] = "ms", ["Failsafe_SafeOperatingStopStandstillTolerance"] = "increments", ["Failsafe_SafeDirectionMonitoringTolerance"] = "increments",
        ["Failsafe_MonitoringWindow"] = "s", ["Failsafe_MaxReadbackTimeDarkTest"] = "ms", ["Failsafe_MaxReadbackTimeSwitchOnTest"] = "ms",
        ["Failsafe_ToleranceWindowAbsolute"] = "%", ["Failsafe_ToleranceWindowRelative"] = "%", ["Failsafe_TimeForShortCircuitTest_0"] = "ms",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_0"] = "ms", ["Failsafe_TimeForShortCircuitTest_1"] = "ms", ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_1"] = "ms",
        ["Failsafe_TimeForShortCircuitTest_2"] = "ms", ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_2"] = "ms", ["Failsafe_TimeForShortCircuitTest_3"] = "ms",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_3"] = "ms", ["Failsafe_TimeForShortCircuitTest_4"] = "ms", ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_4"] = "ms",
        ["Failsafe_TimeForShortCircuitTest_5"] = "ms", ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_5"] = "ms", ["Failsafe_TimeForShortCircuitTest_6"] = "ms",
        ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_6"] = "ms", ["Failsafe_TimeForShortCircuitTest_7"] = "ms", ["Failsafe_StartupTimeOfSensorAfterShortCircuitTest_7"] = "ms",
        ["LockAccountForDuration"] = "min", ["LoginRetryInterval"] = "min", ["CycleMaximumCycleTime"] = "ms", ["CycleMinimumCycleTime"] = "ms", ["CycleCommunicationLoad"] = "%", ["StartupConfigurationTimeout"] = "ms",
        ["TimeOfDayDaylightSavingTimeOffset"] = "min", ["Failsafe_FMonitoringtime"] = "ms", ["Failsafe_DefaultFmonitoringTimeCentral"] = "ms",
        ["Failsafe_DefaultFmonitoringTimeDecentral"] = "ms", ["Failsafe_DiscrepancyTime"] = "ms", ["KeepAlivesInterval"] = "s", ["IecMaximumCommandAge"] = "s", ["ConnectionTcpMonitoringTime"] = "s", ["ConnectionKeepAliveTimeout"] = "s", ["ConnectionPartnerMonitoringTime"] = "s", ["IecSelectOperateTime"] = "s", ["IecT0"] = "s", ["IecT1"] = "s", ["IecT2"] = "s", ["IecT3"] = "s", ["IecPollingInterval"] = "s", ["Dnp3ConnectionMonitoringTime"] = "s", ["Dnp3LinkConfirmationTime"] = "s", ["Dnp3UnsolicitedConfirmationTime"] = "s", ["MtuSize"] = "bytes", ["TCPConnectionMonitoringTime"] = "s", ["TCPKeepAliveTimeout"] = "s",
        ["DisplayTimeToStandbyMode"] = "s", ["DisplayTimeToEnergySavingMode"] = "s", ["DisplayUpdateInterval"] = "s", ["DisplayAutoLogOffTime"] = "s", ["SignalDelayTime"] = "µs", ["WebserverUpdateInterval"] = "s",
        ["DiagnosticsAgingSimaticMemoryCardThreshold"] = "%", ["RemainingCertificateLifetime"] = "%", ["MonitoringWindow"] = "s", ["OpcUaMaxSessionTimeout"] = "s", ["OpcUaDiagnosticsSummarizeInterval"] = "s",
        ["OpcUaMinimumSamplingInterval"] = "ms", ["OpcUaMinimumPublishingInterval"] = "ms", ["TimeSynchronizationUpdateInterval"] = "s",
        ["MeasuringRange"] = "mV/V", ["OversamplingInterval"] = "ms", ["PreFilteringModeB"] = "ms", ["MovingAverageTime"] = "ms", ["LowPassFrequency"] = "Hz", ["NotchFrequency"] = "Hz",
        ["LineVoltageTolerance"] = "%", ["ToleranceTimeOvercurrent"] = "ms", ["ToleranceValueOvercurrent"] = "A", ["LowLimitCurrentMeasurement"] = "mA", ["CurrentTransformerPrimaryCurrent"] = "A", ["NeutralConductorCurrentTransformerPrimaryCurrent"] = "A", ["CurrentTransformerPrimaryRatedCurrent"] = "A",
        ["NeutralConductorCurrentTransformerPrimaryRatedCurrent"] = "A", ["CurrentTransformerSecondaryVoltage"] = "mV", ["NeutralConductorCurrentTransformerSecondaryVoltage"] = "mV",
        ["HardwareInterruptLowLimit1Percentage"] = "%", ["HardwareInterruptLowLimit1HysteresisPercentage"] = "%", ["HardwareInterruptLowLimit2Percentage"] = "%", ["HardwareInterruptLowLimit2HysteresisPercentage"] = "%",
        ["HardwareInterruptHighLimit1Percentage"] = "%", ["HardwareInterruptHighLimit1HysteresisPercentage"] = "%", ["HardwareInterruptHighLimit2Percentage"] = "%", ["HardwareInterruptHighLimit2HysteresisPercentage"] = "%", ["TransformerPrimaryVoltage"] = "V", ["TransformerSecondaryVoltage"] = "V", ["NominalValueCurrent"] = "A", ["NominalValueVoltage"] = "V", ["VoltageDipLimitValue"] = "%", ["VoltageSwellLimitValue"] = "%", ["OvercurrentThresholdValue"] = "%",
        ["RatedOperationalCurrentIe"] = "A", ["FrameLength"] = "bit", ["Failsafe_MaxReadbackTimeDarkTest"] = "ms", ["Failsafe_MaxReadbackTimeSwitchOnTest"] = "ms",
    };

    /// <summary>Texts of the enumerated values of the module parameters (parameter-values.txt).</summary>
    static readonly Dictionary<string, Dictionary<long, string>> Enumerations = LoadEnumerations();

    static readonly Dictionary<long, string> Ranges = Enumerations["OperatingRange"], OutputRanges = Enumerations["OperatingRangeOutput"];

    static Dictionary<string, Dictionary<long, string>> LoadEnumerations()
    {
        using var stream = typeof(ParameterTexts).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.parameter-values.txt")!;
        using var reader = new StreamReader(stream);
        var result = new Dictionary<string, Dictionary<long, string>>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Split('	') is not [var names, var values]) continue;
            var map = Map(values);
            foreach (string name in names.Split(',')) result[name] = map;
        }
        return result;
    }

    /// <summary>All texts of numbers, for the tests.</summary>
    internal static IEnumerable<(string Id, long Number, string Text)> NumberTexts() =>
        Values.Concat(Enumerations).SelectMany(v => v.Value.Select(t => (v.Key, t.Key, t.Value)));

    /// <summary>Value of an analog input or output at the end of its nominal range.</summary>
    internal const double FullScale = 27648;

    /// <summary>Factor and offset from the value in the module to the unit of a measuring or output range; null when the range is not known.</summary>
    /// <param name="step">Size of one step in degrees when the channel states its resolution.</param>
    /// <param name="tenths">The channel measures the climatic ranges in tenths of a degree as well.</param>
    /// <param name="output">The range is the one of an output of a compact CPU, which has numbers of its own.</param>
    public static (double Factor, double Offset)? Scale(string range, double? step, bool tenths = false, bool output = false)
    {
        if (!long.TryParse(range, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) || !(output ? OutputRanges : Ranges).TryGetValue(id, out string? text)) return null;
        string number = text.Split(' ')[0];
        if (number.StartsWith('±')) return (Number(number[1..]) / FullScale, 0);
        if (number.Split("..") is [var low, var high]) return ((Number(high) - Number(low)) / FullScale, Number(low));
        if (text.EndsWith("Ohm", StringComparison.Ordinal)) return (Number(number) * (text.Contains('k') ? 1000 : 1) / FullScale, 0);
        if (text.Contains("climatic", StringComparison.Ordinal)) return (step ?? (tenths ? 0.1 : 0.01), 0);
        return text.Contains("standard", StringComparison.Ordinal) || number == "Type" ? (step ?? 0.1, 0) : null;

        static double Number(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }

    static readonly Dictionary<long, string> Hours = Enumerable.Range(0, 24).ToDictionary(h => (long)h, h => $"{h:00}:00");

    static readonly Dictionary<long, string> Weeks = Map("1 First|2 Second|3 Third|4 Fourth|5 Last");

    static readonly Dictionary<long, string> Weekdays = Map("1 Sunday|2 Monday|3 Tuesday|4 Wednesday|5 Thursday|6 Friday|7 Saturday");

    static readonly Dictionary<long, string> Months =
        Map("1 January|2 February|3 March|4 April|5 May|6 June|7 July|8 August|9 September|10 October|11 November|12 December");

    /// <summary>The time zones: difference to UTC, then number and region of each. An entry with a time that is no longer in use says so.</summary>
    internal static readonly Dictionary<long, string> TimeZones = """
        -12:00|0 Date line, west side (Kwajalein, former time)
        -11:00|65 Midway
        -10:00|2 Hawaii (Honolulu)
        -09:00|3 Alaska (Anchorage)
        -08:00|106 Mexico, Pacific coast (Tijuana);107 USA and Canada, Pacific coast (Los Angeles)
        -07:00|5 Arizona (Phoenix);6 USA and Canada, Rocky Mountains (Denver);67 Mexico, north-west (Mazatlán)
        -06:00|7 USA and Canada, central (Chicago);8 Mexico, central (Mexico City);9 Saskatchewan (Regina);68 Central America (Guatemala)
        -05:00|10 South America, north-west (Bogotá, Lima);11 USA and Canada, east coast (New York);12 Indiana, east (Indianapolis)
        -04:30|13 Venezuela, time from 2007 to 2016 (Caracas)
        -04:00|14 South America and Caribbean (La Paz, San Juan);69 Paraguay (Asunción);70 Canada, Atlantic coast (Halifax);71 Brazil, west (Cuiabá);72 Chile (Santiago);112 Venezuela (Caracas)
        -03:30|15 Newfoundland (St. John's)
        -03:00|16 Brazil, capital (Brasília);17 Argentina (Buenos Aires);73 South America, north-east (Cayenne, Fortaleza);74 Greenland (Nuuk);75 Uruguay (Montevideo);76 Brazil, Bahia (Salvador)
        -02:00|77 Atlantic, middle, with daylight saving time;105 Fixed difference to UTC
        -01:00|19 Azores (Ponta Delgada);20 Cape Verde (Praia)
        +00:00|21 Morocco (Casablanca);22 British Isles and Portugal (London, Lisbon);23 Iceland and Liberia (Reykjavik, Monrovia);78 Coordinated universal time
        +01:00|24 Central Europe (Berlin, Rome);25 Western Europe (Paris, Madrid);26 Poland and western Balkans (Warsaw, Zagreb);27 Central Europe, south-east (Prague, Budapest);79 Libya (Tripoli), first entry;80 Africa, west (Lagos);81 Namibia (Windhoek);101 Libya (Tripoli), second entry
        +02:00|28 Greece and Romania (Athens, Bucharest);29 Africa, south (Pretoria, Harare);30 Israel (Jerusalem);31 Egypt (Cairo);32 Finland, Baltic states, Ukraine and Bulgaria (Helsinki, Kyiv);33 Eastern Europe, general;34 Türkiye, time until 2016 (Istanbul);82 Lebanon (Beirut);83 Syria (Damascus);116 Russia, Kaliningrad
        +03:00|35 Iraq (Baghdad);36 Arabian Peninsula (Riyadh, Kuwait);37 Africa, east (Nairobi);84 Jordan (Amman), first entry;85 Belarus and Kaliningrad (Minsk);102 Jordan (Amman), second entry;113 Türkiye (Istanbul);117 Russia, west (Moscow)
        +03:30|38 Iran (Tehran)
        +04:00|40 Gulf states, east (Abu Dhabi, Muscat);41 Azerbaijan (Baku);42 Georgia (Tbilisi);86 Armenia (Yerevan);87 Mauritius (Port Louis);119 Russia, west, time from 2011 to 2014 (Moscow)
        +04:30|43 Afghanistan (Kabul)
        +05:00|44 Pakistan (Karachi);45 Uzbekistan and Turkmenistan (Tashkent, Ashgabat);118 Russia, Ural (Yekaterinburg)
        +05:30|46 India (New Delhi, Mumbai);88 Sri Lanka (Colombo)
        +05:45|47 Nepal (Kathmandu)
        +06:00|48 Kazakhstan (Astana);89 Bangladesh (Dhaka);90 Russia, Ural, time from 2011 to 2014 (Yekaterinburg);115 Russia, western Siberia (Novosibirsk)
        +06:30|49 Myanmar (Yangon)
        +07:00|50 South-east Asia (Bangkok, Jakarta);91 Russia, western Siberia, time from 2011 to 2014 (Novosibirsk);120 Russia, central Siberia (Krasnoyarsk)
        +08:00|51 China (Beijing, Hong Kong);52 Australia, west (Perth);92 Russia, central Siberia, time from 2011 to 2014 (Krasnoyarsk);93 Malaysia and Singapore (Kuala Lumpur);94 Taiwan (Taipei);95 Mongolia (Ulaanbaatar);108 Russia, Lake Baikal (Irkutsk)
        +09:00|53 Russia, Lake Baikal, time from 2011 to 2014 (Irkutsk);96 Japan (Tokyo);97 Korea (Seoul);109 Russia, eastern Siberia (Yakutsk)
        +09:30|54 Australia, south and north (Adelaide, Darwin);55 Australia, north (Darwin)
        +10:00|56 Australia, east (Brisbane, Sydney);57 Australia, south-east (Sydney, Melbourne);58 Papua New Guinea and Guam (Port Moresby);59 Tasmania (Hobart);98 Russia, eastern Siberia, time from 2011 to 2014 (Yakutsk);110 Russia, Pacific coast (Vladivostok);111 Russia, north-east, time from 2014 to 2016 (Magadan)
        +11:00|60 Solomon Islands and New Caledonia (Honiara, Nouméa);61 Russia, Pacific coast, time from 2011 to 2014 (Vladivostok);63 Russia, north-east (Magadan), first entry;114 Russia, north-east (Magadan), second entry
        +12:00|62 New Zealand (Auckland);64 Fiji (Suva);99 Fixed difference to UTC
        +13:00|1 Samoa (Apia);100 Tonga (Nuku'alofa)
        """.Split('\n', StringSplitOptions.TrimEntries).Select(line => line.Split('|'))
        .SelectMany(line => line[1].Split(';').Select(zone => zone.Split(' ', 2)).Select(zone => (Number: long.Parse(zone[0], CultureInfo.InvariantCulture), Text: $"UTC{line[0]}, {zone[1]}")))
        .ToDictionary(z => z.Number, z => z.Text);

    /// <summary>Texts of the numeric values.</summary>
    static readonly Dictionary<string, Dictionary<long, string>> Values = new(StringComparer.Ordinal)
    {
        ["ReactionToCpuStop"] = Map("0 Off|1 Last value is kept|6 No current and no voltage|11 Substitute value 1|12 Off|16 Substitute value|24 Substitute value 1"),
        ["ProcessDataVariant"] = Map("0 None|1 Compiled by the user, first set (16#01)|2 Compiled by the user, second set (16#02)|129 Energy profile E0, variant 16#81|130 Energy profile E1, variant 16#82|131 Energy profile E2, variant 16#83|132 Energy profile E3, variant 16#84|154 L3 with factor for the voltage (16#9A)|155 L3, basic values (16#9B)|156 L2 with factor for the voltage (16#9C)|157 L2, basic values (16#9D)|158 L1 with factor for the voltage (16#9E)|159 L1, basic values (16#9F)|224 Energy profile E0, variant 16#E0|225 Energy profile E1, variant 16#E1|226 Energy profile E2, variant 16#E2|227 Energy profile E3, variant 16#E3|239 Energy and overflows of L1 to L3 (16#EF)|240 Quality of the three phases (16#F0)|244 Reactive power compensation of L1 to L3 (16#F4)|245 L1 to L3, basic values (16#F5)|246 Energy of L3 (16#F6)|247 Energy of L2 (16#F7)|248 Energy of L1 (16#F8)|249 Energy of L1 to L3, total (16#F9)|250 Currents, voltages and power factors of L1 to L3 (16#FA)|251 Apparent power of L1 to L3 (16#FB)|252 Reactive power of L1 to L3 (16#FC)|253 Active power of L1 to L3 (16#FD)|254 Power of L1 to L3, total (16#FE)"),
        ["SourceCycleTime"] = Map("0 Own clock of the CPU|1 Send clock of the IO system"),
        ["ReactionToError"] = Map("1 Last value is kept|2 Substitute value 0"),
        ["StartupComparisonPresetToActualModule"] = Map("0 As set for the CPU|1 Start only with a compatible module|2 Start also with another module"),
        ["BaudRate"] = Map("5 1200 bps|6 2400 bps|7 4800 bps|8 9600 bps|9 19200 bps|10 300 bps|11 38400 bps|12 600 bps|13 57600 bps|14 115200 bps"),
        ["StartupActionAfterPowerOn"] = Map("0 Stays in STOP|1 Warm restart, then RUN|3 Warm restart, then the state before power off"),
        ["SystemPowerSupplyExternal"] = Map("0 L+ not connected|1 L+ connected"),
        ["Smoothing"] = Map("0 None|1 Weak|2 Medium|3 Strong|4 Off"),
        ["InterferenceFrequencySuppression"] = Map("0 50 Hz|1 60 Hz|2 400 Hz|4 10 Hz"),
        ["TemperatureUnit"] = Map("0 Off|1 °C|2 °F|3 K"),
        ["OperatingType"] = Map("0 Off|1 Voltage|2 Current|3 Current, 4-wire transmitter|4 Current, 2-wire transmitter|5 Resistance, 4 wires|6 Resistance, 3 wires|7 Resistance, 2 wires|8 Resistance thermometer, 4 wires|9 Resistance thermometer, 3 wires|10 Thermocouple|25 Resistance thermometer, 2 wires"),
        ["MeasuringTemperatureCoefficient"] = Map("1 Pt 0.003916|2 Pt 0.003902|3 Pt 0.003920|4 Pt 0.003851|6 Pt 0.00385055|7 Ni 0.006180|8 Ni 0.006720|9 Pt 0.003850|11 Pt 0.003910|12 Cu 0.00427|13 Cu 0.00428|16 Ni 0.005000|18 Ni 0.006170"),
        ["OperatingMode"] = Map("1 Fast|7 PWM|8 Time-controlled output|26 Count or position|27 Measured value|31 Period|34 Time-controlled input|52 Digital input|57 Standard|269 Motion control|276 Digital output|277 Technology object|278 Manual operation by the user program|281 Off|282 Output with oversampling|283 Input with oversampling"),
        ["SignalType"] = Map("0 Pulses on A|1 Pulses on A, direction on B|2 Up on A, down on B|3 Incremental encoder with tracks A and B|4 Incremental encoder with tracks A, B and N|5 Absolute encoder, SSI"),
        ["PulseStretching"] = Map("0 None|1 0.5 s|2 1 s|3 2 s|4 0.05 s|5 0.1 s|6 0.2 s"),
        ["ChatterMonitoring"] = Enumerable.Range(2, 30).ToDictionary(n => (long)n, n => $"{n + 1} signal changes").Append(new(0, "Off")).Append(new(32, "2 signal changes")).ToDictionary(e => e.Key, e => e.Value),
        ["MonitoringWindow"] = Map("0 0.5"),
        ["BlockingTime"] = Enumerable.Range(2, 14).ToDictionary(n => (long)n, n => (n * 0.5).ToString("0.0", CultureInfo.InvariantCulture) + " s"),
        ["BlockingCurrent"] = Enumerable.Range(3, 18).ToDictionary(n => (long)n, n => $"{n * 50} %"),
        ["LowLimitCurrent"] = CurrentLimits(6, 32), ["LowerCurrentWarningLimit"] = CurrentLimits(6, 32),
        ["HighLimitCurrent"] = CurrentLimits(16, 128), ["UpperCurrentWarningLimit"] = CurrentLimits(16, 128),
        ["PrewarningLimitForMotorHeating"] = Enumerable.Range(1, 99).ToDictionary(n => (long)n, n => $"{n} %").Append(new(0, "Off")).ToDictionary(e => e.Key, e => e.Value),
        ["ExMotor"] = Map("0 No|1 Yes"),
        ["ResponseToAsymmetry"] = Map("0 Warning only|1 Trip"),
        ["ResponseToSafetyRelatedSwitchOff"] = Map("0 No message|1 Warning"),
        ["DigitalInputDirection"] = Map("0 Not inverted|1 Inverted"),
        ["EdgeSelection"] = Map("0 Rising edge|1 Falling edge"),
        ["ReactionToCountingLimit"] = Map("0 The count stops|1 The count goes on"),
        ["ResetWhenCountingLimitIsViolated"] = Map("0 Goes on from the other limit|1 Goes on from the start value"),
        ["SetOutputDO"] = Map("3 From the comparison value to the high limit|4 From the low limit to the comparison value"),
        ["CommunicationMode"] = Map("0 With and without TLS|1 Only with TLS"),
        ["PlcProtectionAccessLevel"] = Map("1 Full access|2 Read access|3 HMI access|4 No access|5 Full access including fail-safe"),
        ["TimeOfDayTypeOfSynchronizationOnDp"] = Map("0 None|1 Master|2 Slave"),
        ["TimeOfDayTimeIntervalOnDp"] = Map("0 None|1 1 s|2 10 s|3 1 min|4 10 min|5 1 h|6 12 h|7 24 h"),
        ["ParameterSettings"] = Map("0 Own settings|1 From the template"),
        ["TimeOfDayDaylightSavingTimeStartHour"] = Hours, ["TimeOfDayStandardTimeStartHour"] = Hours,
        ["TimeOfDayDaylightSavingTimeStartWeek"] = Weeks, ["TimeOfDayStandardTimeStartWeek"] = Weeks,
        ["TimeOfDayDaylightSavingTimeStartWeekday"] = Weekdays, ["TimeOfDayStandardTimeStartWeekday"] = Weekdays,
        ["TimeOfDayDaylightSavingTimeStartMonth"] = Months, ["TimeOfDayStandardTimeStartMonth"] = Months,
        ["TimeOfDayLocalTimeZone"] = TimeZones,
        ["DisplayDefaultLanguage"] = Map("1 German"),
        ["ProtectionUnitForSummarizeOfSecurityEvents"] = Map("2 Seconds|3 Minutes|4 Hours"),
        ["TimeSynchronizationNtpV2"] = Map("0 Off|1 Servers set at the device|2 Servers set in the project|3 Servers from the network"),
        ["SNMPConfigurationSource"] = Map("0 Set in the project|1 From the IO controller"),
        ["HostnameConfiguration"] = Map("0 Off|1 Set at the device|2 Set in the project|3 From the network"),
        ["DomainConfiguration"] = Map("0 Off|1 Set at the device|2 Set in the project|3 From the network"),
        ["RecordingMode"] = Map("1 Ring buffer|2 Single"),
        ["SyslogTransport"] = Map("1 UDP|2 TLS"),
        ["UmcConnectionState"] = Map("1 By the server ID|2 By certificates"),
        ["PlcAccessControlConfiguration"] = Map("0 Disabled|2 By users and roles|3 By access levels (procedure of older CPUs)|4 By users and roles, central users|5 By access levels (procedure of older CPUs), central users|6 By users and roles, local and central users|7 By access levels (procedure of older CPUs), local and central users"),
        ["OpcUaPurchasedLicense"] = Map("0 None|1 S7-1500 small|2 S7-1500 medium|3 S7-1500 large"),
        ["WebserverEntryPage"] = Map("0 Standard page|1 Own page"),
        ["PwmOutputFormat"] = Map("1 Analog value (27648 = 100 %)|2 1 Hz|3 1 %|4 0.1 %|5 0.01 %"),
        ["MacRtLicensePurchased"] = Map("0 None"),
        ["ProDiagUsedLicenses"] = Map("0 None"),
    };

    static Dictionary<long, string> Map(string text) => text.Split(['|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToDictionary(e => long.Parse(e[..e.IndexOf(' ')], CultureInfo.InvariantCulture), e => e[(e.IndexOf(' ') + 1)..]);

    /// <summary>Current limits of a motor starter in steps of 3.125 % of the rated operational current.</summary>
    static Dictionary<long, string> CurrentLimits(int first, int last) =>
        Enumerable.Range(first, last - first + 1).ToDictionary(n => (long)n, n => (n * 3.125).ToString("0.###", CultureInfo.InvariantCulture) + " %");

    /// <summary>The setting that a compact CPU has under a name of its own for its inputs or its outputs.</summary>
    static string Common(string id) => id switch
    {
        "OperatingTypeOutput" => "OperatingType",
        _ when id.EndsWith("ForAI", StringComparison.Ordinal) || id.EndsWith("ForAQ", StringComparison.Ordinal) || id.EndsWith("ForDQ", StringComparison.Ordinal) => id[..^5],
        _ => id,
    };

    /// <summary>A terminal of the front connectors of a compact CPU; each has 40 terminals, 1 to 18 of them are counted for the inputs.</summary>
    static string Terminal(long number) => number == 0 ? "None" : number <= 18 ? $"X11, terminal {number}" : $"X12, terminal {number - 18}";

    /// <summary>The name of a parameter: from the table, else the words of the attribute name.</summary>
    public static string Name(string id)
    {
        id = Common(id);
        if (Names.TryGetValue(id, out string? name)) return name;
        if (id.Contains('@')) return Name(Attribute(id)); // only the texts of the values differ
        string s = id.StartsWith("Failsafe_", StringComparison.Ordinal) ? id[9..] : id;
        var words = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool start = i > 0 && (char.IsUpper(c) && (char.IsLower(s[i - 1]) || i + 1 < s.Length && char.IsLower(s[i + 1]))
                || char.IsAsciiDigit(c) && !char.IsAsciiDigit(s[i - 1]) && !(char.IsUpper(s[i - 1]) && i > 1 && char.IsUpper(s[i - 2])));
            if (c == '_') words.Append(' ');
            else
            {
                if (start && words[^1] != ' ') words.Append(' ');
                bool abbreviation = char.IsUpper(c) && (i + 1 >= s.Length || !char.IsLower(s[i + 1]));
                words.Append(i > 0 && !abbreviation ? char.ToLowerInvariant(c) : c);
            }
        }
        return words.ToString();
    }

    /// <summary>Attributes of TIA Portal that are True when the filter is off.</summary>
    static readonly string[] OffWhenTrue = ["IIRLowPassFilterActive", "NotchFilterActive", "FloatingMeanValueFilterActive"];

    /// <summary>Attributes that hold the code of one character.</summary>
    static readonly string[] Characters = ["XonCharacterHex", "XoffCharacterHex", "MessageStartCharacterHex", "FirstEndDelimiterSender", "SecondEndDelimiterSender"];

    /// <summary>Attributes that count in tenths of their unit.</summary>
    static readonly string[] Tenths = ["OversamplingInterval", "ToleranceValueOvercurrent"];

    /// <summary>The measuring input of a counter: 0 is the zero mark there, and no input at a pulse output.</summary>
    public const string MeasuringInput = "MeasuringInput", ZeroMark = "Signal N of the encoder";

    public static string Unit(string id) => Units.GetValueOrDefault(Common(id)) ?? "";

    /// <summary>The text of a value: from the table, enabled or disabled, the words of an enumeration name, else the value itself.</summary>
    public static string Value(string id, string raw)
    {
        id = Common(id);
        if (raw is "True" or "False" && OffWhenTrue.Contains(id)) return raw == "True" ? "Disabled" : "Enabled";
        if (raw is "True" or "False" && id.EndsWith("PasswordSet", StringComparison.Ordinal)) return raw == "True" ? "Set" : "Not set";
        if (Tenths.Contains(id) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double tenths)) return (tenths / 10).ToString("0.#", CultureInfo.InvariantCulture);
        if (raw is "True" or "False" && id == "SubstituteValue") return raw == "True" ? "1" : "0"; // of a digital output
        if (raw is "True" or "False") return raw == "True" ? "Enabled" : "Disabled";
        if (id is "InputProcessImage" or "OutputProcessImage")
            return raw switch { "0" => "Updated automatically", "32768" => "Process image of the servo OB", "33024" => "Process image of the fail-safe program", "65535" => "None", { Length: < 3 } => "Process image partition " + raw, _ => "code " + raw };
        // technology modules have fixed inputs and outputs for these; compact CPUs have terminals, and 37 for the first one of the measuring input
        switch (id, raw)
        {
            case ("MeasuringInput", "1"): return "DI 1";
            case ("DriveReadyInput", "37"): return "DI 0";
            case ("DriveReadyInput", "38"): return "DI 1";
            case ("DriveReadyInput", "39"): return "DIQ 2";
            case ("DriveEnableOutput", "57"): return "DQ 0";
        }
        if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n))
            return Characters.Contains(id) ? $"16#{n:X2}" : id == "MeasuringInput" && n == 37 ? Terminal(1) : id is "HscDI0" or "HscDI1" or "DriveReadyInput" or "MeasuringInput" or "ReferenceSwitchInput" ? Terminal(n) : id is "HscDQ1" or "PulseOutput" or "OutputA" or "OutputB" or "DriveEnableOutput" ? n == 0 ? "None" : $"X11, terminal {n}" : id == "OpcUaSecurityPolicies" ? SecurityPolicies(n)
                : Values.TryGetValue(id, out var map) && map.TryGetValue(n, out string? text) || Enumerations.TryGetValue(id, out map) && map.TryGetValue(n, out text) ? text : raw;
        if (id == "BusProfile") return raw switch { "Dp" => "DP", "UserDefined" => "User-defined", _ => raw };
        if (id == "SendUpToAndIncludingEndDelimiter" && raw == "False") return "Disabled, or enabled without an end delimiter"; // the module holds the same for both
        if (id == "MediumAttachmentType") return raw switch { "FiberOptic" => "Fiber optic", _ => raw };
        if (id == "SignalDelaySelection") return raw switch { "CableLength" => "Cable length", "SignalDelayTime" => "Entered time", _ => raw };
        if (id == "CableLength" && raw.StartsWith("Length", StringComparison.Ordinal)) return raw["Length".Length..^1] + " m";
        if (id == "Direction") return raw switch { "LocalToPartner" => "To the IO controller", "PartnerToLocal" => "From the IO controller", "Bidirectional" => "To and from the IO controller", _ => raw };
        if (id == "InterfaceOperatingMode") return raw switch { "None" => "Neither IO controller nor IO device", "IoController" => "IO controller", "IoDevice" => "IO device", "IoController, IoDevice" => "IO controller and IO device", _ => raw };
        if (id == "IsochronousTiToCalculationMode") return raw switch { "AutomaticMinimum" => "Calculated, as short as possible", "Manual" => "Entered by hand", "FromOB" => "From the organization block", _ => raw };
        if (id == "RedundancyMode") return raw switch { "S1" => "S1, one connection to one IO controller", _ => raw };
        if (id == "IpProtocolSelection") return raw switch { "Project" => "Set in the project", "Dhcp" => "From a DHCP server", "OtherPath" => "Set directly at the device", "ViaIoController" => "From the IO controller", _ => raw };
        if (raw == "TP100MbpsFullDuplex") return "TP 100 Mbps full duplex";
        return raw.Length > 0 && char.IsAsciiLetter(raw[0]) && raw.All(char.IsAsciiLetterOrDigit) ? Name(raw) : raw;
    }

    /// <summary>Names of the enabled security policies of the OPC UA server; bits without a known policy stay visible as a number.</summary>
    static string SecurityPolicies(long flags)
    {
        string[] names =
        [
            "None", "Basic128Rsa15 - Sign", "Basic128Rsa15 - Sign & Encrypt", "Basic256 - Sign", "Basic256 - Sign & Encrypt", "Basic256Sha256 - Sign", "Basic256Sha256 - Sign & Encrypt",
            "Aes128Sha256RsaOaep - Sign", "Aes128Sha256RsaOaep - Sign & Encrypt", "Aes256Sha256RsaPss - Sign", "Aes256Sha256RsaPss - Sign & Encrypt",
        ];
        var enabled = names.Where((_, bit) => (flags >> bit & 1) != 0).ToList();
        if (flags >> names.Length << names.Length is not 0 and var rest) enabled.Add("16#" + rest.ToString("X", CultureInfo.InvariantCulture));
        return enabled.Count == 0 ? "No policy enabled" : string.Join(", ", enabled);
    }

    /// <summary>Number of the right of the F-admin among the rights of a user of the web server.</summary>
    public const int FailsafeAdminRight = 17;

    /// <summary>Runtime rights of a role, by the number the CPU holds.</summary>
    static readonly Dictionary<long, string> RuntimeRightNames = new()
    {
        [2] = "full access", [3] = "read access", [4] = "HMI access",
        [1000] = "query diagnostics", [1001] = "read watch tables", [1002] = "write watch tables", [1003] = "read tags", [1004] = "write tags", [1005] = "acknowledge alarms",
        [1006] = "open own web pages", [1007] = "write in own web pages", [1008] = "read files", [1009] = "write and delete files", [1010] = "change the operating mode",
        [1011] = "flash the LEDs", [1012] = "update the firmware", [1015] = "back up the CPU", [1016] = "restore the CPU", [1018] = "manage own web pages",
        [1048] = "access to the OPC UA server", [1050] = "manage certificates",
        [1200] = "set the clock", [1201] = "change the start page", [1202] = "download service data", [1203] = "read the syslog", [1204] = "change the response headers", [1205] = "manage the system pages",
    };

    public static string RuntimeRight(long number) => RuntimeRightNames.GetValueOrDefault(number, $"right {number} {PlainTextGaps.Mark}");

    /// <summary>The rights of a user of the web server, by bit. Rights without a text are shown with the number of the bit.</summary>
    static readonly Dictionary<int, string> WebServerRightNames = new()
    {
        [0] = "query diagnostics", [1] = "read tags", [2] = "write tags", [3] = "read tag status", [4] = "write tag status", [5] = "acknowledge alarms",
        [6] = "open own web pages", [7] = "write in own web pages", [8] = "read files", [9] = "write and delete files", [10] = "change the operating mode",
        [11] = "flash the LEDs", [12] = "update the firmware", [15] = "back up the CPU", [16] = "restore the CPU", [FailsafeAdminRight] = "act as F-admin", [18] = "manage own web pages",
    };

    /// <summary>The rights of a user of the web server as text.</summary>
    public static string WebServerRights(uint rights) => rights == 0 ? "No rights"
        : string.Join(", ", Enumerable.Range(0, 32).Where(b => (rights >> b & 1) != 0).Select(b => WebServerRightNames.GetValueOrDefault(b) ?? $"right {b}"));

    public static HardwareParameter Create(string group, string id, string raw) => new(group, Name(id), Value(id, raw), Unit(id), Attribute(id), raw);

    /// <summary>The distribution of the channels of a module to submodules, by its text.</summary>
    public static HardwareParameter Divided(string text)
    {
        const string id = "ModuleDistribution";
        long? number = new[] { Values, Enumerations }.Where(v => v.ContainsKey(id)).SelectMany(v => v[id]).Where(v => v.Value == text).Select(v => (long?)v.Key).FirstOrDefault();
        return new("Shared device", Name(id), text, "", id, number?.ToString(CultureInfo.InvariantCulture) ?? "");
    }

    /// <summary>The attribute name without the variant behind the @.</summary>
    public static string Attribute(string id) => id.Split('@')[0];
}
