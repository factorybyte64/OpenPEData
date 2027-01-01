using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>Builds the detail tabs for a tree node. Tab contents are created when the tab is first shown.</summary>
public static class DetailViews
{
    private static readonly JsonSerializerOptions JsonOut = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Lists with their own views; not repeated as generic tables.</summary>
    private static readonly HashSet<string> SpecialLists = ["interface", "networks", "members"];

    public static List<(string Header, Func<UIElement> Create)> Tabs(TreeNode node)
    {
        var tabs = new List<(string, Func<UIElement>)>();
        var data = node.Data;
        if (node.Kind == NodeKind.Network && node.Tag is JsonNode project) return NetworkView.Tabs(node, project);
        var folder = node.Kind is NodeKind.Folder or NodeKind.BlocksFolder or NodeKind.TagsFolder or NodeKind.TypesFolder
            or NodeKind.ScreensFolder or NodeKind.Libraries or NodeKind.Project;
        if (node.Children.Count > 0 && (folder || data is not JsonObject))
            tabs.Add(($"Content ({node.Children.Count})", () => Children(node)));
        if (data is not JsonObject obj)
        {
            if (tabs.Count == 0)
                tabs.Add(("Info", () => Text(data?.ToJsonString(JsonOut) ?? "No data for this node.")));
            return tabs;
        }
        // folders share the data object of their PLC/HMI; repeating it there would only confuse
        if (folder && node.Kind != NodeKind.Project && node.Kind != NodeKind.Libraries) return tabs;

        var props = node.Kind == NodeKind.HwItem ? PropertyView.Hardware(obj, TreeBuilder.HiddenParts(obj))
            : PropertyView.Rows(obj, node.Kind == NodeKind.Hardware ? ["parameters"] : [.. node.ListsInTree, .. SpecialLists, "simaticml", "code"]);
        if (props.Count > 0) tabs.Add(("Properties", () => PropertyView.View(props)));

        if (obj["networks"] is JsonArray nets && nets.Count > 0)
        {
            tabs.Insert(0, ("Program", () => BlockView.Create(obj)));
            if (nets.Any(n => n?["graphRole"] != null))
                tabs.Insert(1, ("Conditions", () => new NetworkDiagrams(ProjectNetworks.Read(obj).Networks, numbered: false).View));
        }
        else if (obj["interface"] is JsonArray iface && iface.Count > 0)
            tabs.Add(("Interface", () => StructureTable.View(StructureTable.Sections(iface))));
        if (obj["members"] is JsonArray members && members.Count > 0)
            tabs.Add(($"Elements ({members.Count})", () => StructureTable.View(StructureTable.Elements(members), "UDT")));
        if (obj["code"] is JsonValue cv && cv.TryGetValue<string>(out var code) && code.Length > 0)
            tabs.Add(("Code", () => Text(code, mono: true)));
        if (obj["simaticml"] is JsonArray sml && sml.Any(x => x is not null))
            tabs.Add(("SimaticML", () => Text(string.Join("\n\n", sml.Select((x, i) => x is null ? null
                : $"<!-- Network {i + 1} -->\n{TreeBuilder.Str(x)}").Where(x => x is not null)), mono: true)));

        if (node.Kind == NodeKind.Screen)
            tabs.Add(("Preview", () => ScreenPreview.Preview(obj, Arr(obj["items"]))));
        if (node.Kind == NodeKind.LibVersion && obj["content"] is JsonObject content && Arr(content["items"]).Any())
            tabs.Add(("Preview", () => ScreenPreview.Preview(content, Arr(content["items"]))));
        // library image types: the image of the version, on the type that of its default version
        if (node.Kind == NodeKind.LibVersion && obj["image"] is JsonObject image)
            tabs.Add(("Preview", () => ScreenPreview.GraphicPreview(image)));
        if (node.Kind == NodeKind.LibType && ScreenRenderer.TypeImage(obj) is { } typeImage)
            tabs.Add(("Preview", () => ScreenPreview.GraphicPreview(typeImage)));

        foreach (var (path, arr) in ObjectLists(obj, "", 0))
        {
            if (path.Length == 0) continue;
            var top = path.Split('.')[0];
            // objects shown as their own tree nodes (project: network, umac, plcAlarms ...) also skip their nested lists
            if ((node.ListsInTree.Contains(top)) || (!path.Contains('.') && SpecialLists.Contains(top))) continue;
            var a = arr;
            if (path == "items" && (node.Kind == NodeKind.Screen || node.Kind == NodeKind.LibVersion) || path == "content.items")
            {
                var screen = path == "items" ? obj : (JsonObject)obj["content"]!;
                tabs.Add(($"Screen items ({a.Count})", () => ScreenItems.View(screen)));
                continue;
            }
            tabs.Add(($"{Label(path)} ({a.Count})", () => LinkOf(node, path) is { } link
                ? Linked(Grid(ListTable(a), true), [.. a], link, o => TreeBuilder.Str(o["name"]) is { Length: > 0 } name ? name : TreeBuilder.Str(o["address"])) : Grid(ListTable(a), true)));
        }

        if (tabs.Count == 0)
            tabs.Add(node.Children.Count > 0 ? ($"Content ({node.Children.Count})", () => Children(node)) : ("Info", () => Text("No data for this node.")));
        return tabs;
    }

