using System;

namespace OpenPEData.Online.S7Comm;

/// <summary>Options of <see cref="S7CommConnection.ConnectAsync"/>. Without options a connection only reads.</summary>
public sealed record S7CommOptions
{
    /// <summary>TCP port of the CPU or communication module (default 102).</summary>
    public int Port { get; init; } = 102;

    /// <summary>Rack of the CPU (default 0).</summary>
    public int Rack { get; init; }

    /// <summary>Slot of the CPU; null tries slot 2 (S7-300) and then slot 3 (S7-400).</summary>
    public int? Slot { get; init; }

    /// <summary>Kind of connection the CPU reserves for this client (default: programming device).</summary>
    public S7CommConnectionType ConnectionType { get; init; } = S7CommConnectionType.ProgrammingDevice;

    /// <summary>Password of the protection level; null for a CPU without protection. Sent right after connecting.</summary>
    public string? Password { get; init; }

    /// <summary>Time limit of connecting and of every single request (default 10 s).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Allow writing values to bit memory, data blocks and outputs (<see cref="S7CommConnection.WriteValuesAsync"/>).
    /// Default false: writing throws <see cref="OpenPEData.Online.PlcOperationNotAllowedException"/>.</summary>
    public bool AllowWrite { get; init; }

    /// <summary>Allow writing inputs and peripheral addresses (PE/PA), in addition to <see cref="AllowWrite"/>.</summary>
    public bool AllowInputAndPeripheryWrite { get; init; }

    /// <summary>Allow RUN/STOP, restarts and setting the clock (<see cref="S7CommConnection.SetOperatingStateAsync"/>,
    /// <see cref="S7CommConnection.SetClockAsync"/>).</summary>
    public bool AllowStateChange { get; init; }

    /// <summary>Allow downloading and deleting blocks, compressing the memory and copying RAM to ROM
    /// (<see cref="S7CommConnection.DownloadBlockAsync"/>, <see cref="S7CommConnection.DeleteBlockAsync"/>,
    /// <see cref="S7CommConnection.CompressMemoryAsync"/>, <see cref="S7CommConnection.CopyRamToRomAsync"/>).</summary>
    public bool AllowDownload { get; init; }

    /// <summary>Receives an entry for every write action, successful or not, before the call returns. Null: no record.
    /// <see cref="S7CommAuditLog.File"/> appends the entries to a file.</summary>
    public Action<S7CommAuditEntry>? Audit { get; init; }
}

/// <summary>Kind of connection resource a CPU reserves for the client.</summary>
public enum S7CommConnectionType
{
    /// <summary>Programming device (PG).</summary>
    ProgrammingDevice = 1,

    /// <summary>Operator panel (OP).</summary>
    OperatorPanel = 2,

    /// <summary>Basic S7 communication.</summary>
    Basic = 3,
}
