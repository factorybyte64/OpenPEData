using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm;

namespace OpenPEData.Viewer;

/// <summary>Detail views of a CPU connected over S7comm (S7-300/400).</summary>
internal static partial class OnlineViews
{
    private static string Bytes(long? n) => n is { } v ? v.ToString("N0", CultureInfo.InvariantCulture) + " bytes" : "";

    /// <summary>The rows of the status page of an S7comm CPU (label, value).</summary>
    internal static List<(string Label, string Value)> S7StatusRows(S7CommStatus s, string host) =>
    [
        ("Address", host),
        ("Operating state", s.OperatingState),
        ("Mode selector", s.ModeSelector ?? ""),
        ("Module", s.ModuleType ?? ""),
        ("CPU family", s.Family == S7CommFamily.Other ? "" : s.Family.ToString().Replace('_', '-').Replace("Et200Cpu", "ET 200 CPU").Replace("WinAc", "WinAC")),
        ("Order number", s.OrderNumber ?? ""),
        ("Serial number", s.SerialNumber ?? ""),
        ("Firmware", s.Firmware ?? ""),
        ("Hardware version", s.HardwareVersion ?? ""),
        ("Station", s.StationName ?? ""),
        ("Module name", s.ModuleName ?? ""),
        ("Plant designation", s.PlantDesignation ?? ""),
        ("Location", s.Location ?? ""),
        ("Protection level", s.ProtectionLevel is { } p
            ? p + (s.ConfiguredProtectionLevel is { } c && c != p ? $" (configured {c})" : "") : ""),
        ("Cycle time", s.CycleTimeMs is { } ct ? $"{ct} ms (shortest {s.MinCycleTimeMs} ms, longest {s.MaxCycleTimeMs} ms)" : ""),
        ("Clock of the CPU", s.Clock?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? ""),
        ("LEDs", string.Join(", ", s.Leds.Where(l => l.On || l.Flashing).Select(l => l.Name + (l.Flashing ? " (flashing)" : "")))),
        .. s.Memory.Select(m => (m.Name, m.Used is { } u ? Bytes(u) + " used" + (m.Size is { } size and < int.MaxValue ? " of " + Bytes(size) : "") : Bytes(m.Size))),
        ("Connection", $"S7comm, PDU {s.PduLength} bytes"),
        ("Access", "read-only"),
    ];

