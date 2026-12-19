using System;
using System.Collections.Generic;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Diagnostics;

/// <summary>
/// PROFINET interface state read as PROFINET record 0xF841 (PDRealData) via the interface object
/// (RID 0x40, address path {2371, 0xF841}); the content is standard IEC 61158-6-10 block coding.
/// Parsed blocks: 0x0240 PDInterfaceDataReal (station name, MAC, IP) and 0x020F PDPortDataReal
/// (port name, peer, MAU type, link state).
/// </summary>
internal sealed class PnInterfaceInfo
{
    public string? StationName { get; private set; }
    public string? Mac { get; private set; }
    public string? Ip { get; private set; }
    public string? Mask { get; private set; }
    public string? Gateway { get; private set; }
    public List<PnPort> Ports { get; } = new();

    public static PnInterfaceInfo Parse(byte[] rec)
    {
        var info = new PnInterfaceInfo();
        info.Walk(rec, 0, rec.Length);
        return info;
    }

    private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];
    private static string IpText(byte[] b, int o) => $"{b[o]}.{b[o + 1]}.{b[o + 2]}.{b[o + 3]}";
    private static int Align4(int start, int pos) => start + ((pos - start + 3) & ~3);

    private void Walk(byte[] b, int pos, int end)
    {
        while (pos + 6 <= end)
        {
            int type = U16(b, pos), len = U16(b, pos + 2), blockEnd = pos + 4 + len;
            if (blockEnd > end || len < 2) break;
            try
            {
                switch (type)
                {
                    case 0x0400: Walk(b, pos + 4 + 2 + 2 + 4 + 2 + 2, blockEnd); break;   // MultipleBlockHeader: API, slot, subslot, blocks
                    case 0x0240: ParseInterface(b, pos); break;
                    case 0x020F: ParsePort(b, pos); break;
                }
            }
            catch (IndexOutOfRangeException) { /* tolerate unexpected lengths */ }
            pos = blockEnd;
        }
    }

    private void ParseInterface(byte[] b, int start)
    {
        int p = start + 6;
        int n = b[p++];
        StationName = Encoding.ASCII.GetString(b, p, n);
        p = Align4(start, p + n);
        Mac = BitConverter.ToString(b, p, 6);
        p = Align4(start, p + 6);
        Ip = IpText(b, p); Mask = IpText(b, p + 4); Gateway = IpText(b, p + 8);
    }

    private void ParsePort(byte[] b, int start)
    {
        int p = start + 6 + 2;
        int slot = U16(b, p), subslot = U16(b, p + 2);
        p += 4;
        int n = b[p++];
        var port = new PnPort { Slot = slot, Subslot = subslot, Name = Encoding.ASCII.GetString(b, p, n) };
        p += n;
        int peers = b[p++];
        p = Align4(start, p);
        for (int i = 0; i < peers; i++)
        {
            int lp = b[p++]; string peerPort = Encoding.ASCII.GetString(b, p, lp); p += lp;
            int ls = b[p++]; string peerStation = Encoding.ASCII.GetString(b, p, ls); p += ls;
            p = Align4(start, p);
            p += 4;                                                        // line delay
            string mac = BitConverter.ToString(b, p, 6); p += 6;
            p = Align4(start, p);
            port.Peers.Add($"{peerStation} / {peerPort} ({mac})");
        }
        port.MauType = U16(b, p); p += 2;
        p = Align4(start, p);
        p += 8;                                                            // domain + multicast boundary
        port.LinkState = U16(b, p);
        Ports.Add(port);
    }
}

internal sealed class PnPort
{
    public int Slot { get; init; }
    public int Subslot { get; init; }
    public string Name { get; init; } = "";
    public int MauType { get; set; }
    public int LinkState { get; set; }
    public List<string> Peers { get; } = new();

    /// <summary>LinkState low byte = link (1 up, 2 down), high byte = port state (5 forwarding); seen: 0x0501 up, 0x0002 down.</summary>
    public bool LinkUp => (LinkState & 0xFF) == 1;

    public string MauText => MauType switch
    {
        0 => "-",
        0x05 => "TP 10 Mbps full duplex",
        0x0F => "TP 100 Mbps half duplex",
        0x10 => "TP 100 Mbps full duplex",
        0x1E => "TP 1000 Mbps full duplex",
        var m => $"MAU type {m}",
    };
}
