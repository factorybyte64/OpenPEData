using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Diagnostics;

/// <summary>Attribute ids used by the online diagnostics (found by capturing TIA "Online &amp; diagnostics").</summary>
internal static class DiagIds
{
    public const uint HwConfigurationRid = 0x2;      // Explore root of the hardware tree
    public const uint AlarmSubsystemRid = 0x8;       // active alarms (Explore with request id 2667)
    public const uint AlarmExploreRequest = 2667;
    public const uint DiagBufferRid = 0x9;           // "ASLog"
    public const uint CpuRid = 0x31;                 // CPU (rel 2270 → hardware objects TIA polls)
    public const uint CpuModuleRid = 0x32;           // CPU module: LEDs, work memory
    public const uint CardReaderRid = 0x33;          // load memory
    public const uint CpuExecUnitRid = 0x34;         // operating state, cycle times
    public const uint PnInterfaceRid = 0x40;         // PROFINET interface X1

    public const uint Name = 233;
    public const uint StateInfo = 2237;              // struct 0xD99
    public const uint DisplayState = 2259;           // 5 = ok, 4 = fault (presumed aggregated state)
    public const uint SubordinateState = 4633;
    public const uint HwIdentifier = 4014;           // struct 0xFD7, member 4061 = hardware identifier
    public const uint Identification = 3753;         // I&amp;M blob (order number, serial, version)
    public const uint PnRecord = 2371;               // read a PROFINET record: path {2371, index}

    public const uint DiagBuffer = 2447, DiagBufferCount = 2497, DiagBufferRetainCount = 2446, DiagBufferChangeCounter = 3693;
    public const uint Leds = 3701, ModeSelector = 4570;
    public const uint LoadMemTotal = 2116, LoadMemUsed = 2117;
    public const uint RetainTotal = 2416, RetainUsed = 2417;
    public const uint CodeWorkTotal = 4554, DataWorkTotal = 4555, DataWorkUsed = 4556, CodeWorkUsed = 4557;
}

/// <summary>One object of the hardware tree (station, device, module, submodule, port …).</summary>
internal sealed class HwNode
{
    public uint RelId { get; init; }
    public uint ClassId { get; init; }
    public string Name { get; init; } = "";
    public HwNode? Parent { get; set; }
    public List<HwNode> Children { get; } = new();

    /// <summary>State struct 0xD99 (attribute 2237); null if the object has none.</summary>
    public ModuleState? State { get; init; }
    public int? DisplayState { get; init; }
    public int? SubordinateState { get; init; }
    public int? HardwareId { get; init; }
    public ModuleIdent? Ident { get; set; }

    /// <summary>True when the object reports a problem of its own (maintenance state ≠ 0 or IO state ≠ good).</summary>
    public bool HasFault => State is { } s && (s.MaintenanceState != 0 || (s.IoState & ~1) != 0);

    public IEnumerable<HwNode> Descendants() => Children.SelectMany(c => c.Descendants().Prepend(c));

    internal static HwNode FromObject(PObject o, HwNode? parent)
    {
        o.Attributes.TryGetValue(DiagIds.Name, out var name);
        o.Attributes.TryGetValue(DiagIds.StateInfo, out var st);
        o.Attributes.TryGetValue(DiagIds.DisplayState, out var ds);
        o.Attributes.TryGetValue(DiagIds.SubordinateState, out var ss);
        o.Attributes.TryGetValue(DiagIds.HwIdentifier, out var hw);
        var n = new HwNode
        {
            RelId = o.RelationId,
            ClassId = o.ClassId,
            Name = (name?.Scalar as string)?.Trim() ?? "",
            Parent = parent,
            State = st?.Members is { } m ? ModuleState.From(m) : null,
            DisplayState = ds?.Scalar is null ? null : Convert.ToInt32(ds.Scalar),
            SubordinateState = ss?.Scalar is null ? null : Convert.ToInt32(ss.Scalar),
            HardwareId = hw?.Members is { } hm && hm.TryGetValue(4061, out var h) && h.Scalar is not null ? Convert.ToInt32(h.Scalar) : null,
        };
        foreach (var c in o.Children) n.Children.Add(FromObject(c, n));
        return n;
    }
}

