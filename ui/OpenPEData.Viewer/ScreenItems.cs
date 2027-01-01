using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace OpenPEData.Viewer;

/// <summary>The items of a screen: a row for each with what identifies it, below it all properties of the selected item.</summary>
internal static partial class ScreenItems
{
    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordStart();

    /// <summary>"HmiIOField" = "IO field", "HmiCircularArc" = "Circular arc".</summary>
    internal static string TypeName(string? type)
    {
        var words = WordStart().Split((type ?? "").StartsWith("Hmi", StringComparison.Ordinal) ? type![3..] : type ?? "");
        return string.Join(" ", words.Select((w, i) => i == 0 || w.All(char.IsUpper) ? w : w.ToLowerInvariant()));
    }

    internal static List<Dictionary<string, string?>> Rows(IEnumerable<JsonNode> items, IReadOnlyDictionary<string, string> layers) => [.. items.Select(i =>
    {
        var p = i["properties"];
        string? Value(string own, string property) => DetailViews.Scalar(i[own]) ?? DetailViews.Scalar(p?[property]);
        // circles and arcs are stored with their centre
        string? Edge(string own, string property, string center, string radius) =>
            Number(p?[center]) is { } c && (Number(p?[radius]) ?? Number(p?["Radius"])) is { } r ? (c - r).ToString(System.Globalization.CultureInfo.InvariantCulture) : Value(own, property);
        string? Size(string own, string property, string radius) =>
            Value(own, property) ?? ((Number(p?[radius]) ?? Number(p?["Radius"])) is { } r ? (2 * r).ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
        static double? Number(JsonNode? n) => double.TryParse(DetailViews.Scalar(n), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
        static string Names(JsonNode? list, string key) => string.Join(", ", TreeBuilder.Arr(list).Select(x => x is JsonObject o ? TreeBuilder.Str(o[key]) : TreeBuilder.Str(x)).Where(x => !string.IsNullOrEmpty(x)).Distinct());
        return new Dictionary<string, string?>
        {
            ["Name"] = TreeBuilder.Str(i["name"]), ["Type"] = TypeName(TreeBuilder.Str(i["type"])), ["Layer"] = Layer(i, layers),
            ["Left"] = Edge("left", "Left", "CenterX", "RadiusX"), ["Top"] = Edge("top", "Top", "CenterY", "RadiusY"), ["Width"] = Size("width", "Width", "RadiusX"), ["Height"] = Size("height", "Height", "RadiusY"),
            ["Text"] = i["text"] is JsonObject text ? text.Select(t => DetailViews.Scalar(t.Value)).FirstOrDefault(t => !string.IsNullOrEmpty(t)) : TreeBuilder.Str(i["text"]),
            ["Tags"] = Names(i["tags"], "name"), ["Events"] = Names(i["events"], "name"), ["Dynamizations"] = Names(i["dynamizations"], "property"),
        };
    })];

    private static string? Layer(JsonNode item, IReadOnlyDictionary<string, string> layers) =>
        TreeBuilder.Str(item["properties"]?["Layer"]) is { } id && layers.TryGetValue(id, out var name) ? name : DetailViews.Scalar(item["layerIndex"]);

    /// <summary>The properties of an item, each once, then the scripts of its events.</summary>
    internal static List<PropertyView.Row> Properties(JsonObject item, IReadOnlyDictionary<string, string> layers)
    {
        var o = new JsonObject { ["name"] = TreeBuilder.Str(item["name"]), ["type"] = TypeName(TreeBuilder.Str(item["type"])), ["layer"] = Layer(item, layers) };
        if (item["properties"] is JsonObject properties)
        {
            foreach (var (key, value) in properties)
                if (key != "Layer") o[key] = value?.DeepClone();
        }
        else
            foreach (var (key, value) in item)
                if (value is JsonValue && !o.ContainsKey(key)) o[key] = value.DeepClone();
        var rows = PropertyView.Rows(o, []);
        foreach (var tag in TreeBuilder.Arr(item["tags"])) rows.Add(new("Tags", "Tag", tag is JsonObject t ? TreeBuilder.Str(t["name"]) ?? "" : TreeBuilder.Str(tag) ?? ""));
        foreach (var e in TreeBuilder.Arr(item["events"])) rows.Add(new("Events", TreeBuilder.Str(e["name"]) ?? "", (TreeBuilder.Str(e["code"]) ?? "").Trim()));
        return [.. rows.Where(r => r.Value.Length > 0)];
    }

    public static UIElement View(JsonObject screen)
    {
        var items = TreeBuilder.Arr(screen["items"]).OfType<JsonObject>().ToList();
        var layers = TreeBuilder.Arr(screen["layers"]).Where(l => TreeBuilder.Str(l["guid"]) is not null).GroupBy(l => TreeBuilder.Str(l["guid"])!).ToDictionary(g => g.Key, g => TreeBuilder.Str(g.First()["name"]) ?? "");
        var table = DetailViews.ToTable(Rows(items, layers));
        var grid = (DataGrid)DetailViews.Grid(table, false);
        grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        grid.SelectionMode = DataGridSelectionMode.Single;
        var below = new ContentControl();
        grid.SelectionChanged += (_, _) => below.Content = grid.SelectedItem is System.Data.DataRowView row ? Details(items[table.Rows.IndexOf(row.Row)]) : null;
        UIElement Details(JsonObject item) => ObjectLinks.WithRows(PropertyView.View(Properties(item, layers)), (line, _) => line is PropertyView.Row { Group: "Tags" } tag ? new ObjectLink("\"" + tag.Value + "\"") : null);
        ObjectLinks.WithRows(grid, (item, _) => item is System.Data.DataRowView row ? new ObjectLink("") { Item = TreeBuilder.Str(items[table.Rows.IndexOf(row.Row)]["name"]), SelectOnly = true } : null);
        ObjectLinks.WithPlaces(grid, at => at.Item is not null && ObjectLinks.ShowRow(grid, table.DefaultView.Cast<System.Data.DataRowView>().FirstOrDefault(r => TreeBuilder.Str(items[table.Rows.IndexOf(r.Row)]["name"]) == at.Item)));
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = LadDiagram.Fill("#E1E5EA") };
        var view = new Grid { RowDefinitions = { new() { MinHeight = 60 }, new() { Height = GridLength.Auto }, new() { MinHeight = 60 } }, Children = { grid, splitter, below } };
        Grid.SetRow(splitter, 1);
        Grid.SetRow(below, 2);
        if (items.Count > 0) grid.SelectedIndex = 0;
        return view;
    }
}
