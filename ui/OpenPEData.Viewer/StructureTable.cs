using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>The interface of a block or the elements of a data type as a table whose sections and structures open and
/// close, as in the block editor of TIA Portal.</summary>
internal static class StructureTable
{
    /// <summary>A line of the table: a section, an element, or an element of a structure.</summary>
    internal sealed class Line(string name, int depth, IReadOnlyDictionary<string, string?> values)
    {
        public string Name { get; } = name;
        public int Depth { get; } = depth;
        /// <summary>The name with the structures it is in.</summary>
        public string Path { get; init; } = name;
        public IReadOnlyDictionary<string, string?> Values { get; } = values;
        public List<Line> Children { get; } = [];
        public bool IsOpen { get; set; }
        public bool IsSection { get; init; }
        public string Sign => Children.Count == 0 && !IsSection ? "" : IsOpen || Children.Count == 0 ? "\uE70D" : "\uE76C";
        public Thickness Indent => new(Math.Max(0, Depth - 1) * 16, 0, 0, 0);
        public Visibility Mark => IsSection ? Visibility.Collapsed : Visibility.Visible;
        public FontWeight Weight => IsSection ? FontWeights.SemiBold : FontWeights.Normal;
        public string? this[string column] => Values.GetValueOrDefault(column);
    }

    /// <summary>The sections of an interface with their elements, open; structures are closed.</summary>
    internal static List<Line> Sections(JsonArray sections, string? type = null, string? block = null, bool step7 = false)
    {
        var lines = Read(sections);
        string[] kinds = (type, step7) switch
        {
            ("OB", false) => ["Input", "Temp", "Constant"],
            ("FB", false) => ["Input", "Output", "InOut", "Static", "Temp", "Constant"],
            ("FC", false) => ["Input", "Output", "InOut", "Temp", "Constant", "Return"],
            ("OB", true) => ["TEMP"],
            ("FB", true) => ["IN", "OUT", "IN_OUT", "STAT", "TEMP"],
            ("FC", true) => ["IN", "OUT", "IN_OUT", "TEMP"],
            _ => [],
        };
        if (kinds.Length == 0) return lines;
        // the block editor lists every section the block can have, those without elements too
        var all = kinds.Select(k => lines.Find(l => l.Name.Equals(k, StringComparison.OrdinalIgnoreCase))
            ?? new Line(k, 0, new Dictionary<string, string?>()) { IsSection = true, IsOpen = true }).ToList();
        all.AddRange(lines.Where(l => !all.Contains(l)));
        // a function without a return value
        if (block is not null && all.Find(l => l.Name == "Return") is { Children.Count: 0 } result)
            result.Children.Add(new Line(block, 1, new Dictionary<string, string?> { ["dataType"] = "Void" }));
        return all;
    }

    private static List<Line> Read(JsonArray sections) => [.. TreeBuilder.Arr(sections).Select(s =>
    {
        var line = new Line(TreeBuilder.Str(s["section"]) ?? "", 0, new Dictionary<string, string?>()) { IsSection = true, IsOpen = true };
        line.Children.AddRange(Elements(s["members"], 1));
        return line;
    })];

    internal static List<Line> Elements(JsonNode? members, int depth = 1, string path = "") => [.. TreeBuilder.Arr(members).OfType<JsonObject>().Select(m =>
    {
        var name = TreeBuilder.Str(m["name"]) ?? "";
        var line = new Line(name, depth, DetailViews.Flatten(m, skip: "members")) { Path = path + name };
        line.Children.AddRange(Elements(m["members"], depth + 1, line.Path + "."));
        return line;
    })];

    /// <summary>The lines in sight: the children of open lines only.</summary>
    internal static IEnumerable<Line> Shown(IEnumerable<Line> lines) =>
        lines.SelectMany(l => l.IsOpen ? Shown(l.Children).Prepend(l) : [l]);

    /// <summary>The columns of the block editor in its order; others follow, then the comments.</summary>
    private static readonly string[] Order = ["dataType", "offset", "defaultValue", "startValue", "retain", "externalAccessible", "externalWritable", "externalVisible", "setpoint"];

    private static IEnumerable<Line> All(IEnumerable<Line> lines) => lines.SelectMany(l => All(l.Children).Prepend(l));

    private static string Header(string key, bool code) => key switch
    {
        "startValue" => code ? "Default value" : "Start value",
        "externalAccessible" => "Accessible from HMI/OPC UA",
        "externalWritable" => "Writable from HMI/OPC UA",
        "externalVisible" => "Visible in HMI engineering",
        _ => DetailViews.Caption(key),
    };

