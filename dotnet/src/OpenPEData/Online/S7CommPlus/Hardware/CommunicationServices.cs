using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The services of a communication processor for Industrial Ethernet, in one record: number, length and value of each.</summary>
internal static class CommunicationServices
{
    const int FetchWrite = 0x0200, FtpServer = 0x0300, FtpFiles = 0x0400, FrameBuffering = 0x0600;

    const string Group = "Communication", Fetch = "FETCH/WRITE", FetchWriteId = "FetchWriteActive", FtpServerId = "ActivateFtpServer", SecurityId = "ActivateSecurityFeatures", SubscriberId = "St7SubscriberNumber", CpuSubscriberId = "St7CpuSubscriberNumber", TelecontrolId = "TelecontrolCommunicationActive", UtcId = "UseUTCActivate", ProtocolId = "ProtocolType", TelecontrolGroup = "Telecontrol";

    /// <summary>Decodes the content of the record; false when a service in it is not known completely.</summary>
    public static bool Decode(byte[] c, List<HardwareParameter> parameters)
    {
        bool all = true;
        int at = 2; // padding
        while (at + 4 <= c.Length)
        {
            int number = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at)), length = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at + 2));
            at += 4;
            if (at + length > c.Length) return false;
            byte[] value = c[at..(at + length)];
            at += length;
            all &= number switch
            {
                FetchWrite => Table(value, parameters),
                FtpServer => Ftp(value, parameters),
                FrameBuffering => Switch("DisableUdpFrameBufferingActive", value, inverted: true, parameters),
                FtpFiles => value.All(b => b == 0),
                _ => false,
            };
        }
        return all && at == c.Length;
    }

    /// <summary>
    /// Decodes the content of the record with the general settings of the communication processors for ET 200SP: number, length and value of
    /// each; false when one that is not known differs from the value it always has.
    /// </summary>
    public static bool DecodeGeneral(byte[] c, List<HardwareParameter> parameters)
    {
        const int Mtu = 0x0D03;
        var found = new List<HardwareParameter>();
        int at = 2; // padding
        while (at + 4 <= c.Length)
        {
            int number = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at)), length = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at + 2));
            at += 4;
            if (at + length > c.Length) return false;
            var value = c.AsSpan(at, length);
            at += length;
            bool on = value.SequenceEqual(On), off = value.IndexOfAnyExcept((byte)0) < 0;
            string? id = number switch { 0x0202 => "S7CommunicationToCpuActive", 0x0302 => "ActivateSnmp", 0x0402 => "OnlineFunctionsActive", 0x0502 => TelecontrolId, _ => null };
            if (id is not null && (on || off)) found.Add(ParameterTexts.Create(Group, id, on ? "True" : "False"));
            else if (number == Mtu && length == 2) found.Add(ParameterTexts.Create(Group, "MtuSize", BinaryPrimitives.ReadUInt16BigEndian(value).ToString(CultureInfo.InvariantCulture)));
            else if (!(number switch
            {
                0x0101 or 0x0C02 => on,
                0x0602 or 0x0702 or 0x0703 or 0x0A02 => off,
                0x0B02 => true, // firmware version of the CPU
                _ => false,
            })) return false;
        }
        if (at != c.Length) return false;
        parameters.AddRange(found);
        return true;
    }

    static ReadOnlySpan<byte> On => [0, 1, 0, 0];

    /// <summary>The tags a communication processor for ET 200SP writes to or is triggered by: number of the name; the reference to the tag has the next one.</summary>
    static readonly Dictionary<int, string> Tags = new()
    {
        [0x03] = "WatchdogMonitoringTag", [0x05] = "TimeTriggerTag", [0x07] = "CpTimeTag", [0x09] = "DiagnosticsTriggerTag", [0x0B] = "FrameMemoryOverflowWarningTag",
        [0x0D] = "FrameMemoryOccupationTag", [0x0F] = "CurrentIpAddressTag", [0x27] = "SinemaRemoteConnectTag",
    };

    /// <summary>What is switched on when the tag with this number is set.</summary>
    static readonly (int Tag, string Id)[] Uses = [(0x03, "WatchdogMonitoringActive"), (0x05, "CpTimeToCpuActive"), (0x09, "AdvancedCpDiagnosticsActive")];

    /// <summary>
    /// Decodes the content of the record with the communication between a communication processor for ET 200SP and the CPU: number and kind,
    /// length and value of each setting; false when one is not known.
    /// </summary>
    public static bool DecodeCpuCommunication(int version, byte[] c, List<HardwareParameter> parameters)
    {
        const int Dnp3 = 1, Iec104 = 2, St7 = 3;
        const int Jobs = 0x0101, Memory = 0x0202, TimeSource = 0x2903, FormerWatchdogTag = 0x0301, TagKind = 2, NewestVersion = 3;
        var tags = new SortedDictionary<int, string>();
        var numbers = new List<HardwareParameter>();
        int? source = null;
        int at = 2; // padding
        while (at + 4 <= c.Length)
        {
            int number = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at)), length = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at + 2)), tag = number >> 8;
            at += 4;
            if (at + length > c.Length) return false;
            var value = c.AsSpan(at, length);
            at += length;
            if (number == Jobs && length == 10 && value[6..].IndexOfAnyExcept((byte)0) < 0)
            {
                Add("CpuCycleIdleTime", BinaryPrimitives.ReadUInt16BigEndian(value));
                Add("CpuWriteJobs", BinaryPrimitives.ReadUInt16BigEndian(value[2..]));
                Add("CpuReadJobs", BinaryPrimitives.ReadUInt16BigEndian(value[4..]));
            }
            else if (number == Memory && length == 16 && value[6] is >= Dnp3 and <= St7 && value[7] <= 1
                && (value[6] == St7 || BinaryPrimitives.ReadUInt32BigEndian(value[8..]) == 0)
                && value[12] == 0 && value[13] == 0)
            {
                Add("FrameMemorySize", BinaryPrimitives.ReadInt32BigEndian(value));
                numbers.Add(ParameterTexts.Create(TelecontrolGroup, ProtocolId, value[6].ToString(CultureInfo.InvariantCulture)));
                if (value[6] == St7)
                {
                    numbers.Add(ParameterTexts.Create(TelecontrolGroup, SubscriberId, BinaryPrimitives.ReadUInt16BigEndian(value[8..]).ToString(CultureInfo.InvariantCulture)));
                    numbers.Add(ParameterTexts.Create(TelecontrolGroup, CpuSubscriberId, BinaryPrimitives.ReadUInt16BigEndian(value[10..]).ToString(CultureInfo.InvariantCulture)));
                }
                else
                {
                    numbers.Add(ParameterTexts.Create(TelecontrolGroup, "ListenerPort", BinaryPrimitives.ReadUInt16BigEndian(value[4..]).ToString(CultureInfo.InvariantCulture)));
                    numbers.Add(ParameterTexts.Create(TelecontrolGroup, "SecureListenerPort", BinaryPrimitives.ReadUInt16BigEndian(value[14..]).ToString(CultureInfo.InvariantCulture)));
                }
                numbers.Add(ParameterTexts.Create("Time of day", UtcId, value[7] == 1 ? "True" : "False"));
            }
            else if (number == TimeSource && length == 8 && value[..3].IndexOfAnyExcept((byte)0) < 0 && value[3] <= 2 && value[4..].IndexOfAnyExcept((byte)0) < 0) source = value[3];
            else if (((number & 0xFF) == TagKind || number == FormerWatchdogTag && version == 1) && Tags.ContainsKey(tag) && Name(value) is { } name) tags[tag] = name;
            else if (!((number & 0xFF) == TagKind && tags.ContainsKey(tag - 1))) return false;
        }
        if (at != c.Length || source is null) return false;
        parameters.AddRange(numbers);
        foreach (var (tag, id) in Uses) parameters.Add(ParameterTexts.Create(CpuGroup, id, tags.ContainsKey(tag) ? "True" : "False"));
        foreach (var (tag, name) in tags) parameters.Add(new(CpuGroup, ParameterTexts.Name(Tags[tag]), name, "", Tags[tag], name));
        // Only the newest version of the record tells the local station from no source. Without the numbers it belongs to a type that has its NTP servers as a setting instead.
        if (numbers.Count > 0) parameters.Add(ParameterTexts.Create("Time of day", "TimeOfDaySyncDaySource", source == 1 && version < NewestVersion ? "0" : $"{source}"));
        if (numbers.Count > 0 && source == 1 && version >= NewestVersion) parameters.Add(ParameterTexts.Create("Time of day", "ReceiveTimeFromLocalStationActivate", "True"));
        return true;

        void Add(string id, int value) => numbers.Add(ParameterTexts.Create(CpuGroup, id, value.ToString(CultureInfo.InvariantCulture)));

        static string? Name(ReadOnlySpan<byte> value)
        {
            int end = value.IndexOf((byte)0);
            return end > 0 && value[end..].IndexOfAnyExcept((byte)0) < 0 ? Encoding.UTF8.GetString(value[..end]) : null;
        }
    }

    /// <summary>
    /// Decodes the content of the record with the settings of IEC 60870-5-104: number, length and value of each part; false when a place whose
    /// meaning is not known differs from the value it always has.
    /// </summary>
    public static bool DecodeIec104(byte[] c, List<HardwareParameter> parameters)
    {
        const int EventTypes = 8, FirstNumber = 4, FirstHoldTime = 68, NumberOfPartners = 38;
        if (!ProtocolParts(c, 44, 100, out var general, out var partners, out var events)) return false;
        if (!general[..2].SequenceEqual((ReadOnlySpan<byte>)[1, 0]) || !general[4..10].SequenceEqual((ReadOnlySpan<byte>)[2, 1, 0, 0, 0, 0]) || general[10] > 1 || general[30..NumberOfPartners].ContainsAnyExcept((byte)0)
            || Word(general, NumberOfPartners) != partners.Length || general[(NumberOfPartners + 2)..].ContainsAnyExcept((byte)0)) return false;
        if (events[0] != 1 || events[1] > 1 || events[2..4].ContainsAnyExcept((byte)0) || events[36..FirstHoldTime].ContainsAnyExcept((byte)0) || events[84..].ContainsAnyExcept((byte)0)) return false;

        Add("ASDUAddressValue", Word(general, 2));
        parameters.Add(ParameterTexts.Create(TelecontrolGroup, "StructuredASDUAddressValue", $"{general[2]}.{general[3]}"));
        Add("IecMaximumCommandAge", general[11]);
        parameters.Add(ParameterTexts.Create(TelecontrolGroup, "IecActTerm", general[10] == 1 ? "True" : "False"));
        foreach (var (at, id) in Iec104Numbers) Add(id, Word(general, at));
        parameters.Add(ParameterTexts.Create(TelecontrolGroup, "IecSequentialTransfer", events[1] == 1 ? "True" : "False"));
        for (int i = 0; i < EventTypes; i++)
        {
            string types = $"type IDs {2 * i + 1} and {30 + i}"; // without and with a time stamp
            uint number = BinaryPrimitives.ReadUInt32BigEndian(events[(FirstNumber + 4 * i)..]);
            parameters.Add(new(TelecontrolGroup, $"Events before a transfer, {types}", $"{number}", "", $"IecEvents{i + 1}", $"{number}"));
            int hold = Word(events, FirstHoldTime + 2 * i);
            parameters.Add(new(TelecontrolGroup, $"Hold time after an event, {types}", $"{hold}", "s", $"IecHoldTime{i + 1}", $"{hold}"));
        }
        AddPartners(partners, parameters);
        return true;

        void Add(string id, int value) => parameters.Add(ParameterTexts.Create(TelecontrolGroup, id, value.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Decodes the content of the record with the settings of DNP3; false when a place whose meaning is not known differs from the value it always has.</summary>
    public static bool DecodeDnp3(byte[] c, List<HardwareParameter> parameters)
    {
        const int Classes = 3, FirstBuffer = 6, FirstDelay = 18, NumberOfPartners = 34;
        if (!ProtocolParts(c, 40, 32, out var general, out var partners, out var events)) return false;
        if (!general[..2].SequenceEqual((ReadOnlySpan<byte>)[1, 0]) || general[4] != 2 || general[5] > 2 || general[6..10].ContainsAnyExcept((byte)0) || general[10] > 1 || general[11] != 0
            || general[15] > 2 || general[18] != 1 || general[28..NumberOfPartners].ContainsAnyExcept((byte)0) || Word(general, NumberOfPartners) != partners.Length
            || general[(NumberOfPartners + 2)..].ContainsAnyExcept((byte)0)) return false;
        if (!events[..2].SequenceEqual((ReadOnlySpan<byte>)[1, 0]) || events[2] > Classes || events[3..FirstBuffer].ContainsAnyExcept((byte)0) || events[24..].ContainsAnyExcept((byte)0)) return false;

        Add("Dnp3Address", Word(general, 2));
        parameters.Add(ParameterTexts.Create(TelecontrolGroup, "Dnp3CheckPartnerAddress", general[10] == 1 ? "True" : "False"));
        Add("Dnp3ReactionToStop", general[5]);
        Add("IecSelectOperateTime", Word(general, 12));
        Add("Dnp3ConnectionMonitoringTime", Word(general, 26));
        Add("Dnp3LinkRetries", general[14]);
        Add("Dnp3LinkConfirmation", general[15]);
        Add("Dnp3LinkConfirmationTime", Word(general, 16));
        Add("IecPollingInterval", Word(general, 22));
        Add("IecEventsPerCall", Word(general, 24));
        Add("Dnp3ImageEventClass", events[2]);
        for (int i = 0; i < Classes; i++)
        {
            uint buffer = BinaryPrimitives.ReadUInt32BigEndian(events[(FirstBuffer + 4 * i)..]);
            parameters.Add(new(TelecontrolGroup, $"Buffer for events of class {i + 1}", $"{buffer}", "", $"Dnp3Buffer{i + 1}", $"{buffer}"));
            int delay = Word(events, FirstDelay + 2 * i);
            parameters.Add(new(TelecontrolGroup, $"Delay of events of class {i + 1}", $"{delay}", "s", $"Dnp3Delay{i + 1}", $"{delay}"));
        }
        Add("Dnp3UnsolicitedRetries", general[19]);
        Add("Dnp3UnsolicitedConfirmationTime", Word(general, 20));
        AddPartners(partners, parameters);
        return true;

        void Add(string id, int value) => parameters.Add(ParameterTexts.Create(TelecontrolGroup, id, value.ToString(CultureInfo.InvariantCulture)));
    }

    static int Word(ReadOnlySpan<byte> part, int at) => BinaryPrimitives.ReadUInt16BigEndian(part[at..]);

    /// <summary>
    /// Decodes the content of the record with the telecontrol connections: their number and two parts for each, the partner and the path to it;
    /// false when a place whose meaning is not known differs from the value it always has.
    /// </summary>
    public static bool DecodeConnections(byte[] c, List<HardwareParameter> parameters)
    {
        const int Partner = 0x0101, Path = 0x0203, PartnerLength = 26, Header = 4, AddressLength = 42;
        if (c.Length < Header || c[0] != 0 || c[1] != 0) return false;
        var found = new List<HardwareParameter>();
        int at = Header;
        for (int i = 1; i <= Word(c, 2); i++)
        {
            if (Part(Partner) is not { Length: PartnerLength } partner || Part(Path) is not { Length: > AddressLength + 2 } path) return false;
            if (Word(partner, 0) != i || !partner.AsSpan(2, 2).SequenceEqual((ReadOnlySpan<byte>)[0, 0]) || !partner.AsSpan(6).SequenceEqual(FixedPartner)) return false;
            if (!path.AsSpan(0, 3).SequenceEqual((ReadOnlySpan<byte>)[0x80, 0, 0]) || path[3] > 1 || !path.AsSpan(4, 4).SequenceEqual((ReadOnlySpan<byte>)[1, 0, 0, 1])
                || path.AsSpan(16, AddressLength - 16).ContainsAnyExcept((byte)0)) return false;
            int length = Word(path, AddressLength), end = AddressLength + 2 + length;
            if (length == 0 || end >= path.Length || path.AsSpan(end).ContainsAnyExcept((byte)0)) return false;

            string group = $"Telecontrol connection {i}";
            Add("ConnectionPartner", Word(partner, 4));
            string address = Encoding.ASCII.GetString(path, AddressLength + 2, length);
            found.Add(new(group, ParameterTexts.Name("ConnectionAddress"), address, "", "ConnectionAddress", address));
            Add("ConnectionPort", Word(path, 8));
            found.Add(ParameterTexts.Create(group, "ConnectionTcpMonitoring", path[3] == 1 ? "True" : "False"));
            if (path[3] == 1)
            {
                Add("ConnectionTcpMonitoringTime", Word(path, 10));
                Add("ConnectionKeepAliveTimeout", Word(path, 12));
            }
            Add("ConnectionPartnerMonitoringTime", Word(path, 14));

            void Add(string id, int value) => found.Add(ParameterTexts.Create(group, id, value.ToString(CultureInfo.InvariantCulture)));
        }
        if (at != c.Length) return false;
        parameters.AddRange(found);
        return true;

        byte[]? Part(int number)
        {
            if (at + Header > c.Length || Word(c, at) != number || at + Header + Word(c, at + 2) > c.Length) return null;
            byte[] part = c[(at + Header)..(at + Header + Word(c, at + 2))];
            at += Header + part.Length;
            return part;
        }
    }

    /// <summary>What follows the station address of a partner that is a master station and is reached without security options.</summary>
    static ReadOnlySpan<byte> FixedPartner => [5, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 5, 0, 0];

    static void AddPartners(int[] partners, List<HardwareParameter> parameters)
    {
        if (partners.Length > 0) parameters.Add(new(TelecontrolGroup, ParameterTexts.Name("TelecontrolPartners"), string.Join(", ", partners), "", "TelecontrolPartners", string.Join(",", partners)));
    }

    /// <summary>
    /// Splits the record of a telecontrol protocol after its padding: the transmission, the station addresses of the partners and the events,
    /// each with number and length. False when the record is built differently.
    /// </summary>
    static bool ProtocolParts(byte[] c, int transmissionLength, int eventsLength, out ReadOnlySpan<byte> transmission, out int[] partners, out ReadOnlySpan<byte> events)
    {
        const int Transmission = 0x0101, Partners = 0x0202, Events = 0x0503, Header = 4, Count = 10, First = 12;
        transmission = events = default;
        partners = [];
        int second = 2 + Header + transmissionLength;
        if (c.Length < second + Header + First || c[0] != 0 || c[1] != 0) return false;
        int partnersLength = Word(c, second + 2), third = second + Header + partnersLength;
        if (partnersLength < First || c.Length != third + Header + eventsLength) return false;
        if (!Is(2, Transmission, transmissionLength) || !Is(second, Partners, partnersLength) || !Is(third, Events, eventsLength)) return false;
        byte[] list = c[(second + Header)..third];
        if (list[0] != 1 || list.AsSpan(1, Count - 1).ContainsAnyExcept((byte)0) || partnersLength != First + 2 * Word(list, Count)) return false;
        partners = [.. Enumerable.Range(0, Word(list, Count)).Select(i => Word(list, First + 2 * i))];
        transmission = c.AsSpan(2 + Header, transmissionLength);
        events = c.AsSpan(third + Header, eventsLength);
        return true;

        bool Is(int at, int number, int length) => Word(c, at) == number && Word(c, at + 2) == length;
    }

    /// <summary>Where the numbers of the transmission are in their part of the record for IEC 60870-5-104.</summary>
    static readonly (int At, string Id)[] Iec104Numbers =
    [
        (12, "IecSelectOperateTime"), (14, "IecT0"), (16, "IecT1"), (18, "IecT2"), (20, "IecT3"), (24, "IecK"), (22, "IecW"), (26, "IecPollingInterval"), (28, "IecEventsPerCall"),
    ];

    const string CpuGroup = "Communication with the CPU";

    /// <summary>
    /// The time zone of a communication processor: the difference to UTC in minutes and, as a second block, daylight saving time with its
    /// start and its end. The last block has the mark 0x02. The region is not stored.
    /// </summary>
    public static bool DecodeTime(byte[] c, List<HardwareParameter> parameters)
    {
        const string group = "Time of day";
        const string saving = "TimeOfDayDaylightSavingTime", standard = "TimeOfDayStandardTime";
        if (c.Length is not (10 or 26) || c[0] != 0 || c[1] != 0) return false; // padding
        bool daylight = c.Length == 26;
        if (BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(2)) != (daylight ? 0x01010004u : 0x01030004u) || c[8] != (daylight ? 1 : 0) || c[9] != 0) return false;
        if (daylight && (BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(10)) != 0x0203000C || c[20] != 0 || c[25] != 0
            || c[16] is 0 or > 12 || c[21] is 0 or > 12 || c[17] is 0 or > 5 || c[22] is 0 or > 5 || c[18] is 0 or > 7 || c[23] is 0 or > 7 || c[19] > 23 || c[24] > 23)) return false;
        string utc = GeneralParameters.Utc(BinaryPrimitives.ReadInt16BigEndian(c.AsSpan(6)));
        parameters.Add(new(group, ParameterTexts.Name("TimeOfDayLocalTimeZone"), utc, "", "TimeOfDayLocalTimeZone", utc));
        parameters.Add(ParameterTexts.Create(group, "TimeOfDayActivateDaylightSavingTime", daylight ? "True" : "False"));
        if (!daylight) return true;
        Add(saving + "Offset", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(14)));
        foreach (var (start, at) in new[] { (saving, 16), (standard, 21) })
        {
            Add(start + "StartWeek", c[at + 1]);
            Add(start + "StartWeekday", c[at + 2] % 7 + 1); // from Monday to Sunday, elsewhere the week begins with Sunday
            Add(start + "StartMonth", c[at]);
            Add(start + "StartHour", c[at + 3]);
        }
        return true;

        void Add(string id, int value) => parameters.Add(ParameterTexts.Create(group, id, value.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>The parameter with the number of the tag that requests the diagnostics; its name is in the program.</summary>
    public const string TriggerTagNumber = "DiagnosticsTriggerTagNumber";

    /// <summary>
    /// Decodes the record a communication processor of the S7-1500 has when it writes its diagnostics to tags: the symbolic address of the tag
    /// that requests them, that is the memory area, the checksum of the symbol, the values of the area and the number of the tag.
    /// </summary>
    public static bool DecodeDiagnostics(byte[] data, List<HardwareParameter> parameters)
    {
        const uint Values = 3736;
        ReadOnlySpan<byte> head = [0x25, 0x60, 0x1C, 0, 0, 0, 0, 0, 0, 0x80, 0x14, 0, 1, 2, 0, 0];
        if (data.Length != 32 || !data.AsSpan(0, head.Length).SequenceEqual(head)) return false;
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        if (U32(24) != Values || TagArea(U32(16)) is not { } area) return false;
        parameters.Add(ParameterTexts.Create(CpuGroup, "AdvancedCpDiagnosticsActive", "True"));
        parameters.Add(new(CpuGroup, ParameterTexts.Name("DiagnosticsTriggerTag"), $"tag number {U32(28)} in the {area.Text}", "", TriggerTagNumber, $"{area.Letter}/{U32(28)}/{U32(20)}"));
        return true;

        static (string Letter, string Text)? TagArea(uint number) => number switch { 81 => ("Q", "outputs"), 82 => ("M", "bit memory"), _ => null };
    }

    /// <summary>The number of the record with the tag that requests the diagnostics.</summary>
    public const int Diagnostics = 0x6025;

    const int Certificates = 0x4000; // a record the module itself always has, but not its interfaces

    /// <summary>A communication processor that can write its diagnostics to tags has no record for them when that is switched off.</summary>
    public static void AddDiagnosticsOff(string orderNumber, string firmware, List<(int Number, byte[] Data)> records, List<HardwareParameter> parameters)
    {
        bool possible = orderNumber.StartsWith("6GK7 543-1AX10", StringComparison.Ordinal) || orderNumber.StartsWith("6GK7 543-1AX00", StringComparison.Ordinal) && firmware.StartsWith("V3.", StringComparison.Ordinal) || orderNumber.StartsWith("6GK7 545-1GX10", StringComparison.Ordinal)
            || orderNumber.StartsWith("6GK7 545-1GX00", StringComparison.Ordinal) && !firmware.StartsWith("V1.0", StringComparison.Ordinal);
        if (possible && records.Any(r => r.Number == Certificates) && records.All(r => r.Number != Diagnostics))
            parameters.Add(ParameterTexts.Create(CpuGroup, "AdvancedCpDiagnosticsActive", "False"));
    }

    /// <summary>Whether the name of a tag that requests the diagnostics is still to be read from the program.</summary>
    public static bool NeedsTagNames(HardwareConfiguration c) => c.Modules.SelectMany(m => m.WithSubmodules()).SelectMany(m => m.Parameters).Any(p => p.Id == TriggerTagNumber);

    /// <summary>The configuration with the names of the tags that request the diagnostics.</summary>
    /// <param name="name">The name of the tag with this area (Q or M), number and checksum; null when the program has none.</param>
    public static HardwareConfiguration WithTagNames(HardwareConfiguration c, Func<string, uint, uint, string?> name)
    {
        return c with { Modules = [.. c.Modules.Select(Named)] };

        HardwareModule Named(HardwareModule m) => m with
        {
            Parameters = [.. m.Parameters.Select(p => p.Id == TriggerTagNumber && p.RawValue.Split('/') is [var area, var number, var checksum]
                && name(area, uint.Parse(number, CultureInfo.InvariantCulture), uint.Parse(checksum, CultureInfo.InvariantCulture)) is { Length: > 0 } text
                ? new(p.Group, ParameterTexts.Name("DiagnosticsTriggerTag"), text, "", "DiagnosticsTriggerTag", text) : p)],
            Submodules = [.. m.Submodules.Select(Named)],
        };
    }

    /// <summary>
    /// Removes what a module has no setting for: the older types of the CP 1543-1 have their FTP server switched by the security functions
    /// and before V3.0 no FETCH/WRITE, but the same places in their record; other types have no switch for the security functions or for telecontrol,
    /// and only telecontrol has a choice between local time and UTC.
    /// </summary>
    public static void RemoveFixed(string orderNumber, string firmware, List<HardwareParameter> parameters)
    {
        if (orderNumber.StartsWith("6GK7 543-1AX00", StringComparison.Ordinal))
            parameters.RemoveAll(p => p.Id == FtpServerId || p.Id == FetchWriteId && p.RawValue == "False" && !firmware.StartsWith("V3.", StringComparison.Ordinal));
        if (!orderNumber.StartsWith("6GK7 542-6VX00", StringComparison.Ordinal)) parameters.RemoveAll(p => p.Id == TelecontrolId && p.RawValue == "False");
        if (!parameters.Exists(p => p.Id == TelecontrolId && p.RawValue == "True")) parameters.RemoveAll(p => p.Id == UtcId && p.RawValue == "False" || p.Id is ProtocolId or SubscriberId or CpuSubscriberId);
        if (!orderNumber.StartsWith("6GK7 543-1", StringComparison.Ordinal)) parameters.RemoveAll(p => p.Id == SecurityId && p.RawValue == "False");
    }

    /// <summary>The FTP server and, next to it, whether the security functions of the module are active; that stays when the server is off.</summary>
    static bool Ftp(byte[] value, List<HardwareParameter> parameters)
    {
        const int Server = 1, Security = 2;
        if (value.Length == 0 || value[0] > (Server | Security) || value.AsSpan(1).ContainsAnyExcept((byte)0)) return false;
        parameters.Add(ParameterTexts.Create(Group, FtpServerId, (value[0] & Server) != 0 ? "True" : "False"));
        parameters.Add(ParameterTexts.Create("Security", SecurityId, (value[0] & Security) != 0 ? "True" : "False"));
        return true;
    }

    static bool Switch(string id, byte[] value, bool inverted, List<HardwareParameter> parameters)
    {
        if (value.Length == 0 || value[0] > 1 || value.AsSpan(1).ContainsAnyExcept((byte)0)) return false;
        parameters.Add(ParameterTexts.Create(Group, id, value[0] != 0 != inverted ? "True" : "False"));
        return true;
    }

    /// <summary>The access points for FETCH/WRITE: switched on, number of TSAPs, the TSAPs, number of TCP ports, the ports. Each has a flag for the addressing of S7.</summary>
    static bool Table(byte[] v, List<HardwareParameter> parameters)
    {
        const int Point = 36, Name = 32, Port = 4;
        if (v.Length < 8 || v[0] > 1 || v[1] != 0) return false;
        int points = BinaryPrimitives.ReadUInt16BigEndian(v.AsSpan(2)), at = 4;
        if (v.Length < 4 + points * Point + 4) return false;
        var found = new List<HardwareParameter> { ParameterTexts.Create(Fetch, FetchWriteId, v[0] != 0 ? "True" : "False") };
        for (int i = 0; i < points; i++, at += Point)
        {
            int length = v[at + 1];
            if (v[at] > 1 || length > Name || v[at + 2] != 0 || v[at + 3] != 0 || v.AsSpan(at + 4 + length, Name - length).ContainsAnyExcept((byte)0)) return false;
            byte[] tsap = v[(at + 4)..(at + 4 + length)];
            string id = $"TransportServiceAccessPointTable[{i}].", hex = string.Join(".", tsap.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            string text = tsap.All(b => b is >= 0x20 and < 0x7F) ? Encoding.ASCII.GetString(tsap) : hex;
            found.Add(new(Fetch, $"TSAP {i + 1}", text, "", id + "TransportServiceAccessPoint", text));
            found.Add(new(Fetch, $"TSAP {i + 1}, hexadecimal", hex, "", id + "TransportServiceAccessPointAsHex", hex));
            Addressing($"TSAP {i + 1}", id, v[at]);
        }
        int ports = BinaryPrimitives.ReadInt32BigEndian(v.AsSpan(at));
        at += 4;
        if (ports < 0 || v.Length - at != (long)ports * Port) return false;
        for (int i = 0; i < ports; i++, at += Port)
        {
            if (v[at] > 1 || v[at + 1] != 0) return false;
            string id = $"TcpPortTable[{i}].", port = BinaryPrimitives.ReadUInt16BigEndian(v.AsSpan(at + 2)).ToString(CultureInfo.InvariantCulture);
            found.Add(new(Fetch, $"TCP port {i + 1}", port, "", id + "TcpPort", port));
            Addressing($"TCP port {i + 1}", id, v[at]);
        }
        parameters.AddRange(found);
        return true;

        void Addressing(string name, string id, byte s7) =>
            found.Add(new(Fetch, name + ", addressing as in S7", s7 != 0 ? "Enabled" : "Disabled", "", id + "S7AddressingActive", s7 != 0 ? "True" : "False"));
    }
}
