using System.Text.RegularExpressions;
using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>Named value data types of software units. The project holds one object per type (DocumentHandleData, name with
/// the extension .nvt); its text is a file of its own: src/PLC/UNITS/unit/TYPES/group/name.nvt.</summary>
internal static class NamedValues
{
    public const string Extension = ".nvt";

    /// <summary>The global namespace, which data types and start values begin with in the interface: "_.Color", "_.Plant.State".</summary>
    public const string Root = "_.";

    public static string WithoutRoot(string name) => name.StartsWith(Root, StringComparison.Ordinal) ? name[Root.Length..] : name;

    static readonly Regex NamespaceRe = new(@"^\s*NAMESPACE\s+(?<name>[^\s;]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    static readonly Regex TypeRe = new(@"\bTYPE\b.*?(?<name>""[^""]+""|[\p{L}_][\p{L}\p{Nd}_]*)\s*:\s*(?<type>\w+)\s*\((?<values>.*?)\)\s*(?::=\s*(?<default>[^;]+?)\s*)?;", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    static readonly Regex ValueRe = new(@"(?<name>""[^""]+""|[\p{L}_][\p{L}\p{Nd}_]*)\s*:=\s*(?<value>[^,\s]+)");

    static readonly Regex RemarkRe = new(@"//[^\n]*|\(\*.*?\*\)|/\*.*?\*/|\{.*?\}", RegexOptions.Singleline);

    /// <summary>The named value data types of a PLC, sorted by unit, group and name.</summary>
    public static List<object?> Of(ProjectModel model, string plc)
    {
        var p = model.P;
        var res = new List<PyDict>();
        List<string>? files = null;
        foreach (var k in model.Sources(plc, "Target"))
        {
            if (p.TypeName(k) != "DocumentHandleData" || p.Name(k) is not { } file || !file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                continue;
            files ??= ProjectFiles.MembersBelow(p.Path, "src");
            var unit = Unit(model, k);
            var group = model.FolderPath(k);
            var d = PyDict.Of("name", file[..^Extension.Length], "group", group, "unit", unit);
            if (Text(p.Path, files, p.Name(plc), unit, group, file) is { } text)
            {
                Describe(d, text);
                d["text"] = text;
            }
            d["key"] = k;
            res.Add(d);
        }
        return Py.Sorted(res, x => Py.T(Py.Or(x["unit"], ""), Py.Or(x["group"], ""), Py.Or(x["name"], ""))).Cast<object?>().ToList();
    }

    /// <summary>Name of the software unit: the object has no relation to it, its topmost folder belongs to the unit.</summary>
    static string? Unit(ProjectModel model, string key)
    {
        var top = key;
        while (model.Rel1(top, "AggregatingFolder") is { } folder)
            top = folder;
        return model.Rel1(top, "FolderParent") is { } unit && model.P.IsA(unit, "UnitData") ? model.P.Name(unit) : null;
    }

    static string? Text(string project, List<string> files, string? plc, string? unit, string group, string file)
    {
        var name = string.Join('/', new[] { "src", plc, "UNITS", unit, "TYPES", group, file }.Where(x => !string.IsNullOrEmpty(x)));
        if (!files.Contains(name))
        {
            // names with characters that a file name cannot have: only when the file name leaves no doubt
            var same = files.Where(f => f.EndsWith("/" + file, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count != 1)
                return null;
            name = same[0];
        }
        return ProjectFiles.Member(project, name) is { } b ? Py.Utf8SigExact(b) : null;
    }

    /// <summary>Namespace, data type, values and default value out of the text; what the text does not show stays away.</summary>
    public static void Describe(PyDict d, string text)
    {
        text = RemarkRe.Replace(text, " ");
        d["namespace"] = NamespaceRe.Match(text) is { Success: true } ns ? ns.Groups["name"].Value : "";
        if (TypeRe.Match(text) is not { Success: true } t)
            return;
        d["dataType"] = t.Groups["type"].Value;
        d["values"] = ValueRe.Matches(t.Groups["values"].Value)
            .Select(v => (object?)PyDict.Of("name", v.Groups["name"].Value.Trim('"'), "value", v.Groups["value"].Value)).ToList();
        if (t.Groups["default"].Success)
            d["defaultValue"] = t.Groups["default"].Value;
    }
}
