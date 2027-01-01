using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>Detail views of a connected CPU.</summary>
internal static partial class OnlineViews
{
    private static string Ms(TimeSpan? t) => t is { } v ? v.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms" : "";

    /// <summary>The rows of the status page (label, value).</summary>
    internal static List<(string Label, string Value)> StatusRows(PlcStatus s, string host, bool encrypted) =>
    [
        ("Address", host),
        ("Operating state", s.OperatingState),
        ("Order number", s.OrderNumber ?? ""),
        ("Serial number", s.SerialNumber ?? ""),
        ("Firmware", s.Firmware ?? ""),
        ("Hardware version", s.HardwareVersion?.ToString() ?? ""),
        ("Protection level", s.ProtectionLevel?.ToString() ?? ""),
        ("Cycle time", s.LastCycle is null ? "" : $"{Ms(s.LastCycle)} (shortest {Ms(s.ShortestCycle)}, longest {Ms(s.LongestCycle)})"),
        ("Connection", encrypted ? "encrypted (TLS)" : "not encrypted (CPU firmware without TLS)"),
        ("Access", "read-only"),
    ];

    public static UIElement Status(PlcStatus s, S7CommPlusConnection plc, IReadOnlyList<string> languages, Action<string> choose, Action refresh, Action disconnect)
    {
        var grid = new Grid { Margin = new Thickness(16, 14, 16, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var muted = (Brush)Application.Current.FindResource("Muted");
        var row = 0;
        foreach (var (label, value) in StatusRows(s, plc.Host, plc.IsEncrypted))
        {
            if (value.Length == 0) continue;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Foreground = muted, Margin = new Thickness(0, 3, 0, 3) };
            var v = new TextBox
            {
                Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap,
            };
            if (label == "Operating state")
            {
                v.FontWeight = FontWeights.SemiBold;
                v.Foreground = s.IsRunning ? new SolidColorBrush(Color.FromRgb(0x1E, 0x7B, 0x34)) : new SolidColorBrush(Color.FromRgb(0xB3, 0x6B, 0x00));
            }
            Grid.SetRow(l, row);
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
            row++;
        }
        if (languages.Count > 0)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = "Language of the texts", Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
            var box = Languages(languages, plc.TextLanguage, choose);
            Grid.SetRow(label, row);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.Children.Add(label);
            grid.Children.Add(box);
        }
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(Bar(("Refresh", refresh), ("Go offline", disconnect)));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The languages the CPU has texts in; the one chosen is used for comments, titles, alarms and events.</summary>
    internal static ComboBox Languages(IReadOnlyList<string> languages, string? current, Action<string> choose)
    {
        var box = new ComboBox
        {
            Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 3), Padding = new Thickness(6, 0, 6, 0),
            ToolTip = "Language of comments, titles, alarms and events of the CPU. The list has the languages the CPU has texts in.",
        };
        foreach (string culture in languages) box.Items.Add(new ComboBoxItem { Content = OpenPEData.Online.S7CommPlus.Hardware.TextLanguages.Name(culture), Tag = culture });
        box.SelectedIndex = current is null ? -1 : languages.ToList().IndexOf(current);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: string culture }) choose(culture); };
        return box;
    }

    private static StackPanel Bar(params (string Text, Action Click)[] buttons)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };
        foreach (var (text, click) in buttons)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => click();
            bar.Children.Add(b);
        }
        return bar;
    }

    private static UIElement WithBar(UIElement content, Action refresh, string? note = null)
    {
        var panel = new DockPanel();
        var bar = Bar(("Refresh", refresh));
        if (note != null)
            bar.Children.Add(new TextBlock
            {
                Text = note, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
                Foreground = (Brush)Application.Current.FindResource("Muted"),
            });
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(content);
        return panel;
    }

    private static UIElement Table(List<Dictionary<string, string?>> rows, string empty) =>
        rows.Count == 0 ? Message(empty) : DetailViews.Grid(DetailViews.ToTable(rows), false);

    private static UIElement Message(string text) => new TextBlock
    {
        Text = text, Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap, FontSize = 14,
        Foreground = (Brush)Application.Current.FindResource("Muted"),
    };

    internal static List<Dictionary<string, string?>> BlockRows(IReadOnlyList<OnlineBlock> blocks) =>
        blocks.Select(b => new Dictionary<string, string?>
        {
            ["Type"] = b.Type, ["Number"] = b.Number.ToString(CultureInfo.InvariantCulture), ["Name"] = b.Name, ["Comment"] = b.Comment,
        }).ToList();

    public static UIElement Blocks(IReadOnlyList<OnlineBlock> blocks, Func<OnlineBlock, string?>? comment = null) =>
        Table(BlockRows([.. blocks.Select(b => comment is null ? b : b with { Comment = comment(b) })]), "The CPU holds no blocks.");

    /// <summary>A list of blocks whose rows open the blocks below the folder.</summary>
    internal static UIElement Opening(UIElement table, TreeNode folder) => DetailViews.OpenOnDoubleClick(table, row =>
    {
        string Cell(string caption) => row.Table.Columns.Cast<System.Data.DataColumn>().FirstOrDefault(c => c.Caption == caption) is { } column ? row[column].ToString() ?? "" : "";
        var address = Cell("Type") + Cell("Number");
        return folder.Children.FirstOrDefault(c => c.Suffix == address || c.Name == address);
    });

    internal static List<Dictionary<string, string?>> VariableRows(IReadOnlyList<OnlineVariable> variables) =>
        variables.Select(v => new Dictionary<string, string?>
        {
            ["Name"] = v.Name, ["Data type"] = v.DataType, ["Address"] = v.Address, ["Value"] = v.Value,
        }).ToList();

    public static UIElement Tags(IReadOnlyList<OnlineVariable> tags, Func<CancellationToken, Task<IReadOnlyList<OnlineVariable>>> read, Action refresh, Func<bool, UIElement> caption, MonitorActivity activity) =>
        LiveValues.View(tags, read, refresh, Number(tags.Count, "tag"), "The CPU holds no PLC tags.", caption, activity, name => "\"" + name + "\"");

    /// <summary>The groups and tables of a group of tag tables.</summary>
    public static UIElement TagTables(TreeNode group) => Table([.. group.Children.Select(n => new Dictionary<string, string?> { ["Name"] = n.Name, ["Tags"] = n.Suffix })], "The group is empty.");

    public static UIElement DbValues(OnlineDbValues db, Func<CancellationToken, Task<IReadOnlyList<OnlineVariable>>> read, Action refresh, Func<bool, UIElement> caption, MonitorActivity activity) =>
        LiveValues.View(db.Variables, read, refresh, Number(db.Variables.Count, "variable") + (db.Problems.Count == 0 ? "" : "  ·  " + string.Join("; ", db.Problems)),
            "The data block has no variables.", caption, activity, name => "#" + name);

    private static string Number(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    private static string Count(int n, string noun) => $"{Number(n, noun)}, read {DateTime.Now:HH:mm:ss}";

    /// <summary>A time of the CPU, which counts in UTC, as local time or as it is.</summary>
    private static string Time(DateTime time, bool utc) =>
        (utc ? time : DateTime.SpecifyKind(time, DateTimeKind.Utc).ToLocalTime()).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    internal static List<Dictionary<string, string?>> DiagnosticRows(IReadOnlyList<DiagnosticEntry> entries, bool utc) =>
        entries.Select(e => new Dictionary<string, string?>
        {
            ["No."] = e.Index.ToString(CultureInfo.InvariantCulture),
            [utc ? "Time (UTC)" : "Time"] = Time(e.TimestampUtc, utc),
            ["Event"] = "16#" + e.EventId.ToString("X4", CultureInfo.InvariantCulture),
            ["Direction"] = e.IsIncoming ? "incoming" : "outgoing",
            ["Category"] = e.Category,
            ["Text"] = string.Join(" ", (e.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            ["Details"] = string.Join("; ", e.Details),
        }).ToList();

    public static UIElement Diagnostics(IReadOnlyList<DiagnosticEntry> entries, Action refresh) =>
        WithBar(Table(DiagnosticRows(entries, ViewerSettings.Current.OnlineTimesUtc), "The diagnostic buffer is empty."), refresh, Count(entries.Count, "entry").Replace("entrys", "entries"));

    internal static List<Dictionary<string, string?>> AlarmRows(IReadOnlyList<OnlineAlarm> alarms, bool utc) =>
        alarms.Select(a => new Dictionary<string, string?>
        {
            [utc ? "Time (UTC)" : "Time"] = a.ComingUtc is { } coming ? Time(coming, utc) : null,
            ["Text"] = a.Text, ["Source"] = a.Source, ["Info"] = string.Join(" ", a.Info.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            ["Event"] = a.EventId is { } e ? "16#" + e.ToString("X4", CultureInfo.InvariantCulture) : null,
            ["Priority"] = a.Priority?.ToString(CultureInfo.InvariantCulture),
        }).ToList();

    public static UIElement Alarms(IReadOnlyList<OnlineAlarm> alarms, Action refresh) =>
        WithBar(Table(AlarmRows(alarms, ViewerSettings.Current.OnlineTimesUtc), "No alarm is pending."), refresh, Count(alarms.Count, "alarm"));

    /// <summary>The hardware tree as rows; the level is shown by the indent of the name.</summary>
    internal static List<Dictionary<string, string?>> ModuleRows(OnlineModule root)
    {
        var rows = new List<Dictionary<string, string?>>();
        void Add(OnlineModule m, int depth)
        {
            rows.Add(new Dictionary<string, string?>
            {
                ["Name"] = new string(' ', 3 * depth) + m.Name, ["State"] = m.State,
                ["Hardware ID"] = m.HardwareId?.ToString(CultureInfo.InvariantCulture),
                ["Order number"] = m.OrderNumber, ["Serial number"] = m.SerialNumber, ["Firmware"] = m.Firmware,
            });
            foreach (var c in m.Children) Add(c, depth + 1);
        }
        foreach (var c in root.Children) Add(c, 0);
        return rows;
    }

    public static UIElement Hardware(OnlineModule root, Action refresh)
    {
        var rows = ModuleRows(root);
        int faults = rows.Count(r => r["State"] is { Length: > 0 } s && s != "ok");
        return WithBar(Table(rows, "The CPU reports no hardware."), refresh, faults == 0 ? "no faults" : Count(faults, "fault"));
    }

    internal static List<Dictionary<string, string?>> PortRows(OnlineProfinetInterface pn) =>
        pn.Ports.Select(p => new Dictionary<string, string?>
        {
            ["Port"] = p.Name, ["Link"] = p.LinkUp ? "up" : "down", ["Medium"] = p.Medium, ["Neighbour"] = string.Join("; ", p.Neighbours),
        }).ToList();

    public static UIElement Profinet(OnlineProfinetInterface? pn, Action refresh) => pn == null
        ? WithBar(Message("The CPU does not report its PROFINET interface."), refresh, "")
        : WithBar(Table(PortRows(pn), "The interface has no ports."), refresh,
            $"{pn.StationName}  ·  {pn.MacAddress}  ·  {pn.IpAddress} / {pn.SubnetMask}  ·  router {pn.Router}");

    /// <summary>Colour, word and meaning of the verdicts (the same in the tree and in the tabs).</summary>
    internal static Brush VerdictBrush(BlockMonitorVerdict verdict) => LadDiagram.Fill(verdict switch
    {
        BlockMonitorVerdict.DebugInfo => "#2E9E5B",
        BlockMonitorVerdict.Refused => "#C0362C",
        _ => "#00808B",
    });

    internal static string VerdictWord(BlockMonitorVerdict verdict) => verdict switch
    {
        BlockMonitorVerdict.Refused => "not available",
        BlockMonitorVerdict.Graph => "GRAPH",
        _ => "from debug information",
    };

    internal static string VerdictMeaning(BlockMonitorVerdict verdict) => verdict switch
    {
        BlockMonitorVerdict.Refused => "The program status of this block cannot be shown.",
        BlockMonitorVerdict.Graph => "GRAPH sequence: monitored with one measuring point at the start of the block.",
        _ => "The measuring points come from the debug information the CPU holds for the block, as in the block editor.",
    };

    internal static List<string[]> AssessmentRows(BlockMonitorAssessment a) =>
    [
        ["Verdict", VerdictWord(a.Verdict)],
        ["Meaning", VerdictMeaning(a.Verdict)],
        ["Reason", a.Reason],
        ["Networks", a.Networks.ToString(CultureInfo.InvariantCulture)],
        ["Debug information in the CPU", a.HasDebugInfo ? "yes" : "no"],
        ["Know-how protected", a.KnowHowProtected ? "yes" : "no"],
    ];

    /// <summary>The assessment of a block.</summary>
    public static UIElement Assessment(BlockMonitorAssessment a) => KeyValues(AssessmentRows(a), VerdictBrush(a.Verdict));

    private static Grid KeyValues(List<string[]> rows, Brush? first)
    {
        var grid = new Grid { Margin = new Thickness(16, 14, 16, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var muted = (Brush)Application.Current.FindResource("Muted");
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i][0], Foreground = muted, Margin = new Thickness(0, 3, 0, 3) };
            var value = new TextBox
            {
                Text = rows[i][1], IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap,
            };
            if (i == 0 && first != null) { value.Foreground = first; value.FontWeight = FontWeights.SemiBold; }
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }
        return grid;
    }

    /// <summary>What the viewer did with the CPU, newest line last.</summary>
    public static UIElement Log(IEnumerable<string> lines) => new TextBox
    {
        Text = string.Join(Environment.NewLine, lines), IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(12),
        FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    public static UIElement Source(OnlineBlockSource source)
    {
        if (source.Source is null)
            return Message(source.IsKnowHowProtected ? "The block is know-how protected." : source.Error ?? "The CPU delivered no source for this block.");
        return new TextBox
        {
            Text = source.Source, IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(8),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }
}
