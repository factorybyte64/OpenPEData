namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The type names of modules for which the CPU holds none even with access to them, only a placeholder or a former one, by article number.</summary>
internal static class ModuleNames
{
    static readonly Lazy<Dictionary<string, string>> Names = new(Load);

    /// <summary>Modules for which the CPU holds a former name or the one of another module.</summary>
    static readonly Dictionary<string, string> Renamed = new(StringComparer.Ordinal)
    {
        ["6AG1 193-6PA00-7AA0"] = "Server module SIPLUS",
        ["6AG1 522-5EH00-7AB0"] = "DQ 16x24...48VUC/125VDC/0.5A ST SIPLUS",
        ["6AG1 522-5FH00-7AB0"] = "DQ 16x230VAC/1A ST SIPLUS",
        ["6AG2 521-7EH00-4AB0"] = "DI 16x110VDC HF SIPLUS RAIL",
        ["6AG2 522-5EH00-4AB0"] = "DQ 16x110VDC ST SIPLUS RAIL",
        ["6ES7 132-6HC70-0BU0"] = "RQ 3x120VDC/230VAC/5A CO n.i. ST",
        ["6ES7 134-6PA00-0CU0"] = "AI EnergyMeter 480VAC/CT HF",
        ["6ES7 134-6PA01-0BD0"] = "AI EnergyMeter 400VAC ST",
        ["6ES7 134-6PA01-0BU0"] = "AI Energy Meter CT ST",
        ["6ES7 134-6PA01-0CU0"] = "AI Energy Meter CT HF",
        ["6ES7 134-6PA20-0BD0"] = "AI EnergyMeter 480VAC ST",
        ["6ES7 134-6PA20-0CU0"] = "AI EnergyMeter 480VAC/RC HF",
        ["6ES7 134-6PA21-0BU0"] = "AI Energy Meter RC ST",
        ["6ES7 134-6PA21-0CU0"] = "AI Energy Meter RC HF",
        ["6ES7 155-5AA00-0AA0"] = "IM 155-5 PN BA",
        ["6ES7 155-5AA00-0AC0"] = "IM 155-5 PN HF",
        ["6ES7 155-6AU01-0CN0"] = "IM 155-6 PN/2 HF",
        ["6ES7 522-5EH00-0AB0"] = "DQ 16x24...48VUC/125VDC/0.5A ST",
        ["6ES7 522-5FH00-0AB0"] = "DQ 16x230VAC/1A ST",
        ["6ES7 523-1BL00-0AA0"] = "DI 16x24VDC / DQ 16x24VDC/0.5A BA",
    };

    /// <summary>The name the CPU gives, or the known one when that is empty or a placeholder.</summary>
    public static string Find(string name, string orderNumber) =>
        name is "" or "undefined" || name.EndsWith("_TypeName", StringComparison.Ordinal) ? OfType(orderNumber) : Renamed.GetValueOrDefault(orderNumber) ?? Siplus(name, orderNumber);

    /// <summary>Many modules of the SIPLUS series have in the CPU the name of the module they are derived from.</summary>
    static string Siplus(string name, string orderNumber)
    {
        if (name.Contains("SIPLUS", StringComparison.Ordinal)) return name;
        string series = orderNumber.StartsWith("6AG1 ", StringComparison.Ordinal) ? " SIPLUS" : orderNumber.StartsWith("6AG2 ", StringComparison.Ordinal) ? " SIPLUS RAIL" : "";
        return series.Length > 0 ? name.TrimEnd() + series : name;
    }

    /// <summary>The start of the article number of the standard type a SIPLUS module is derived from; any other article number is returned as it is.</summary>
    public static string StandardType(string orderNumber) =>
        orderNumber.StartsWith("6AG1 ", StringComparison.Ordinal) || orderNumber.StartsWith("6AG2 ", StringComparison.Ordinal) ? "6ES7 " + orderNumber[5..] : orderNumber;

    /// <summary>The type name of an article number, empty when it is unknown.</summary>
    public static string OfType(string orderNumber) => Renamed.GetValueOrDefault(orderNumber) ?? Names.Value.GetValueOrDefault(orderNumber) ?? OfDerived(orderNumber);

    /// <summary>The name of a SIPLUS module after the one it is derived from: the same article number up to the last group.</summary>
    static string OfDerived(string orderNumber)
    {
        const int Series = 5, Last = 14; // "6AG1 ", "540-1AB00"
        if (orderNumber.Length <= Last || !orderNumber.StartsWith("6AG", StringComparison.Ordinal)) return "";
        string type = "6ES7 " + orderNumber[Series..Last] + "-";
        return Names.Value.FirstOrDefault(n => n.Key.StartsWith(type, StringComparison.Ordinal)).Value is { } name ? Siplus(name, orderNumber) : "";
    }

    static Dictionary<string, string> Load()
    {
        using var stream = typeof(ModuleNames).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.module-names.txt")
            ?? throw new InvalidOperationException("The table of the module names is missing.");
        using var reader = new StreamReader(stream);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#' && line.Split(' ', 3) is [var a, var b, var name]) // the article number has two words
                result.Add($"{a} {b}", name);
        return result;
    }
}