    // ---------- tables ----------

    /// <summary>Opens an object of the tree from a table; set by the main window.</summary>
    public static Action<TreeNode>? Open { get; set; }

    /// <summary>The children of a node as a table; a double click opens the child.</summary>
    private static UIElement Children(TreeNode node)
    {
        var children = node.Children.ToList();
        var table = ToTable(ChildRows(children));
        return OpenOnDoubleClick(Grid(table, true), row => children[table.Rows.IndexOf(row)]);
    }

    /// <summary>Blocks with address, type and language; other objects with the note of the tree.</summary>
    internal static List<Dictionary<string, string?>> ChildRows(IReadOnlyList<TreeNode> children)
    {
        var blocks = children.Any(c => c.Kind == NodeKind.Block);
        return children.Select(c =>
        {
            var d = new Dictionary<string, string?> { ["Name"] = c.Name, [blocks ? "Address" : "Info"] = c.Suffix };
            if (c.Data is JsonObject o && c.Kind != NodeKind.BlocksFolder)
                foreach (var k in new[] { "type", "language", "dataType", "address", "group" })
                    if (o[k] is JsonValue v) d[k] = k switch { "type" => BlockType(Scalar(v)), "language" => Language(Scalar(v)), _ => Scalar(v) };
            return d;
        }).ToList();
    }

    internal static string? BlockType(string? type) => type switch
    {
        "GlobalDB" => "Global DB", "InstanceDB" => "Instance DB", "ArrayDB" => "Array DB", "TechnologyDB" => "Technology object", "TypedDB" => "DB of a data type", _ => type,
    };

    internal static string? Language(string? language) => language == "GRAPH_PLUS" ? "GRAPH" : language;

    /// <summary>Opens the object of a row with a double click (not on column headers and scroll bars).</summary>
    internal static UIElement OpenOnDoubleClick(UIElement element, Func<DataRow, TreeNode?> target) =>
        ObjectLinks.WithRows(element, (item, _) => item is DataRowView row && target(row.Row) is { } node ? new ObjectLink("", node) : null);

    /// <summary>A table whose rows stand for the objects of a list, named by <paramref name="link"/>; <paramref name="name"/>: how a place in the object names a row.</summary>
    internal static UIElement Linked(UIElement element, IReadOnlyList<JsonNode?> objects, Func<JsonNode, string?> link, Func<JsonNode, string?> name)
    {
        if (element is not DataGrid { ItemsSource: DataView view } grid) return element;
        ObjectLinks.WithRows(grid, (item, _) => item is DataRowView row && objects[view.Table!.Rows.IndexOf(row.Row)] is { } o && link(o) is { Length: > 0 } text ? new ObjectLink(text) : null);
        return ObjectLinks.WithPlaces(grid, at => at.Item is { } wanted && objects.ToList().FindIndex(o => o is not null && name(o) is { Length: > 0 } own
                && (own.Equals(wanted, StringComparison.OrdinalIgnoreCase) || wanted.StartsWith(own + ".", StringComparison.OrdinalIgnoreCase) || wanted.StartsWith(own + "[", StringComparison.OrdinalIgnoreCase))) is >= 0 and var index
            && ObjectLinks.ShowRow(grid, view.Cast<DataRowView>().FirstOrDefault(r => r.Row == view.Table!.Rows[index])));
    }

