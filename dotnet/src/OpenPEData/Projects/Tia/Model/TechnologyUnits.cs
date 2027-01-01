using System.Globalization;
using OpenPEData.Projects.Tia.Format;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>
/// The units of a motion technology object. Their variables (Units.*) have the start value 0, the CPU sets them when it starts. The
/// project holds the units in a compile unit "units": pairs of a quantity and the unit chosen for it, both as numbers of their own.
/// </summary>
internal sealed class TechnologyUnits
{
    const string Prefix = "Units.";

    /// <summary>The kinds of units an object works with: linear or rotary, each also with six decimal places.</summary>
    const int Linear = 1, Rotary = 2, LinearFine = 16, RotaryFine = 32;

    readonly Dictionary<int, int> _chosen = [];
    int _kind;

    /// <summary>The unit numbers of the program (1013 = mm) by the numbers of the project, for each quantity.</summary>
    static readonly Dictionary<int, Dictionary<int, int>> Numbers = new()
    {
        [Length] = new() { [3] = 1010, [5] = 1011, [4] = 1013, [6] = 1014, [236] = 1015, [342] = 1018, [341] = 1019, [429] = 1021 },
        [Angle] = new() { [56] = 1004, [59] = 1005 },
        [Velocity] = new() { [62] = 1061, [63] = 1062, [68] = 1063, [64] = 1524, [65] = 1525, [67] = 1526, [66] = 1527, [430] = 1075 },
        [AngularVelocity] = new() { [186] = 1086, [148] = 1521, [149] = 1522, [187] = 1523 },
        [Speed] = new() { [52] = 1082, [53] = 1083, [54] = 1528 },
        [Time] = new() { [15] = 1054, [19] = 1056 },
        [Force] = new() { [22] = 1120, [23] = 1122, [353] = 1093, [352] = 1094, [354] = 1535 },
        [Torque] = new() { [88] = 1126, [89] = 1128, [362] = 1529, [363] = 1530, [364] = 1531, [438] = 1532, [365] = 1533, [439] = 1534 },
    };

    const int Length = 2, Time = 14, Force = 21, Speed = 51, Angle = 55, Velocity = 61, Torque = 87, AngularVelocity = 147;

    /// <summary>The units of an object; null when the project holds none for it.</summary>
    public static TechnologyUnits? Of(ProjectModel m, string db)
    {
        var p = m.P;
        foreach (var unit in m.Sources(db, "Parent"))
        {
            if (p.TypeName(unit) != "CompileUnitData" || p.Attr(unit, "ICompileUnitData", "ProgrammingContext") as string != "units") continue;
            if (p.Attr(unit, "ICompileUnitData", "Data") is not byte[] raw || Interface.XmlOf(raw) is not { } root) continue;
            if (!int.TryParse(root.Element("configuration")?.Value, out int kind) || kind is not (Linear or Rotary or LinearFine or RotaryFine)) return null;
            var result = new TechnologyUnits { _kind = kind };
            foreach (var item in root.Descendants("item"))
                if (int.TryParse(item.Element("first")?.Value, out int quantity) && int.TryParse(item.Element("second")?.Value, out int chosen))
                    result._chosen[quantity] = chosen;
            return result;
        }
        return null;
    }

    /// <summary>The variables with the units that are known.</summary>
    public List<(string Name, string Value)> Fill(IReadOnlyList<(string Name, string Value)> variables) =>
        [.. variables.Select(v => v.Name.StartsWith(Prefix, StringComparison.Ordinal) && v.Value == "0" && Number(v.Name[Prefix.Length..]) is { } number
            ? (v.Name, number.ToString(CultureInfo.InvariantCulture)) : v)];

    int? Number(string variable)
    {
        bool rotary = _kind is Rotary or RotaryFine;
        // a speed axis has neither a length nor an angle
        bool speed = !_chosen.ContainsKey(Length) && !_chosen.ContainsKey(Angle);
        int? quantity = variable switch
        {
            "LengthUnit" => rotary ? Angle : Length,
            "VelocityUnit" => speed ? Speed : rotary ? AngularVelocity : Velocity,
            "TimeUnit" => Time,
            "TorqueUnit" => Torque,
            "ForceUnit" when !speed => Force,
            _ => null,
        };
        if (quantity is not { } q || !_chosen.TryGetValue(q, out int chosen) || !Numbers[q].TryGetValue(chosen, out int number)) return null;
        // positions with six decimal places have units of their own
        return _kind is LinearFine or RotaryFine ? number switch { 1013 => 1536, 1005 => 1537, 1062 => 1538, 1521 => 1539, _ => q is Length or Angle or Velocity or AngularVelocity ? null : number } : number;
    }
}
