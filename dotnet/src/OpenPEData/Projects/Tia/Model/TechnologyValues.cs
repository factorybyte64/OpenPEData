using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>
/// The start values of all variables of the technology objects. The project holds only the values that differ from the type;
/// the values of the type are in its interface, those of a structure in the interface of the structure. A value of an outer
/// type replaces that of the inner one. The notation is that of the values of a CPU (LReal 0.5, DWord 16#0000000A, TRUE).
/// </summary>
internal sealed class TechnologyValues(ProjectModel m)
{
    /// <summary>The object an extended type is based on, e.g. the speed axis in a positioning axis; its variables have no name part of their own.</summary>
    const string BaseObject = "Base";

    static readonly string[] Sections = ["Input", "Output", "InOut", "Static"];

    readonly Project p = m.P;
    readonly Dictionary<string, (XElement? Root, List<string?> Parts, PyDict Values)> _types = [];

    public List<HardwareLoadData.TechnologyBlock> Read(string cpu)
    {
        var result = new List<HardwareLoadData.TechnologyBlock>();
        foreach (var db in m.Sources(cpu, "Target"))
        {
            if (p.TypeName(db) != "TechnologicalDataBlockData") continue;
            m.Cancellation.ThrowIfCancellationRequested();
            object? scope = Py.Or(p.Attr(db, "IExpandoInformationData", "TargetFamily"), "S71500");
            var own = new Interface(m, db, scope);
            // a controller is an instance of a block; the type name in its data block is that of the variant for the CPU, e.g. PID_Compact_1500
            string? block = m.Rel1(db, "IsGeneratedFrom");
            string? type = block is not null ? new Interface(m, block, scope).Root : own.Parts.FirstOrDefault(k => k is not null && p.IsA(k, "InterfaceVersionRootData"));
            var variables = new List<(string, string)>();
            if (type is not null) AddType(type, "", path => own.Values.Get(path) as string, m.ElementaryTypes(scope), variables);
            if (TechnologyUnits.Of(m, db) is { } units) variables = units.Fill(variables);
            result.Add(new((int)Py.Long(p.Attr(db, "IGeneralBlockSourceData", "Number")), p.Name(db) ?? "",
                (block is null ? p.Attr(db, "IGeneralDataBlockSourceData", "OfName") as string : p.Name(block)) ?? "", variables, Assigned(db)));
        }
        return [.. result.OrderBy(b => b.Number)];
    }

    /// <summary>The technology objects that belong to an object, e.g. the output cams of an axis and the axis of an output cam.</summary>
    List<string> Assigned(string db) => [.. p.Targets(m.Rel1(db, "CoreObject2IdentContainer"), "TypeOperandToProgramObj")
        .Where(k => k != db && p.TypeName(k) == "TechnologicalDataBlockData").Distinct()
        .OrderBy(k => Py.Long(p.Attr(k, "IGeneralBlockSourceData", "Number"))).Select(k => p.Name(k) ?? "")];

    (XElement? Root, List<string?> Parts, PyDict Values) TypeOf(string part)
    {
        if (_types.TryGetValue(part, out var type)) return type;
        var root = Interface.XmlOf(p.Attr(part, "IInterfacePartData", "Payload"));
        return _types[part] = (root, [.. p.Links(part, "UsedParts").Select(l => p.Objects.ContainsKey(l.Key) ? l.Key : null)], Interface.ValuesMap(root));
    }

