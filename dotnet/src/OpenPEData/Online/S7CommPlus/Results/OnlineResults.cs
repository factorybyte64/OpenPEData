namespace OpenPEData.Online.S7CommPlus;

/// <summary>Status of a CPU.</summary>
/// <param name="OperatingState">Operating state as text, e.g. "RUN" or "STOP".</param>
/// <param name="OrderNumber">Article number.</param>
/// <param name="SerialNumber">Serial number.</param>
/// <param name="Firmware">Firmware version, e.g. "V4.1.0".</param>
/// <param name="HardwareVersion">Hardware version.</param>
/// <param name="ProtectionLevel">Effective protection level of this connection, if the CPU reports it.</param>
/// <param name="LastCycle">Duration of the last program cycle.</param>
/// <param name="ShortestCycle">Shortest program cycle.</param>
/// <param name="LongestCycle">Longest program cycle.</param>
public sealed record PlcStatus(string OperatingState, string? OrderNumber, string? SerialNumber, string? Firmware,
    int? HardwareVersion, int? ProtectionLevel, TimeSpan? LastCycle, TimeSpan? ShortestCycle, TimeSpan? LongestCycle)
{
    /// <summary>True in RUN.</summary>
    public bool IsRunning => OperatingState.StartsWith("RUN", StringComparison.Ordinal);
}

/// <summary>A block in the CPU.</summary>
/// <param name="Type">OB, FB, FC, DB or UDT; other values are system objects.</param>
/// <param name="Number">Block number.</param>
/// <param name="Name">Block name.</param>
/// <param name="Comment">Block comment, if the CPU has one.</param>
public sealed record OnlineBlock(string Type, int Number, string Name, string? Comment);

/// <summary>A block read from the CPU.</summary>
/// <param name="Block">The block.</param>
/// <param name="Source">Source text, or null if it could not be created (see <paramref name="Error"/>).</param>
/// <param name="Error">Why there is no source text, e.g. a missing dictionary.</param>
/// <param name="IsKnowHowProtected">The block is know-how protected.</param>
public sealed record OnlineBlockSource(OnlineBlock Block, string? Source, string? Error, bool IsKnowHowProtected);

/// <summary>A variable of a data block or a PLC tag with its value.</summary>
/// <param name="Name">Name; for a data block the path below the block, e.g. "Motor.Speed".</param>
/// <param name="DataType">Data type, e.g. "Int".</param>
/// <param name="Address">Absolute address of a PLC tag, e.g. "%M10.0"; null for a data block variable.</param>
/// <param name="Value">Value as text, or null if it was not read.</param>
public sealed record OnlineVariable(string Name, string DataType, string? Address, string? Value)
{
    /// <summary>Key of a PLC tag in its tag table.</summary>
    internal string? Key { get; init; }

    /// <summary>Tag table of a PLC tag; null when it is not known.</summary>
    internal string? Table { get; init; }

    /// <summary>Comment of a PLC tag; null when it has none.</summary>
    internal string? Comment { get; init; }
}

/// <summary>The values of a data block.</summary>
/// <param name="Block">The data block.</param>
/// <param name="Variables">All elementary variables in declaration order.</param>
/// <param name="Problems">Variables that could not be decoded.</param>
public sealed record OnlineDbValues(OnlineBlock Block, IReadOnlyList<OnlineVariable> Variables, IReadOnlyList<string> Problems);

/// <summary>An entry of the diagnostic buffer.</summary>
/// <param name="Index">Position in the buffer, 1 = newest.</param>
/// <param name="TimestampUtc">Time of the event (UTC).</param>
/// <param name="EventId">Event id.</param>
/// <param name="IsIncoming">True for an incoming event, false for an outgoing one.</param>
/// <param name="Category">Kind of event, e.g. "Info" or "CPU error".</param>
/// <param name="Text">Event text; "Event 16#xxxx" for an id without a known text.</param>
/// <param name="Details">Decoded parameters of the event.</param>
public sealed record DiagnosticEntry(int Index, DateTime TimestampUtc, int EventId, bool IsIncoming, string Category,
    string Text, IReadOnlyList<string> Details);

/// <summary>A value that <see cref="S7CommPlusConnection.WatchAsync"/> reports.</summary>
/// <param name="Name">The variable as it was requested, with the member path for structures.</param>
/// <param name="Value">Value as text; null together with <paramref name="Error"/>.</param>
/// <param name="TimestampUtc">Time stamp of the CPU (UTC), if the CPU sent one.</param>
/// <param name="Error">Access error of the CPU for this variable.</param>
public sealed record OnlineValueChange(string Name, string? Value, DateTime? TimestampUtc, string? Error);

/// <summary>Result of writing one variable.</summary>
/// <param name="Name">The variable.</param>
/// <param name="Error">Null if the CPU accepted the value, else its error code as text.</param>
public sealed record OnlineWriteResult(string Name, string? Error)
{
    /// <summary>True if the CPU accepted the value.</summary>
    public bool Succeeded => Error is null;
}

/// <summary>A value that <see cref="S7CommPlusConnection.ReadValuesAsync"/> reads.</summary>
/// <param name="Name">The variable as it was requested, with the member path for a structure.</param>
/// <param name="DataType">Data type, e.g. "Int" or "Array[1..10] of Int"; empty if the variable was not found.</param>
/// <param name="Value">Numbers, <c>bool</c> and strings as the .NET type, an array as an array of it (e.g. <c>short[]</c>);
/// dates, times and other types as text in the notation of the block editors. Null together with <paramref name="Error"/>.</param>
/// <param name="Error">Why the value was not read; null on success.</param>
public sealed record OnlineValue(string Name, string DataType, object? Value, string? Error)
{
    internal int Softdatatype { get; init; }

    /// <summary>True if the value was read.</summary>
    public bool Succeeded => Error is null;

    /// <summary>The value as text in the notation of the block editors, e.g. "TRUE", "16#00FF" or "[1, 2, 3]".</summary>
    public string? Text => Value is null ? null : Values.WireValue.Format(Value, Softdatatype);
}

/// <summary>The values of one reading of <see cref="S7CommPlusConnection.PollValuesAsync"/> or
/// <see cref="S7CommPlusPoller"/>. They are read over one or more cycles of the CPU, so they need not come from the same
/// cycle.</summary>
/// <param name="Number">Running number of the reading, from 1.</param>
/// <param name="TimestampUtc">Time of this computer when the values had arrived (UTC); the CPU sends none.</param>
/// <param name="Duration">Time the reading took.</param>
/// <param name="Values">The values in the order of the requested variables.</param>
public sealed record OnlineSample(long Number, DateTime TimestampUtc, TimeSpan Duration, IReadOnlyList<OnlineValue> Values);