    public static UIElement S7Status(S7CommStatus s, string host, Action refresh, Action disconnect,
        IReadOnlyList<(string Text, Action Click)>? actions = null)
    {
        var grid = new Grid { Margin = new Thickness(16, 14, 16, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var muted = (Brush)Application.Current.FindResource("Muted");
        var row = 0;
        foreach (var (label, value) in S7StatusRows(s, host).Concat(s.Problems.Select(p => ("Not read", p))))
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
                v.Foreground = s.OperatingState == "RUN" ? new SolidColorBrush(Color.FromRgb(0x1E, 0x7B, 0x34)) : new SolidColorBrush(Color.FromRgb(0xB3, 0x6B, 0x00));
            }
            Grid.SetRow(l, row);
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
            row++;
        }
        var panel = new StackPanel();
        if (actions is { Count: > 0 }) panel.Children.Add(ActionBar("Change the CPU:", actions));
        panel.Children.Add(grid);
        panel.Children.Add(Bar(("Refresh", refresh), ("Disconnect", disconnect)));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    internal static List<Dictionary<string, string?>> S7BlockRows(IReadOnlyList<S7CommBlock> blocks) =>
        blocks.Select(b => new Dictionary<string, string?>
        {
            ["Type"] = b.Type, ["Number"] = b.Number.ToString(CultureInfo.InvariantCulture), ["Language"] = b.Language,
        }).ToList();

    public static UIElement S7Blocks(IReadOnlyList<S7CommBlock> blocks, Action upload,
        IReadOnlyList<(string Text, Action Click)>? actions = null)
    {
        var panel = new DockPanel();
        if (actions is { Count: > 0 })
        {
            var change = ActionBar("Change the CPU:", actions);
            DockPanel.SetDock(change, Dock.Top);
            panel.Children.Add(change);
        }
        var bar = Bar(("Upload to folder …", upload));
        bar.Children.Add(new TextBlock
        {
            Text = "all blocks as .mc7 files, the statement list of code blocks as .awl, and index.json",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Foreground = (Brush)Application.Current.FindResource("Muted"),
        });
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(Table(S7BlockRows(blocks), "The CPU holds no blocks."));
        return panel;
    }

    /// <summary>The addresses entered last in the Values tab.</summary>
    private static string _s7Addresses = "MW0 DB1.DBW0 IW0:INT";

    internal static List<Dictionary<string, string?>> S7ValueRows(IReadOnlyList<S7CommValue> values) =>
        values.Select(v => new Dictionary<string, string?>
        {
            ["Address"] = v.Address, ["Value"] = v.Value ?? "", ["Bytes"] = Convert.ToHexString(v.Bytes), ["Error"] = v.Error ?? "",
        }).ToList();

    /// <summary>Values by address: absolute addresses with an optional format, e.g. MW10 DB1.DBD4:REAL "DB2.DBB0:STRING[20]".</summary>
    public static UIElement S7Values(Func<IReadOnlyList<string>, Task<IReadOnlyList<S7CommValue>>> read,
        Func<IReadOnlyList<string>, CancellationToken, IAsyncEnumerable<IReadOnlyList<S7CommValue>>> watch)
    {
        var panel = new DockPanel();
        var input = new TextBox { Text = _s7Addresses, Padding = new Thickness(4, 3, 4, 3), MinWidth = 420, VerticalContentAlignment = VerticalAlignment.Center };
        var result = new ContentControl { Content = Message("Addresses separated by blanks, e.g. MW10 DB1.DBD4:REAL IW2:INT T5 C3 DB2.DBB0:STRING[20]. Formats: BOOL, BYTE, WORD, DWORD, INT, UINT, DINT, REAL, CHAR, S5TIME, TIME, DATE, TOD, DT, STRING[n].") };
        async void Read()
        {
            _s7Addresses = input.Text.Trim();
            var addresses = _s7Addresses.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (addresses.Length == 0) return;
            result.Content = Message("Reading from the CPU …");
            try
            {
                result.Content = Table(S7ValueRows(await read(addresses)), "No values.");
            }
            catch (Exception ex)
            {
                result.Content = Message(ex.Message);
            }
        }
        CancellationTokenSource? watching = null;
        var bar = Bar(("Read", Read), ("Watch", () => { }));
        var watchButton = (Button)bar.Children[^1];
        watchButton.Click += async (_, _) =>
        {
            if (watching is { } running)
            {
                running.Cancel();
                return;
            }
            _s7Addresses = input.Text.Trim();
            var addresses = _s7Addresses.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (addresses.Length == 0) return;
            watching = new CancellationTokenSource();
            watchButton.Content = "Stop";
            result.Content = Message("Reading from the CPU …");
            try
            {
                // stops when the tab is left
                result.Unloaded += (_, _) => watching?.Cancel();
                await foreach (var values in watch(addresses, watching.Token))
                    result.Content = Table(S7ValueRows(values), "No values.");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                result.Content = Message(ex.Message);
            }
            finally
            {
                watching = null;
                watchButton.Content = "Watch";
            }
        };
        bar.Children.Insert(0, input);
        input.Margin = new Thickness(0, 0, 8, 0);
        input.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Read(); };
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(result);
        return panel;
    }

