using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>Tags or the variables of a data block with "Monitor all": the values are read again and again, without
/// measuring points in the program, until it is switched off or its editor is closed. The column of the values is filled only
/// while monitoring, so a value shown is always the current one.</summary>
internal static class LiveValues
{
    internal sealed class Line(OnlineVariable v) : INotifyPropertyChanged
    {
        public string Name { get; } = v.Name;
        public string? DataType { get; } = v.DataType;
        public string? Address { get; } = v.Address;
        public string? Value { get; private set; }
        /// <summary>The line shows a current value.</summary>
        public bool IsLive => Value != null;
        public string? Table { get; } = v.Table;
        public string? Comment { get; } = v.Comment;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Take(string? value)
        {
            if (value == Value) return;
            Value = value;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
            PropertyChanged?.Invoke(this, new(nameof(IsLive)));
        }
    }

    /// <summary>Background of a current value.</summary>
    internal static readonly Brush LiveFill = LadDiagram.Fill("#FFCF73");

    /// <summary>Tag of the button that starts the monitoring.</summary>
    internal const string StartTag = "Monitor";

    /// <summary>Puts new values into the lines; false when the variables are no longer the same.</summary>
    internal static bool Take(IReadOnlyList<Line> lines, IReadOnlyList<OnlineVariable> read)
    {
        if (lines.Count != read.Count || lines.Where((l, i) => l.Name != read[i].Name).Any()) return false;
        for (var i = 0; i < lines.Count; i++) lines[i].Take(read[i].Value);
        return true;
    }

    public static UIElement View(IReadOnlyList<OnlineVariable> first, Func<CancellationToken, Task<IReadOnlyList<OnlineVariable>>> read, Action refresh, string note, string empty, Func<bool, UIElement> caption, MonitorActivity activity, Func<string, string>? link = null)
    {
        var lines = first.Select(v => new Line(v)).ToList();
        var grid = new DataGrid
        {
            IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = LadDiagram.Fill("#E4E7EB"), AlternatingRowBackground = LadDiagram.Fill("#F7F9FB"),
            BorderThickness = new Thickness(0), Background = Brushes.White, EnableRowVirtualization = true, ItemsSource = lines,
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader, SelectionUnit = DataGridSelectionUnit.CellOrRowHeader,
        };
        // a line stands for a tag or an element of the data block
        if (link is not null) ObjectLinks.WithRows(grid, (item, _) => item is Line line ? new ObjectLink(link(line.Name)) : null);
        ObjectLinks.WithPlaces(grid, at => ObjectLinks.ShowRow(grid, at.Item is { } wanted ? lines.Find(l => l.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? lines.Find(l => l.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) : null));
        void Column(string header, string property)
        {
            if (lines.Any(l => !string.IsNullOrEmpty(property switch { "DataType" => l.DataType, "Address" => l.Address, "Table" => l.Table, "Comment" => l.Comment, _ => l.Name })))
                grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property) { Mode = BindingMode.OneWay }, MaxWidth = 600 });
        }
        Column("Name", "Name");
        Column("Tag table", "Table");
        Column("Data type", "DataType");
        Column("Address", "Address");
        var live = new Style(typeof(DataGridCell), (Style?)Application.Current?.TryFindResource(typeof(DataGridCell)));
        live.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(Line.IsLive)), Value = true, Setters = { new Setter(Control.BackgroundProperty, LiveFill) } });
        grid.Columns.Add(new DataGridTextColumn { Header = "Monitor value", Binding = new Binding("Value") { Mode = BindingMode.OneWay }, MinWidth = 130, MaxWidth = 600, CellStyle = live });
        Column("Comment", "Comment");

        var monitor = new Button { Content = caption(false), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0), Tag = StartTag, ToolTip = "Shows the current values" };
        var again = new Button { Content = "Refresh", Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 12, 0), ToolTip = "Reads the list again" };
        var text = new TextBlock { Text = note, VerticalAlignment = VerticalAlignment.Center, Foreground = Application.Current?.TryFindResource("Muted") as Brush ?? Brushes.Gray };
        again.Click += (_, _) => refresh();
        CancellationTokenSource? running = null;
        monitor.Click += async (_, _) =>
        {
            if (running is not null)
            {
                running.Cancel();
                return;
            }
            using var own = running = new CancellationTokenSource();
            monitor.Content = caption(true);
            again.IsEnabled = false;
            activity.Start(own);
            try
            {
                while (true)
                {
                    var reading = System.Diagnostics.Stopwatch.StartNew();
                    var values = await read(own.Token);
                    own.Token.ThrowIfCancellationRequested();
                    if (!Take(lines, values))
                    {
                        text.Text = "The program of the CPU has changed. Refresh reads the list again.";
                        break;
                    }
                    activity.Step(own);
                    text.Text = $"Monitoring, {DateTime.Now:HH:mm:ss}";
                    // most of the time is left to the CPU
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(reading.ElapsedMilliseconds * 2, 500, 2000)), own.Token);
                }
            }
            catch (OperationCanceledException) { text.Text = note; }
            catch (Exception ex) { text.Text = "Monitoring ended: " + ex.Message; }
            finally
            {
                activity.Stop(own);
                running = null;
                foreach (var line in lines) line.Take(null);   // no values without monitoring
                monitor.Content = caption(false);
                again.IsEnabled = true;
            }
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8), Children = { monitor, again, text } };
        monitor.IsEnabled = lines.Count > 0;
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(lines.Count > 0 ? grid : DetailViews.Text(empty));
        return panel;
    }
}
