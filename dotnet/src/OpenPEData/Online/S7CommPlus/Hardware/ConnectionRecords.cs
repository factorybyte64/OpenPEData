using System.Globalization;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The records with which the CPU sets up the connection to an IO device, and the planned times of IRT: fields as in
/// the PROFINET connect request and in PDIRData (IEC 61158). A record is complete when each byte is read or zero.
/// </summary>
internal static class ConnectionRecords
{
    const string Group = "Connection";

    public const string IdentityGroup = "PROFINET identity";

    /// <summary>Key of the record with the slots and subslots of the CPU as IO device.</summary>
    public const uint OwnModules = 0x3082;

    /// <summary>EtherType of PROFINET.</summary>
    const uint Profinet = 0x8892;

    /// <summary>Reads numbers one after the other and notes whether everything was as expected.</summary>
    ref struct Reader(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> _data = data;
        int _at;

        public bool Ok { get; private set; } = true;

        public uint Next(int size)
        {
            if (_at + size > _data.Length)
            {
                Ok = false;
                _at = _data.Length;
                return 0;
            }
            uint value = 0;
            for (int i = 0; i < size; i++) value = value << 8 | _data[_at++];
            return value;
        }

        public uint U8() => Next(1);

        public uint U16() => Next(2);

        public uint U32() => Next(4);

        /// <summary>A value that has to be as given.</summary>
        public void Expect(uint value, int size) => Ok &= Next(size) == value;

        public void Zero(int count)
        {
            while (count-- > 0) Expect(0, 1);
        }

        public readonly int Left => _data.Length - _at;

        /// <summary>Padding behind an item up to a multiple of four bytes.</summary>
        public void Align(int length) => Zero(-length & 3);

        public string Uuid()
        {
            if (_at + 16 > _data.Length)
            {
                Ok = false;
                return "";
            }
            _at += 16;
            return new Guid(_data.Slice(_at - 16, 16), bigEndian: true).ToString();
        }

        /// <summary>True when all was as expected and only zeros are left.</summary>
        public bool End() => Ok && !_data[_at..].ContainsAnyExcept((byte)0);
    }

