using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Settings of a module that show in the number of its input and output bytes, such as the value status (quality information). The CPU
/// does not hold these settings themselves. The resource <c>value-status.txt</c> lists for each article number the numbers of input bytes
/// with and without value status, and for other settings the numbers of input and output bytes of each value. A line for one firmware
/// version (6ES7 .../V2.0) replaces the one for all versions; without values (-) this version does not have the setting.
/// </summary>
internal static class ValueStatus
{
    const string StatusId = "EnableValueStatus", SizeId = "InputOrOutputType";

    static readonly Lazy<ILookup<string, (string Id, Dictionary<string, string> Values)>> All = new(Load);

    static readonly Lazy<HashSet<(string, string)>> VersionDependent = new(() =>
        [.. All.Value.Where(g => g.Key.Contains('/')).SelectMany(g => g.Select(v => (g.Key[..g.Key.IndexOf('/')], v.Id)))]);

    /// <summary>Whether the number of input and output bytes of this module tells the setting.</summary>
    internal static bool Knows(string orderNumber, string id) => All.Value[orderNumber].Any(v => v.Id == id);

    /// <summary>Adds the settings that the number of input and output bytes is known to tell.</summary>
    public static void Decode(PObject o, string orderNumber, string firmware, List<HardwareParameter> parameters)
    {
        if (!o.Attributes.ContainsKey(Ids.Addresses)) return;
        long inputs = o.Member(Ids.Addresses, Ids.InputLength) ?? 0, outputs = o.Member(Ids.Addresses, Ids.OutputLength) ?? 0;
        var version = All.Value[orderNumber + "/" + firmware].ToList();
        foreach (var (id, values) in version.Concat(All.Value[orderNumber].Where(g => version.All(v => v.Id != g.Id))))
            if (values.TryGetValue(id == StatusId ? $"{inputs}" : $"{inputs}/{outputs}", out string? value) && !parameters.Any(p => p.Id == id))
            {
                var setting = ParameterTexts.Create("Module", id, value);
                if (id == SizeId) setting = setting with { Value = $"{inputs} and {outputs}" };
                // the versions of this module have different codes for the same lengths: without the version only the text is known
                parameters.Add(firmware.Length == 0 && VersionDependent.Value.Contains((orderNumber, id)) ? setting with { RawValue = "" } : setting);
            }
    }

    /// <summary>
    /// The status of the AS-i network, which an AS-i master puts into its input data: bits 4 to 7 of byte 16. The CPU holds only the
    /// addresses of the inputs. Known for the largest input area, 32 bytes.
    /// </summary>
    public static void AsiStatus(PObject o, string orderNumber, string firmware, List<HardwareParameter> parameters)
    {
        if (!orderNumber.StartsWith("3RK7 137-6SA00-0BC1", StringComparison.Ordinal) || !o.Attributes.ContainsKey(Ids.Addresses)) return;
        if (o.Member(Ids.Addresses, Ids.InputStart) is not { } start || o.Member(Ids.Addresses, Ids.InputLength) is not { } length) return;
        void Add(string id, string value) => parameters.Add(ParameterTexts.Create("Module", id, value));
        if (length is not (AsiInputs or AsiInputsWithoutStatus)) return;
        Add("LengthOfIORange", $"{length}");
        if (firmware is "" or "V1.0") return; // the first version has no such setting
        Add("StatusInfoActivate", length == AsiInputs ? "True" : "False");
        if (length != AsiInputs) return;
        Add("StatusInfoStartAddressByte", $"{start + AsiStatusByte}");
        Add("StatusInfoStartAddressBit", $"{AsiStatusBit}");
        foreach (var (name, i) in new[] { "DIAG", "CFGOK", "CM", "EFD" }.Select((name, i) => (name, i)))
            Add("StatusInfo" + name, $"{start + AsiStatusByte}.{AsiStatusBit + i}");
    }

    const int AsiInputs = 32, AsiInputsWithoutStatus = 16, AsiStatusByte = 16, AsiStatusBit = 4;

    static ILookup<string, (string, Dictionary<string, string>)> Load()
    {
        using var stream = typeof(ValueStatus).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.value-status.txt")
            ?? throw new InvalidOperationException("The table of the value status is missing.");
        using var reader = new StreamReader(stream);
        var result = new List<(string Order, string Id, Dictionary<string, string> Values)>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] w = line.Split(' '); // article number (two words), setting unless it is the value status, values
            result.Add(($"{w[0]} {w[1]}", w.Length > 3 ? w[2] : StatusId, (w[^1] == "-" ? [] : w[^1].Split(';')).Select(e => e.Split('=')).ToDictionary(e => e[0], e => e[1])));
        }
        return result.ToLookup(r => r.Order, r => (r.Id, r.Values));
    }
}
