using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace OpenPEData.Blocks.Mc7;

/// <summary>A module entry of the address table in SDB 1: logical address, slot, length and direction.</summary>
internal sealed record Mc7SdbAddress(int LogicalAddress, int Slot, int Length, bool Output, int TypeCode);

/// <summary>An occupied slot from the module records of SDB 1, also for modules without addresses (power supply).</summary>
internal sealed record Mc7SdbSlot(int Slot);

/// <summary>The IP settings and the device name of an Industrial Ethernet interface (SDBs from 1000 on).</summary>
internal sealed record Mc7SdbEthernet(int Slot, int SubSlot, string IpAddress, string SubnetMask, string Router, string DeviceName);

/// <summary>The bus parameters of a PROFIBUS DP interface (SDBs from 2000 on).</summary>
internal sealed record Mc7SdbProfibus(int Slot, int SubSlot, int Address, string BaudRate, int HighestAddress);

/// <summary>A PROFINET IO system with its devices (SDBs from 1000 on).</summary>
internal sealed record Mc7SdbIoSystem(int Number, IReadOnlyList<Mc7SdbIoDevice> Devices);

/// <summary>A PROFINET IO device: number, IP address and device name.</summary>
internal sealed record Mc7SdbIoDevice(int Number, string IpAddress, string Name);

/// <summary>Reads the parts of system data blocks (SDB) of S7-300/400 CPUs whose layout is known: the address table and
/// the module records of SDB 1, the IP settings and device names of Industrial Ethernet interfaces, the bus parameters of
/// PROFIBUS DP interfaces and the PROFINET IO devices. Every reader checks what it finds and returns null (or nothing)
/// when the block does not have the expected layout.</summary>
internal static class Mc7SystemData
{
    const int Header = 36;

