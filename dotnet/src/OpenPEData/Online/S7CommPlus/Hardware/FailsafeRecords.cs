using System.Buffers.Binary;
using System.Globalization;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Fail-safe modules: record 128 holds the PROFIsafe parameters with their signatures, record 129 the individual parameters of
/// the module and its channels. Both signatures are checked before anything of record 129 is given out.
/// </summary>
static class FailsafeRecords
{
    public const int Individual = 129;
    const int Profisafe = 128, ProfisafeLength = 14;
    const uint Crc32 = 0xF4AC_FB13;
    const ushort Crc16 = 0x4EAB;
    const ulong ManualMonitoringTime = 2100, ManualBlockNumber = 2102, Reintegration = 2105;

    /// <summary>
    /// The settings that are no channel settings go to <paramref name="parameters"/>. The result is record 129 as the layouts
    /// have it, without the F-destination address, the signature and the bytes that only repeat other settings; null when the
    /// signatures do not match.
    /// </summary>
    public static byte[]? Decode(string orderNumber, List<(int Number, byte[] Data)> records, Dictionary<ulong, string> properties, List<HardwareParameter> parameters)
    {
        void Add(string id, string raw) => parameters.Add(ParameterTexts.Create("PROFIsafe", id, raw));
        if (Number(properties, ManualMonitoringTime) is { } time) Add("Failsafe_ManualAssignmentFMonitoringtime", time);
        if (Number(properties, ManualBlockNumber) is { } block) Add("Failsafe_ManualAssignmentFIODBNumber", block);
        if (Number(properties, Reintegration) is { } reintegration) Add("Failsafe_ReintegrationAfterChannelFault", reintegration);
        if (records.FirstOrDefault(r => r.Number == Profisafe).Data is not { Length: ProfisafeLength } f || records.FirstOrDefault(r => r.Number == Individual).Data is not { Length: > 8 } i) return null;
        int address = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(4));
        // the switches of the module hold the last ten bits of the address
        Add("Failsafe_DIPSwitchSetting", Convert.ToString(address & 0x3FF, 2).PadLeft(10, '0'));
        uint signature = BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(8));
        bool closing = BinaryPrimitives.ReadUInt32BigEndian(i.AsSpan(i.Length - 4)) == signature;
        byte[] content = closing ? i[..^4] : i;
        if (Signature(content) != signature || Checksum([.. f[8..12], .. f[..8]]) != BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(12))) return null;
        bool addressed = closing && BinaryPrimitives.ReadUInt16BigEndian(i.AsSpan(2)) == address;
        byte[] rest = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(rest, addressed ? Signature([.. content[..2], .. content[4..]]) : signature);
        Add("Failsafe_FParameterSignatureWithoutAddresses", Checksum([.. rest, .. f[..2], .. f[6..8]]).ToString(CultureInfo.InvariantCulture));

        byte[] result = [.. i];
        if (closing) result.AsSpan(i.Length - 4).Clear();
        if (addressed) result.AsSpan(2, 2).Clear();
        var (first, count) = Outputs(orderNumber);
        for (int at = first; count > 0; count--, at += OutputLength)
        {
            // the readback time of the switch-on test is there twice
            if (result[at + 5] == result[at + 4]) result[at + 5] = 0;
        }
        if (orderNumber.Contains("526-1BH", StringComparison.Ordinal) && Supplies(result) is { } supplies)
        {
            for (int k = 0; k < supplies.Length; k++) Add($"Failsafe_SuppliedChannels_{k}", supplies[k].ToString(CultureInfo.InvariantCulture));
        }
        return result;
    }

    const int SuppliedInputs = 60, SuppliedInputLength = 8, SupplyBits = 0b0011_1100;

    /// <summary>
    /// Which channels the four sensor supplies of a module with 16 inputs feed. The first input of each group of four has the origin of its
    /// supply: 0 external, 1 the supply of the group, 2 the supply of a group before it. The bits are cleared in the record when they are plausible.
    /// </summary>
    internal static int[]? Supplies(byte[] record)
    {
        const int Inputs = 16, External = 0, Own = 1, Before = 2;
        if (record.Length < SuppliedInputs + Inputs * SuppliedInputLength) return null;
        int[] origin = [.. Enumerable.Range(0, Inputs).Select(n => (record[SuppliedInputs + n * SuppliedInputLength] & SupplyBits) >> 2)];
        if (origin.Where((o, n) => n % 4 == 0 ? o is not (External or Own or Before) : o != Before).Any()) return null;
        var (a, b, c, d) = (origin[0], origin[4], origin[8], origin[12]);
        // a group is only fed by an earlier supply when that one is in use and reaches this far
        if (a == Before || b == Before && a != Own || c == Before && b != Before || d == Before && c == External) return null;
        for (int n = 0; n < Inputs; n++) record[SuppliedInputs + n * SuppliedInputLength] &= unchecked((byte)~SupplyBits);
        return
        [
            a != Own ? 3 : b != Before ? 0 : c == Before && d == Before ? 2 : 1,
            b == Own ? 0 : 1,
            c != Own ? 2 : d == Before ? 1 : 0,
            d == Own ? 0 : 1,
        ];
    }

    const string BlockNumber = "Failsafe_FIODBNumber";

    /// <summary>The numbers of the F-I/O data blocks of all fail-safe modules.</summary>
    public static HashSet<int> BlockNumbers(HardwareConfiguration c) =>
        [.. c.Modules.Concat(c.IoSystems.SelectMany(s => s.Devices).SelectMany(d => d.Modules)).SelectMany(m => m.WithSubmodules()).SelectMany(m => m.Parameters)
            .Where(p => p.Id == BlockNumber).Select(p => int.Parse(p.RawValue, CultureInfo.InvariantCulture))];

    /// <summary>The configuration with the names of the F-I/O data blocks that are in the CPU.</summary>
    public static HardwareConfiguration WithBlockNames(HardwareConfiguration c, Func<int, string?> name)
    {
        return c with
        {
            Modules = [.. c.Modules.Select(Named)],
            IoSystems = [.. c.IoSystems.Select(s => s with { Devices = [.. s.Devices.Select(d => d with { Modules = [.. d.Modules.Select(Named)] })] })],
        };

        HardwareModule Named(HardwareModule m) => m with
        {
            Parameters = [.. m.Parameters.SelectMany(p => p.Id == BlockNumber && name(int.Parse(p.RawValue, CultureInfo.InvariantCulture)) is { Length: > 0 } text
                ? new[] { p, ParameterTexts.Create(p.Group, "Failsafe_FIODBName", text) } : [p])],
            Submodules = [.. m.Submodules.Select(Named)],
        };
    }

    const int OutputLength = 6;

    static (int First, int Count) Outputs(string orderNumber) =>
        orderNumber.Contains("136-6DB", StringComparison.Ordinal) ? (8, 4) : orderNumber.Contains("136-6PA", StringComparison.Ordinal) ? (38, 1) : (0, 0);

    static string? Number(Dictionary<ulong, string> properties, ulong id) => properties.GetValueOrDefault(id) is { Length: > 0 } text && long.TryParse(text, CultureInfo.InvariantCulture, out long value) ? value.ToString(CultureInfo.InvariantCulture)
        : properties.GetValueOrDefault(id) is "True" ? "1" : properties.GetValueOrDefault(id) is "False" ? "0" : null;

    /// <summary>CRC of PROFIsafe with 32 bits, start value 1.</summary>
    public static uint Signature(ReadOnlySpan<byte> data)
    {
        uint crc = 1;
        foreach (byte b in data)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++) crc = (crc & 0x8000_0000) != 0 ? crc << 1 ^ Crc32 : crc << 1;
        }
        return crc;
    }

    /// <summary>CRC of PROFIsafe with 16 bits, start value 0.</summary>
    public static ushort Checksum(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++) crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ Crc16 : crc << 1);
        }
        return crc;
    }
}
