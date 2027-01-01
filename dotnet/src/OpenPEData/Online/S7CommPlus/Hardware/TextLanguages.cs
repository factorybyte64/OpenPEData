using System.Globalization;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The project languages whose texts are in the CPU, and for which languages of the web server and of the display each of them is used.
/// They are part of the texts of the program, not of the hardware configuration.
/// </summary>
internal static class TextLanguages
{
    /// <summary>The object that holds the texts, one child for each language.</summary>
    public const uint Root = 0x72;

    public const uint Language = 4676, InterfaceLanguages = 4679;

    const string Group = "Multilingual support";

    /// <summary>The culture names of the project languages, in alphabetical order.</summary>
    public static IReadOnlyList<string> Cultures(IEnumerable<PObject> texts) =>
        [.. texts.SelectMany(t => t.Children).Select(o => o.Attributes.GetValueOrDefault(Language)?.Scalar as string)
            .OfType<string>().Where(c => c.Contains('-')).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>One entry for each project language; its raw value are the languages of the user interface, separated by commas.</summary>
    public static List<HardwareParameter> Read(IEnumerable<PObject> texts)
    {
        var result = new List<HardwareParameter>();
        foreach (var o in texts.SelectMany(t => t.Children).OrderBy(o => o.RelationId))
        {
            // the texts without a language have no culture name
            if (o.Attributes.GetValueOrDefault(Language)?.Scalar is not string culture || !culture.Contains('-')) continue;
            string[] used = o.Attributes.GetValueOrDefault(InterfaceLanguages)?.Items?.OfType<string>().Where(s => s.Length > 0).ToArray() ?? [];
            result.Add(new HardwareParameter(Group, $"Project language {Name(culture)}",
                used.Length == 0 ? "Loaded, not used for web server and display" : "Used for web server and display in " + string.Join(", ", used.Select(Name).Order(StringComparer.Ordinal)),
                "", $"ProjectLanguage[{culture}]", string.Join(',', used)));
        }
        return result;
    }

    /// <summary>Settings of the CPU that are not in its hardware configuration, at the module that has the web server.</summary>
    public static HardwareConfiguration WithCpuSettings(HardwareConfiguration configuration, List<HardwareParameter> settings)
    {
        if (settings.Count == 0) return configuration;
        bool done = false;
        return configuration with { Modules = [.. configuration.Modules.Select(m => done || !(done = IsCpu(m)) ? m : Cpu(m))] };

        HardwareModule Cpu(HardwareModule m)
        {
            var cpu = UserAccessSettings.WithLevel(m, settings);
            return cpu with { Parameters = [.. cpu.Parameters, .. settings] };
        }
    }

    static bool IsCpu(HardwareModule m) => m.WithSubmodules().Any(s => s.Parameters.Any(p => p.Id == "WebserverActivate"));

    internal static string Name(string culture)
    {
        try { return CultureInfo.GetCultureInfo(culture).EnglishName; }
        catch (CultureNotFoundException) { return culture; }
    }
}