    /// <param name="part">The interface of the type.</param>
    /// <param name="name">The name before the variables, empty or with a dot at the end.</param>
    /// <param name="outer">The value the types around it give to a path in this type.</param>
    /// <param name="types">The names of the elementary types.</param>
    /// <param name="result">Name and value of each variable.</param>
    void AddType(string part, string name, Func<string, string?> outer, Dictionary<long, string?> types, List<(string, string)> result)
    {
        var (root, parts, values) = TypeOf(part);
        if (root is null) return;
        string? Value(string path) => outer(path) ?? values.Get(path) as string;
        var members = Et.Kids(root).Where(e => Et.Local(e) == "Member").ToList();
        if (!members.Any(e => Et.Get(e, "Name") == "Static" && Et.Get(e, "ID") == "5"))
        {
            AddMembers(members, "");
            return;
        }
        foreach (var e in members.Where(e => Et.Get(e, "Name") == BaseObject && PartOf(e) is not null))
            AddType(PartOf(e)!, name, Below(Et.Get(e, "ID") + ":"), types, result);
        AddMembers(members.Where(e => Sections.Contains(Et.Get(e, "Name"))).SelectMany(e => Et.Kids(e).Any() || PartOf(e) is not { } own ? Et.Kids(e) : Et.Kids(TypeOf(own).Root)), "");

        string? PartOf(XElement e) => Et.Get(e, "SubPartIndex") is { } index && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < parts.Count ? parts[i] : null;

        Func<string, string?> Below(string path) => inner => Value(path + inner);

        void AddMembers(IEnumerable<XElement> elements, string path, string inside = "")
        {
            // the CPU lists the variables in the order of their numbers, not of the sections
            foreach (var e in elements.OrderBy(e => Et.Get(e, "LID") is { } lid ? Py.ParseInt(lid) : long.MaxValue))
            {
                if (Et.Local(e) != "Member" || Et.Get(e, "AtMemberID") is not null) continue;
                string id = path + Et.Get(e, "ID"), full = name + inside + Et.Get(e, "Name");
                string declared = Et.Get(e, "Type") is { Length: > 0 } t ? t : types.GetValueOrDefault(Py.ParseHex(Et.Get(e, "RID", "0")) & 0xFFFF) ?? "";
                if (ArrayType.Match(declared) is { Success: true } array)
                    foreach (string index in Indices(array.Groups[1].Value)) Add($"{id}[{index}]", $"{full}[{index}]", array.Groups[2].Value);
                else Add(id, full, declared);

                void Add(string at, string called, string type)
                {
                    if (Et.Kids(e).Any(k => Et.Local(k) == "Member")) AddMembers(Et.Kids(e), at + ":", called[name.Length..] + ".");
                    else if (type != "DTL" && PartOf(e) is { } inner) AddType(inner, called + ".", Below(at + ":"), types, result);
                    else if (type is not ("Struct" or "Void" or "")) result.Add((called, Text(type, Value(at))));
                }
            }
        }
    }

    static readonly Regex ArrayType = new(@"^Array\s*\[([^\]]*)\] of (.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The indices of "1..4" or "0..1,1..3", the last dimension first; none when a limit is not a number.</summary>
    static IEnumerable<string> Indices(string dimensions)
    {
        IEnumerable<string> result = [""];
        foreach (string dimension in dimensions.Split(','))
        {
            string[] limits = dimension.Split("..");
            if (limits.Length != 2 || !int.TryParse(limits[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int from) || !int.TryParse(limits[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int to)) return [];
            result = [.. result.SelectMany(r => Enumerable.Range(from, Math.Max(0, to - from + 1)).Select(i => (r.Length > 0 ? r + "," : "") + i.ToString(CultureInfo.InvariantCulture)))];
        }
        return result;
    }

    /// <summary>A value as the values of a CPU are written; no value is the zero of the type.</summary>
    static string Text(string type, string? value)
    {
        var ci = CultureInfo.InvariantCulture;
        string kind = type.ToUpperInvariant();
        string v = (value ?? "").Trim();
        switch (kind)
        {
            case "BOOL": return v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" ? "TRUE" : "FALSE";
            case "LREAL": return double.TryParse(v, NumberStyles.Float, ci, out double d) ? d.ToString("R", ci) : v.Length == 0 ? "0" : v;
            case "REAL": return float.TryParse(v, NumberStyles.Float, ci, out float f) ? f.ToString("R", ci) : v.Length == 0 ? "0" : v;
            case "BYTE" or "WORD" or "DWORD" or "LWORD":
                int digits = kind switch { "BYTE" => 2, "WORD" => 4, "DWORD" => 8, _ => 16 };
                return Number(v) is { } bits ? "16#" + ((ulong)bits).ToString("X" + digits, ci) : v;
            case "TIME": return v.Length == 0 ? "T#0MS" : v;
            default: return v.Length == 0 ? "0" : Number(v) is { } n ? n.ToString(ci) : v;
        }
    }

    static Int128? Number(string text)
    {
        string s = text.Replace("_", "", StringComparison.Ordinal);
        if (s.Length == 0) return 0;
        if (s.IndexOf('#') is > 0 and var at && !char.IsAsciiDigit(s[0])) s = s[(at + 1)..]; // DINT#5, DW#16#5
        if (s.StartsWith("16#", StringComparison.Ordinal)) return Int128.TryParse(s[3..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        if (s.StartsWith("2#", StringComparison.Ordinal))
            return s.Length is > 2 and <= 66 && s.AsSpan(2).IndexOfAnyExcept('0', '1') < 0 ? (Int128)Convert.ToUInt64(s[2..], 2) : null;
        return Int128.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}