    /// <summary>A system status list part as hex records (ID and index in hex).</summary>
    public static UIElement S7Szl(Func<int, int, Task<S7CommSzl>> read)
    {
        var panel = new DockPanel();
        var id = new TextBox { Text = "0011", Width = 70, Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(0, 0, 6, 0) };
        var index = new TextBox { Text = "0000", Width = 70, Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(0, 0, 8, 0) };
        var result = new ContentControl { Content = Message("ID and index in hex, e.g. 0011 0000 (identification), 0424 0000 (operating state), 0019 0000 (LEDs), 00A0 0000 (diagnostic buffer).") };
        async void Read()
        {
            if (!int.TryParse(id.Text.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var i) ||
                !int.TryParse(index.Text.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var x))
                return;
            result.Content = Message("Reading from the CPU …");
            try
            {
                var szl = await read(i, x);
                var rows = szl.Records.Select((r, n) => new Dictionary<string, string?>
                {
                    ["No."] = (n + 1).ToString(CultureInfo.InvariantCulture), ["Record"] = Convert.ToHexString(r),
                    ["Text"] = new string(r.Select(b => b is >= 0x20 and < 0x7F ? (char)b : '.').ToArray()),
                }).ToList();
                result.Content = Table(rows, $"SZL 16#{szl.Id:X4} index 16#{szl.Index:X4} has no records.");
            }
            catch (Exception ex)
            {
                result.Content = Message(ex.Message);
            }
        }
        var bar = Bar(("Read", Read));
        bar.Children.Insert(0, new TextBlock { Text = "ID", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        bar.Children.Insert(1, id);
        bar.Children.Insert(2, new TextBlock { Text = "Index", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        bar.Children.Insert(3, index);
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(result);
        return panel;
    }

    /// <summary>The messages of type ALARM_S the CPU keeps: number, state, acknowledgement, coming and going.</summary>
    internal static List<Dictionary<string, string?>> S7AlarmRows(IReadOnlyList<S7CommAlarm> alarms) =>
        alarms.Select(a => new Dictionary<string, string?>
        {
            ["Message number"] = "16#" + a.EventId.ToString("X8", CultureInfo.InvariantCulture),
            ["State"] = a.IsActive ? "coming" : "going",
            ["Acknowledged"] = a.IsAcknowledged ? "yes" : "no",
            ["Coming"] = a.Coming?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "",
            ["Value coming"] = a.ComingValue.Length > 0 ? "16#" + a.ComingValue : "",
            ["Going"] = a.Going?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "",
            ["Value going"] = a.GoingValue.Length > 0 ? "16#" + a.GoingValue : "",
        }).ToList();

    public static UIElement S7Alarms(IReadOnlyList<S7CommAlarm> alarms, Action refresh) =>
        WithBar(Table(S7AlarmRows(alarms), "The CPU keeps no messages of type ALARM_S."), refresh,
            Count(alarms.Count, "message") + " · " + alarms.Count(a => a.IsActive).ToString(CultureInfo.InvariantCulture) + " coming · " +
            alarms.Count(a => !a.IsAcknowledged).ToString(CultureInfo.InvariantCulture) + " not acknowledged");

    internal static List<Dictionary<string, string?>> S7ModuleRows(IReadOnlyList<S7CommModuleState> modules) =>
        modules.Select(m => new Dictionary<string, string?>
        {
            ["Address"] = m.Address, ["Logical address"] = m.LogicalAddress.ToString(CultureInfo.InvariantCulture),
            ["Configured type"] = "16#" + m.ConfiguredType.ToString("X4", CultureInfo.InvariantCulture),
            ["Actual type"] = "16#" + m.ActualType.ToString("X4", CultureInfo.InvariantCulture),
            ["State"] = "16#" + m.State.ToString("X4", CultureInfo.InvariantCulture),
        }).ToList();

    public static UIElement S7Modules(IReadOnlyList<S7CommModuleState> modules, Action refresh) =>
        WithBar(Table(S7ModuleRows(modules), "The CPU lists no modules."), refresh, Count(modules.Count, "module"));

    /// <summary>The head data of a block as the CPU keeps them.</summary>
    internal static List<(string Label, string Value)> S7BlockInfoRows(S7CommBlockInfo b) =>
    [
        ("Block", b.Type + b.Number.ToString(CultureInfo.InvariantCulture)),
        ("Language", b.Language),
        ("Name (header)", b.Name),
        ("Family", b.Family),
        ("Author", b.Author),
        ("Version", b.Version),
        ("Know-how protection", b.IsKnowHowProtected ? "yes" : "no"),
        ("Load memory", Bytes(b.LoadLength)),
        ("MC7 code", Bytes(b.Mc7Length)),
        ("Local data", b.Type is "DB" or "SDB" ? "" : Bytes(b.LocalDataLength)),
        ("Code time stamp", b.CodeTimestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? ""),
        ("Interface time stamp", b.InterfaceTimestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? ""),
        ("Checksum", "16#" + b.Checksum.ToString("X4", CultureInfo.InvariantCulture)),
    ];

    public static UIElement S7BlockInfo(S7CommBlockInfo b, IReadOnlyList<(string Text, Action Click)>? actions = null)
    {
        var grid = new Grid { Margin = new Thickness(16, 14, 16, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var muted = (Brush)Application.Current.FindResource("Muted");
        var row = 0;
        foreach (var (label, value) in S7BlockInfoRows(b))
        {
            if (value.Length == 0) continue;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Foreground = muted, Margin = new Thickness(0, 3, 0, 3) };
            var v = new TextBox
            {
                Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                Margin = new Thickness(0, 3, 0, 3),
            };
            Grid.SetRow(l, row);
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
            row++;
        }
        var panel = new StackPanel();
        if (actions is { Count: > 0 }) panel.Children.Add(ActionBar("Change the CPU:", actions));
        panel.Children.Add(grid);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>A bar of buttons that change the CPU, after a muted label and above a line, apart from the reading buttons.</summary>
    private static UIElement ActionBar(string label, IReadOnlyList<(string Text, Action Click)> actions)
    {
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        bar.Children.Add(new TextBlock
        {
            Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 4),
            Foreground = (Brush)Application.Current.FindResource("Muted"),
        });
        foreach (var (text, click) in actions)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 4) };
            b.Click += (_, _) => click();
            bar.Children.Add(b);
        }
        return new Border
        {
            BorderBrush = (Brush)Application.Current.FindResource("Line"), BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(10, 0, 10, 0), Child = bar,
        };
    }

    internal static List<Dictionary<string, string?>> S7WriteRows(IReadOnlyList<S7CommWriteResult> results) =>
        results.Select(r => new Dictionary<string, string?>
        {
            ["Address"] = r.Address, ["Before"] = r.Before ?? "", ["Value now"] = r.Value ?? "", ["Result"] = r.Error ?? "written",
        }).ToList();

    /// <summary>The addresses and values entered last in the Modify tab.</summary>
    private static string _s7Modify = "MW10:INT=0";

    /// <summary>Modify values: address=value pairs; <paramref name="write"/> asks for confirmation and writes them.</summary>
    public static UIElement S7Modify(Func<IReadOnlyDictionary<string, string>, Task<IReadOnlyList<S7CommWriteResult>?>> write)
    {
        var panel = new DockPanel();
        var input = new TextBox { Text = _s7Modify, Padding = new Thickness(4, 3, 4, 3), MinWidth = 420, VerticalContentAlignment = VerticalAlignment.Center };
        var result = new ContentControl { Content = Message("Address=value separated by blanks, e.g. MW10:INT=5 M1.0=TRUE DB1.DBD4:REAL=1.5 QB0=16#0F \"DB2.DBB0:STRING[20]='text'\". Each address is read before and after writing.") };
        async void Write()
        {
            _s7Modify = input.Text.Trim();
            var values = new Dictionary<string, string>();
            foreach (var pair in Split(_s7Modify))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0)
                {
                    result.Content = Message($"\"{pair}\" is not address=value.");
                    return;
                }
                values[pair[..eq]] = pair[(eq + 1)..];
            }
            if (values.Count == 0) return;
            try
            {
                if (await write(values) is { } written)
                    result.Content = Table(S7WriteRows(written), "Nothing written.");
            }
            catch (Exception ex)
            {
                result.Content = Message(ex.Message);
            }
        }
        var bar = Bar(("Write …", Write));
        bar.Children.Insert(0, input);
        input.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(result);
        return panel;
    }