/// <summary>
/// Struct 0xD99 (attribute 2237) of a hardware object. Field meaning follows the S7-1500 "DIS"
/// diagnostic state (GET_DIAG): healthy objects report 0 / 0 / 0x0001 / 0x8000.
/// </summary>
internal sealed record ModuleState(int MaintenanceState, uint ComponentStateDetail, int IoState, uint Extra, int OperatingState, byte[] AlarmInfo)
{
    internal static ModuleState From(Dictionary<uint, PValue> m)
    {
        long L(uint id) => m.TryGetValue(id, out var v) && v.Scalar is not null ? Convert.ToInt64(v.Scalar) : 0;
        return new ModuleState((int)L(3482), (uint)L(3483), (int)L(3484), (uint)L(3485), (int)L(3486),
            m.TryGetValue(3487, out var b) && b.Scalar is byte[] bb ? bb : Array.Empty<byte>());
    }

    /// <summary>MaintenanceState as documented for GET_DIAG (value 7 seen with "I/O data not available").</summary>
    public string MaintenanceText => MaintenanceState switch
    {
        0 => "good",
        1 => "disabled",
        2 => "maintenance required",
        3 => "maintenance demanded",
        4 => "error",
        5 => "not reachable / status unknown",
        7 => "I/O data not available",
        var x => $"state {x}",
    };

    /// <summary>IOState bits (GET_DIAG): 0 good, 1 disabled, 2 maint. required, 3 maint. demanded, 4 error, 5 not available, 7 I/O not available.</summary>
    public string IoStateText
    {
        get
        {
            var parts = new List<string>();
            string[] names = { "good", "disabled", "maintenance required", "maintenance demanded", "error", "not available", "qualified", "I/O not available" };
            for (int i = 0; i < names.Length; i++) if ((IoState & (1 << i)) != 0) parts.Add(names[i]);
            int rest = IoState & ~0xFF;
            if (rest != 0) parts.Add($"0x{rest:X4}");
            return parts.Count == 0 ? "-" : string.Join(", ", parts);
        }
    }
}

/// <summary>Identification (attribute 3753): order number, serial number, hardware and firmware version.</summary>
internal sealed record ModuleIdent(string OrderNumber, string SerialNumber, int? Hardware, string? Firmware)
{
    public static ModuleIdent? Parse(byte[]? ib)
    {
        if (ib is null || ib.Length < 28) return null;
        string order = Encoding.ASCII.GetString(ib, 8, 20).Trim();
        int serEnd = Array.IndexOf(ib, (byte)0, 28);
        if (serEnd < 0) serEnd = ib.Length;
        string serial = Encoding.ASCII.GetString(ib, 28, serEnd - 28).Trim();
        int v = Array.IndexOf(ib, (byte)'V', serEnd);
        string? fw = null; int? hw = null;
        if (v > 0 && v + 3 < ib.Length) { fw = $"V{ib[v + 1]}.{ib[v + 2]}.{ib[v + 3]}"; hw = ib[v - 1]; }
        return new ModuleIdent(order, serial, hw, fw);
    }
}

/// <summary>Memory area usage in bytes.</summary>
internal sealed record MemoryArea(string Name, long Total, long Used)
{
    public long Free => Total - Used;
    public double Percent => Total > 0 ? 100.0 * Used / Total : 0;
}

/// <summary>
/// LEDs and memory of the CPU. LED struct 0xE79 (RID 0x32 attribute 3701): 3700 RUN/STOP, 3696 ERROR,
/// 3697 MAINT, 3698 a fourth LED (0 = not present on the 1512SP). Values as the LED instruction:
/// 0 not present, 1 off, 2 colour 1 on, 3 colour 2 on, 4 colour 1 flashing, 5 colour 2 flashing,
/// 6 colours 1/2 alternating (RUN/STOP: colour 1 green, colour 2 yellow; ERROR: red).
/// Verified on the 1512SP: RUN = 2, STOP = 3, startup = 6, pending fault → ERROR 4, MAINT off = 1.
/// </summary>
internal sealed record CpuDiagInfo(Dictionary<uint, int> Leds, int ModeSelector, MemoryArea LoadMemory, MemoryArea CodeWork, MemoryArea DataWork, MemoryArea Retain)
{
    public static readonly (uint id, string name, string c1, string c2)[] LedNames =
    {
        (3700, "RUN/STOP", "green", "yellow"), (3696, "ERROR", "red", "red"), (3697, "MAINT", "yellow", "yellow"), (3698, "LED 4", "", ""),
    };

    public static string LedText(int v, string c1, string c2) => v switch
    {
        0 => "not present",
        1 => "off",
        2 => $"{c1} on",
        3 => $"{c2} on",
        4 => $"{c1} flashing",
        5 => $"{c2} flashing",
        6 => $"{c1}/{c2} flashing",
        _ => $"state {v}",
    };
}
