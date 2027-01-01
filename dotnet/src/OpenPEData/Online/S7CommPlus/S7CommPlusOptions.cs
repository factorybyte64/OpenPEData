namespace OpenPEData.Online.S7CommPlus;

/// <summary>Options of <see cref="S7CommPlusConnection.ConnectAsync"/>. Without options a connection only reads.</summary>
public sealed record S7CommPlusOptions
{
    /// <summary>TCP port of the CPU (default 102).</summary>
    public int Port { get; init; } = 102;

    /// <summary>Password of the access level or of the user; null for a CPU without protection.</summary>
    public string? Password { get; init; }

    /// <summary>User name for a CPU with user management; null or empty for an access level password.</summary>
    public string? UserName { get; init; }

    /// <summary>Time limit of connecting and of every single request (default 10 s).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Allow <see cref="S7CommPlusConnection.WriteValuesAsync"/>. Default false: writing throws
    /// <see cref="PlcOperationNotAllowedException"/>.</summary>
    public bool AllowWrite { get; init; }

    /// <summary>Allow <see cref="S7CommPlusConnection.SetOperatingStateAsync"/> (RUN/STOP). Default false: the call throws
    /// <see cref="PlcOperationNotAllowedException"/>.</summary>
    public bool AllowStateChange { get; init; }

    /// <summary>Folder with the zlib preset dictionaries of the block attributes, one file <c>&lt;dictid-hex&gt;.bin</c> per
    /// dictionary; null: the folder <c>dictionaries</c> next to the application, which the package fills.</summary>
    public string? DictionaryPath { get; init; }

    /// <summary>Folder with device descriptions (GSDML and GSD files, also in subfolders) that give the parameters of
    /// third-party devices their names in <see cref="S7CommPlusConnection.ReadHardwareConfigurationAsync"/>; null: raw bytes.</summary>
    public string? DeviceDescriptionPath { get; init; }
}

/// <summary>Operating state that <see cref="S7CommPlusConnection.SetOperatingStateAsync"/> requests.</summary>
public enum PlcOperatingState
{
    /// <summary>STOP.</summary>
    Stop = 1,

    /// <summary>RUN.</summary>
    Run = 3,
}