    /// <summary>What the rows of a list of a node name in the program; null: nothing.</summary>
    private static Func<JsonNode, string?>? LinkOf(TreeNode node, string path) => (node.Kind, path) switch
    {
        (NodeKind.TagTable or NodeKind.AllTags, "tags") => t => TreeBuilder.Str(t["name"]) is { } name ? "\"" + name + "\"" : null,
        (NodeKind.WatchTable, "entries") => e => TreeBuilder.Str(e["name"]) is { Length: > 0 } name ? name : TreeBuilder.Str(e["address"]),
        (NodeKind.Alarms, "discreteAlarms" or "analogAlarms") => a => TreeBuilder.Str(a["triggerTag"]) is { Length: > 0 } tag ? "\"" + tag + "\"" : null,
        _ => null,
    };

    /// <summary>Tab titles for the list properties of the parser JSON.</summary>
    public static readonly Dictionary<string, string> Labels = new()
    {
        ["tags"] = "Tags", ["items"] = "Screen items", ["alarmClasses"] = "Alarm classes",
        ["discreteAlarms"] = "Discrete alarms", ["analogAlarms"] = "Analog alarms", ["textLists"] = "Text lists",
        ["cycles"] = "Cycles", ["connections"] = "Connections", ["versions"] = "Versions", ["instances"] = "Instances",
        ["entries"] = "Entries", ["events"] = "Events", ["dynamizations"] = "Dynamizations",
        ["dependsOn"] = "Dependencies", ["contents"] = "Content", ["context"] = "Context", ["usedBy"] = "Used by",
        ["masterCopies"] = "Master copies", ["types"] = "Types", ["deviceGroups"] = "Device groups",
        ["referencedObjects"] = "Referenced objects", ["parts"] = "Parts", ["categories"] = "Categories",
        ["unresolvedTags"] = "Unresolved tags", ["instanceOf"] = "Instance of",
        ["localTags"] = "Local tags", ["parameters"] = "Parameters", ["properties"] = "Property list",
        ["referencedBy"] = "Referenced by", ["elements"] = "Elements", ["folders"] = "Folders",
        ["systemFolders"] = "System folders", ["versionsWithoutType"] = "Versions without type",
        ["environmentObjects"] = "Objects of the hidden device", ["standardObjects"] = "Standard objects",
        ["references"] = "Usages", ["addresses"] = "Addresses", ["files"] = "Files", ["commits"] = "Commits",
        ["problems"] = "Problems", ["recordHashErrors"] = "Record hash errors", ["SelectionItems"] = "Selection items",
        ["Points"] = "Points", ["Entries"] = "Entries", ["screens"] = "Screens", ["tagTables"] = "Tag tables",
        ["interface"] = "Interface", ["content"] = "Content", ["layers"] = "Layers",
        ["subnets"] = "Subnets", ["ioSystems"] = "IO systems", ["syncDomains"] = "Domains", ["portLinks"] = "Port interconnections",
        ["nodes"] = "Nodes", ["certificates"] = "Certificates", ["users"] = "Users", ["roles"] = "Roles",
        ["alarms"] = "Alarms", ["units"] = "Software units", ["supervisions"] = "Supervisions",
        ["runtimeGroups"] = "F-runtime groups", ["fModules"] = "F-I/O", ["interfaces"] = "Interfaces",
        ["dataLogs"] = "Data logs", ["alarmLogs"] = "Alarm logs", ["auditTrails"] = "Audit trails",
        ["loggingTags"] = "Logging tags", ["runtimeSettings"] = "Runtime settings",
        ["runtimeLanguages"] = "Runtime languages", ["functions"] = "Functions", ["graphicLists"] = "Graphic lists",
        ["opcUaAlarmTypes"] = "OPC UA alarm types", ["parameterSets"] = "Parameter sets",
        ["functionKeys"] = "Function keys", ["nodes"] = "Nodes",
    };

    /// <summary>Tab title of a (possibly dotted) list path, e.g. "interface.tags" = "Interface: Tags".</summary>
    private static string Label(string path) =>
        Labels.TryGetValue(path, out var l) ? l
            : string.Join(": ", path.Split('.').Where(s => s != "content").DefaultIfEmpty("content").Select(s => Labels.TryGetValue(s, out var w) ? w : Caption(s)));