    /// <summary>One comment for each line, in the language given, else the one most comments are written in, else in another one; the tooltip
    /// has all languages.</summary>
    internal static void OneComment(IReadOnlyList<Line> lines, string? language = null)
    {
        const string prefix = "comment.";
        var all = All(lines).ToList();
        var languages = all.SelectMany(l => l.Values).Where(v => v.Key.StartsWith(prefix, StringComparison.Ordinal) && !string.IsNullOrEmpty(v.Value))
            .GroupBy(v => v.Key).OrderBy(g => language is null || g.Key != prefix + language).ThenByDescending(g => g.Count()).Select(g => g.Key).ToList();
        foreach (var line in all)
        {
            if (line.Values is not Dictionary<string, string?> values) continue;
            var texts = languages.Where(k => !string.IsNullOrEmpty(values.GetValueOrDefault(k))).ToList();
            if (texts.Count == 0) continue;
            values["comment"] = values[texts[0]];
            values["commentTip"] = string.Join("\n", texts.Select(k => k[prefix.Length..] + ": " + values[k]));
        }
    }

    /// <summary>The columns that have a value anywhere, the comment last. The block editor always shows data type, default
    /// value and comment of a code block; an OB and an FC have no other columns.</summary>
    internal static List<string> Columns(IReadOnlyList<Line> lines, string? type = null)
    {
        if (type is "OB" or "FC") return ["dataType", "startValue", "comment"];
        var columns = type == "FB" ? new List<string> { "dataType", "startValue", "comment" } : [];
        foreach (var (name, value) in All(lines).SelectMany(l => l.Values))
        {
            var key = name.StartsWith("comment", StringComparison.Ordinal) ? "comment" : name;
            if (key != "name" && !string.IsNullOrEmpty(value) && !columns.Contains(key)) columns.Add(key);
        }
        return [.. columns.OrderBy(c => c == "comment" ? 100 : Array.IndexOf(Order, c) is >= 0 and var at ? at : 50)];
    }

