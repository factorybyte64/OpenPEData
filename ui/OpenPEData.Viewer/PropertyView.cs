using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OpenPEData.Viewer;

/// <summary>The properties of an object in groups and plain words. Values that only the project file needs (identifiers,
/// bytes, names of catalog files) are left out; the JSON export has them.</summary>
internal static partial class PropertyView
{
    internal sealed record Row(string Group, string Name, string Value);

    private const string General = "General";

    /// <summary>Properties that say nothing to the user.</summary>
    private static readonly HashSet<string> Internal =
    [
        "kind", "languageInternal", "catalog", "catalogVersion", "objectType", "deviceItemType", "subtype", "attributes", "opennessNames", "raw", "guid",
        "style", "isCentral", "gsd",
    ];

    private static readonly Dictionary<string, string> Names = new()
    {
        ["typeName"] = "Type", ["orderNumber"] = "Article number", ["knowHowProtected"] = "Know-how protection", ["optimized"] = "Optimized block access",
        ["instanceOf"] = "Instance of", ["backColor"] = "Background color", ["group"] = "Folder", ["esVisible"] = "Visible", ["BackColor"] = "Background color", ["CenterX"] = "Center X", ["CenterY"] = "Center Y",
    };

    [GeneratedRegex(@"^(hex:|\(set, |[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$)")]
    private static partial Regex InternalValue();

    [GeneratedRegex("^0x([0-9A-Fa-f]{2})([0-9A-Fa-f]{2})([0-9A-Fa-f]{2})([0-9A-Fa-f]{2})$")]
    private static partial Regex ColorValue();

    /// <summary>Bytes, an identifier or the mark of a password.</summary>
    internal static bool IsInternal(string? value) => value is not null && InternalValue().IsMatch(value);

    /// <summary>A property or column, by its path, that the user does not need.</summary>
    internal static bool IsInternalKey(string path) => Internal.Contains(path.Split('.')[0]) && path is not ("kind" or "subtype" or "style" or "gsd" or "isCentral");

    internal static bool IsColor(string? value) => value is not null && ColorValue().IsMatch(value);

    /// <summary>A colour of the project (0xAARRGGBB) as red, green, blue.</summary>
    internal static string ColorText(string value)
    {
        var m = ColorValue().Match(value);
        if (!m.Success) return value;
        int Part(int i) => int.Parse(m.Groups[i].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Part(1) == 0 ? "Transparent" : $"{Part(2)}, {Part(3)}, {Part(4)}" + (Part(1) == 255 ? "" : $" ({Part(1) * 100 / 255} %)");
    }

    /// <summary>The rows of an object; <paramref name="skip"/>: lists and parts shown elsewhere.</summary>
    internal static List<Row> Rows(JsonObject obj, ICollection<string> skip)
    {
        var rows = new List<Row>();
        void Walk(JsonObject o, string path)
        {
            foreach (var (key, value) in o)
            {
                if (path.Length == 0 && (Internal.Contains(key) || skip.Contains(key))) continue;
                if (value is JsonObject sub)
                {
                    Walk(sub, path.Length == 0 ? key : path + "." + key);
                    continue;
                }
                if (value is JsonArray list && list.Any(x => x is JsonObject or JsonArray)) continue;
                var text = value is JsonArray plain ? string.Join(", ", plain.Select(DetailViews.Scalar)) : DetailViews.Scalar(value);
                if (string.IsNullOrWhiteSpace(text) || IsInternal(text)) continue;
                text = key switch
                {
                    "type" when path.Length == 0 => DetailViews.BlockType(text)!, "language" when path.Length == 0 => DetailViews.Language(text)!,
                    "group" when path.Length == 0 => TreeBuilder.FolderDisplay(text)!,
                    _ => text switch { "true" => "Yes", "false" => "No", _ => text },
                };
                // texts by language: the language belongs to the name, not to a group
                var culture = path.Length > 0 && key.Contains('-') && key.Length <= 12 && char.IsLower(key[0]);
                var group = culture ? path.LastIndexOf('.') is > 0 and var cut ? path[..cut] : "" : path;
                var name = culture ? path[(path.LastIndexOf('.') + 1)..] + "." + key : key;
                rows.Add(new(group.Length == 0 ? General : DetailViews.Caption(group), Names.GetValueOrDefault(name) ?? DetailViews.Caption(name), text));
            }
        }
        Walk(obj, "");
        // each group in one place, the general properties first
        return [.. rows.GroupBy(r => r.Group).OrderBy(g => g.Key == General ? 0 : 1).SelectMany(g => g)];
    }

    /// <summary>The rows of a module, an interface or a port. <paramref name="parts"/>: parts of it that have no node of their own.</summary>
    internal static List<Row> Hardware(JsonNode item, IEnumerable<JsonNode> parts)
    {
        var rows = new List<Row>();
        void Add(string group, string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !rows.Contains(new(group, name, value))) rows.Add(new(group, name, value));
        }
        var all = parts.Prepend(item).ToList();
        Add(General, "Name", TreeBuilder.Str(item["name"])?.Trim());
        Add(General, "Type", TreeBuilder.Str(item["typeName"]));
        Add(General, "Article number", TreeBuilder.Str(item["orderNumber"]));
        Add(General, "Firmware", TreeBuilder.Str(item["firmware"]));
        if (int.TryParse(TreeBuilder.Str(item["positionNumber"]), out var slot) && slot is >= 0 and < 1000) Add(General, "Slot", TreeBuilder.Str(item["positionNumber"]));
        Add(General, "Device description", TreeBuilder.Str(item["gsd"]));
        Add(General, "HW identifier", all.Select(i => i["hwIdentifier"] is JsonObject id ? TreeBuilder.Str(id["value"]) : null).FirstOrDefault(v => v is not null));
        foreach (var part in all)
        {
            foreach (var n in TreeBuilder.Arr(part["nodes"]))
            {
                var bus = TreeBuilder.Str(n["profibusAddress"]) is null ? "Ethernet addresses" : "PROFIBUS address";
                Add(bus, "Subnet", TreeBuilder.Str(n["subnet"]));
                Add(bus, "Address", TreeBuilder.Str(n["profibusAddress"]));
                Add(bus, "IP address", TreeBuilder.Str(n["ipAddress"]));
                Add(bus, "Subnet mask", TreeBuilder.Str(n["subnetMask"]));
                Add(bus, "Router", TreeBuilder.Str(n["router"]));
                Add(bus, "PROFINET device name", TreeBuilder.Str(n["profinetDeviceName"]));
            }
            foreach (var a in TreeBuilder.Arr(part["addresses"]))
                if (int.TryParse(TreeBuilder.Str(a["startAddress"]), out var start) && int.TryParse(TreeBuilder.Str(a["lengthBits"]), out var bits) && start >= 0 && bits > 0)
                    Add("I/O addresses", TreeBuilder.Str(a["ioType"]) + "s", $"{start} … {start + (bits + 7) / 8 - 1}");
            Add("Port interconnection", "Partner port", string.Join(", ", TreeBuilder.Arr(part["partnerPorts"]).Select(p => TreeBuilder.Str(p)?.Replace("/", " › "))));
            // only the parameters that have a name in TIA Openness; the others are internal
            if (part["opennessNames"] is JsonObject names && part["parameters"] is JsonObject values)
                foreach (var (key, name) in names)
                    if (DetailViews.Scalar(values[key]) is { } value && !IsInternal(value))
                        Add("Parameters", DetailViews.Caption(DetailViews.Scalar(name is JsonArray list ? list.FirstOrDefault() : name) ?? key), value switch { "true" => "Yes", "false" => "No", _ => value });
        }
        return rows;
    }

