namespace OpenPEData;

/// <summary>
/// The hardware configuration of an S7-1200 or S7-1500 CPU as the project holds it for loading: made when the project is
/// compiled, in the format of the CPU. <c>TiaProject.GetHardwareLoadData</c> reads it from a project and
/// <c>HardwareConfiguration.FromLoadData</c> decodes it.
/// </summary>
public sealed class HardwareLoadData
{
    internal HardwareLoadData(string station, string cpu)
    {
        Station = station;
        Cpu = cpu;
    }

    /// <summary>The name of the station.</summary>
    public string Station { get; }

    /// <summary>The name of the CPU.</summary>
    public string Cpu { get; }

    /// <summary>False when the project holds no load data for the CPU because its hardware was not compiled.</summary>
    public bool IsCompiled => Hardware.Count > 0;

    /// <summary>When the load data was made; later changes of the hardware are not in it.</summary>
    public DateTime? CompiledUtc { get; internal init; }

    /// <summary>
    /// The modules of the station that were added or changed after the load data was made. Changes of the CPU itself, of distributed
    /// devices and deleted modules are not recognized.
    /// </summary>
    public IReadOnlyList<string> ChangedModules { get; internal init; } = [];

    /// <summary>The object trees by their kind, each as the bytes that are loaded into the CPU.</summary>
    internal IReadOnlyList<byte[]> Hardware { get; init; } = [];

    internal IReadOnlyList<byte[]> Connections { get; init; } = [];

    internal IReadOnlyList<byte[]> Routing { get; init; } = [];

    internal IReadOnlyList<byte[]> Syslog { get; init; } = [];

    internal IReadOnlyList<byte[]> Certificates { get; init; } = [];

    /// <summary>The device descriptions in the project: file name and content.</summary>
    internal IReadOnlyList<(string Name, Func<byte[]> Read)> Descriptions { get; init; } = [];

    /// <summary>The names of the data blocks by their number.</summary>
    internal IReadOnlyDictionary<int, string> DataBlocks { get; init; } = new Dictionary<int, string>();

    internal IReadOnlyList<TechnologyBlock> TechnologyBlocks { get; init; } = [];

    /// <summary>The data block of a technology object with its start values in the notation of the program.</summary>
    internal sealed record TechnologyBlock(int Number, string Name, string TypeName, IReadOnlyList<(string Name, string Value)> Variables, IReadOnlyList<string> AssignedObjects);
}