    public static UIElement View(List<Line> lines, string? type = null, string? language = null)
    {
        OneComment(lines, language);
        var code = type is "OB" or "FB" or "FC" or "UDT";
        var frame = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE0));
        var head = new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xF0));
        var accent = new SolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xB8));
        var icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        var shown = new ObservableCollection<Line>(Shown(lines));
        var grid = new DataGrid
        {
            IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserSortColumns = false, HeadersVisibility = DataGridHeadersVisibility.All, RowHeaderWidth = 34,
            GridLinesVisibility = DataGridGridLinesVisibility.All, HorizontalGridLinesBrush = frame, VerticalGridLinesBrush = frame, RowHeight = 27,
            BorderThickness = new Thickness(0), Background = Brushes.White, EnableRowVirtualization = true, EnableColumnVirtualization = true,
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader, SelectionUnit = DataGridSelectionUnit.CellOrRowHeader, ItemsSource = shown,
        };

        // the lines are numbered as they are in sight
        var number = new FrameworkElementFactory(typeof(Border));
        number.SetValue(Border.BackgroundProperty, head);
        number.SetValue(Border.BorderBrushProperty, frame);
        number.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
        var digits = new FrameworkElementFactory(typeof(ContentPresenter));
        digits.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        digits.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        number.AppendChild(digits);
        grid.RowHeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridRowHeader))
        {
            Setters = { new Setter(Control.TemplateProperty, new ControlTemplate(typeof(System.Windows.Controls.Primitives.DataGridRowHeader)) { VisualTree = number }), new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x5B, 0x65, 0x72))) },
        };
        grid.RowStyle = new Style(typeof(DataGridRow), Application.Current?.TryFindResource(typeof(DataGridRow)) as Style)
        {
            Triggers = { new DataTrigger { Binding = new Binding(nameof(Line.IsSection)), Value = true, Setters = { new Setter(Control.BackgroundProperty, head) } } },
        };
        grid.LoadingRow += (_, e) => e.Row.Header = e.Row.GetIndex() + 1;
        void Number()
        {
            for (var i = 0; i < shown.Count; i++)
                if (grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow row) row.Header = i + 1;
        }

        void Toggle(Line line)
        {
            if (line.Children.Count == 0) return;
            var at = shown.IndexOf(line);
            var inside = Shown(line.Children).Count();
            line.IsOpen = !line.IsOpen;
            if (line.IsOpen) foreach (var child in Shown(line.Children)) shown.Insert(++at, child);
            else for (; inside > 0; inside--) shown.RemoveAt(at + 1);
            shown[shown.IndexOf(line)] = line;   // draws the sign again
            grid.Dispatcher.BeginInvoke(Number, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        var sign = new FrameworkElementFactory(typeof(TextBlock));
        sign.SetBinding(TextBlock.TextProperty, new Binding(nameof(Line.Sign)));
        sign.SetValue(TextBlock.FontFamilyProperty, icons);
        sign.SetValue(TextBlock.FontSizeProperty, 8.0);
        sign.SetValue(FrameworkElement.WidthProperty, 16.0);
        sign.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var mark = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
        mark.SetValue(FrameworkElement.WidthProperty, 5.0);
        mark.SetValue(FrameworkElement.HeightProperty, 5.0);
        mark.SetValue(FrameworkElement.MarginProperty, new Thickness(18, 0, 6, 0));
        mark.SetValue(System.Windows.Shapes.Shape.FillProperty, accent);
        mark.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Line.Mark)));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Line.Name)));
        name.SetBinding(TextBlock.FontWeightProperty, new Binding(nameof(Line.Weight)));
        var cell = new FrameworkElementFactory(typeof(StackPanel));
        cell.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        cell.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        cell.SetBinding(FrameworkElement.MarginProperty, new Binding(nameof(Line.Indent)));
        cell.AppendChild(mark);
        cell.AppendChild(sign);
        cell.AppendChild(name);
        cell.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((sender, e) =>
        {
            if (sender is not FrameworkElement { DataContext: Line line } element) return;
            if (e.ClickCount != 2 && e.GetPosition(element).X > (line.IsSection ? 18 : 46)) return;
            Toggle(line);
            e.Handled = true;
        }));
        var tag = new FrameworkElementFactory(typeof(TextBlock));
        tag.SetValue(TextBlock.TextProperty, "\uE8EC");
        tag.SetValue(TextBlock.FontFamilyProperty, icons);
        tag.SetValue(TextBlock.FontSizeProperty, 11.0);
        tag.SetValue(TextBlock.ForegroundProperty, accent);
        tag.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        tag.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.Columns.Add(new DataGridTemplateColumn { CellTemplate = new DataTemplate { VisualTree = tag }, Width = 28, CanUserResize = false });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Name", CellTemplate = new DataTemplate { VisualTree = cell }, ClipboardContentBinding = new Binding(nameof(Line.Name)), MinWidth = 190 });
        foreach (var key in Columns(lines, type))
        {
            var column = new DataGridTextColumn { Header = Header(key, code), Binding = new Binding($"Values[{key}]") { Mode = BindingMode.OneWay, FallbackValue = "" }, MaxWidth = 600, MinWidth = key switch { "dataType" => 120, "startValue" => 110, "comment" => 300, _ => 0 } };
            if (Flag(key, lines)) DetailViews.ShowAsCheck(column);
            if (key.StartsWith("external", StringComparison.Ordinal))
            {
                // long names are cut, the tooltip has them in full
                var title = new FrameworkElementFactory(typeof(TextBlock));
                title.SetBinding(TextBlock.TextProperty, new Binding());
                title.SetBinding(FrameworkElement.ToolTipProperty, new Binding());
                title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                column.HeaderTemplate = new DataTemplate { VisualTree = title };
                column.Width = 100;
            }
            if (key == "comment")
                column.ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(FrameworkElement.ToolTipProperty, new Binding("Values[commentTip]") { FallbackValue = null }) } };
            grid.Columns.Add(column);
        }
        var types = grid.Columns.FirstOrDefault(c => c.Header as string == Header("dataType", code));
        ObjectLinks.WithRows(grid, (item, column) => item is not Line { IsSection: false } line ? null
            : column == types && line["dataType"] is { } declared && CodeReferences.Read(declared, new CodeLanguage(Step7: true)).FirstOrDefault() is { } used ? new ObjectLink(used.Text)
            : new ObjectLink("#" + line.Path) { SelectOnly = line.Children.Count > 0 && column == grid.Columns[1] });
        return ObjectLinks.WithPlaces(grid, at =>
        {
            if (at.Item is null) return false;
            var wanted = System.Text.RegularExpressions.Regex.Replace(at.Item.TrimStart('#'), @"\[[^\]]*\]", "");
            // the structures around the element are opened, as far as the table has them
            Line? found = null;
            for (var level = lines.SelectMany(l => l.IsSection ? l.Children : [l]); level.FirstOrDefault(l => wanted.Equals(l.Path, StringComparison.OrdinalIgnoreCase) || wanted.StartsWith(l.Path + ".", StringComparison.OrdinalIgnoreCase)) is { } next; level = next.Children)
            {
                if (found is { IsOpen: false }) Toggle(found);
                found = next;
            }
            return ObjectLinks.ShowRow(grid, found);
        });
    }

    private static bool Flag(string key, IReadOnlyList<Line> lines) => DetailViews.IsFlag(key, All(lines).Select(l => l[key]));
}