    /// <summary>Arrays of objects in the object and its nested dictionaries (depth ≤ 2), with dotted paths.</summary>
    private static IEnumerable<(string, JsonArray)> ObjectLists(JsonObject o, string prefix, int depth)
    {
        foreach (var (k, v) in o)
        {
            if (v is JsonArray a && a.Count > 0 && a.Any(x => x is JsonObject))
                yield return (prefix + k, a);
            else if (v is JsonObject sub && depth < 2)
                foreach (var x in ObjectLists(sub, prefix + k + ".", depth + 1))
                    yield return x;
        }
    }

    private static DataTable ListTable(JsonArray arr)
    {
        var rows = arr.Select(x => x is JsonObject o ? Flatten(o) : new Dictionary<string, string?> { ["Value"] = Scalar(x) }).ToList();
        // identifiers, bytes and names of catalog files are for the project file only
        foreach (var key in rows.SelectMany(r => r.Keys).Distinct().ToList())
        {
            var values = rows.Select(r => r.GetValueOrDefault(key)).Where(v => !string.IsNullOrEmpty(v)).ToList();
            if (PropertyView.IsInternalKey(key) || values.Count > 0 && values.All(PropertyView.IsInternal))
                foreach (var row in rows) row.Remove(key);
        }
        return ToTable(rows);
    }

    internal static Dictionary<string, string?> Flatten(JsonObject o, string? skip = null)
    {
        var d = new Dictionary<string, string?>();
        void Walk(JsonObject x, string prefix)
        {
            foreach (var (k, v) in x)
            {
                if (prefix.Length == 0 && k == skip) continue;
                switch (v)
                {
                    case JsonObject sub:
                        Walk(sub, prefix + k + ".");
                        break;
                    case JsonArray a when a.All(e => e is null or JsonValue):
                        d[prefix + k] = string.Join(", ", a.Select(Scalar));
                        break;
                    case JsonArray a:
                        d[prefix + k] = a.Count == 0 ? "" : $"[{a.Count}]";
                        break;
                    default:
                        d[prefix + k] = Scalar(v);
                        break;
                }
            }
        }
        Walk(o, "");
        return d;
    }

    public static DataTable ToTable(List<Dictionary<string, string?>> rows)
    {
        var cols = new List<string>();
        var seen = new HashSet<string>();
        foreach (var r in rows)
            foreach (var k in r.Keys)
                if (seen.Add(k)) cols.Add(k);
        // columns that are empty in every row only add noise
        cols = cols.Where(c => rows.Any(r => !string.IsNullOrEmpty(r.GetValueOrDefault(c)))).ToList();

        var t = new DataTable();
        for (var i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            var numeric = rows.All(r => r.GetValueOrDefault(c) is not { Length: > 0 } s
                                        || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
            var col = t.Columns.Add("c" + i, numeric ? typeof(double) : typeof(string));
            col.Caption = c;
            col.AllowDBNull = true;
        }
        foreach (var r in rows)
        {
            var row = t.NewRow();
            for (var i = 0; i < cols.Count; i++)
            {
                var v = r.GetValueOrDefault(cols[i]);
                if (string.IsNullOrEmpty(v)) continue;
                row[i] = t.Columns[i].DataType == typeof(double)
                    ? double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)
                    : v;
            }
            t.Rows.Add(row);
        }
        return t;
    }

    // ---------- controls ----------

    /// <summary>A column that only says yes or no (start values stay as they are written).</summary>
    internal static bool IsFlag(string column, IEnumerable<string?> values)
    {
        if (column.Contains("value", StringComparison.OrdinalIgnoreCase)) return false;
        var any = false;
        foreach (var v in values)
        {
            if (string.IsNullOrEmpty(v)) continue;
            if (v is not ("true" or "false")) return false;
            any = true;
        }
        return any;
    }