    static string Text(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    static string Hex(uint v) => "0x" + v.ToString("X4", CultureInfo.InvariantCulture);

    /// <summary>Slot and subslot, the interface and its ports in hexadecimal as usual.</summary>
    static string Place(uint slot, uint subSlot) => $"{slot}.{(subSlot >= 0x8000 ? Hex(subSlot) : Text(subSlot))}";

    /// <summary>The three parts of the PROFINET object identifier that tell devices apart.</summary>
    static void Identity(ref Reader r, List<HardwareParameter> p)
    {
        p.Add(new(IdentityGroup, "Vendor ID", Hex(r.U16()), ""));
        p.Add(new(IdentityGroup, "Device ID", Hex(r.U16()), ""));
        p.Add(new(IdentityGroup, "Instance", Hex(r.U16()), ""));
    }

    /// <summary>Identity and startup of an IO device. The constants are the same for all devices and settings.</summary>
    static bool Device(ref Reader r, List<HardwareParameter> p)
    {
        r.Zero(2);
        Identity(ref r, p);
        uint longest = r.U16();
        if (longest == 0) // the CPU itself as IO device
        {
            const uint AssetManagement = 0x20;
            r.Zero(2);
            uint own = r.U16();
            p.Add(ParameterTexts.Create("IO device", "AssetManagementViaUserProgram", (own & AssetManagement) != 0 ? "True" : "False"));
            return (own & ~AssetManagement) == 0 && r.End();
        }
        p.Add(new(IdentityGroup, "Maximum length of a record", Text(longest), "bytes"));
        r.Zero(2);
        r.Expect(1, 2);
        r.Zero(2);
        const uint AdvancedStartup = 0x10, OwnRouter = 1, Prioritized = 6, OverwriteName = 0x20;
        uint flags = r.U8();
        bool prioritized = (flags & Prioritized) == Prioritized;
        p.Add(new(IdentityGroup, "Router settings", (flags & OwnRouter) != 0 ? "Own" : "Synchronized with the IO controller", ""));
        p.Add(new(IdentityGroup, "Prioritized startup", prioritized ? "Enabled" : "Disabled", ""));
        p.Add(new(IdentityGroup, "Overwrite the device name", (flags & OverwriteName) != 0 ? "Enabled" : "Disabled", ""));
        r.Expect(prioritized ? 50u : 0, 1);
        return (flags & ~(AdvancedStartup | OwnRouter | Prioritized | OverwriteName)) == 0 && (prioritized || (flags & Prioritized) == 0) && r.End();
    }

    /// <summary>The interface of a device and its ports.</summary>
    static bool Places(ref Reader r, List<HardwareParameter> p)
    {
        const uint Interface = 0x0101, Port = 0x0001;
        r.Expect(1, 2);
        r.Zero(4);
        r.Expect(1, 4);
        uint slot = r.U16();
        r.Zero(4);
        uint count = r.U16();
        var places = new List<string>();
        bool known = true;
        while (count-- > 0 && r.Ok)
        {
            uint subSlot = r.U16(), kind = r.U16();
            known &= kind == ((subSlot & 0xFF) == 0 ? Interface : Port);
            r.Zero(8);
            places.Add(Place(slot, subSlot));
        }
        p.Add(new(IdentityGroup, "Interface and ports", string.Join(", ", places), ""));
        return known && r.End();
    }

    // The first word of the block: the device is optional, the IO system is for multiple use, and a bit newer CPUs add at the interface of the IO controller then.
    const int Optional = 0x01, MultipleUse = 0x36, OfController = 0x08;

    /// <summary>Whether the device of an interface is optional, from the content of its planned links.</summary>
    public static bool IsOptional(byte[]? plannedLinks) => plannedLinks is { Length: >= 2 } && (plannedLinks[1] & Optional) != 0;

    /// <summary>Whether the IO system of an interface is for multiple use, from the content of its planned links.</summary>
    public static bool IsForMultipleUse(byte[]? plannedLinks) => plannedLinks is { Length: >= 2 } && (plannedLinks[1] & MultipleUse) == MultipleUse;

    /// <summary>The planned links of the ports of an interface, there with optional IO devices and with an IO system for multiple use.</summary>
    static bool PlannedLinks(ref Reader r, List<HardwareParameter> p)
    {
        bool known = (r.U16() & ~Optional) is 0 or MultipleUse or (MultipleUse | OfController); // decoded with the settings of the interface and of the IO system
        r.Zero(2);
        for (uint n = r.U16(); n > 0 && r.Ok; n--)
        {
            string port = Port(r.U16(), r.U16());
            uint optional = r.U16(), number = r.U16(); // the central station has the number 0
            known &= optional <= 1;
            p.Add(new("PROFINET details", $"Planned link of port {port}",
                $"{(number == 0 ? "central station" : $"{(optional == 1 ? "optional " : "")}IO device {number}")}, port {Port(r.U16(), r.U16())}"));
        }
        return known && r.End();

        static string Port(uint slot, uint subSlot) => $"{slot} X{(subSlot >> 8 & 0x7F) + 1} P{subSlot & 0xFF}";
    }

    const string ConnectionType = "Type of the connection", SingleConnection = "IO controller";

    /// <summary>Whether the device has one connection to one IO controller and no redundant ones.</summary>
    public static bool IsSingle(IEnumerable<HardwareParameter> parameters) =>
        parameters.Any(p => p.Name == ConnectionType && p.Value.StartsWith(SingleConnection, StringComparison.Ordinal));

    /// <summary>Whether the device has a connection of another type, a redundant one for example.</summary>
    public static bool HasOtherConnection(IEnumerable<HardwareParameter> parameters) =>
        parameters.Any(p => p.Name == ConnectionType && !p.Value.StartsWith(SingleConnection, StringComparison.Ordinal));

    /// <summary>Decodes the content of a block; null when the block is none of these.</summary>
    public static bool? Decode(ushort type, byte[] content, List<HardwareParameter> p)
    {
        var r = new Reader(content);
        void Add(string name, string value, string unit = "") => p.Add(new(Group, name, value, unit));
        switch (type)
        {
            case 0x3060:
                return Device(ref r, p);
            case 0x3110:
                return Places(ref r, p);
            case 0x7081:
                return PlannedLinks(ref r, p);
            case 0xF001: // the CPU or communication module itself
                r.Zero(2);
                Identity(ref r, p);
                return r.End();
            case 0xF002: // the hardware identifier of the interface or port, twice; shown with the module
                r.Zero(2);
                r.Expect(0x88E1, 2);
                uint identifier = r.U16();
                r.Expect(identifier, 2);
                return r.End();
            case 0x3023: // no setting changes this record of the CPU
                r.Zero(2);
                r.Expect(0xFFFF, 2);
                return r.End();
            case 0x3100:
                r.Zero(2);
                r.Expect(0x0100, 2);
                uint kind = r.U16();
                Add(ConnectionType, kind switch { 1 => SingleConnection, 0x10 => SingleConnection + " with IRT", _ => $"code {kind}" });
                Add("Connection ID", r.Uuid());
                uint properties = r.U32();
                Add("Startup mode", (properties & 0x4000_0000) != 0 ? "Advanced" : "Legacy");
                const uint Active = 1, ByController = 0x10;
                Add("Timeout of the connection setup", Text(r.U16() / 10.0), "s");
                return (properties & ~0x4000_0000u) == (Active | ByController) && kind is 1 or 0x10 && r.End();
            case 0x3080:
                return OwnData(ref r, p);
            case 0x3081:
                return ExpectedModules(ref r, own: true);
            case 0x3082:
                return OwnLengths(ref r);
            case 0x3101:
                return ExpectedModules(ref r);
            case 0x3102:
                return CyclicData(ref r, p);
            case 0x3104:
                return OtherSendClock(ref r, p);
            case 0x3105:
                return StartupParameters(ref r, p);
            case 0x3106:
                r.Zero(2);
                Add("ID of the IRT planning", r.Uuid());
                return r.End();
            case 0x3107:
                r.Zero(2);
                r.Expect(0x0100, 2);
                r.Expect(1, 2);
                r.Expect(Profinet, 2);
                r.Zero(2);
                r.Expect(0, 4); // both priorities, over Ethernet
                Add("Alarms: timeout", Text(r.U16() * 100), "ms");
                Add("Alarms: repetitions", Text(r.U16()));
                Add("Alarms: VLAN priority", $"{r.U16() >> 13} (high), {r.U16() >> 13} (low)");
                return r.End();
            case 0x0206:
                return IrtTimes(ref r, p);
            case 0x0207:
                return IrtFrames(ref r, p);
            case 0x0208:
                return IrtPeriods(ref r, p);
            default:
                return null;
        }
    }

    const string IrtGroup = "IRT planning";

    /// <summary>The delays the planning was made with (PDIRGlobalData).</summary>
    static bool IrtTimes(ref Reader r, List<HardwareParameter> p)
    {
        void Add(string name, uint value, string unit = "ns") => p.Add(new(IrtGroup, name, Text(value), unit));
        r.Zero(2);
        p.Add(new(IrtGroup, "ID of the IRT planning", r.Uuid()));
        Add("Maximum bridge delay", r.U32());
        uint ports = r.U32();
        for (uint i = 1; i <= ports && r.Ok; i++)
        {
            Add($"Port {i}: maximum send delay", r.U32());
            Add($"Port {i}: maximum receive delay", r.U32());
            Add($"Port {i}: maximum line delay", r.U32());
            Add($"Port {i}: yellow time", r.U32());
        }
        return r.End();
    }

    /// <summary>The planned frames (PDIRFrameData): when and through which ports each of them is sent.</summary>
    static bool IrtFrames(ref Reader r, List<HardwareParameter> p)
    {
        r.Zero(2);
        uint properties = r.U32();
        p.Add(new(IrtGroup, "Forwarding", (properties & 1) != 0 ? "Relative" : "Absolute"));
        uint address = properties >> 1 & 3, fragments = properties >> 3 & 3;
        p.Add(new(IrtGroup, "Destination address of the frames", address switch { 0 => "Address of the interface", 1 => "Multicast address of IRT", 2 => "Multicast address of fast forwarding", _ => "code 3" }));
        p.Add(new(IrtGroup, "Fragmentation", fragments switch { 0 => "Off", 1 => "128 bytes", 2 => "256 bytes", _ => "code 3" }));
        bool known = properties < 32 && address < 3 && fragments < 3;
        while (r.Left >= 18 && r.Ok)
        {
            uint offset = r.U32(), length = r.U16(), ratio = r.U16(), phase = r.U16(), frame = r.U16();
            r.Expect(Profinet, 2);
            uint from = r.U8();
            r.Zero(1); // no sync frame, offset as given
            uint groups = r.U8();
            var to = new List<string>();
            for (uint g = 0; g < (groups + 7) / 8; g++)
            {
                uint bits = r.U8();
                for (uint b = 0; b < 8; b++)
                    if ((bits >> (int)b & 1) != 0) to.Add(8 * g + b == 0 ? "own device" : "port " + Text(8 * g + b));
            }
            r.Align(18 + (int)(groups + 7) / 8 - 1);
            p.Add(new(IrtGroup, $"Frame {Hex(frame)}", $"offset {Text(offset)} ns, {Text(length)} bytes, reduction ratio {Text(ratio)}, phase {Text(phase)}, from {(from == 0 ? "own device" : "port " + Text(from))} to {string.Join(", ", to)}"));
        }
        return known && r.End();
    }

    /// <summary>The periods of a cycle reserved for IRT at each port (PDIRBeginEndData).</summary>
    static bool IrtPeriods(ref Reader r, List<HardwareParameter> p)
    {
        r.Zero(2);
        p.Add(new(IrtGroup, "Frame IDs of the reserved period", $"{Hex(r.U16())} to {Hex(r.U16())}"));
        uint ports = r.U32();
        for (uint i = 1; i <= ports && r.Ok; i++)
        {
            uint assignments = r.U32();
            for (uint a = 0; a < assignments && r.Ok; a++)
                foreach (string direction in new[] { "send", "receive" })
                    p.Add(new(IrtGroup, $"Port {i}: periods {direction}{(assignments > 1 ? $" ({a + 1})" : "")}",
                        $"red from {Text(r.U32())} ns, orange from {Text(r.U32())} ns, green from {Text(r.U32())} ns"));
            uint phases = r.U32();
            var used = new List<string>();
            for (uint n = 0; n < phases && r.Ok; n++) used.Add($"send {Phase(r.U16())}, receive {Phase(r.U16())}");
            if (assignments > 0) p.Add(new(IrtGroup, $"Port {i}: periods of the phases", string.Join("; ", used)));
        }
        return r.End();

        // assignment for the begin of the red, begin of the orange and end of the reserved period
        static string Phase(uint v) => $"{(v & 15) + 1}/{(v >> 4 & 15) + 1}/{(v >> 8 & 15) + 1}";
    }

    /// <summary>The expected configuration: the identifications go to the modules, the lengths repeat their addresses.</summary>
    /// <param name="own">The configuration of the CPU itself as IO device.</param>
    /// <param name="energy">Gets the slots and subslots of the CPU as IO device and whether PROFIenergy is enabled for them.</param>
    static bool ExpectedModules(ref Reader r, bool own = false, Dictionary<(int Slot, int SubSlot), bool>? energy = null)
    {
        const uint WithoutEnergy = 0x80, WithoutData = 0x40, WithoutStatus = 0x20;
        r.Zero(2);
        for (uint profiles = r.U16(); profiles > 0 && r.Ok; profiles--)
        {
            r.U32(); // number of the application profile, 0 without one
            for (uint slots = r.U32(); slots > 0 && r.Ok; slots--)
            {
                r.U16(); // length
                r.Expect(0x0100, 2);
                uint slot = r.U16();
                r.Zero(2);
                r.U32(); // identification of the module
                r.Zero(2);
                uint highest = r.U16(), last = 0;
                r.Zero(2);
                for (uint n = r.U16(); n > 0 && r.Ok; n--)
                {
                    uint subSlot = r.U16();
                    last = Math.Max(last, subSlot);
                    r.Zero(2);
                    r.U32(); // identification of the submodule
                    uint directions = r.U16();
                    r.Zero(2);
                    if (own)
                    {
                        energy?.TryAdd(((int)slot, (int)subSlot), (directions & WithoutEnergy) == 0);
                        directions &= ~(WithoutEnergy | WithoutData);
                    }
                    if (directions == WithoutStatus) directions = 0; // no data, and no provider and consumer status either
                    if (directions > 3) return false;
                    for (int i = directions == 3 ? 2 : 1; i > 0; i--)
                    {
                        if (r.U16() > 1) return false; // 1 input, 0 output
                        r.U16(); // length of the data
                        r.Expect(1, 2); // length of the provider and the consumer status
                        r.Expect(1, 2);
                        r.Zero(4);
                    }
                }
                if (highest != last) return false;
            }
        }
        return r.End();
    }

    /// <summary>For each slot and subslot of the CPU as IO device whether PROFIenergy is enabled; empty when the record is not as expected.</summary>
    public static Dictionary<(int Slot, int SubSlot), bool> Energy(byte[] record)
    {
        var energy = new Dictionary<(int Slot, int SubSlot), bool>();
        return NetworkRecords.Blocks(record).FirstOrDefault().Content is { } content && Read(content) ? energy : [];

        bool Read(byte[] data)
        {
            var r = new Reader(data);
            return ExpectedModules(ref r, own: true, energy);
        }
    }

    /// <summary>What the CPU as IO device exchanges with its IO controller.</summary>
    static bool OwnData(ref Reader r, List<HardwareParameter> p)
    {
        r.Zero(2);
        for (uint n = r.U16(); n > 0 && r.Ok; n--)
        {
            r.Expect(24, 2); // length
            uint kind = r.U16();
            r.Expect(0x20, 2);
            r.Expect(1, 2);
            r.Expect(1, 2);
            r.Zero(2);
            r.Expect(0xFFFF_FFFF, 4);
            p.Add(new("IO device", kind == 1 ? "Data from the IO controller" : "Data to the IO controller", Text(r.U16()), "bytes"));
            r.Expect(1, 2);
            r.Zero(4);
            if (kind is not (1 or 2)) return false;
        }
        return r.End();
    }

    /// <summary>The same lengths with a status byte per transfer area and direction, and their sum.</summary>
    static bool OwnLengths(ref Reader r)
    {
        r.Zero(2);
        r.Expect(r.U16() + r.U16(), 2);
        r.Expect(1, 2);
        return r.End();
    }

    static bool CyclicData(ref Reader r, List<HardwareParameter> p)
    {
        r.Zero(2);
        bool known = true;
        for (uint relations = r.U16(); relations > 0 && r.Ok; relations--)
        {
            r.U16(); // length
            r.Expect(0x0100, 2);
            uint type = r.U16();
            r.U16(); // number of the relation
            string direction = type switch { 1 => "Input data", 2 => "Output data", _ => $"Data of type {type}" };
            known &= type is 1 or 2;
            void Add(string name, string value, string unit = "") => p.Add(new(Group, $"{direction}: {name}", value, unit));
            r.Expect(Profinet, 2);
            r.Zero(2);
            known &= r.U32() is 1 or 2 or 3; // RT class, shown with the IO cycle
            Add("length", Text(r.U16()), "bytes");
            Add("frame ID", Hex(r.U16()));
            double clock = r.U16() * 0.03125;
            uint ratio = r.U16();
            if (type != 1) Add("update time", Text(clock * ratio), "ms"); // the one of the input data is shown with the IO cycle
            Add("phase", Text(r.U16()));
            r.Zero(2);
            uint offset = r.U32();
            Add("send offset", offset == uint.MaxValue ? "Best effort" : Text(offset), offset == uint.MaxValue ? "" : "ns");
            string watchdog = Text(r.U16());
            if (type != 1) Add("watchdog factor", watchdog);
            Add("data hold factor", Text(r.U16()));
            r.Zero(2);
            uint tag = r.U16();
            Add("VLAN priority", Text(tag >> 13));
            known &= (tag & 0x1FFF) == 0;
            r.Zero(18); // multicast address and reserved
            for (uint profiles = r.U16(); profiles > 0 && r.Ok; profiles--)
            {
                uint profile = r.U32(); // 0 without an application profile
                string of = profile == 0 ? "" : $" (application profile {Hex(profile)})";
                if (Positions(ref r) is { Length: > 0 } data) Add("positions of the data" + of, data);
                if (Positions(ref r) is { Length: > 0 } status) Add("positions of the consumer status" + of, status);
            }
        }
        return known && r.End();
    }

    /// <summary>
    /// The times of the cyclic data with another send clock: of a device that several IO controllers use and whose own send clock differs
    /// from the one of this CPU. The update times stay the same.
    /// </summary>
    static bool OtherSendClock(ref Reader r, List<HardwareParameter> p)
    {
        const int Length = 20;
        r.Zero(2);
        uint relations = r.U16();
        for (uint i = 1; i <= relations && r.Ok; i++)
        {
            string direction = i == 1 ? "Input data" : "Output data";
            void Add(string name, string value, string unit = "") => p.Add(new(Group, $"{direction} with another send clock: {name}", value, unit));
            r.Expect(Length, 2);
            r.Expect(i, 2); // input data, output data
            double clock = r.U16() * 0.03125;
            Add("send clock", Text(clock), "ms");
            Add("update time", Text(clock * r.U16()), "ms");
            Add("phase", Text(r.U16()));
            r.Zero(2);
            r.Expect(uint.MaxValue, 4); // best effort
            Add("watchdog factor", Text(r.U16()));
            Add("data hold factor", Text(r.U16()));
        }
        return relations <= 2 && r.End();
    }

    /// <summary>Slot, subslot and offset in the frame of each submodule.</summary>
    static string Positions(ref Reader r)
    {
        var result = new List<string>();
        for (uint n = r.U16(); n > 0 && r.Ok; n--)
        {
            string place = Place(r.U16(), r.U16());
            result.Add($"{place} at {r.U16()}");
            r.Zero(2);
        }
        r.Zero(2);
        return string.Join(", ", result);
    }

    /// <summary>The parameters the device compares to start up faster (FSParameterBlock in ARFSUDataAdjust).</summary>
    static bool StartupParameters(ref Reader r, List<HardwareParameter> p)
    {
        r.Zero(2);
        r.Expect(1, 2);
        r.U16(); // length with and without the number of the record
        r.U16();
        r.Expect(0xE050, 2); // the record it is written to
        r.Zero(2);
        r.Expect(0x0609, 2);
        r.U16();
        r.Expect(0x0100, 2);
        r.Zero(2);
        r.Expect(0x0601, 2);
        r.U16();
        r.Expect(0x0100, 2);
        r.Zero(2);
        uint mode = r.U32();
        p.Add(new(Group, "Check of the parameters at startup", mode switch { 0 => "Off", 1 => "On", _ => $"code {mode}" }));
        p.Add(new(Group, "ID of the parameters", r.Uuid()));
        return mode <= 1 && r.End();
    }
}
