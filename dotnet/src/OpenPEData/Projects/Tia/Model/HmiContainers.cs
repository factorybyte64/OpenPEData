using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>Responsive containers of WinCC Unified screens (grid, stack and wrap container): their settings, the objects
/// in them and the layout values of an object.</summary>
internal static class HmiContainers
{
    // names of the stored fields
    private const string Name = "\u0003", ColumnDefinition = "(\u0003", RowDefinition = ")\u0003", AreaDefinition = "*\u0003",
        Breakpoints = ".\u0003", MinWidth = "+\u0003", MinHeight = ",\u0003", ScreenOrientation = "-\u0003",
        Overflow = "&\u0003", Orientation = "i8", Objects = "1\u0003", AreaName = "%\u0003", Spacing = "M\t",
        Layout = "'\u0003", WidthMin = "C\t", WidthMax = "D\t", HeightMin = "E\t", HeightMax = "F\t",
        Horizontal = "$\u0002", Vertical = "5\u0002", Margin = "N\t", Bottom = "L\t", Left = "c", Right = "K\t", Top = "d";

    private static readonly string[] HorizontalNames = ["Left", "Center", "Right", "Stretch"];
    private static readonly string[] VerticalNames = ["Top", "Center", "Bottom", "Stretch"];

    /// <summary>Settings of a container with the values TIA Portal shows (defaults are not stored); null for any other
    /// item. <paramref name="names"/>: item names by the id of the item.</summary>
    public static PyDict? Container(Project p, string item, string? type, IReadOnlyDictionary<string, string?> names)
    {
        if (type is not ("HmiGridContainer" or "HmiStackContainer" or "HmiWrapContainer"))
            return null;
        var a = p.Sets(item).Set("IPropertyExpandoAttributes");
        var grid = type == "HmiGridContainer";
        var d = new PyDict();
        if (grid)
        {
            d["columns"] = a.Get(ColumnDefinition) as string ?? "* * *";
            d["rows"] = a.Get(RowDefinition) as string ?? "* * *";
            d["areas"] = a.Get(AreaDefinition) as string ?? "A B C;D E F;G H I";
            d["breakpoints"] = HmiExpando.Items(a.Get(Breakpoints) as byte[]).Select(HmiExpando.Fields).Select(f => (object?)PyDict.Of(
                "name", HmiExpando.Text(f.GetValueOrDefault(Name)),
                "minWidth", Number(f, MinWidth), "minHeight", Number(f, MinHeight),
                "orientation", Of(["None", "Landscape", "Portrait"], Number(f, ScreenOrientation)),
                "columns", HmiExpando.Text(f.GetValueOrDefault(ColumnDefinition)),
                "rows", HmiExpando.Text(f.GetValueOrDefault(RowDefinition)),
                "areas", HmiExpando.Text(f.GetValueOrDefault(AreaDefinition)))).ToList();
        }
        else
        {
            d["orientation"] = Of(["Horizontal", "Vertical"], a.Get(Orientation) as long? ?? (type == "HmiStackContainer" ? 1 : 0));
            d["overflow"] = Of(["ScrollOnDemand", "ScrollAlways", "Clip"], a.Get(Overflow) as long? ?? 0);
        }
        d["spacing"] = Sides(a.Get(Spacing) as byte[]);
        d["objects"] = HmiExpando.Items(a.Get(Objects) as byte[]).Select(HmiExpando.Fields).Select(f =>
        {
            var o = PyDict.Of("name", f.GetValueOrDefault("_Guid") is { Length: 16 } id ? names.GetValueOrDefault(new Guid(id).ToString()) : null);
            if (grid)
                o["area"] = HmiExpando.Text(f.GetValueOrDefault(AreaName));
            return (object?)o;
        }).ToList();
        return d;
    }

    /// <summary>Layout values of an item in a container; null when all have their default.</summary>
    public static PyDict? ItemLayout(Project p, string item)
    {
        if (p.Sets(item).Set("IPropertyExpandoAttributes").Get(Layout) is not byte[] blob)
            return null;
        var f = HmiExpando.Fields(blob);
        return PyDict.Of(
            "horizontalAlignment", f.ContainsKey(Horizontal) ? Of(HorizontalNames, Number(f, Horizontal)) : "None",
            "verticalAlignment", f.ContainsKey(Vertical) ? Of(VerticalNames, Number(f, Vertical)) : "None",
            "minWidth", Number(f, WidthMin), "maxWidth", Number(f, WidthMax),
            "minHeight", Number(f, HeightMin), "maxHeight", Number(f, HeightMax),
            "margin", Sides(f.GetValueOrDefault(Margin)));
    }

    /// <summary>Id of an item, by which a container names its objects.</summary>
    public static string? ItemId(Project p, string item) => p.Sets(item).Set("IAdditionalAttributes").Get("PartObjectId") switch
    {
        byte[] { Length: 16 } b => new Guid(b).ToString(),
        { } v => Guid.TryParse(v.ToString(), out var g) ? g.ToString() : null,
        _ => null,
    };

    private static PyDict Sides(byte[]? blob)
    {
        var f = HmiExpando.Fields(blob);
        return PyDict.Of("left", Number(f, Left), "top", Number(f, Top), "right", Number(f, Right), "bottom", Number(f, Bottom));
    }

    /// <summary>Whole number of a field, 0 when it is not stored.</summary>
    private static long Number(Dictionary<string, byte[]> fields, string name) => fields.GetValueOrDefault(name) switch
    {
        { Length: 1 } b => b[0],
        { Length: 2 } b => BitConverter.ToInt16(b),
        { Length: 4 } b => BitConverter.ToInt32(b),
        { Length: 8 } b => BitConverter.ToInt64(b),
        _ => 0,
    };

    private static string Of(string[] names, long value) => value >= 0 && value < names.Length ? names[value] : Py.Str(value);
}
