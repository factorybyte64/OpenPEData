using System.Globalization;
using System.Text;
using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>Parameter set types of a WinCC Unified device (recipes) with their parameter sets. A type refers to a version
/// of a PLC data type in the project library; its elements hold the settings of the HMI (display name, start value,
/// limits, unit) and name the member of the data type they belong to. A parameter set stores only the values that differ
/// from the start values.</summary>
internal sealed class HmiParameterSets(ProjectModel m)
{
    readonly Project p = m.P;

    public List<object?> Types(Func<string, List<string>> ofApp)
    {
        var outl = new List<PyDict>();
        foreach (var t in ofApp("ParameterSetTypeData"))
        {
            var a = p.Sets(t).Set("IParameterSetTypeAttributes");
            var version = m.Rel1(t, "TagTypeRelation");
            var library = version is not null ? m.Rel1(version, "VersionObjectToTypeObject") : null;
            var udt = p.Targets(version, "VisibleParts").FirstOrDefault(k => p.IsA(k, "UserTypeData"));
            var members = udt is null ? [] : new Interface(m, udt, null) { KeepPath = true }.Members();
            var texts = HmiExpando.Fields(p.Sets(t).Set("ITextAttributes").Get("Texts") as byte[]);
            var leaves = new List<(string Id, string Path, object? Start)>();
            var elements = Elements(t, p.Sets(t).Set("IParameterSetTypeElements").Get("Members") as byte[], members, null, "", texts, leaves);
            var sets = new List<PyDict>();
            foreach (var s in p.Targets(t, "ParameterSetDataChildren").Distinct())
            {
                var stored = HmiExpando.Fields(p.Sets(s).Set("IParameters").Get("OptimizedParameters") as byte[]);
                var values = new PyDict();
                foreach (var (id, path, start) in leaves)
                    values[path] = stored.TryGetValue(id, out var raw) ? HmiExpando.Text(raw) : start;
                sets.Add(PyDict.Of("name", p.Name(s), "id", p.Attr(s, "IParameterSetAttributes", "ID"),
                    "displayName", Texts(HmiExpando.Fields(p.Sets(s).Set("ITextAttributes").Get("Texts") as byte[]).GetValueOrDefault("DisplayName")),
                    "values", values, "key", s));
            }
            outl.Add(PyDict.Of("name", p.Name(t), "group", m.FolderPath(t), "id", a.Get("ID"),
                "displayName", Texts(a.Get("DisplayName") is byte[] dn ? TextAt(texts, dn) : a.Get("DisplayName") is string key ? texts.GetValueOrDefault(key) : null),
                "dataType", library is not null ? p.Name(library) : null,
                "dataTypeVersion", version is not null ? Faceplates.DecodeVersionText(p.Attr(version, "IVersionInfo", "Version")) : null,
                "storagePath", (a.Get("StoragePath") as string)?.TrimEnd(';'),
                "tag", NameOf(m.Rel1(t, "DefaultTagRelation")), "editTag", NameOf(m.Rel1(t, "EditTagRelation")),
                "elements", elements, "parameterSets", ById(sets), "key", t));
        }
        return ById(outl);
    }

    static List<object?> ById(List<PyDict> list) =>
        [.. list.OrderBy(x => Py.IsInt(x.Get("id")) ? Py.Long(x.Get("id")) : long.MaxValue).ThenBy(x => x.Get("name") as string, StringComparer.Ordinal)];

    string? NameOf(string? key) => key is not null ? p.Name(key) : null;

