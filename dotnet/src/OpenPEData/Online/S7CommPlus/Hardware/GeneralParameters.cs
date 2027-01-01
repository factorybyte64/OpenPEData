using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The parameters the CPU holds as attributes of its own objects, and the safety parameters of fail-safe modules.</summary>
internal static class GeneralParameters
{
    /// <summary>Property of the program execution: no minimum cycle time.</summary>
    const ulong NoMinimumCycle = 57;

    /// <summary>Property of the OPC UA server: the elements of arrays are nodes of their own.</summary>
    const ulong OpcUaArrayMembers = 68;

    /// <summary>Keys in the settings of OPC UA. A setting starts with an identification, the key, its length and a version (16-bit each).</summary>
    const uint OpcUaSecurity = 1, OpcUaClient = 2, OpcUaLimits = 3, OpcUaDiagnostics = 4, OpcUaAlarms = 5, OpcUaCertificates = 7, OpcUaGdsPush = 8;

    /// <summary>Bits of the communication options.</summary>
    const long PutGetLocked = 0x03, SecureCommunicationOnly = 0x40;

    /// <summary>
    /// The configured access level. CPUs of the third generation (order numbers ending in 03) also have the value 4 when their access control is
    /// switched off, so it needs <see cref="UserAccessSettings.WithLevel"/> there. The same is assumed for the S7-1200.
    /// </summary>
    static HardwareParameter AccessLevel(long level, string orderNumber)
    {
        var parameter = ParameterTexts.Create("Protection", "PlcProtectionAccessLevel", level.ToString(CultureInfo.InvariantCulture));
        return level is < 1 or > 5 || level == 4 && (orderNumber.Contains("03-0", StringComparison.Ordinal) || ModuleNames.StandardType(orderNumber).StartsWith("6ES7 21", StringComparison.Ordinal)) ? parameter with { Value = PlainTextGaps.Mark } : parameter;
    }