    /// <summary>Splits at blanks outside double quotes (a STRING value may hold blanks).</summary>
    internal static List<string> Split(string text)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (var ch in text)
        {
            if (ch == '"') quoted = !quoted;
            else if (ch == ' ' && !quoted)
            {
                if (current.Length > 0) parts.Add(current.ToString());
                current.Clear();
            }
            else current.Append(ch);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    /// <summary>The statement list of an uploaded block, network by network.</summary>
    internal static string S7StatementText(Mc7Block block, Mc7Mnemonics mnemonics)
    {
        var statements = block.Decode();
        if (statements.Count == 0) return "";
        var text = new StringBuilder();
        var ends = new List<int>();
        var end = 0;
        foreach (var length in block.NetworkLengths) ends.Add(end += length);
        var network = 0;
        text.Append("Network 1").AppendLine();
        foreach (var s in statements)
        {
            while (network < ends.Count - 1 && s.Offset >= ends[network])
            {
                network++;
                text.AppendLine().Append("Network ").Append(network + 1).AppendLine();
            }
            var label = s.Label.Length > 0 ? s.Label + ":" : "";
            text.Append("  ").Append(label.PadRight(7)).Append(s.ToString(mnemonics)).AppendLine();
        }
        return text.ToString();
    }

    /// <summary>The statement list of a block with the program status of the last cycle: RLO, STA, ACCU 1 and ACCU 2 after
    /// each statement that ran; statements that did not run stay without values.</summary>
    internal static string S7StatusText(Mc7Block block, Mc7Mnemonics mnemonics, S7CommBlockStatus? status)
    {
        var statements = block.Decode();
        var after = status?.Lines.GroupBy(l => l.Address).ToDictionary(g => g.Key, g => g.Last()) ?? [];
        var ends = new List<int>();
        var end = 0;
        foreach (var length in block.NetworkLengths) ends.Add(end += length);
        var text = new StringBuilder();
        text.Append(' ', 9).Append("Statement".PadRight(36)).Append("RLO  STA  ACCU 1        ACCU 2").AppendLine().AppendLine();
        text.Append("Network 1").AppendLine();
        var network = 0;
        foreach (var s in statements)
        {
            while (network < ends.Count - 1 && s.Offset >= ends[network])
            {
                network++;
                text.AppendLine().Append("Network ").Append(network + 1).AppendLine();
            }
            var label = s.Label.Length > 0 ? s.Label + ":" : "";
            text.Append(S7StatusLine("  " + label.PadRight(7) + s.ToString(mnemonics), s, after)).AppendLine();
        }
        return text.ToString();
    }

    /// <summary>A statement with RLO, STA, ACCU 1 and ACCU 2 after it, where it ran in the cycle shown.</summary>
    internal static string S7StatusLine(string line, Mc7Statement statement, IReadOnlyDictionary<int, S7CommStatusLine> after)
    {
        if (after.TryGetValue(statement.Offset, out var l))
            line = line.PadRight(45) + (l.Rlo ? " 1   " : " 0   ") + (l.Sta ? " 1   " : " 0   ") +
                (l.Accumulator1 is { } a1 ? "16#" + a1.ToString("X8", CultureInfo.InvariantCulture) : "").PadRight(14) +
                (l.Accumulator2 is { } a2 ? "16#" + a2.ToString("X8", CultureInfo.InvariantCulture) : "");
        return line.TrimEnd();
    }

    public static UIElement S7Statements(Mc7Block block, Mc7Mnemonics mnemonics)
    {
        var text = S7StatementText(block, mnemonics);
        if (text.Length == 0)
            return Message(block.IsKnowHowProtected ? "The block is know-how protected." : $"{block.Type}{block.Number} holds no statements.");
        return new TextBox
        {
            Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(8),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    internal static List<Dictionary<string, string?>> S7DiagnosticRows(IReadOnlyList<S7CommDiagnosticEntry> entries) =>
        entries.Select(e => new Dictionary<string, string?>
        {
            ["No."] = e.Index.ToString(CultureInfo.InvariantCulture),
            ["Time (CPU)"] = e.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "",
            ["Event"] = "16#" + e.EventId.ToString("X4", CultureInfo.InvariantCulture),
            ["Direction"] = e.IsIncoming switch { true => "incoming", false => "outgoing", null => "" },
            ["Text"] = e.Text,
            ["Details"] = e.Info,
        }).ToList();

    public static UIElement S7Diagnostics(IReadOnlyList<S7CommDiagnosticEntry> entries, Action refresh) =>
        WithBar(Table(S7DiagnosticRows(entries), "The diagnostic buffer is empty."), refresh, Count(entries.Count, "entry").Replace("entrys", "entries"));

    internal static string CompareWord(Mc7CompareState state) => state switch
    {
        Mc7CompareState.Same => "same",
        Mc7CompareState.Different => "different",
        Mc7CompareState.OnlineOnly => "online only",
        _ => "offline only",
    };

    internal static Brush CompareBrush(Mc7CompareState state) => LadDiagram.Fill(state switch
    {
        Mc7CompareState.Same => "#2E9E5B",
        Mc7CompareState.Different => "#D9822B",
        Mc7CompareState.OnlineOnly => "#00808B",
        _ => "#8A8A8A",
    });

    private static string Stamp(DateTime? t) => t?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "";

    internal static List<Dictionary<string, string?>> S7CompareRows(IReadOnlyList<Mc7CompareResult> results) =>
        results.Select(r => new Dictionary<string, string?>
        {
            ["Block"] = r.ToString(), ["Result"] = CompareWord(r.State), ["Differences"] = string.Join(", ", r.Differences),
            ["Code online"] = Stamp(r.Online?.CodeTimestamp), ["Code offline"] = Stamp(r.Offline?.CodeTimestamp),
            ["Interface online"] = Stamp(r.Online?.InterfaceTimestamp), ["Interface offline"] = Stamp(r.Offline?.InterfaceTimestamp),
            ["Length online"] = r.Online?.Mc7Length.ToString(CultureInfo.InvariantCulture) ?? "",
            ["Length offline"] = r.Offline?.Mc7Length.ToString(CultureInfo.InvariantCulture) ?? "",
        }).ToList();

    /// <summary>Whether the Compare tab shows only the blocks that differ.</summary>
    private static bool _onlyDifferences;

    /// <summary>The Compare tab when there is nothing to compare with yet.</summary>
    public static UIElement S7CompareStart(Action pickFolder)
    {
        var panel = new DockPanel();
        var bar = Bar(("Upload folder …", pickFolder));
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(Message("Open the STEP 7 project of the CPU, or choose a folder of an earlier upload, to compare the blocks online and offline: by the time stamps of code and interface, the length and the checksum."));
        return panel;
    }

    /// <summary>Online/offline comparison of the blocks with the open STEP 7 project or an upload folder.</summary>
    public static UIElement S7Compare(IReadOnlyList<Mc7CompareResult> results, string with, Action refresh, Action pickFolder)
    {
        var panel = new DockPanel();
        var bar = Bar(("Compare again", refresh), ("Upload folder …", pickFolder));
        var only = new CheckBox { Content = "Only differences", IsChecked = _onlyDifferences, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 14, 0) };
        bar.Children.Add(only);
        var same = results.Count(r => r.State == Mc7CompareState.Same);
        bar.Children.Add(new TextBlock
        {
            Text = $"with {with}  ·  {same} of {results.Count} blocks the same, compared {DateTime.Now:HH:mm:ss}",
            VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("Muted"),
        });
        var table = new ContentControl();
        void Fill() => table.Content = Table(S7CompareRows(_onlyDifferences ? [.. results.Where(r => r.State != Mc7CompareState.Same)] : results),
            _onlyDifferences ? "Online and offline are the same." : "Neither side holds blocks.");
        only.Click += (_, _) =>
        {
            _onlyDifferences = only.IsChecked == true;
            Fill();
        };
        Fill();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(table);
        return panel;
    }

    /// <summary>The statements of a block online and offline line by line: removed lines (online only) red, added lines
    /// (offline only) green.</summary>
    public static UIElement S7Diff(string block, IReadOnlyList<Mc7DiffLine> lines)
    {
        if (lines.Count == 0) return Message($"{block} holds no statements online or offline.");
        var changed = lines.Count(l => l.Kind != ' ');
        var text = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, Padding = new Thickness(8) };
        foreach (var l in lines)
        {
            var run = new System.Windows.Documents.Run((l.Kind == ' ' ? "  " : l.Kind + " ") + l.Text + "\n");
            if (l.Kind != ' ')
                run.Background = LadDiagram.Fill(l.Kind == '-' ? "#33C0362C" : "#332E9E5B");
            text.Inlines.Add(run);
        }
        var panel = new DockPanel();
        var note = new TextBlock
        {
            Text = changed == 0 ? "The statements are the same online and offline." : $"{changed} lines differ  ·  - online only  ·  + offline only",
            Margin = new Thickness(10, 8, 10, 4), Foreground = (Brush)Application.Current.FindResource("Muted"),
        };
        DockPanel.SetDock(note, Dock.Top);
        panel.Children.Add(note);
        panel.Children.Add(new ScrollViewer { Content = text, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return panel;
    }

    /// <summary>The rows of the values of a data block with the time each value last changed while watched.</summary>
    internal static List<Dictionary<string, string?>> S7DbWatchRows(IReadOnlyList<OpenPEData.Projects.Step7.Step7DataValue> values,
        IReadOnlyDictionary<string, DateTime> changed)
    {
        var rows = S7DbValueRows(values);
        foreach (var (row, value) in rows.Zip(values))
            row["Changed"] = changed.TryGetValue(value.Address + " " + value.Name, out var at) ? at.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) : "";
        return rows;
    }

    /// <summary>The values of a data block with Refresh and Watch: watching reads the block every 500 ms and shows when
    /// each value last changed; it stops when the tab is left.</summary>
    private static UIElement S7DbWatch(int number, IReadOnlyList<OpenPEData.Projects.Step7.Step7DataValue> first,
        OpenPEData.Projects.Step7.Step7Block offline, Action refresh, Func<CancellationToken, Task<byte[]>> readAgain, string note)
    {
        var panel = new DockPanel();
        var bar = Bar(("Refresh", refresh), ("Watch", () => { }));
        var watchButton = (Button)bar.Children[^1];
        var state = new TextBlock { Text = note, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Foreground = (Brush)Application.Current.FindResource("Muted") };
        bar.Children.Add(state);
        var result = new ContentControl { Content = Table(S7DbValueRows(first), $"DB{number} has no variables.") };
        CancellationTokenSource? watching = null;
        result.Unloaded += (_, _) => watching?.Cancel();
        watchButton.Click += async (_, _) =>
        {
            if (watching is { } running)
            {
                running.Cancel();
                return;
            }
            watching = new CancellationTokenSource();
            watchButton.Content = "Stop";
            var changed = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            var last = first.ToDictionary(v => v.Address + " " + v.Name, v => v.ActualValue, StringComparer.Ordinal);
            try
            {
                while (true)
                {
                    var values = offline.ValuesOf(await readAgain(watching.Token));
                    var now = DateTime.Now;
                    foreach (var v in values)
                    {
                        var key = v.Address + " " + v.Name;
                        if (last.TryGetValue(key, out var before) && before != v.ActualValue)
                            changed[key] = now;
                        last[key] = v.ActualValue;
                    }
                    result.Content = Table(S7DbWatchRows(values, changed), $"DB{number} has no variables.");
                    state.Text = $"{note}  ·  watching, read {now:HH:mm:ss}";
                    await Task.Delay(500, watching.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                result.Content = Message(ex.Message);
            }
            finally
            {
                watching = null;
                watchButton.Content = "Watch";
                state.Text = note;
            }
        };
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(result);
        return panel;
    }

    internal static List<Dictionary<string, string?>> S7DbValueRows(IReadOnlyList<OpenPEData.Projects.Step7.Step7DataValue> values) =>
        values.Select(v => new Dictionary<string, string?>
        {
            ["Address"] = v.Address, ["Name"] = v.Name, ["Data type"] = v.DataType, ["Start value"] = v.InitialValue,
            ["Online value"] = v.ActualValue, ["Comment"] = v.Comment,
        }).ToList();

    internal static List<Dictionary<string, string?>> S7SequenceRows(OpenPEData.Projects.Step7.Step7SequenceState state) =>
        [.. state.Steps.Select(s => new Dictionary<string, string?>
        {
            ["Element"] = "S" + s.Number.ToString(CultureInfo.InvariantCulture), ["Name"] = s.Name,
            ["State"] = s.IsActive ? "active" : "", ["Time"] = s.Time, ["Without error"] = s.UndisturbedTime,
            ["Error"] = string.Join(", ", new[] { s.InterlockError ? "interlock" : "", s.SupervisionError ? "supervision" : "" }.Where(e => e.Length > 0)),
        }),
        .. state.Transitions.Select(t => new Dictionary<string, string?>
        {
            ["Element"] = "T" + t.Number.ToString(CultureInfo.InvariantCulture), ["Name"] = t.Name,
            ["State"] = t.IsValid ? (t.IsSatisfied ? "valid, satisfied" : "valid") : t.IsSatisfied ? "satisfied" : "",
            ["Time"] = "", ["Without error"] = "", ["Error"] = "",
        })];

    /// <summary>The state of an S7-GRAPH sequencer read from its instance data block: steps and transitions with
    /// their state, the mode and the active steps in the bar.</summary>
    public static UIElement S7Sequence(string block, OpenPEData.Projects.Step7.Step7SequenceState state, Action refresh)
    {
        var active = state.ActiveSteps;
        var note = $"{block}  ·  mode {(state.Mode.Length > 0 ? state.Mode : "-")}  ·  " +
                   (active.Count > 0 ? "active " + string.Join(", ", active.Select(s => "S" + s.ToString(CultureInfo.InvariantCulture))) : "no step active") +
                   (state.HasError ? "  ·  error" : "") + $"  ·  read {DateTime.Now:HH:mm:ss}";
        return WithBar(Table(S7SequenceRows(state), "The sequencer has no steps."), refresh, note);
    }

    /// <summary>The current data of a data block: along the declaration of the offline block when a STEP 7 project holds
    /// it, else as bytes.</summary>
    public static UIElement S7DbValues(int number, byte[] data, OpenPEData.Projects.Step7.Step7Block? offline, Action refresh,
        Func<CancellationToken, Task<byte[]>>? readAgain = null)
    {
        if (offline is not null)
        {
            var values = offline.ValuesOf(data);
            var note = Count(values.Count, "value") + "  ·  declaration from the open STEP 7 project";
            if (readAgain is null)
                return WithBar(Table(S7DbValueRows(values), $"DB{number} has no variables."), refresh, note);
            return S7DbWatch(number, values, offline, refresh, readAgain, note);
        }
        var rows = data.Chunk(16).Select((c, i) => new Dictionary<string, string?>
        {
            ["Address"] = (i * 16).ToString(CultureInfo.InvariantCulture), ["Bytes"] = string.Join(" ", c.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))),
            ["Text"] = new string(c.Select(b => b is >= 0x20 and < 0x7F ? (char)b : '.').ToArray()),
        }).ToList();
        return WithBar(Table(rows, $"DB{number} holds no data."), refresh, $"{data.Length} bytes, read {DateTime.Now:HH:mm:ss}  ·  open the STEP 7 project for names and types");
    }}
