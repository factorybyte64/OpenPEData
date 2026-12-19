using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Tia;

/// <summary>Which saved state of the project was read (<see cref="TiaProject.GetReadState"/>, command line --state).</summary>
public sealed class ReadState
{
    internal ReadState(long? commitTicks, string? saveId, string? xrefExpected, string? xrefFile, bool hasXref, int uncommitted, long trailing)
    {
        SavedUtc = commitTicks is { } t && t >= DateTime.MinValue.Ticks && t <= DateTime.MaxValue.Ticks ? new DateTime(t, DateTimeKind.Utc) : null;
        SaveId = saveId;
        XrefSavepointId = xrefFile;
        XrefCurrent = hasXref && xrefExpected is not null ? xrefExpected == xrefFile : null;
        UncommittedRecords = uncommitted;
        TrailingBytes = trailing;
    }

    /// <summary>Time of the last commit in PEData.plf (UTC): the save that was read. Null without commit.</summary>
    public DateTime? SavedUtc { get; }

    /// <summary>Id of the last save in the project history (SaveCommit), if found.</summary>
    public string? SaveId { get; }

    /// <summary>savepointID of XRef\XRef.db; null without the file.</summary>
    public string? XrefSavepointId { get; }

    /// <summary>True if XRef.db belongs to the save that was read, false if it is older or newer; null if it cannot be
    /// told (no XRef.db or no savepoint in the project history).</summary>
    public bool? XrefCurrent { get; }

    /// <summary>Records behind the last commit that were left out (written by a save in progress).</summary>
    public int UncommittedRecords { get; }

    /// <summary>Bytes of an incomplete record at the end of PEData.plf that were left out.</summary>
    public long TrailingBytes { get; }

    /// <summary>True if nothing was left out: the files held one complete save.</summary>
    public bool IsComplete => UncommittedRecords == 0 && TrailingBytes == 0;

    /// <summary>The state as JSON (command line --state).</summary>
    public JsonObject ToJson() => new()
    {
        ["savedUtc"] = SavedUtc?.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture),
        ["saveId"] = SaveId,
        ["xrefSavepointId"] = XrefSavepointId,
        ["xrefCurrent"] = XrefCurrent,
        ["uncommittedRecords"] = UncommittedRecords,
        ["trailingBytes"] = TrailingBytes,
        ["complete"] = IsComplete,
    };
}
