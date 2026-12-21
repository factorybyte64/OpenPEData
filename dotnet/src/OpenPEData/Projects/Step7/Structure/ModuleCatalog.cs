using System.Globalization;
using System.Text;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>What the catalog knows of an object type: order number, firmware version, short name and catalog class.</summary>
internal sealed record CatalogEntry(string OrderNumber, string Firmware, string ShortName, string ClassName = "", bool FailSafe = false);

/// <summary>The hardware catalog: the tables only store an object type number per module. The project keeps a copy of
/// the catalog entries it uses (Global\S7hMetaData.umf, a text file of sections with ObjType, MLFB, FW_VERSION and
/// SHORTNAME). A type the project does not describe is given by its number.</summary>
internal sealed class ModuleCatalog
{
    private readonly Dictionary<int, CatalogEntry> _project;

    private ModuleCatalog(Dictionary<int, CatalogEntry> project) => _project = project;

    public static ModuleCatalog Read(string projectFolder)
    {
        var project = new Dictionary<int, CatalogEntry>();
        try
        {
            if (ProjectFiles.Find(projectFolder, "Global", "S7hMetaData.umf") is { } file)
                ReadMetaData(Encoding.Latin1.GetString(SharedFile.ReadAllBytes(file)), project);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the modules are given by their type number
        }
        return new ModuleCatalog(project);
    }

    public CatalogEntry? Get(int type) => _project.GetValueOrDefault(type);

    /// <summary>Keys that mark a fail-safe type: F-module, F-CPU (coded processing), fail-safe slave. FAIL_SAVE_ABLE is the
    /// PROFIBUS DP "fail safe" mode of outputs, not safety.</summary>
    private static readonly string[] FailSafeKeys = ["F_BAUGRUPPE", "CAPABLE_FAILSAFE", "CAPABLE_FAILSAFE_CODEDPROC"];

    private static bool Flag(string? value)
    {
        if (value is null)
            return false;
        var v = value.Split(';', '\t', ' ')[0];
        return v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) && h != 0
            : long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) && d != 0;
    }

    /// <summary>Reads the sections of the meta data file. A section inherits SHORTNAME, FW_VERSION and the fail-safe keys
    /// from its basetype.</summary>
    internal static void ReadMetaData(string text, Dictionary<int, CatalogEntry> result)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var bases = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        string? currentName = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == ';')
                continue;
            if (line[0] == '[')
            {
                var end = line.IndexOf(']');
                if (end < 0)
                    continue;
                currentName = line[1..end];
                if (!sections.TryGetValue(currentName, out current))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections[currentName] = current;
                    bases[currentName] = [];
                }
                continue;
            }
            var eq = line.IndexOf('=');
            if (current is null || currentName is null || eq <= 0)
                continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (key.Equals("basetype", StringComparison.OrdinalIgnoreCase))
                bases[currentName].Add(value);
            else
                current.TryAdd(key, value);
        }

        string? Inherited(string name, string key, int depth)
        {
            if (depth > 30 || !sections.TryGetValue(name, out var s))
                return null;
            if (s.TryGetValue(key, out var v))
                return v;
            // "<section>_ALT" holds further keys of a section
            if (sections.TryGetValue(name + "_ALT", out var alt) && alt.TryGetValue(key, out var a))
                return a;
            foreach (var b in bases[name])
                if (Inherited(b, key, depth + 1) is { } found)
                    return found;
            return null;
        }

        foreach (var (name, s) in sections)
        {
            if (!s.TryGetValue("ObjType", out var t) || !int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
                continue;
            var order = s.GetValueOrDefault("MLFB") ?? "";
            result.TryAdd(type, new CatalogEntry(order, order.Length > 0 ? Inherited(name, "FW_VERSION", 0) ?? "" : "",
                Inherited(name, "SHORTNAME", 0) ?? "", name, FailSafeKeys.Any(k => Flag(Inherited(name, k, 0)))));
        }
    }
}
