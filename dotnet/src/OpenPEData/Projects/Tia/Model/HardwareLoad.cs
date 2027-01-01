using System.Globalization;
using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>
/// The compiled hardware configuration of the CPUs: LoadableHWConfigurationS7Data objects, whose parent is the CPU. Their name
/// tells the kind; more than one object can have the name of the hardware tree (one more for each communication module).
/// </summary>
internal sealed class HardwareLoad(ProjectModel m, string projectPath)
{
    const string LoadObject = "LoadableHWConfigurationS7Data";
    const string Tree = "ASO", ConnectionTable = "ASO_CONN", RoutingTables = "ASO_ROUTING", SyslogServers = "ASO_SYSLOG", CertificateStore = "ASO_PKI_ADVANCED";

    /// <summary>First byte of an object tree; the load data of a communication module begins otherwise.</summary>
    const byte StartOfObject = 0xA1;

    readonly Project p = m.P;

    public List<HardwareLoadData> Read()
    {
        var descriptions = Descriptions();
        var result = new List<HardwareLoadData>();
        foreach (var device in p.OfType("DeviceData"))
            foreach (var cpu in Py.Sorted(m.Sources(device, "LogicalContainer")))
                if (p.IsA(cpu, "S7ControllerTargetData") && IsPlus(cpu))
                    result.Add(Read(device, cpu, descriptions));
        return result;
    }

    /// <summary>S7-1200 and S7-1500 with their compact, drive and software controllers; other CPUs have no object trees.</summary>
    bool IsPlus(string cpu) => Loads(cpu).Any() ||
        (p.Attr(cpu, "IDeviceItemData", "OrderNumber") as string)?.Replace(" ", "") is { Length: > 7 } order && (order[4..6] is "21" or "51" || order[4..7] is "615" or "672");

    IEnumerable<string> Loads(string cpu) => m.Sources(cpu, "Parent").Where(k => p.TypeName(k) == LoadObject);

    HardwareLoadData Read(string device, string cpu, List<(string, Func<byte[]>)> descriptions)
    {
        var parts = new Dictionary<string, List<byte[]>>();
        DateTime? compiled = null;
        foreach (var k in Loads(cpu))
        {
            m.Cancellation.ThrowIfCancellationRequested();
            if (p.Name(k) is not (Tree or ConnectionTable or RoutingTables or SyslogServers or CertificateStore) || p.Attr(k, "ILoadableObjectS7", "BinaryData") is not byte[] raw) continue;
            var data = p.DecodeBlob(raw) ?? raw;
            if (data.Length == 0 || data[0] != StartOfObject) continue;
            string name = p.Name(k)!;
            if (!parts.TryGetValue(name, out var list)) parts[name] = list = [];
            list.Add(data);
            if (name == Tree && Time(k) is { } time && (compiled is null || time > compiled)) compiled = time;
        }
        return new HardwareLoadData(p.Name(device) ?? "", p.Name(cpu) ?? "")
        {
            CompiledUtc = compiled,
            ChangedModules = compiled is { } made ? Changed(device, p.Name(cpu), made) : [],
            Hardware = Part(Tree), Connections = Part(ConnectionTable), Routing = Part(RoutingTables), Syslog = Part(SyslogServers), Certificates = Part(CertificateStore),
            Descriptions = descriptions,
            DataBlocks = DataBlocks(cpu),
            TechnologyBlocks = new TechnologyValues(m).Read(cpu),
        };

        List<byte[]> Part(string name) => parts.GetValueOrDefault(name) ?? [];
    }

    /// <summary>
    /// The modules of the station that were added or changed later than the load data. Compiling gives a module the time of the load
    /// data at the latest. The CPU itself is left out: its time changes with the program as well.
    /// </summary>
    List<string> Changed(string device, string? cpuName, DateTime compiled)
    {
        var modules = new List<string>();
        var items = new List<(string Key, string Module)> { (device, "") }; // each with the module it belongs to
        var known = new HashSet<string> { device };
        for (int i = 0; i < items.Count; i++)
        {
            var (item, module) = items[i];
            foreach (var part in m.Incoming.GetValueOrDefault(item) ?? [])
            {
                if (part.Rel is not ("LogicalContainer" or "Parent" or "Container") || !p.IsA(part.Src, "DeviceItemData") || !known.Add(part.Src)) continue;
                bool cpu = IsCpu(part.Src) || p.Name(part.Src) == cpuName;
                string name = cpu ? "" : module.Length > 0 ? module : IsCpu(item) || p.Attr(part.Src, "IDeviceItemData", "OrderNumber") is string { Length: > 0 } ? p.Name(part.Src) ?? "" : "";
                items.Add((part.Src, name));
                if (name.Length > 0 && Time(part.Src) > compiled && !modules.Contains(name)) modules.Add(name);
            }
        }
        return modules;

        bool IsCpu(string k) => p.IsA(k, "S7ControllerTargetData") || m.Sources(k, "Container").Concat(m.Sources(k, "Parent")).Any(c => p.IsA(c, "S7ControllerTargetData"));
    }

    DateTime? Time(string k) => DateTime.TryParse(Py.Str(p.Attr(k, "ICoreAttributes", "ModifiedTime")), CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    Dictionary<int, string> DataBlocks(string cpu)
    {
        var result = new Dictionary<int, string>();
        foreach (var k in m.Sources(cpu, "Target"))
            if (Py.Eq(p.Attr(k, "IGeneralBlockSourceData", "BlockType"), "DB") && p.Attr(k, "IGeneralBlockSourceData", "Number") is { } number)
                result[(int)Py.Long(number)] = p.Name(k) ?? "";
        return result;
    }

    /// <summary>The device descriptions of AdditionalFiles/GSD, read when a device needs them.</summary>
    List<(string, Func<byte[]>)> Descriptions()
    {
        const string Folder = "AdditionalFiles/GSD/";
        string folder = File.Exists(projectPath) && !ProjectFiles.IsZip(projectPath) ? Path.GetDirectoryName(Path.GetFullPath(projectPath))! : projectPath;
        try
        {
            if (Directory.Exists(folder))
            {
                string gsd = Path.Combine(folder, "AdditionalFiles", "GSD");
                return Directory.Exists(gsd) ? [.. Directory.EnumerateFiles(gsd, "*", SearchOption.AllDirectories).Where(IsDescription)
                    .Select(f => (Path.GetFileName(f), (Func<byte[]>)(() => ProjectFiles.ReadAllShared(f))))] : [];
            }
            // an archive is open only while it is read
            using var z = ProjectFiles.OpenZip(projectPath);
            return [.. z.Entries.Where(e => e.FullName.Replace('\\', '/').StartsWith(Folder, StringComparison.OrdinalIgnoreCase) && IsDescription(e.FullName)).Select(e =>
            {
                string entry = e.FullName;
                return (Py.AfterLast(entry.Replace('\\', '/'), "/"), (Func<byte[]>)(() =>
                {
                    using var archive = ProjectFiles.OpenZip(projectPath);
                    return ProjectFiles.ReadEntry(archive.GetEntry(entry)!);
                }));
            })];
        }
        catch (IOException) { return []; }
    }

    static bool IsDescription(string file) => Path.GetExtension(file).ToLowerInvariant() is ".xml" or ".gsd" or ".gse" or ".gsg";
}