    static int U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b[o..]);

    static int Le16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b[o..]);

    /// <summary>The data part of an SDB (after the 36-byte header, before the 36-byte footer).</summary>
    static ReadOnlySpan<byte> Body(Mc7Block block) =>
        block.Bytes.Length >= 2 * Header ? block.Bytes.AsSpan(Header, block.Bytes.Length - 2 * Header) : [];

    /// <summary>The address table of SDB 1: after 24 bytes a count and 10-byte entries (logical address, two constant bytes,
    /// slot, reserved, length in bytes, direction 16#80 for outputs, type code).</summary>
    public static IReadOnlyList<Mc7SdbAddress> Addresses(Mc7Block sdb1)
    {
        var b = Body(sdb1);
        int codeLength = sdb1.Mc7Length;
        if (b.Length < 26 || codeLength > b.Length) return [];
        int count = U16(b, 24);
        if (26 + count * 10 != codeLength) return [];
        var list = new List<Mc7SdbAddress>();
        for (int i = 0, o = 26; i < count; i++, o += 10)
        {
            int slot = b[o + 4] & 0x1F;
            list.Add(new Mc7SdbAddress(U16(b, o), slot, b[o + 6], (b[o + 7] & 0x80) != 0, U16(b, o + 8)));
        }
        return list;
    }

    /// <summary>The occupied slots of the central rack from the module records ("M") after the address table of SDB 1.</summary>
    public static IReadOnlyList<Mc7SdbSlot> Slots(Mc7Block sdb1)
    {
        var b = Body(sdb1);
        int o = sdb1.Mc7Length;
        if (o + 2 > b.Length) return [];
        int count = U16(b, o);
        o += 2;
        var list = new List<Mc7SdbSlot>();
        for (int i = 0; i < count && o + 12 <= b.Length; i++)
        {
            int length = b[o];
            if (length < 2 || o + length > b.Length) break;
            // 'M': module record, bytes 4..5 zero for the central rack, byte 6 the slot
            if (length == 12 && b[o + 1] == (byte)'M' && b[o + 4] == 0 && b[o + 5] == 0)
                list.Add(new Mc7SdbSlot(b[o + 6]));
            o += length;
        }
        return list;
    }

    /// <summary>The IP settings and device name of an Ethernet interface: a 14-byte head (16#0E0C, type, slot and submodule)
    /// and then little-endian tag-length-value items; tag 16#000B holds IP address (16#3001), subnet mask (16#3002) and
    /// router (16#3003), tag 16#A201 the device name.</summary>
    public static Mc7SdbEthernet? Ethernet(Mc7Block sdb)
    {
        var b = Body(sdb);
        if (b.Length < 18 || b[0] != 0x0E || b[1] != 0x0C) return null;
        int slot = b[8], subSlot = b[9];
        string ip = "", mask = "", router = "", name = "";
        foreach (var (tag, value) in Items(b, 14, sdb.Mc7Length))
        {
            if (tag == 0x000B)
                foreach (var (t, v) in Items(value, 0, value.Length))
                {
                    if (v.Length != 4) continue;
                    var text = $"{v[0]}.{v[1]}.{v[2]}.{v[3]}";
                    if (t == 0x3001) ip = text;
                    else if (t == 0x3002) mask = text;
                    else if (t == 0x3003) router = text;
                }
            else if (tag == 0xA201 && value.Length >= 2)
                name = Ascii(value[2..], Le16(value, 0));
        }
        return ip.Length > 0 ? new Mc7SdbEthernet(slot, subSlot, ip, mask, router, name) : null;
    }

    /// <summary>The bus parameters of a PROFIBUS DP interface: a 14-byte head (16#0E0C, type, slot and submodule), the
    /// offset of the bus parameter set at byte 18, and there its length (2 bytes), station address, baud rate code, slot
    /// time, the two station delay times, quiet and setup time, target rotation time, gap factor and highest station
    /// address.</summary>
    public static Mc7SdbProfibus? Profibus(Mc7Block sdb)
    {
        var b = Body(sdb);
        if (b.Length < 20 || b[0] != 0x0E || b[1] != 0x0C) return null;
        int o = U16(b, 18);
        if (o < 20 || o + 18 > b.Length) return null;
        int address = b[o + 2], baud = b[o + 3], hsa = b[o + 17];
        string? rate = BaudRate(baud);
        if (rate is null || address > 126 || hsa is < 1 or > 126) return null;
        return new Mc7SdbProfibus(b[8], b[9], address, rate, hsa);
    }

    /// <summary>A PROFINET IO system: a 14-byte head with 16#0E0C and the type of an Ethernet interface, at byte 18 the
    /// count of IO systems and at byte 20 the number (little-endian); the devices are records with the device number, the IP
    /// address and the device name (length and text).</summary>
    public static Mc7SdbIoSystem? IoSystem(Mc7Block sdb)
    {
        var b = Body(sdb);
        if (b.Length < 24 || b[0] != 0x0E || b[1] != 0x0C || U16(b, 18) != 1) return null;
        int number = Le16(b, 20);
        if (number is < 100 or > 115) return null;
        var devices = new List<Mc7SdbIoDevice>();
        for (int o = 22; o + 10 <= b.Length; o++)
        {
            // IP address, name length (2 bytes), name
            int n = U16(b, o + 4);
            if (n is < 1 or > 240 || o + 6 + n > b.Length || o < 8) continue;
            var name = b.Slice(o + 6, n);
            if (!IsName(name) || b[o] == 0 || (o + 6 + n < b.Length && b[o + 6 + n] != 0)) continue;
            int device = U16(b, o - 8);
            if (device is < 1 or > 2047) continue;
            devices.Add(new Mc7SdbIoDevice(device, $"{b[o]}.{b[o + 1]}.{b[o + 2]}.{b[o + 3]}", Encoding.ASCII.GetString(name)));
            o += 5 + n;
        }
        return new Mc7SdbIoSystem(number, devices);
    }

    /// <summary>PROFINET device names: lower case letters, digits, hyphen and dot.</summary>
    static bool IsName(ReadOnlySpan<byte> s)
    {
        if (s.Length == 0 || s[0] is < (byte)'a' or > (byte)'z') return false;
        foreach (var c in s)
            if (c is not ((>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'-' or (byte)'.'))
                return false;
        return true;
    }

    static IEnumerable<(int Tag, byte[] Value)> Items(ReadOnlySpan<byte> b, int start, int end)
    {
        var list = new List<(int, byte[])>();
        end = Math.Min(end, b.Length);
        for (int o = start; o + 4 <= end;)
        {
            int tag = Le16(b, o), n = Le16(b, o + 2);
            if (o + 4 + n > end) break;
            list.Add((tag, b.Slice(o + 4, n).ToArray()));
            o += 4 + n;
        }
        return list;
    }

    static string Ascii(ReadOnlySpan<byte> b, int n)
    {
        n = Math.Min(n, b.Length);
        var s = b[..n];
        int end = s.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end >= 0 ? s[..end] : s);
    }

    /// <summary>The transmission rate of a PROFIBUS baud rate code.</summary>
    public static string? BaudRate(int code) => code switch
    {
        0 => "9.6 kbit/s",
        1 => "19.2 kbit/s",
        2 => "93.75 kbit/s",
        3 => "187.5 kbit/s",
        4 => "500 kbit/s",
        6 => "1.5 Mbit/s",
        7 => "3 Mbit/s",
        8 => "6 Mbit/s",
        9 => "12 Mbit/s",
        10 => "31.25 kbit/s",
        11 => "45.45 kbit/s",
        _ => null,
    };
}
