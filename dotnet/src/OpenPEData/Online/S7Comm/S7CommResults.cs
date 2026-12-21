using System;
using System.Collections.Generic;

namespace OpenPEData.Online.S7Comm;

/// <summary>A system status list part (SZL) as the CPU returns it: ID, index and the data records.</summary>
public sealed record S7CommSzl(int Id, int Index, int RecordLength, IReadOnlyList<byte[]> Records);

/// <summary>CPU family, recognized from the order number.</summary>
public enum S7CommFamily
{
    /// <summary>Not recognized (for example a simulation or a PC-based controller).</summary>
    Other,

    /// <summary>S7-300.</summary>
    S7_300,

    /// <summary>S7-400.</summary>
    S7_400,

    /// <summary>CPU of the ET 200 distributed I/O.</summary>
    Et200Cpu,

    /// <summary>PC-based controller WinAC.</summary>
    WinAc,

    /// <summary>S7-1200 (S7comm only with PUT/GET).</summary>
    S7_1200,

    /// <summary>S7-1500 (S7comm only with PUT/GET).</summary>
    S7_1500,
}

/// <summary>Functions a connection offers for the family of the CPU.</summary>
[Flags]
public enum S7CommCapabilities
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Status of the CPU (operating state, protection, identification, LEDs, cycle, memory).</summary>
    Status = 1,

    /// <summary>Reading values by address.</summary>
    Values = 2,

    /// <summary>Block list and head data of blocks.</summary>
    Blocks = 4,

    /// <summary>Upload of blocks.</summary>
    Upload = 8,

    /// <summary>Diagnostic buffer and module states.</summary>
    Diagnostics = 16,
}

/// <summary>State of one LED of the CPU.</summary>
public sealed record S7CommLed(string Name, bool On, bool Flashing);

/// <summary>Memory area of the CPU in bytes; null where the CPU does not report it.</summary>
public sealed record S7CommMemory(string Name, long? Size, long? Used, long? LargestFree);

/// <summary>An operating state read by <see cref="S7CommConnection.WatchOperatingStateAsync"/>.</summary>
public sealed record S7CommStateChange
{
    /// <summary>Local time of the reading.</summary>
    public DateTime Time { get; init; }

    /// <summary>RUN, STOP, STARTUP, HALT or another state as text.</summary>
    public string OperatingState { get; init; } = "";

    /// <summary>Position of the mode selector, when the CPU reports it.</summary>
    public string? ModeSelector { get; init; }

    /// <summary>The operating state before; null for the first reading.</summary>
    public string? Previous { get; init; }
}

/// <summary>Status of the CPU, collected from several system status lists. A value the CPU does not report is null.</summary>
public sealed record S7CommStatus
{
    /// <summary>RUN, STOP, STARTUP, HALT or another state as text.</summary>
    public string OperatingState { get; init; } = "";

    /// <summary>Position of the mode selector: RUN, RUN-P, STOP or MRES.</summary>
    public string? ModeSelector { get; init; }

    /// <summary>Protection level in effect (1 = no protection, 2 = write protection, 3 = read/write protection).</summary>
    public int? ProtectionLevel { get; init; }

    /// <summary>Protection level set in the hardware configuration.</summary>
    public int? ConfiguredProtectionLevel { get; init; }

    /// <summary>Order number of the module.</summary>
    public string? OrderNumber { get; init; }

    /// <summary>Hardware version (module identification).</summary>
    public string? HardwareVersion { get; init; }

    /// <summary>Firmware version as Vx.y.z.</summary>
    public string? Firmware { get; init; }

    /// <summary>Name of the automation system (station).</summary>
    public string? StationName { get; init; }

    /// <summary>Name of the module.</summary>
    public string? ModuleName { get; init; }

    /// <summary>Module type name.</summary>
    public string? ModuleType { get; init; }

    /// <summary>Plant designation.</summary>
    public string? PlantDesignation { get; init; }

    /// <summary>Location designation.</summary>
    public string? Location { get; init; }

    /// <summary>Serial number of the module.</summary>
    public string? SerialNumber { get; init; }

    /// <summary>Serial number of the memory card.</summary>
    public string? MemoryCardSerialNumber { get; init; }

    /// <summary>CPU family from the order number.</summary>
    public S7CommFamily Family { get; init; }

    /// <summary>Clock of the CPU (local time of the CPU).</summary>
    public DateTime? Clock { get; init; }

    /// <summary>Cycle time of OB 1 in ms: last, shortest and longest since the last startup.</summary>
    public int? CycleTimeMs { get; init; }

    /// <summary>Shortest cycle time of OB 1 in ms.</summary>
    public int? MinCycleTimeMs { get; init; }

    /// <summary>Longest cycle time of OB 1 in ms.</summary>
    public int? MaxCycleTimeMs { get; init; }

    /// <summary>LEDs of the CPU.</summary>
    public IReadOnlyList<S7CommLed> Leds { get; init; } = [];

    /// <summary>Work and load memory.</summary>
    public IReadOnlyList<S7CommMemory> Memory { get; init; } = [];

    /// <summary>PDU length of the connection.</summary>
    public int PduLength { get; init; }

    /// <summary>Lists the CPU did not answer, with the reason.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>Value read from an address of the CPU.</summary>
/// <param name="Address">Address as requested, e.g. <c>DB1.DBW4</c>, <c>MW10</c>, <c>IW2:INT</c>.</param>
/// <param name="Value">Formatted value; null on error.</param>
/// <param name="Bytes">Raw bytes as read; empty on error.</param>
/// <param name="Error">Why the address could not be read; null on success.</param>
public sealed record S7CommValue(string Address, string? Value, byte[] Bytes, string? Error);

/// <summary>One entry of the diagnostic buffer, newest first.</summary>
/// <param name="Index">Position in the buffer, 1 = newest.</param>
/// <param name="EventId">Event ID (16#xxxx).</param>
/// <param name="Timestamp">Time stamp of the CPU (local time of the CPU); null if not set.</param>
/// <param name="Text">Short text of the event; for events without a known text the ID.</param>
/// <param name="IsIncoming">True for an incoming event, false for an outgoing one, null where the class has no direction.</param>
/// <param name="Info">The ten additional information bytes as hex.</param>
public sealed record S7CommDiagnosticEntry(int Index, int EventId, DateTime? Timestamp, string Text, bool? IsIncoming, string Info);