    /// <summary>The settings of a part of the CPU, with the attribute names of TIA Portal Openness.</summary>
    public static void Decode(PObject o, List<HardwareParameter> parameters, string orderNumber = "")
    {
        void Add(string group, string id, long? value)
        {
            if (value is { } v) parameters.Add(ParameterTexts.Create(group, id, v.ToString(CultureInfo.InvariantCulture)));
        }
        void Flag(string group, string id, long? value)
        {
            if (value is { } v) parameters.Add(ParameterTexts.Create(group, id, v != 0 ? "True" : "False"));
        }

        // the address of the memory byte; all ones when it is switched off
        void Memory(string id, long? value)
        {
            if (value is null) return;
            bool on = (uint)value != uint.MaxValue;
            Flag("System and clock memory", id, on ? 1 : 0);
            if (on) Add("System and clock memory", id + "Address", value);
        }

        switch (o.ClassId)
        {
            case Ids.CpuExecution:
                Add("Startup", "StartupActionAfterPowerOn", o.Number(Ids.StartupMode));
                Add("Cycle", "CycleMaximumCycleTime", o.Number(Ids.MaximumCycle) / 1_000_000);
                bool off = HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)).ContainsKey(NoMinimumCycle);
                if (off || o.Number(Ids.MinimumCycle) > 0) Flag("Cycle", "CycleEnableMinimumCycleTime", off ? 0 : 1);
                Add("Cycle", "CycleMinimumCycleTime", o.Number(Ids.MinimumCycle) / 1_000_000);
                break;
            case Ids.CpuCommon:
                // the load data of a project holds the setting only as the copy that every module keeps
                Add("Startup", "StartupComparisonPresetToActualModule", o.Number(Ids.PresetComparison) ?? o.Number(Ids.ModulePresetComparison));
                Add("Startup", "StartupConfigurationTimeout", o.Number(Ids.ConfigurationTimeout) / 1_000_000);
                Add("Cycle", "CycleCommunicationLoad", o.Number(Ids.CommunicationLoad));
                Memory("ClockMemoryByte", o.Number(Ids.ClockMemoryByte));
                Memory("SystemMemoryByte", o.Number(Ids.SystemMemoryByte));
                Time(o, Add, Flag);
                CheckTimeZone(o, parameters, orderNumber);
                if (o.Bytes(Ids.StationTime) is { } stationTime && SettingRecords.StationTime(stationTime) is { } time) parameters.Add(time);
                if (o.Number(Ids.AccessLevel) is { } level) parameters.Add(AccessLevel(level, orderNumber));
                long? unit = o.Number(Ids.SecurityEventUnit);
                Flag("Protection", "ProtectionSummarizeSecurityEventsOnHighLoad", unit);
                Add("Protection", "ProtectionIntervalForSummarizeOfSecurityEvents", o.Number(Ids.SecurityEventInterval));
                if (unit != 0) Add("Protection", "ProtectionUnitForSummarizeOfSecurityEvents", unit);
                if (o.Number(Ids.CertificateExpiryLimit) is { } limit)
                {
                    // the percentage of the validity that is left; 0 without the event
                    Flag("Certificate manager", "CertificateExpirationEventActivated", limit != 0 ? 1 : 0);
                    if (limit != 0) Add("Certificate manager", "RemainingCertificateLifetime", limit);
                }
                Flag("PLC alarms", "CentralAlarmManagement", o.Number(Ids.CentralAlarmManagement) & 1);
                if (o.Number(Ids.CommunicationOptions) is { } options)
                {
                    Flag("Protection", "ProtectionEnablePutGetCommunication", (options & PutGetLocked) == 0 ? 1 : 0);
                    Add("Protection", "CommunicationMode", (options & SecureCommunicationOnly) != 0 ? 1 : 0);
                }
                break;
            case Ids.CardReader when o.Number(Ids.CardAgingThreshold) is { } percent:
                Flag("SIMATIC memory card", "DiagnosticsAgingSimaticMemoryCard", percent == 0xFF ? 0 : 1);
                if (percent != 0xFF) Add("SIMATIC memory card", "DiagnosticsAgingSimaticMemoryCardThreshold", percent);
                break;
            case Ids.WebServer when o.Number(Ids.WebServerOff) is { } stopped:
                Flag("Web server", "WebserverActivate", stopped == 0 ? 1 : 0);
                foreach (var user in o.Children.Where(u => u.ClassId == Ids.WebServerUser))
                    parameters.Add(WebServerUser(user));
                if (stopped != 0) break;
                Flag("Web server", "WebserverHttpsOnly", o.Number(Ids.WebServerHttpsOnly));
                Flag("Web server", "WebserverDataAccessViaWebApiOnly", o.Number(Ids.WebServerApiOnly));
                if (o.Number(Ids.WebServerApiOnly) is > 0) break; // no web pages
                Flag("Web server", "WebserverAutomaticUpdate", o.Number(Ids.WebServerAutomaticUpdate));
                if (o.Number(Ids.WebServerAutomaticUpdate) != 0) Add("Web server", "WebserverUpdateInterval", o.Number(Ids.WebServerUpdateInterval));
                string page = o.Text(Ids.WebServerStartPage); // of the user-defined pages: application name and file
                Add("Web server", "WebserverEntryPage", page.Length > 0 ? 1 : 0);
                if (page.IndexOf('/') is > 0 and var slash)
                {
                    parameters.Add(new("Web server", ParameterTexts.Name("WebserverApplicationName"), page[..slash], "", "WebserverApplicationName", page[..slash]));
                    parameters.Add(new("Web server", ParameterTexts.Name("WebserverDefaultHTMLPage"), page[(slash + 1)..], "", "WebserverDefaultHTMLPage", page[(slash + 1)..]));
                }
                break;
            case Ids.OpcUa:
                Flag("OPC UA", "OpcUaServer", o.Number(Ids.OpcUaServer));
                var settings = o.SparseBytes(Ids.OpcUaSettings).ToDictionary(s => s.Key, s => s.Data);
                if (settings.GetValueOrDefault(OpcUaClient) is { Length: > 8 } client) Flag("OPC UA", "OpcUaClient", client[8]);
                if (o.Text(Ids.OpcUaApplication) is { Length: > 0 } application)
                    parameters.Add(new("OPC UA", ParameterTexts.Name("OpcUaApplicationName"), application, "", "OpcUaApplicationName", application));
                if (o.Text(Ids.OpcUaApplicationUri) is { Length: > 0 } uri) parameters.Add(new("OPC UA", ParameterTexts.Name("OpcUaApplicationUri"), uri, "", "OpcUaApplicationUri", uri));
                if (o.Number(Ids.OpcUaServer) is > 0) OpcUaServer(o, settings, parameters, Add, Flag);
                foreach (string user in o.Children.Where(u => u.ClassId == Ids.WebServerUser).Select(u => u.Text(Ids.WebServerUserName)))
                    parameters.Add(new("OPC UA", $"User {user}", "Login with a password", "", $"OpcUaUser[{user}]", user));
                if (HardwareObject.Properties(o.Bytes(Ids.SubmoduleProperties)).TryGetValue(OpcUaArrayMembers, out string? members))
                    parameters.Add(ParameterTexts.Create("OPC UA", "OpcUaExportArrayMembers", members));
                break;
        }
    }

    const int NoFailsafeAdmin = 0xB154, FailsafeAdmin = 0x4EAB;

    /// <summary>
    /// A user of the web server with the rights: a version (8-bit), a reserved byte and one bit per right (32-bit). A fail-safe CPU adds
    /// the right of the F-admin as one of two codes (16-bit) that are the complement of each other. Rights in another form are marked. The password is not read.
    /// </summary>
    static HardwareParameter WebServerUser(PObject user)
    {
        string name = user.Text(Ids.WebServerUserName);
        byte[] data = user.Bytes(Ids.WebServerUserRights);
        int failsafe = data.Length == 8 ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6)) : NoFailsafeAdmin;
        if (data.Length is not (6 or 8) || data[0] != 1 || failsafe is not (NoFailsafeAdmin or FailsafeAdmin)) return new("Web server", $"User {name}", $"rights {PlainTextGaps.Mark}", "", $"WebserverUser[{name}]", Convert.ToHexString(data));
        uint rights = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(2)) | (failsafe == FailsafeAdmin ? 1u << ParameterTexts.FailsafeAdminRight : 0);
        return new("Web server", $"User {name}", ParameterTexts.WebServerRights(rights), "", $"WebserverUser[{name}]", rights.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>A block of the OPC UA settings in the known form: long enough for its settings, or with the content every CPU of a firmware has.</summary>
    static bool IsKnownOpcUaBlock(uint key, byte[] data)
    {
        const int Header = 8;
        ReadOnlySpan<byte> content = data.Length > Header ? data.AsSpan(Header) : [];
        return key switch
        {
            OpcUaSecurity => data.Length >= 19,
            OpcUaClient => data.Length > Header,
            OpcUaLimits => data.Length >= 30,
            OpcUaDiagnostics => data.Length >= 22,
            OpcUaAlarms or OpcUaCertificates or OpcUaGdsPush => data.Length >= 12,
            6 => content is [0, 0, 0x20 or 0x30, 0, 0, 0, 0x10, 0],
            9 or 10 => content is [0],
            _ => false,
        };
    }

    /// <summary>The settings of the OPC UA server.</summary>
    static void OpcUaServer(PObject o, Dictionary<uint, byte[]> settings, List<HardwareParameter> parameters, Action<string, string, long?> add, Action<string, string, long?> flag)
    {
        const string group = "OPC UA server";
        foreach (var (key, data) in settings.OrderBy(s => s.Key))
            if (!IsKnownOpcUaBlock(key, data)) parameters.Add(new(group, $"Settings block {key}", PlainTextGaps.Mark, "", $"OpcUaSettings[{key}]", Convert.ToHexString(data)));
        add(group, "OpcUaPort", o.Number(Ids.OpcUaPort));
        add(group, "OpcUaMinimumSamplingInterval", o.Number(Ids.OpcUaSampling));
        add(group, "OpcUaMinimumPublishingInterval", o.Number(Ids.OpcUaPublishing));
        if (settings.GetValueOrDefault(OpcUaLimits) is { Length: >= 30 } limits)
        {
            flag(group, "OpcUaStandardServerInterface", limits[8]);
            flag(group, "OpcUaDeprecatedTypeDictionary", limits[9]);
            add(group, "OpcUaMaxSessionTimeout", BinaryPrimitives.ReadUInt32BigEndian(limits.AsSpan(14)));
            add(group, "OpcUaMaxSessions", BinaryPrimitives.ReadUInt32BigEndian(limits.AsSpan(18)));
            add(group, "OpcUaMaxRegisteredNodes", BinaryPrimitives.ReadUInt32BigEndian(limits.AsSpan(22)));
            add(group, "OpcUaMaxMonitoredItems", BinaryPrimitives.ReadUInt32BigEndian(limits.AsSpan(26)));
        }
        if (settings.GetValueOrDefault(OpcUaSecurity) is { Length: >= 19 } security)
        {
            add(group, "OpcUaSecurityPolicies", BinaryPrimitives.ReadUInt32BigEndian(security.AsSpan(12)));
            flag(group, "OpcUaAutoAcceptAllClientCertificates", security[16]);
            flag(group, "OpcUaGuestAuthentication", security[17]);
            flag(group, "OpcUaPasswordAuthentication", security[18]);
        }
        if (settings.GetValueOrDefault(OpcUaCertificates) is { Length: >= 12 } certificates)
        {
            uint source = BinaryPrimitives.ReadUInt32BigEndian(certificates.AsSpan(8));
            add(group, "OpcUaServerCertificateSettings", source);
            if (source == 1 && Encoding.UTF8.GetString(certificates.AsSpan(12)).TrimEnd('\0') is { Length: > 0 } name)
                parameters.Add(new(group, ParameterTexts.Name("OpcUaServerCertificatesGroupName"), name, "", "OpcUaServerCertificatesGroupName", name));
        }
        if (settings.GetValueOrDefault(OpcUaGdsPush) is { Length: >= 12 } push) flag(group, "OpcUaServerGDSPushActive", BinaryPrimitives.ReadUInt32BigEndian(push.AsSpan(8)));
        if (settings.GetValueOrDefault(OpcUaAlarms) is { Length: > 8 } alarms)
        {
            flag(group, "OpcUaAlarmsAndConditionsEnable", alarms[8]);
            if (alarms[8] != 0 && alarms.Length >= 12) flag(group, "OpcUaAlarmsAndConditionsAcknowledgeActive", alarms[11]);
        }
        if (settings.GetValueOrDefault(OpcUaDiagnostics) is { Length: >= 22 } diagnostics)
        {
            int events = BinaryPrimitives.ReadUInt16BigEndian(diagnostics.AsSpan(20));
            flag(group, "OpcUaDiagnosticsServerStatusChangedActive", events & 0x000C);
            flag(group, "OpcUaDiagnosticsSessionStatusChangedActive", events & 0x0020);
            flag(group, "OpcUaDiagnosticsSubscriptionsStatusChangedActive", events & 0x0010);
            flag(group, "OpcUaDiagnosticsSecurityChecksFailedActive", events & 0x0100);
            flag(group, "OpcUaDiagnosticsClientRequestsFailedActive", events & 0x0243);
            flag(group, "OpcUaDiagnosticsSamplingTimeErrorActive", events & 0x0080);
            if (events != 0) flag(group, "OpcUaDiagnosticsSummarizeMessagesActive", diagnostics[8]);
            if (events != 0 && diagnostics[8] != 0) add(group, "OpcUaDiagnosticsSummarizeInterval", BinaryPrimitives.ReadUInt32BigEndian(diagnostics.AsSpan(9)) / 1000);
        }
    }

    /// <summary>
    /// The CPU also holds the difference to UTC in minutes. The region is only given when the number of the zone has the same one; the
    /// S7-1200 numbers its zones in another way.
    /// </summary>
    static void CheckTimeZone(PObject o, List<HardwareParameter> parameters, string orderNumber)
    {
        const uint Difference = 3456;
        int at = parameters.FindIndex(p => p.Id == "TimeOfDayLocalTimeZone");
        if (at < 0 || o.Member(Ids.TimeZone, Difference) is not { } value) return;
        string utc = Utc((short)value);
        bool compact = ModuleNames.StandardType(orderNumber).StartsWith("6ES7 21", StringComparison.Ordinal);
        if (compact || !parameters[at].Value.StartsWith(utc, StringComparison.Ordinal)) parameters[at] = parameters[at] with { Value = utc };
    }

    /// <summary>The difference to UTC as text.</summary>
    public static string Utc(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"UTC{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}");

    /// <summary>Time zone and daylight saving time.</summary>
    static void Time(PObject o, Action<string, string, long?> add, Action<string, string, long?> flag)
    {
        const string group = "Time of day";
        if (!o.Attributes.TryGetValue(Ids.TimeZone, out var zone) || zone.Members is not { } m) return;
        long? N(uint id) => o.Member(Ids.TimeZone, id);
        if (m.TryGetValue(4062, out var text) && text.Scalar is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long index))
            add(group, "TimeOfDayLocalTimeZone", index);
        bool daylight = N(3457) is > 0;
        flag(group, "TimeOfDayActivateDaylightSavingTime", daylight ? 1 : 0);
        if (!daylight) return;
        add(group, "TimeOfDayDaylightSavingTimeOffset", N(3457));
        add(group, "TimeOfDayDaylightSavingTimeStartWeek", N(3459));
        add(group, "TimeOfDayDaylightSavingTimeStartWeekday", N(3460));
        add(group, "TimeOfDayDaylightSavingTimeStartMonth", N(3458));
        add(group, "TimeOfDayDaylightSavingTimeStartHour", N(3461));
        add(group, "TimeOfDayStandardTimeStartWeek", N(3463));
        add(group, "TimeOfDayStandardTimeStartWeekday", N(3464));
        add(group, "TimeOfDayStandardTimeStartMonth", N(3462));
        add(group, "TimeOfDayStandardTimeStartHour", N(3465));
    }

    /// <summary>
    /// The PROFIsafe parameters of a fail-safe module: two bytes of flags, source and destination address, monitoring time,
    /// signature of the individual parameters (32-bit) and of the PROFIsafe parameters (16-bit).
    /// </summary>
    public static bool ProfisafeParameters(byte[] r, List<HardwareParameter> parameters)
    {
        if (r.Length != 14 || (r[1] >> 3 & 7) != 1) return false;
        void Add(string id, long value, string? text = null)
        {
            var p = ParameterTexts.Create("PROFIsafe", id, value.ToString(CultureInfo.InvariantCulture));
            parameters.Add(text is null ? p : p with { Value = text });
        }
        int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(at));
        int sil = r[0] >> 2 & 3, crc = r[0] >> 4 & 3;
        Add("Failsafe_FSIL", sil, sil < 3 ? $"SIL {sil + 1}" : "No SIL");
        Add("Failsafe_F_CRC_Length", crc, crc switch { 0 => "3 bytes", 1 => "2 bytes", 2 => "4 bytes", _ => null });
        Add("Failsafe_FCRCSeed", r[0] >> 6 & 1);
        Add("Failsafe_FCheckSeqNr", r[0] & 1);
        Add("Failsafe_FCheckiPar", r[0] >> 1 & 1);
        Add("Failsafe_FPassivation", r[1] & 1, (r[1] & 1) == 0 ? "Device/module" : "Channel");
        Add("Failsafe_FBlockID", r[1] >> 3 & 7);
        Add("Failsafe_FParVersion", r[1] >> 6);
        Add("Failsafe_FSourceAddress", U16(2));
        Add("Failsafe_FDestinationAddress", U16(4));
        Add("Failsafe_FMonitoringtime", U16(6));
        Add("Failsafe_FParameterSignatureIndividualParameters", BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(8)));
        Add("Failsafe_FParameterSignatureWithAddresses", U16(12));
        return true;
    }
}
