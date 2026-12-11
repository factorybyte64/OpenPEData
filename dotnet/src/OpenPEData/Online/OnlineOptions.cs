namespace OpenPEData.Online;

/// <summary>Options of <see cref="PlcConnection.ConnectAsync"/>. Without options a connection only reads.</summary>
public sealed record OnlineOptions
{
    /// <summary>TCP port of the CPU (default 102).</summary>
    public int Port { get; init; } = 102;

    /// <summary>Password of the access level or of the user; null for a CPU without protection.</summary>
    public string? Password { get; init; }

    /// <summary>User name for a CPU with user management; null or empty for an access level password.</summary>
    public string? UserName { get; init; }

    /// <summary>Time limit of connecting and of every single request (default 30 s).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Allow <see cref="PlcConnection.WriteValuesAsync"/>. Default false: writing throws
    /// <see cref="PlcOperationNotAllowedException"/>.</summary>
    public bool AllowWrite { get; init; }

    /// <summary>Allow <see cref="PlcConnection.SetOperatingStateAsync"/> (RUN/STOP). Default false: the call throws
    /// <see cref="PlcOperationNotAllowedException"/>.</summary>
    public bool AllowStateChange { get; init; }

    /// <summary>Folder with the zlib preset dictionaries of the block attributes, one file <c>&lt;dictid-hex&gt;.bin</c> per
    /// dictionary. The dictionaries are not part of this library. Without them <see cref="PlcConnection.ReadBlockSourceAsync"/>
    /// returns no source text (see <see cref="OnlineBlockSource.Error"/>); everything else works.</summary>
    public string? DictionaryPath { get; init; }
}

/// <summary>Operating state that <see cref="PlcConnection.SetOperatingStateAsync"/> requests.</summary>
public enum PlcOperatingState
{
    /// <summary>STOP.</summary>
    Stop = 1,

    /// <summary>RUN.</summary>
    Run = 3,
}