    /// <summary>Shows a check mark for "true" and nothing for "false".</summary>
    internal static void ShowAsCheck(DataGridTextColumn column)
    {
        if (column.Binding is System.Windows.Data.Binding binding) binding.Converter = new CheckMark();
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center));
        column.ElementStyle = style;
    }

    private sealed class CheckMark : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value as string == "true" ? "✓" : "";
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    internal static UIElement Grid(DataTable table, bool captions)
    {
        var g = new DataGrid
        {
            IsReadOnly = true,
            AutoGenerateColumns = true,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE7, 0xEB)),
            AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFB)),
            BorderThickness = new Thickness(0),
            Background = Brushes.White,
            FontFamily = new FontFamily("Segoe UI"),
            EnableRowVirtualization = true,
            EnableColumnVirtualization = true,
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader,
            SelectionUnit = DataGridSelectionUnit.CellOrRowHeader,
        };
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(g, true);
        g.AutoGeneratingColumn += (_, e) =>
        {
            var col = table.Columns[e.PropertyName];
            if (col == null) return;
            if (captions || col.Caption != col.ColumnName) e.Column.Header = captions ? Caption(col.Caption) : col.Caption;
            if (table.Rows.Count > 0 && table.Rows.Cast<DataRow>().Select(row => row[col] as string).Where(v => v is not null).ToList() is { Count: > 0 } all && all.All(PropertyView.IsColor))
            {
                e.Column = new DataGridTemplateColumn { Header = e.Column.Header, CellTemplate = PropertyView.Swatch(col.ColumnName), SortMemberPath = col.ColumnName, ClipboardContentBinding = new System.Windows.Data.Binding(col.ColumnName) };
                return;
            }
            if (e.Column is DataGridTextColumn tc)
            {
                if (IsFlag(col.Caption, table.Rows.Cast<DataRow>().Select(row => row[col] as string)))
                {
                    ShowAsCheck(tc);
                    return;
                }
                tc.MaxWidth = 600;
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
                    new System.Windows.Data.Binding(col.ColumnName)));
                tc.ElementStyle = style;
            }
        };
        g.ItemsSource = table.DefaultView;
        return g;
    }

    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["plc"] = "PLC", ["hmi"] = "HMI", ["db"] = "DB", ["fb"] = "FB", ["fc"] = "FC", ["ob"] = "OB", ["id"] = "ID",
        ["ip"] = "IP", ["opc"] = "OPC", ["ua"] = "UA", ["udt"] = "UDT", ["url"] = "URL", ["hw"] = "HW",
    };

    /// <summary>Column caption in plain words: "dataType" = "Data type", "tagTable" = "Tag table", "plc" = "PLC",
    /// "comment.en-US" = "Comment (en-US)", "texts.alarmText.en-US" = "Alarm text (en-US)".</summary>
    public static string Caption(string key)
    {
        if (key.Length == 0 || key.Contains(' ')) return key;
        var parts = key.Split('.');
        string? culture = null;
        if (parts.Length > 1 && System.Text.RegularExpressions.Regex.IsMatch(parts[^1], "^[a-z]{2,3}(-[A-Za-z0-9]+)*$") && parts[^1].Contains('-'))
        {
            culture = parts[^1];
            parts = parts[..^1];
        }
        // the last meaningful part names the column ("texts.alarmText" = "Alarm text"); other parent parts as prefix
        var name = parts.Length > 1 && parts[0] is "texts" ? parts[^1] : string.Join(" ", parts);
        var words = System.Text.RegularExpressions.Regex.Matches(name, "[A-Z]{2,}(?=[A-Z][a-z]|\\b|[0-9])|[A-Z]?[a-z]+|[A-Z]+|[0-9]+")
            .Select(m => Words.TryGetValue(m.Value, out var w) ? w : m.Value.ToLowerInvariant()).ToList();
        if (words.Count == 0) return key;
        if (words[0].Length > 0 && char.IsLower(words[0][0])) words[0] = char.ToUpperInvariant(words[0][0]) + words[0][1..];
        var text = string.Join(" ", words);
        return culture == null ? text : $"{text} ({culture})";
    }

    internal static UIElement Text(string text, bool mono = false) => new TextBox
    {
        Text = text,
        IsReadOnly = true,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(8),
        FontFamily = new FontFamily(mono ? "Cascadia Mono, Consolas" : "Segoe UI"),
        FontSize = mono ? 12.5 : 13,
        TextWrapping = mono ? TextWrapping.NoWrap : TextWrapping.Wrap,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        AcceptsReturn = true,
    };

    internal static string Texts(JsonNode? n) =>
        n is JsonObject o ? string.Join("; ", o.Select(kv => $"{kv.Key}: {Scalar(kv.Value)}")) : "";

    // ---------- helpers ----------


    internal static string? Scalar(JsonNode? n) => n switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v => v.ToJsonString(),
        _ => n.ToJsonString(),
    };

    private static IEnumerable<JsonNode> Arr(JsonNode? n) => TreeBuilder.Arr(n);
}
