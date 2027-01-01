namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Firmware version of the modules whose identification block does not hold it. TIA Portal stores a value for the
/// type of each module that is different for every article number and version, and some of the values also differ between the versions of
/// TIA Portal; the resource <c>module-versions.txt</c> lists the known ones.
/// </summary>
internal static class ModuleVersions
{
    const ulong TypeValue = HardwareObject.Extended | 1;

    static readonly Lazy<Dictionary<(string Order, string Value), string>> All = new(Load);

    /// <summary>The version, empty when the module has no type value or an unknown one.</summary>
    public static string Find(string orderNumber, Dictionary<ulong, string> moduleProperties) =>
        moduleProperties.TryGetValue(TypeValue, out string? value) ? All.Value.GetValueOrDefault((orderNumber, value), "") : "";

    /// <summary>Article number and version of a type value; empty when it is unknown or stands for more than one type.</summary>
    public static (string OrderNumber, string Firmware) FindType(string value) =>
        All.Value.Where(t => t.Key.Value == value).Take(2).ToList() is [var (key, version)] ? (key.Order, version) : ("", "");

    static Dictionary<(string, string), string> Load()
    {
        using var stream = typeof(ModuleVersions).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.module-versions.txt")
            ?? throw new InvalidOperationException("The table of the module versions is missing.");
        using var reader = new StreamReader(stream);
        var result = new Dictionary<(string, string), string>();
        while (reader.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#' && line.Split(' ') is [var a, var b, var version, var value]) // the article number has two words
                result.Add(($"{a} {b}", value), version);
        return result;
    }
}
