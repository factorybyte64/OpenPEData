using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Online;

namespace OpenPEData.Viewer;

/// <summary>Detail views of a connected CPU.</summary>
internal static class OnlineViews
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

    public static UIElement Status(PlcStatus s, PlcConnection plc, Action refresh, Action disconnect)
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
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(Bar(("Refresh", refresh), ("Disconnect", disconnect)));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static StackPanel Bar(params (string Text, Action Click)[] buttons)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };
        foreach (var (text, click) in buttons)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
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

    public static UIElement Blocks(IReadOnlyList<OnlineBlock> blocks) => Table(BlockRows(blocks), "The CPU holds no blocks.");

    internal static List<Dictionary<string, string?>> VariableRows(IReadOnlyList<OnlineVariable> variables) =>
        variables.Select(v => new Dictionary<string, string?>
        {
            ["Name"] = v.Name, ["Data type"] = v.DataType, ["Address"] = v.Address, ["Value"] = v.Value,
        }).ToList();

    public static UIElement Tags(IReadOnlyList<OnlineVariable> tags, Action refresh) =>
        WithBar(Table(VariableRows(tags), "The CPU holds no PLC tags."), refresh, Count(tags.Count, "tag"));

    public static UIElement DbValues(OnlineDbValues db, Action refresh) =>
        WithBar(Table(VariableRows(db.Variables), "The data block has no variables."), refresh,
            Count(db.Variables.Count, "value") + (db.Problems.Count == 0 ? "" : "  ·  " + string.Join("; ", db.Problems)));

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}, read {DateTime.Now:HH:mm:ss}";

    internal static List<Dictionary<string, string?>> DiagnosticRows(IReadOnlyList<DiagnosticEntry> entries) =>
        entries.Select(e => new Dictionary<string, string?>
        {
            ["No."] = e.Index.ToString(CultureInfo.InvariantCulture),
            ["Time (UTC)"] = e.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            ["Event"] = "16#" + e.EventId.ToString("X4", CultureInfo.InvariantCulture),
            ["Direction"] = e.IsIncoming ? "incoming" : "outgoing",
            ["Category"] = e.Category,
            ["Text"] = string.Join(" ", (e.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            ["Details"] = string.Join("; ", e.Details),
        }).ToList();

    public static UIElement Diagnostics(IReadOnlyList<DiagnosticEntry> entries, Action refresh) =>
        WithBar(Table(DiagnosticRows(entries), "The diagnostic buffer is empty."), refresh, Count(entries.Count, "entry").Replace("entrys", "entries"));

    internal static List<Dictionary<string, string?>> AlarmRows(IReadOnlyList<OnlineAlarm> alarms) =>
        alarms.Select(a => new Dictionary<string, string?>
        {
            ["Time (UTC)"] = a.ComingUtc?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            ["Text"] = a.Text, ["Source"] = a.Source, ["Info"] = string.Join(" ", a.Info.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            ["Event"] = a.EventId is { } e ? "16#" + e.ToString("X4", CultureInfo.InvariantCulture) : null,
            ["Priority"] = a.Priority?.ToString(CultureInfo.InvariantCulture),
        }).ToList();

    public static UIElement Alarms(IReadOnlyList<OnlineAlarm> alarms, Action refresh) =>
        WithBar(Table(AlarmRows(alarms), "No alarm is pending."), refresh, Count(alarms.Count, "alarm"));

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
        BlockMonitorVerdict.Verified or BlockMonitorVerdict.DebugInfo => "#2E9E5B",
        BlockMonitorVerdict.Unverified => "#C98204",
        BlockMonitorVerdict.Refused => "#C0362C",
        BlockMonitorVerdict.NeedsProbing => "#3B6FD8",
        _ => "#00808B",
    });

    internal static string VerdictWord(BlockMonitorVerdict verdict) => verdict switch
    {
        BlockMonitorVerdict.Verified => "verified",
        BlockMonitorVerdict.Unverified => "unverified",
        BlockMonitorVerdict.Refused => "refused",
        BlockMonitorVerdict.NeedsProbing => "measuring points not known yet",
        BlockMonitorVerdict.Graph => "GRAPH",
        _ => "from debug information",
    };

    internal static string VerdictMeaning(BlockMonitorVerdict verdict) => verdict switch
    {
        BlockMonitorVerdict.Verified => "The positions of the measuring points are verified: values are shown at the right statement or rung.",
        BlockMonitorVerdict.Unverified => "The positions of the measuring points are not verified: monitoring is refused.",
        BlockMonitorVerdict.Refused => "The program status of this block cannot be shown.",
        BlockMonitorVerdict.NeedsProbing => "Monitoring determines the measuring points first, then the positions are checked.",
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

    /// <summary>The assessment of a block with the mapping of its measuring points.</summary>
    public static UIElement Assessment(BlockMonitorAssessment a)
    {
        var panel = new DockPanel();
        var rows = KeyValues(AssessmentRows(a), VerdictBrush(a.Verdict));
        DockPanel.SetDock(rows, Dock.Top);
        panel.Children.Add(rows);
        panel.Children.Add(new TextBox
        {
            Text = a.MeasuringPoints ?? "The mapping of the measuring points is known after the block was monitored once.",
            IsReadOnly = true, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = (Brush)Application.Current.FindResource("Line"),
            Padding = new Thickness(14, 10, 14, 10), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        return panel;
    }

    internal static List<string[]> RuleRows(MonitorSafetyInfo info) => [.. info.Rules.Select(r => new[] { r.Name, r.State })];

    /// <summary>The rules that protect the CPU while blocks are monitored.</summary>
    public static UIElement MonitoringRules(MonitorSafetyInfo info) => new ScrollViewer
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Content = KeyValues(RuleRows(info), null, info.Rules.Select(r => r.Restricts).ToList()),
    };

    private static Grid KeyValues(List<string[]> rows, Brush? first, IReadOnlyList<bool>? restricts = null)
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
            if (restricts != null) value.Foreground = LadDiagram.Fill(restricts[i] ? "#8A5A00" : "#1E7B45");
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

    public static UIElement NeedsDictionaries(string what) =>
        Message(what + (what.EndsWith("s", StringComparison.Ordinal) && what != "Program status" ? " need" : " needs") + " a dictionary folder: choose it in Settings, Online, and connect again.");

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
