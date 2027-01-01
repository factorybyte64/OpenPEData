using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Network settings, bus parameters and the PROFINET blocks (type, length, version 1.0, content; all numbers big-endian)
/// the CPU uses to start up its devices.
/// </summary>
internal static class NetworkRecords
{
    /// <summary>Parameter record numbers of interfaces and ports.</summary>
    public const int PortDataCheck = 0x802B, PortDataAdjust = 0x802F, PortFiberOptic = 0x8062, ProfibusStation = 0x2100, SlaveIdent = 0x2105, BusParameterSet = 0x2102, MasterParameterSet = 0x2103;

    const ushort IpSuite = 0x3000, DeviceName = 0xA201, CheckPeers = 0x020A;

    /// <summary>The blocks of a record: type and content after the version.</summary>
    public static IEnumerable<(ushort Type, byte[] Content)> Blocks(byte[] data)
    {
        for (int p = 0; p + 6 <= data.Length;)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p + 2));
            if (length < 2 || p + 4 + length > data.Length) yield break;
            yield return (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p)), data[(p + 6)..(p + 4 + length)]);
            p += 4 + length;
        }
    }

    // ---- addresses -------------------------------------------------------------------------------

    public static string Address(ReadOnlySpan<byte> b) => b.Length == 4 && (b[0] | b[1] | b[2] | b[3]) != 0
        ? $"{b[0]}.{b[1]}.{b[2]}.{b[3]}" : b.Length == 16 ? new System.Net.IPAddress(b).ToString() : b.Length == 1 ? Text(b[0]) : "";

    /// <summary>Subnet id as TIA Portal writes it: project part and number of the subnet, e.g. 6A58-1. The word between them is not part of it.</summary>
    public static string SubnetId(byte[] b) => b.Length >= 6 && b.Any(x => x != 0)
        ? $"{BinaryPrimitives.ReadUInt16BigEndian(b):X}-{BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(4)):X}" : "";

    /// <summary>A TSAP: as text when it consists of printable characters, else as hexadecimal bytes (10.02).</summary>
    public static string Tsap(byte[] b) => b.Length > 2 && b.All(x => x is >= 0x20 and < 0x7F) ? Encoding.ASCII.GetString(b)
        : string.Join('.', b.Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>The record is a block without content: its header and at most two bytes that are zero. This alone does not tell what it means.</summary>
    public static bool IsEmpty(byte[] data) => data.Length is 6 or 8 && Blocks(data).ToList() is [var (_, content)] && content.Length == data.Length - 6 && content.All(b => b == 0);

    /// <summary>
    /// An encrypted record of a communication processor with security functions: type and length of the record, both with the low byte first,
    /// then blocks of 16 bytes. With the same settings each compilation gives other bytes.
    /// </summary>
    public static bool IsEncrypted(int number, byte[] data) => number is >= 0x4000 and < 0x4100 && data.Length >= 20 && data.Length % 16 == 4
        && BinaryPrimitives.ReadUInt16LittleEndian(data) < 0x100 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) == data.Length;

    /// <summary>The record is the IP address or the device name of an interface.</summary>
    public static bool IsAddress(byte[] data) => Blocks(data).FirstOrDefault().Type is IpSuite or DeviceName;

    /// <summary>IP address and device name of a network parameter object.</summary>
    public static HardwareNetworkSettings Network(PObject? o) => Network(o?.SparseBytes(HardwareIds.NetworkSettings).Select(r => r.Data) ?? []);

    public static HardwareNetworkSettings Network(IEnumerable<byte[]> records)
    {
        var result = new HardwareNetworkSettings { Kind = "PROFINET" };
        foreach (byte[] data in records)
            foreach (var (type, c) in Blocks(data))
                if (type == IpSuite && c.Length >= 14)
                {
                    string ip = Address(c.AsSpan(2, 4)), router = Address(c.AsSpan(10, 4));
                    result = result with { IpAddress = ip, SubnetMask = Address(c.AsSpan(6, 4)), Router = router == ip ? "" : router };
                }
                else if (type == DeviceName && c.Length >= 6)
                {
                    int n = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(2));
                    if (6 + n <= c.Length) result = result with { DeviceName = Encoding.UTF8.GetString(c, 6, n) };
                }
        return result;
    }

    // the second character after an x and what it stands for, in the same order
    const string NameCodes = "xabqp1cefgijklmnors4vwyz2u5679t8", NameCharacters = "x _-p!\"#$%&'()*+,/:<=>?@[\\]`{};|";

    /// <summary>
    /// The PROFINET device name as shown in the project, in lower case. A name with characters that PROFINET does not allow is stored with two characters
    /// that begin with x in the place of each of them, xx for the x itself and a checksum at its end. Null when the stored name has a code that is not known.
    /// </summary>
    public static string? EnteredDeviceName(string stored)
    {
        if (stored.Length == 0) return null;
        string name = stored;
        if (stored.Split('.').Any(l => l.StartsWith("xn--", StringComparison.Ordinal)))
            try { name = new IdnMapping { AllowUnassigned = true }.GetUnicode(stored); }
            catch (ArgumentException) { return stored; } // entered like this
        if (name.Any(c => c >= 0x80 && !char.IsLetterOrDigit(c))) return stored;
        if (HasChecksum(name)) return Unmask(name[..^4]);
        if (name == stored) return stored;
        // international names are stored with ss for the German sharp s; the checksum is the one of the name before this
        var places = Enumerable.Range(0, Math.Max(0, name.Length - 5)).Where(i => name[i] == 's' && name[i + 1] == 's').Take(8).ToList();
        for (int set = 1; set < 1 << places.Count; set++)
        {
            var text = new StringBuilder(name);
            for (int i = places.Count - 1; i >= 0; i--)
                if ((set >> i & 1) != 0) text.Remove(places[i], 2).Insert(places[i], 'ß');
            if (HasChecksum(text.ToString())) return Unmask(text.ToString()[..^4]);
        }
        // without a masked character there is no checksum
        return name.Contains('x') && name.Length > 4 && name[^4..].All(char.IsAsciiHexDigit) ? null : name;
    }

    static bool HasChecksum(string name) => name.Length > 4 && ushort.TryParse(name.AsSpan(name.Length - 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort sum)
        && Checksum(name[..^4]) == sum;

    static string? Unmask(string text)
    {
        var result = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != 'x') { result.Append(text[i]); continue; }
            if (++i >= text.Length) return null;
            int code = NameCodes.IndexOf(text[i], StringComparison.Ordinal);
            if (code >= 0) result.Append(NameCharacters[code]);
            else if (text[i] == 'h' && i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
            {
                result.Append((char)value);
                i += 2;
            }
            else if (text[i] is not ('d' or '3')) return null; // xd stands in front of a digit at the start of a part, x3 for an empty part
        }
        return result.ToString();
    }

    // CRC-16 with the reflected polynomial 0xA001 and start value 0
    static ushort Checksum(string text)
    {
        int crc = 0;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xA001 : crc >> 1;
        }
        return (ushort)crc;
    }

    /// <summary>The PROFIBUS address of an interface, null when its record is missing.</summary>
    public static int? ProfibusAddress(byte[]? record) => record is { Length: >= 10 } && BinaryPrimitives.ReadUInt16BigEndian(record) == ProfibusStation ? record[9] : null;

    /// <summary>The partner ports of a port (block CheckPeers).</summary>
    public static IEnumerable<(string Port, string Station)> PortPartners(byte[] record)
    {
        // PDPortDataCheck: 2 bytes padding, slot, subslot, then the checks
        foreach (var (_, content) in Blocks(record))
            foreach (var (type, c) in Blocks(content.Length > 6 ? content[6..] : []))
            {
                if (type != CheckPeers || c.Length < 1) continue;
                int p = 1;
                for (int i = 0; i < c[0] && p < c.Length; i++)
                {
                    string port = Take(c, ref p), station = Take(c, ref p);
                    if (station.Length > 0) yield return (port, station);
                }
            }

        static string Take(byte[] b, ref int p)
        {
            if (p >= b.Length) return "";
            int n = Math.Min(b[p], b.Length - p - 1);
            string s = Encoding.ASCII.GetString(b, p + 1, n);
            p += 1 + n;
            return s;
        }
    }

    // ---- PROFIBUS --------------------------------------------------------------------------------

    static readonly int[] BaudRates = [9_600, 19_200, 93_750, 187_500, 500_000, 0, 1_500_000, 3_000_000, 6_000_000, 12_000_000, 31_250, 45_450];

    /// <summary>The transmission speed of a code in the bus parameters, 0 when it is unknown.</summary>
    public static int BaudRate(int code) => code < BaudRates.Length ? BaudRates[code] : 0;

    /// <summary>
    /// The initial slot time of the standard profiles when the subnet has optical link modules for 1300 nm; null for another transmission speed.
    /// </summary>
    public static string? InitialSlotTimeWithLongFibers(string? speed) => speed switch
    {
        "Baud9600" or "Baud19200" or "Baud93750" => "100",
        "Baud45450" => "640",
        "Baud187500" => "130",
        "Baud500000" => "230",
        "Baud1500000" => "530",
        "Baud3000000" => "1000",
        "Baud6000000" => "2000",
        "Baud12000000" => "3800",
        _ => null,
    };

    static int InitialSlotTime(int baud) => baud switch
    {
        9_600 or 19_200 or 93_750 or 187_500 => 100,
        45_450 => 640,
        500_000 => 200,
        1_500_000 => 300,
        3_000_000 => 400,
        6_000_000 => 600,
        12_000_000 => 1000,
        _ => 0
    };

    /// <summary>The bus parameter set of a DP interface.</summary>
    public static List<HardwareParameter> BusParameters(PObject o)
    {
        var result = new List<HardwareParameter>();
        var c = o.Records().Where(r => r.Number == BusParameterSet).SelectMany(r => Blocks(r.Data)).FirstOrDefault().Content;
        if (c is not { Length: >= 18 }) return result;
        void Add(string name, long value, string unit, string id) => result.Add(new HardwareParameter("Bus parameters", name, Text(value), unit, id, Text(value)));
        int baud = BaudRate(c[16]);
        result.Add(new HardwareParameter("Network settings", "Transmission speed", baud == 0 ? $"code {c[16]}" : baud < 1_000_000 ? Text(baud / 1e3) + " kbps" : Text(baud / 1e6) + " Mbps",
            "", "TransmissionSpeed", baud == 0 ? Text(c[16]) : "Baud" + Text(baud)));
        Add("Highest PROFIBUS address", c[15], "", "HighestAddress");
        Add("Ttr", BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(2)), "t_Bit", "PbTtr");
        Add("Tslot", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6)), "t_Bit", "PbTslot");
        Add("Min. Tsdr", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(8)), "t_Bit", "PbMinTsdr");
        Add("Max. Tsdr", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(10)), "t_Bit", "PbMaxTsdr");
        Add("Tqui", c[12], "t_Bit", "PbTqui");
        Add("Tset", c[13], "t_Bit", "PbTset");
        Add("Gap factor", c[14], "", "PbGapFactor");
        Add("Retry limit", c[17], "", "PbRetryLimit");
        var m = o.Records().Where(r => r.Number is BusParameterSet or MasterParameterSet).SelectMany(r => Blocks(r.Data)).FirstOrDefault(b => b.Type == 0x2103).Content;
        if (m is not { Length: >= 74 }) return result;
        string profile = m[2] switch { 0 => "Dp", 1 => "Standard", 2 => "Universal", 3 => "UserDefined", _ => "" };
        result.Add(profile.Length > 0 ? ParameterTexts.Create("Network settings", "BusProfile", profile) : new("Network settings", "Profile", $"code {m[2]}"));
        Add("Trdy", BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(68)), "t_Bit", "PbTrdy");
        Add("Tid1", BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(70)), "t_Bit", "PbTid1");
        Add("Tid2", BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(72)), "t_Bit", "PbTid2");
        Add("Watchdog", BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(46)), "t_Bit", "PbWatchdog");
        // only an own profile can have another initial value than this; an optical ring makes Tslot longer
        if (profile is "Dp" or "Standard" && InitialSlotTime(baud) is > 0 and var slot) Add("Initial Tslot", slot, "t_Bit", "PbTslotInit");
        else if (profile == "Universal") Add("Initial Tslot", BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6)), "t_Bit", "PbTslotInit");
        if (m[4] > 1) return result;
        result.Add(ParameterTexts.Create("Isochronous mode", "IsochronousMode", m[4] == 1 ? "True" : "False"));
        if (m[4] == 1 && m[35] > 0) result.Add(ParameterTexts.Create("Isochronous mode", "PbTotalPassivDeviceForIsochronousMode", Text(m[35] - 1)));
        if (m[4] == 1) result.Add(ParameterTexts.Create("Isochronous mode", "DpCycleTime", (BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(10)) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)));
        return result;
    }

    // ---- devices ---------------------------------------------------------------------------------

    /// <summary>Bus parameters of an IO device or DP slave out of the start-up records.</summary>
    public static (List<HardwareParameter> Parameters, List<HardwareRecord> Records) Device(List<(uint Key, byte[] Data)> records)
    {
        var p = new List<HardwareParameter>();
        var r = new List<HardwareRecord>();
        foreach (var (key, data) in records)
        {
            var state = HardwareRecordState.Raw;
            foreach (var (type, c) in Blocks(data))
                if (type switch { 0x3102 => CyclicData(c, p), 0x2302 => SlaveParameters(c, p), _ => false })
                    state = type == 0x2302 && (c.Length > HeadModuleParameters && IsHeadModuleBlock(c) || IsOwnSlave(c)) ? HardwareRecordState.Decoded : HardwareRecordState.Partly;
                else if (type == 0x2300 && IsSlaveLimits(c, records) || type == 0x2306 && IsClearedOutputs(c, records) || type == 0x2304 && IsSlaveHandling(c, records)
                    || type == SlaveIdent && IsSlaveIdent(c) || type == 0x2301 && c is [0, 0, 1, 0] || type == 0x2307 && c.All(b => b == 0)) state = HardwareRecordState.Decoded;
                else if (type == 0x2303 && SlaveConfiguration(c, p) is not null) state = HardwareRecordState.Decoded;
            if (NetworkBlocks.Decode(data, p) is var details and not HardwareRecordState.Raw) state = details;
            r.Add(new HardwareRecord((int)key - 1, data, state));
        }
        return (p, r);
    }

    /// <summary>Record of a DP master system with the cycles in which a slave has to answer.</summary>
    public const int AnswerLimit = 0x2202;

    /// <summary>The number of cycles in this record; null when it is another one.</summary>
    public static int? AnswerCycles(byte[] data) =>
        Blocks(data).FirstOrDefault() is (AnswerLimit, { Length: 6 } c) && BinaryPrimitives.ReadUInt32BigEndian(c) == 0x0720 && BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(4)) is > 0 and <= 255 and var count ? count : null;

    /// <summary>The settings of an IO system or DP master system.</summary>
    public static (List<HardwareParameter> Parameters, List<HardwareRecord> Records) IoSystem(IEnumerable<(uint Key, byte[] Data)> records, ProfibusTiming? timing = null)
    {
        const int Controller = 0x3040, Empty = 0x2200, CpuKind = 0x2203;
        const int KindOfCpu = 0x3E3681; // in front of one byte for the type of the CPU
        // the vendor and the device ident of the CPU in front of it, and the times that are the same in every CPU
        byte[] times = [0x00, 0x64, 0x02, 0x58, 0x01, 0x2C];
        const byte WithOption = 1; // minor version of the block that has the option
        var p = new List<HardwareParameter>();
        var r = new List<HardwareRecord>();
        foreach (var (key, data) in records)
        {
            byte[] c = Blocks(data).FirstOrDefault().Content ?? [];
            var state = HardwareRecordState.Raw;
            if (key - 1 == Controller && c.Length == 14 && c.AsSpan(6, times.Length).SequenceEqual(times) && c[12] == 0 && c[13] <= 1)
            {
                if (data[5] >= WithOption) p.Add(ParameterTexts.Create("General", "MaintainCommunicationDuringNetworkFaults", c[13] != 0 ? "True" : "False"));
                state = HardwareRecordState.Decoded;
            }
            else if (key - 1 == Empty && c.All(b => b == 0)) state = HardwareRecordState.Decoded;
            else if (key - 1 == AnswerLimit && c.Length == 6 && timing is not null && AnswerCycles(data) is not null) state = HardwareRecordState.Decoded;
            else if (key - 1 == CpuKind && c.Length == 6 && BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(1)) == KindOfCpu) state = HardwareRecordState.Decoded;
            r.Add(new HardwareRecord((int)key - 1, data, state));
        }
        return (p, r);
    }

    /// <summary>Communication relations of the cyclic data: send clock factor, reduction ratio, watchdog factor.</summary>
    static bool CyclicData(byte[] c, List<HardwareParameter> p)
    {
        // 4 bytes count, then per relation: length, version, type, reference, link type 8892, properties (4), data length, frame id,
        // send clock factor, reduction ratio, phase, sequence, frame send offset (4), watchdog factor, data hold factor
        if (c.Length < 36 || BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(12)) != 0x8892) return false;
        int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at));
        double clock = U16(24) * 0.03125, update = clock * U16(26);
        int factor = U16(36);
        p.Add(new("IO cycle", "Send clock", Text(clock), "ms", "", Text(clock * 1e6)));
        p.Add(new("IO cycle", "Update time", Text(update), "ms", "PnUpdateTime", Text(update * 1e6)));
        p.Add(new("IO cycle", "Accepted update cycles without IO data", Text(factor), "", "PnWatchdogFactor", Text(factor)));
        p.Add(new("IO cycle", "Watchdog time", Text(update * factor), "ms", "PnWatchdogTime", Text(update * factor * 1e6)));
        string rtClass = (c[19] & 0x0F) switch { 1 or 2 => "RT", 3 => "IRT", var other => $"code {other}" };
        p.Add(new("IO cycle", "RT class", rtClass, "", "RtClass", rtClass));
        return true;
    }

    /// <summary>The ident numbers of the head modules for PROFIBUS of the ET 200SP (IM 155-6 DP HF) and the ET 200MP (IM 155-5 DP ST).</summary>
    const int Im1556DpIdent = 0x81AB, Im1555DpIdent = 0x81AA, Cm1542Ident = 0x81AC, Cp1542Ident = 0x81AD;

    const int HeadModuleParameters = 12, OptionByte = HeadModuleParameters + 4; // with option handling in the lowest bit, only the ET 200SP

    /// <summary>
    /// What the parameter assignment of a head module holds behind its DPV1 status bytes: a fixed start and one byte for each module,
    /// in the ET 200SP with bit 7 for a module that begins a new potential group.
    /// </summary>
    static bool IsHeadModuleBlock(byte[] c)
    {
        const int NewGroup = 0x80, Module = 0x01;
        int ident = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6));
        byte[] start = ident == Im1556DpIdent ? [0x05, 0x21, 0, 0, (byte)(0x02 | (c.Length > OptionByte ? c[OptionByte] & 1 : 0)), 0xFF, 0x81, 0, 0] : ident == Im1555DpIdent ? [0x05, 0x21, 0, 0, 0, 0xFF, 0x81, 0, 0] : [];
        var rest = c.AsSpan(HeadModuleParameters);
        if (start.Length == 0 || !rest.StartsWith(start)) return false;
        foreach (byte module in rest[start.Length..])
            if ((module & ~(ident == Im1556DpIdent ? NewGroup : 0)) != Module) return false;
        return true;
    }

    static int Ident(List<(uint Key, byte[] Data)> records) =>
        records.SelectMany(r => Blocks(r.Data)).FirstOrDefault(b => b.Type == 0x2302).Content is { Length: >= 9 } c ? BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6)) : 0;

    static (int Outputs, int Inputs)? Lengths(List<(uint Key, byte[] Data)> records) =>
        records.SelectMany(r => Blocks(r.Data)).FirstOrDefault(b => b.Type == 0x2303).Content is { } configuration ? SlaveConfiguration(configuration, []) : null;

    /// <summary>The longest telegram of a communication module that is a DP slave itself.</summary>
    const byte ModuleTelegram = 0x58;

    /// <summary>True for the ident numbers of the communication modules of the S7-1500 that can be a DP slave.</summary>
    static bool IsModuleIdent(int ident) => ident is Cm1542Ident or Cp1542Ident;

    /// <summary>True for the parameter assignment of such a module: its DPV1 status bytes are always the same.</summary>
    static bool IsOwnSlave(byte[] c) => c.Length == 12 && IsModuleIdent(BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6))) && c.AsSpan(9).SequenceEqual((ReadOnlySpan<byte>)[0xC0, 0x60, 0x00]);

    /// <summary>The ident number of a module that is a DP slave: padding, expected and own number.</summary>
    public static bool IsSlaveIdent(byte[] c) => c is [0, 0, _, _, _, _] && c[2] == c[4] && c[3] == c[5] && IsModuleIdent(BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(2)));

    /// <summary>The limits of the telegrams of a DP slave: the same in every project, one bit differs with the ET 200MP.</summary>
    static bool IsSlaveLimits(byte[] c, List<(uint Key, byte[] Data)> records)
    {
        int ident = Ident(records);
        bool module = IsModuleIdent(ident);
        byte[] known = [0x00, 0x00, (byte)(ident == Im1555DpIdent || module ? 0x48 : 0x58), 0xA0, 0x00, (byte)(module ? ModuleTelegram : 0xF4), 0x40, 0xF0, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00];
        return c.AsSpan().SequenceEqual(known);
    }

    /// <summary>The outputs that the master sends to a DP slave without a program: all zero, behind their length when there are any.</summary>
    static bool IsClearedOutputs(byte[] c, List<(uint Key, byte[] Data)> records)
    {
        const int Header = 4;
        if (c.All(b => b == 0)) return true;
        return Lengths(records) is { Outputs: > 0 } length && c.Length == Header + 1 + length.Outputs && c[Header] == length.Outputs + 1
            && c.Where((b, i) => i != Header).All(b => b == 0);
    }

    /// <summary>How the master handles a DP slave: only the ident number and the lengths of outputs and inputs differ, and they follow from its configuration.</summary>
    static bool IsSlaveHandling(byte[] c, List<(uint Key, byte[] Data)> records)
    {
        const int IdentAt = 13, Diagnosis = 15, OutputsAt = 19, InputsAt = 20;
        const int Retries = 23; // 8, only with the lowest transmission speed 4
        const int Reaction = 29;
        byte[] known = Convert.FromHexString("00003E3D3C3B3A393837350000" + "0000" + "000064F4" + "0000" + "F4020800000000000500000000");
        if (c.Length != known.Length || Lengths(records) is not { } length) return false;
        int ident = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(IdentAt));
        BinaryPrimitives.WriteUInt16BigEndian(known.AsSpan(IdentAt), (ushort)ident);
        if (ident == Im1555DpIdent) BinaryPrimitives.WriteUInt16BigEndian(known.AsSpan(Diagnosis + 1), 300);
        if (IsModuleIdent(ident)) (known[Diagnosis + 3], known[InputsAt + 1], known[Reaction]) = (ModuleTelegram, ModuleTelegram, 1);
        if (c[Retries] == 4) known[Retries] = 4;
        (known[OutputsAt], known[InputsAt]) = ((byte)length.Outputs, (byte)length.Inputs);
        return c.AsSpan().SequenceEqual(known);
    }

    /// <summary>Parameter assignment of a DP slave: station status, watchdog factors, min. Tsdr, ident number, group.</summary>
    static bool SlaveParameters(byte[] c, List<HardwareParameter> p)
    {
        if (c.Length < 9) return false;
        bool watchdog = (c[2] & 0x08) != 0;
        p.Add(new("General DP parameters", "Watchdog", OnOff(watchdog), "", "DpWatchdog", watchdog ? "True" : "False"));
        const int FineWatchdog = 0x04; // DPV1 status: the factors count milliseconds instead of steps of 10 ms
        bool fine = c.Length > 9 && (c[9] & FineWatchdog) != 0, known = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6)) is Im1556DpIdent or Im1555DpIdent or Cm1542Ident or Cp1542Ident;
        if (watchdog && (known || !fine)) p.Add(new("General DP parameters", "Watchdog time", Text(c[3] * c[4] * (fine ? 1 : 10)), "ms"));
        else if (watchdog) p.Add(new("General DP parameters", "Watchdog factors", $"{c[3]}, {c[4]}")); // the byte can also be a parameter of the slave
        p.Add(new("General DP parameters", "SYNC mode", OnOff((c[2] & 0x20) != 0)));
        p.Add(new("General DP parameters", "FREEZE mode", OnOff((c[2] & 0x10) != 0)));
        p.Add(new("General DP parameters", "SYNC/FREEZE groups", c[8] == 0 ? "none" : string.Join(", ", Enumerable.Range(0, 8).Where(i => (c[8] >> i & 1) != 0).Select(i => i + 1))));
        if (IsOwnSlave(c)) p.Add(ParameterTexts.Create("General DP parameters", "DpProtocolMode", "5"));
        // the DPV1 status bytes; other slaves may have user parameters of their own there, so only for the head module they were checked with
        if (c.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6)) is Im1556DpIdent or Im1555DpIdent && (c[9] & 0x80) != 0)
        {
            p.Add(ParameterTexts.Create("General DP parameters", "DpProtocolMode", "5"));
            p.Add(new("General DP parameters", "Fail-safe mode", OnOff((c[9] & 0x40) != 0)));
            p.Add(new("General DP parameters", "Hardware interrupts", OnOff((c[10] & 0x40) != 0), "", "HardwareInterrupt", (c[10] & 0x40) != 0 ? "True" : "False"));
            p.Add(ParameterTexts.Create("General DP parameters", "StartupIfPresetConfigurationDoesNotMatchActualConfiguration", (c[10] & 1) != 0 ? "True" : "False"));
            if ((c[10] & 1) != 0 && IsHeadModuleBlock(c) && BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6)) == Im1556DpIdent) // only possible with this start
                p.Add(ParameterTexts.Create("General", "OptionHandling", (c[OptionByte] & 1) != 0 ? "True" : "False"));
        }
        return true;
    }

    /// <summary>
    /// The configuration of a DP slave (Chk_Cfg) in the special identifier format (EN 50170): a header with the directions and
    /// the number of manufacturer bytes, a length byte for the outputs and one for the inputs, the manufacturer bytes.
    /// </summary>
    /// <returns>The bytes of outputs and inputs; null when the format is unknown.</returns>
    static (int Outputs, int Inputs)? SlaveConfiguration(byte[] c, List<HardwareParameter> p)
    {
        const int Outputs = 0x80, Inputs = 0x40, General = 0x30, ManufacturerBytes = 0x0F, WholeLength = 0x80, Words = 0x40, Count = 0x3F;
        if (c.Length < 3 || c[0] != 0 || c[1] != 0) return null;
        var result = new List<HardwareParameter>();
        int outputs = 0, inputs = 0;
        for (int at = 2, module = 1; at < c.Length; module++)
        {
            int header = c[at++], own = header & ManufacturerBytes;
            if ((header & General) != 0) return null; // the short formats, in which the bits have another meaning
            var parts = new List<string>();
            foreach (var (direction, name) in new[] { (Outputs, "outputs"), (Inputs, "inputs") })
            {
                if ((header & direction) == 0) continue;
                if (at >= c.Length) return null;
                int length = c[at++], count = (length & Count) + 1;
                int bytes = (length & Words) != 0 ? 2 * count : count;
                if (direction == Outputs) outputs += bytes; else inputs += bytes;
                parts.Add($"{count} {((length & Words) != 0 ? "word" : "byte")}{(count > 1 ? "s" : "")} of {name}{((length & WholeLength) != 0 ? ", consistent as a whole" : "")}");
            }
            if (at + own > c.Length) return null;
            if (own > 0) parts.Add("manufacturer data " + Convert.ToHexString(c, at, own));
            at += own;
            result.Add(new("Configuration of the slave", $"Identifier {module}", parts.Count > 0 ? string.Join("; ", parts) : "empty"));
        }
        p.AddRange(result);
        return (outputs, inputs);
    }

    /// <summary>The user parameters in the parameter assignment of a DP slave (behind the seven standard bytes).</summary>
    public static byte[]? UserParameters(List<(uint Key, byte[] Data)> records) =>
        records.SelectMany(r => Blocks(r.Data)).Where(b => b.Type == 0x2302 && b.Content.Length > 9).Select(b => b.Content[9..]).FirstOrDefault();

    /// <summary>The identifications of modules and submodules out of the expected configuration of an IO device.</summary>
    public static ModuleIdents ExpectedModules(List<(uint Key, byte[] Data)> records)
    {
        var result = new ModuleIdents();
        foreach (var (_, c) in records.SelectMany(r => Blocks(r.Data)).Where(b => b.Type == 0x3101))
        {
            // padding, number of APIs, API (32-bit), number of slots (32-bit); then a block for each slot
            int U16(int at) => at + 2 <= c.Length ? BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(at)) : 0;
            uint U32(int at) => at + 4 <= c.Length ? BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(at)) : 0;
            for (int p = 12; U16(p) is >= 20 and var length && p + length <= c.Length; p += length)
            {
                int slot = U16(p + 4);
                result.Add(slot, U32(p + 8));
                // submodule: subslot, padding, identification, type (0 none, 1 input, 2 output, 3 both), padding; 12 bytes for each data direction
                for (int s = p + 20, n = U16(p + 18); n > 0 && s + 12 <= p + length; n--)
                {
                    result.Add(slot, U16(s), U32(s + 4));
                    s += 12 + ((U16(s + 8) & 3) == 3 ? 24 : 12);
                }
            }
        }
        return result;
    }

    static string OnOff(bool b) => b ? "enabled" : "disabled";

    static string Text(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
