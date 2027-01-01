using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>What a hardware configuration holds but cannot be given in plain text, so that nobody takes the rest for the whole.</summary>
internal static class PlainTextGaps
{
    /// <summary>The end of every note.</summary>
    public const string Mark = "not in plain text";

    /// <summary>Modules whose settings were not compared with TIA Portal, by article number.</summary>
    static readonly (Regex OrderNumber, string What)[] Modules =
    [
        (Article("505-0RB"), "settings of the power supply"),
        (Article("155-6AU00-.HM"), "settings of the redundancy of the head module"),
        (Article("(513-1R|515-2R|517-3H|518-4J)"), "settings of the redundancy of the CPU"),
    ];

    static Regex Article(string number) => new(@"^6(ES7|AG\d) " + number, RegexOptions.CultureInvariant);

    public static List<string> Of(HardwareConfiguration c)
    {
        var result = new List<string>();
        // the CPU holds the name of its rack only
        foreach (var r in c.Racks.Where(r => r.OrderNumber.Length > 0))
            result.Add($"{r.Name}: whether the rack has an active backplane bus, {Mark}; the article number is the one of the mounting rail");
        foreach (var m in c.Modules) Module(m, "", result);
        foreach (var s in c.IoSystems)
        {
            Records(s.Name, s.Records, result);
            foreach (var d in s.Devices)
            {
                if (d.Rack is { OrderNumber.Length: 0 } rack && d.Modules.Any(m => m.OrderNumber.Contains(" 155-5", StringComparison.Ordinal)))
                    result.Add($"{d.Name}, {rack.Name}: type of the rack, {Mark}");
                if (ConnectionRecords.HasOtherConnection(d.Parameters)) result.Add($"{d.Name}: redundant connection to the IO controllers, {Mark}");
                Records(d.Name, d.Records, result);
                foreach (var m in d.Modules) Module(m, d.Name + ", ", result);
            }
        }
        foreach (var o in c.TechnologyObjects.Where(o => !TechnologyObjects.IsKnown(o.TypeName)))
            result.Add($"{o.Name} (DB{o.Number}): settings of this type of technology object, {Mark}; they are listed as the CPU holds them");
        return result;
    }

    static void Module(HardwareModule m, string of, List<string> result)
    {
        string name = of + m.Name;
        if (Array.Find(Modules, x => x.OrderNumber.IsMatch(m.OrderNumber)) is { What: { } what }) result.Add($"{name} ({m.OrderNumber}): {what}, {Mark}");
        foreach (var p in m.Parameters.Where(p => p.Value.EndsWith(Mark, StringComparison.Ordinal))) result.Add($"{name}: {p.Name}, {p.Value}");
        Records(name, m.Records, result);
        foreach (var s in m.Submodules) Module(s with { OrderNumber = s.OrderNumber == m.OrderNumber ? "" : s.OrderNumber }, s.Name == m.Name ? of : name + ", ", result);
    }

    static void Records(string name, IReadOnlyList<HardwareRecord> records, List<string> result)
    {
        foreach (var g in records.GroupBy(r => r.State).Where(g => g.Key != HardwareRecordState.Decoded).OrderBy(g => g.Key))
        {
            string numbers = $"record{(g.Count() == 1 ? "" : "s")} {string.Join(", ", g.Select(r => r.Number))}";
            result.Add($"{name}: {(g.Key == HardwareRecordState.Partly ? "part of " : "")}{numbers}, {Mark}{(g.Key == HardwareRecordState.Encrypted ? $": the CPU holds {(g.Count() == 1 ? "it" : "them")} encrypted" : "")}");
        }
    }
}