    public static UIElement View(IReadOnlyList<Row> rows)
    {
        if (rows.Count == 0) return DetailViews.Text("No properties.");
        var grid = new DataGrid
        {
            IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserSortColumns = false, HeadersVisibility = DataGridHeadersVisibility.None,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = LadDiagram.Fill("#E4E7EB"), BorderThickness = new Thickness(0),
            Background = Brushes.White, SelectionUnit = DataGridSelectionUnit.CellOrRowHeader, ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader, IsSynchronizedWithCurrentItem = false,
        };
        var muted = new Style(typeof(TextBlock));
        muted.Setters.Add(new Setter(TextBlock.ForegroundProperty, Application.Current.FindResource("Muted")));
        muted.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(14, 0, 8, 0)));
        grid.Columns.Add(new DataGridTextColumn { Header = "Property", Binding = new Binding(nameof(Row.Name)), Width = 240, ElementStyle = muted });
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Value", CellTemplate = Swatch(nameof(Row.Value)), ClipboardContentBinding = new Binding(nameof(Row.Value)), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
        });
        var view = new ListCollectionView(rows.ToList());
        if (rows.Any(r => r.Group != rows[0].Group))
        {
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Group)));
            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            title.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 8, 0, 4));
            grid.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = title } });
        }
        grid.ItemsSource = view;
        return grid;
    }

    /// <summary>A cell with the text, for a colour with a field in that colour in front of it.</summary>
    internal static DataTemplate Swatch(string property)
    {
        var field = new FrameworkElementFactory(typeof(Rectangle));
        field.SetValue(FrameworkElement.WidthProperty, 14.0);
        field.SetValue(FrameworkElement.HeightProperty, 14.0);
        field.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 0));
        field.SetValue(Shape.StrokeProperty, LadDiagram.Fill("#9AA5B1"));
        field.SetBinding(Shape.FillProperty, new Binding(property) { Converter = new ColorParts(), ConverterParameter = "fill" });
        field.SetBinding(UIElement.VisibilityProperty, new Binding(property) { Converter = new ColorParts(), ConverterParameter = "shown" });
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property) { Converter = new ColorParts() });
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var cell = new FrameworkElementFactory(typeof(StackPanel));
        cell.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        cell.AppendChild(field);
        cell.AppendChild(text);
        return new DataTemplate { VisualTree = cell };
    }

    private sealed class ColorParts : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var text = value as string ?? "";
            var color = IsColor(text);
            return parameter switch
            {
                "fill" => color ? LadDiagram.Fill("#" + text[2..]) : null,
                "shown" => color ? Visibility.Visible : Visibility.Collapsed,
                _ => color ? ColorText(text) : text,
            };
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