    /// <summary>Elements of a type or of a structured element. members: members of the data type at this level.</summary>
    List<object?> Elements(string type, byte[]? blob, List<object?> members, PyDict? array, string parent, Dictionary<string, byte[]> texts,
        List<(string Id, string Path, object? Start)> leaves)
    {
        var outl = new List<object?>();
        foreach (var item in HmiExpando.Items(blob))
        {
            var f = HmiExpando.Fields(item);
            if (f.Count == 0)
                continue;
            var id = f.TryGetValue("ElementID", out var idRaw) && idRaw.Length >= 4 ? (object)(long)Bin.U32(idRaw, 0) : null;
            var path = MemberPath(HmiExpando.Text(f.GetValueOrDefault("UdtMemberCommonObjectId")));
            // 51 or 57:52 = the member with this id; 57:52[1] = an element of the array 57:52
            var index = path?.EndsWith(']') == true ? path[path.LastIndexOf('[')..] : null;
            var member = index is not null ? array : members.OfType<PyDict>().FirstOrDefault(x => Id(x) == Py.AfterLast(path ?? "", ":"));
            var dataType = member?.Get("dataType") as string;
            string? name;
            if (index is not null)
            {
                // TIA Portal counts the elements of an array from 0
                name = member is null ? index : Py.Str(member["name"]) + FromZero(index, dataType);
                dataType = dataType is not null && dataType.IndexOf("] of ", StringComparison.Ordinal) is var o and > 0 ? dataType[(o + 5)..] : null;
            }
            else
                name = member?.Get("name") as string;
            var full = index is not null && parent.Length > 0 && member is not null ? parent + FromZero(index, member.Get("dataType") as string)
                : parent.Length > 0 ? parent + "." + name : name ?? "";
            var inner = member?.Get("members") as List<object?> ?? [];
            var below = Elements(type, f.GetValueOrDefault("Members"), inner, member, full, texts, leaves);
            var start = HmiExpando.Text(f.GetValueOrDefault("InitialValue"));
            var d = PyDict.Of("name", name, "id", id, "dataType", dataType, "displayName", Texts(TextAt(texts, f.GetValueOrDefault("DisplayName"))),
                "startValue", start, "min", HmiExpando.Text(f.GetValueOrDefault("MinValue")), "minTag", Reference(type, f.GetValueOrDefault("MinValueTag")),
                "max", HmiExpando.Text(f.GetValueOrDefault("MaxValue")), "maxTag", Reference(type, f.GetValueOrDefault("MaxValueTag")),
                "unit", HmiExpando.Text(f.GetValueOrDefault("Unit")), "resourceList", Reference(type, f.GetValueOrDefault("ResourceList")),
                "decimalPlaces", f.TryGetValue("DecimalPlaces", out var dp) && dp.Length >= 4 ? (long)Bin.U32(dp, 0) : 0L);
            if (below.Count > 0)
                d["elements"] = below;
            else if (id is not null)
                leaves.Add((Py.Str(id)!, full, start));
            outl.Add(d);
        }
        return outl;
    }

    static string Id(PyDict member) => Py.AfterLast(member.Get("_path") as string ?? "", ":");

    /// <summary>[2] of Array[1..3] -> [1], for every dimension.</summary>
    static string FromZero(string index, string? arrayType)
    {
        var bounds = arrayType is not null && arrayType.StartsWith("Array[", StringComparison.Ordinal) ? arrayType[6..arrayType.IndexOf(']')].Split(',') : [];
        var parts = index.Trim('[', ']').Split(',');
        for (var i = 0; i < parts.Length; i++)
            if (long.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && i < bounds.Length
                && long.TryParse(Py.BeforeFirst(bounds[i], "..").Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var low))
                parts[i] = (n - low).ToString(CultureInfo.InvariantCulture);
        return $"[{string.Join(",", parts)}]";
    }

    /// <summary>Path of the member in the data type: &lt;COID&gt;hex&lt;/COID&gt;, the text after a header of two bytes, a
    /// length and seven more bytes.</summary>
    static string? MemberPath(string? coid)
    {
        const string open = "<COID>", close = "</COID>";
        if (coid is null || !coid.StartsWith(open, StringComparison.Ordinal) || !coid.EndsWith(close, StringComparison.Ordinal))
            return null;
        try
        {
            var b = Convert.FromHexString(coid[open.Length..^close.Length]);
            var (_, o) = Attrs.Varint(b, 2);
            return o + 7 <= b.Length ? Encoding.UTF8.GetString(b, (int)o + 7, b.Length - (int)o - 7) : null;
        }
        catch (Exception e) when (e is FormatException || Attrs.IsDecodeError(e))
        {
            return null;
        }
    }

    /// <summary>Name of the tag or list an element refers to. A setting without a link has a key, but no such attribute.</summary>
    string? Reference(string type, byte[]? raw) => HmiExpando.Reference(p, type, "IReferenceLinkAttributes", raw);

    static byte[]? TextAt(Dictionary<string, byte[]> texts, byte[]? raw) => raw is null ? null
        : texts.GetValueOrDefault(HmiExpando.Text(raw) ?? "") ?? texts.GetValueOrDefault(Py.Utf8(raw));

    PyDict Texts(byte[]? blob) => blob is null ? new PyDict() : Hmi.Plain(m.CoreTextOf(blob));
}
