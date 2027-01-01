using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenPEData.Online.S7Comm;

namespace OpenPEData.Viewer;

/// <summary>A column of the program status of a statement list.</summary>
/// <param name="Standard">Shown until the columns are chosen.</param>
internal sealed record StatusColumn(string Key, string Caption, double Width, string Description, bool Standard = true);

/// <summary>The value of a column beside one line.</summary>
internal sealed record StatusCell(string Text, bool? State = null, bool Changed = false, string? ToolTip = null);

/// <summary>What was chosen for the program status: the columns shown (null: the standard ones), the place of the columns
/// (null: right of the longest line) and the representation of the numbers.</summary>
public sealed class StatusLayout
{
    public List<string>? Columns { get; set; }
    public double? Left { get; set; }
    public string? Numbers { get; set; }
}

/// <summary>The columns of the program status beside the lines of a block. The standard columns come first; a right click
/// on the statements switches columns on and off, and the columns are dragged to the left or right with the mouse.</summary>
internal sealed class StatusColumns(StatusColumn[] all, bool numbers, Func<StatusLayout> layout, Action save)
{
    public const string Rlo = "RLO", Value = "Value", Extra = "Extra", Sta = "STA", Standard = "Standard", Accu2 = "ACCU2", Ar1 = "AR1", Ar2 = "AR2", StatusWord = "STW";
    public const string Hexadecimal = "Hexadecimal", Decimal = "Decimal", FloatingPoint = "Floating-point";

    internal static readonly StatusColumn[] S71500 =
    [
        new(Rlo, "RLO", 40, "Result of logic operation"),
        new(Value, "Value", 110, "Value of the operand"),
        new(Extra, "Extra", 150, "Status bits of math instructions and other additional values"),
    ];

    internal static readonly StatusColumn[] S7300 =
    [
        new(Rlo, "RLO", 40, "Result of logic operation"),
        new(Sta, "STA", 40, "Status bit"),
        new(Standard, "STANDARD", 100, "Accumulator 1"),
        new(Accu2, "ACCU 2", 100, "Accumulator 2", false),
        new(Ar1, "AR 1", 100, "Address register 1", false),
        new(Ar2, "AR 2", 100, "Address register 2", false),
        new(StatusWord, "Status word", 90, "Status word", false),
    ];

    /// <summary>S7-1500: RLO, value and extra, as the block editor of TIA Portal shows them.</summary>
    public static StatusColumns Tia { get; } = new(S71500, false, () => ViewerSettings.Current.StatusS71500, () => ViewerSettings.Current.Save());

    /// <summary>S7-300/400: RLO, STA and STANDARD, as the block editor of STEP 7 shows them; the other fields on request.</summary>
    public static StatusColumns Step7 { get; } = new(S7300, true, () => ViewerSettings.Current.StatusS7300, () => ViewerSettings.Current.Save());

    private readonly Dictionary<string, double> _widths = [];

    /// <summary>The columns, or the representation of their numbers, were chosen anew.</summary>
    public event Action? Changed;

    /// <summary>The columns shown, always in the same order.</summary>
    public IReadOnlyList<StatusColumn> Visible => [.. all.Where(c => layout().Columns?.Contains(c.Key) ?? c.Standard)];

    public bool Shows(string key) => Visible.Any(c => c.Key == key);

    public string Numbers => layout().Numbers ?? Hexadecimal;

    public double Left(double automatic) => layout().Left ?? automatic;

    public void Toggle(string key)
    {
        bool on = Shows(key);
        layout().Columns = [.. all.Where(c => c.Key == key ? !on : Shows(c.Key)).Select(c => c.Key)];
        Apply();
    }

    public void SetNumbers(string representation)
    {
        layout().Numbers = representation;
        Apply();
    }

    /// <summary>The standard columns at their standard place.</summary>
    public void Reset()
    {
        layout().Columns = null;
        layout().Left = null;
        Apply();
    }

    private void Apply()
    {
        save();
        Changed?.Invoke();
    }

    /// <summary>Width of a column: the largest any value needed, so that the columns do not move from sample to sample.</summary>
    public double Fit(StatusColumn column, double needed) => _widths[column.Key] = Math.Max(Math.Max(needed, column.Width), _widths.GetValueOrDefault(column.Key));

    /// <summary>A number in the representation chosen.</summary>
    public string Number(uint value) => Numbers switch
    {
        Decimal => ((int)value).ToString(CultureInfo.InvariantCulture),
        FloatingPoint => BitConverter.UInt32BitsToSingle(value).ToString("G7", CultureInfo.InvariantCulture),
        _ => "16#" + value.ToString("X8", CultureInfo.InvariantCulture),
    };

    /// <summary>An address register as a pointer, with the area when the register holds one.</summary>
    internal static string Pointer(uint value)
    {
        string? area = (value >> 24) switch { 0 => "", 0x80 => "P ", 0x81 => "I ", 0x82 => "Q ", 0x83 => "M ", 0x84 => "DBX ", 0x85 => "DIX ", 0x86 => "L ", 0x87 => "V ", _ => null };
        return area is null || (value & 0x00F80000) != 0
            ? "16#" + value.ToString("X8", CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"P#{area}{(value >> 3) & 0xFFFF}.{value & 7}");
    }

    private static readonly string[] Bits = ["/FC", "RLO", "STA", "OR", "OS", "OV", "CC 0", "CC 1", "BR"];

    /// <summary>The fields of a statement of an S7-300/400 block.</summary>
    public Dictionary<string, StatusCell> Cells(S7CommStatusLine line)
    {
        var bits = Convert.ToString(line.StatusWord & 0x1FF, 2).PadLeft(9, '0');
        var cells = new Dictionary<string, StatusCell>
        {
            [Rlo] = new(line.Rlo ? "1" : "0", line.Rlo),
            [Sta] = new(line.Sta ? "1" : "0"),
            [StatusWord] = new($"{bits[0]} {bits[1..5]} {bits[5..]}", ToolTip: string.Join("\n", Enumerable.Range(0, 9).Reverse().Select(i => $"{Bits[i]} = {(line.StatusWord >> i) & 1}"))),
        };
        if (line.Accumulator1 is { } a1) cells[Standard] = new(Number(a1));
        if (line.Accumulator2 is { } a2) cells[Accu2] = new(Number(a2));
        if (line.AddressRegister1 is { } r1) cells[Ar1] = new(Pointer(r1));
        if (line.AddressRegister2 is { } r2) cells[Ar2] = new(Pointer(r2));
        return cells;
    }

    /// <summary>The registers the CPU has to report for the columns shown.</summary>
    public S7CommStatusRegisters Registers => S7CommStatusRegisters.Accumulators
        | (Shows(Ar1) ? S7CommStatusRegisters.AddressRegister1 : 0) | (Shows(Ar2) ? S7CommStatusRegisters.AddressRegister2 : 0);

    /// <summary>The entries of the context menu.</summary>
    internal List<Control> MenuItems()
    {
        MenuItem Item(string header, bool on, Action click)
        {
            var item = new MenuItem { Header = header, IsChecked = on };
            item.Click += (_, _) => click();
            return item;
        }
        List<Control> items = [.. all.Select(c => Item(c.Caption == c.Description ? c.Caption : $"{c.Caption}  ({c.Description})", Shows(c.Key), () => Toggle(c.Key)))];
        if (numbers)
        {
            items.Add(new Separator());
            items.AddRange(new[] { Decimal, Hexadecimal, FloatingPoint }.Select(n => Item(n, Numbers == n, () => SetNumbers(n))));
        }
        items.Add(new Separator());
        items.Add(Item("Standard columns and position", false, Reset));
        return items;
    }

    /// <summary>Moves the columns shown in <paramref name="host"/>.</summary>
    internal void Move(DependencyObject host, double left)
    {
        layout().Left = left = Math.Max(0, Math.Round(left));
        void Place(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is StatusArea area) area.Place(left);
                else Place(child);
            }
        }
        Place(host);
    }

    private static T? Above<T>(object? source) where T : DependencyObject
    {
        var at = source as DependencyObject;
        while (at is not null and not T) at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
        return at as T;
    }

    /// <summary>Dragging and the context menu for the lines shown in <paramref name="host"/>. The lines are drawn anew with
    /// every sample: the mouse is held by the host.</summary>
    /// <param name="redraw">Called when the columns were chosen anew.</param>
    public void Attach(ZoomScrollViewer host, Action redraw)
    {
        double? grip = null;
        double from = 0;
        host.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Above<StatusArea>(e.OriginalSource) is not { } area) return;
            double at = e.GetPosition(host).X;
            if (!host.CaptureMouse()) return;
            (grip, from) = (at, area.Margin.Left);
            host.Cursor = Cursors.SizeWE;
            e.Handled = true;
        };
        host.PreviewMouseMove += (_, e) =>
        {
            if (grip is { } start && e.GetPosition(host).X is var x && x != start) Move(host, from + (x - start) / ZoomScrollViewer.Factor);
        };
        host.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (grip is null) return;
            host.ReleaseMouseCapture();
            e.Handled = true;
        };
        host.LostMouseCapture += (_, _) =>
        {
            if (grip is null) return;
            grip = null;
            host.ClearValue(FrameworkElement.CursorProperty);
            save();
        };
        host.ContextMenu = new ContextMenu();
        host.ContextMenuOpening += (_, e) =>
        {
            if (Above<StatementGrid>(e.OriginalSource) is not { } grid) { e.Handled = true; return; }
            host.ContextMenu.Items.Clear();
            foreach (var item in ObjectLinks.MenuItems?.Invoke(e.OriginalSource) ?? []) host.ContextMenu.Items.Add(item);
            if (host.ContextMenu.Items.Count > 0) host.ContextMenu.Items.Add(new Separator());
            var copy = new MenuItem { Header = "Copy network" };
            copy.Click += (_, _) => { try { Clipboard.SetText(grid.Text); } catch (System.Runtime.InteropServices.ExternalException) { /* clipboard in use */ } };
            host.ContextMenu.Items.Add(copy);
            if (!grid.HasColumns) return;
            host.ContextMenu.Items.Add(new Separator());
            foreach (var item in MenuItems()) host.ContextMenu.Items.Add(item);
        };
        host.Loaded += (_, _) => { Changed -= redraw; Changed += redraw; };
        host.Unloaded += (_, _) => Changed -= redraw;
    }
}

/// <summary>The values beside the lines of a network; dragged with the mouse.</summary>
internal sealed class StatusArea : Border
{
    public Canvas Values { get; } = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };

    public StatusArea()
    {
        Background = Brushes.White;
        BorderBrush = LadDiagram.Fill("#B8C0CC");
        BorderThickness = new Thickness(1, 0, 0, 0);
        Padding = new Thickness(6, 0, 6, 0);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        Cursor = Cursors.SizeWE;
        Child = Values;
    }

    public void Place(double left) => Margin = new Thickness(left, Margin.Top, 0, 0);
}

/// <summary>The lines of an STL or SCL network with the values of the program status beside them. The lines have the same
/// place with and without a status: monitoring only adds the values.</summary>
internal sealed class StatementGrid : Grid, IObjectLinks
{
    public const double LineHeight = 22, CaptionHeight = 16;
    private static readonly Brush Muted = LadDiagram.Fill("#5F6B7A"), Ink = LadDiagram.Fill("#1F2933"), Rule = LadDiagram.Fill("#E3E7EC"), ChangedBg = LadDiagram.Fill("#FFF1C2"),
        TrueFg = LadDiagram.Fill("#1E7B45"), FalseFg = LadDiagram.Fill("#4B3C96"), TrueBg = LadDiagram.Fill("#CBEBD4"), FalseBg = LadDiagram.Fill("#DDD8F3");
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private readonly int _lines;
    private readonly IReadOnlyList<string> _text;
    private readonly CodeLanguage _language;
    private List<CodeReference>? _references;

    /// <summary>The columns can be chosen (a statement list).</summary>
    public bool HasColumns { get; }

    /// <summary>The lines as text.</summary>
    public string Text { get; }

    /// <summary>The values; null without a status.</summary>
    public StatusArea? Area { get; private set; }

    public StatementGrid(IReadOnlyList<string> lines, bool columns, CodeLanguage? language = null)
    {
        _text = lines;
        _language = language ?? new CodeLanguage(Statements: columns);
        HasColumns = columns;
        Text = string.Join("\r\n", lines);
        _lines = lines.Count;
        Background = Brushes.Transparent;
        Margin = new Thickness(14, columns ? 6 + CaptionHeight : 6, 0, 4);
        HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(Lines(lines));
    }

    ObjectLink? IObjectLinks.LinkAt(Point point)
    {
        int line = (int)Math.Floor((point.Y + 2) / LineHeight), column = ObjectLinks.Column(point.X, Mono, 12.5);
        if (line < 0 || line >= _text.Count || column < 0 || column >= _text[line].Length) return null;
        _references ??= CodeReferences.Read(string.Join("\n", _text), _language);
        return CodeReferences.At(_references, _text.Take(line).Sum(l => l.Length + 1) + column) is { } found ? new ObjectLink(found.Text) { German = _language.German, IsCall = found.Access == Access.Call } : null;
    }

    private static TextBlock Lines(IReadOnlyList<string> lines) => new()
    {
        Text = string.Join("\n", lines), FontFamily = Mono, FontSize = 12.5, Foreground = Ink, Height = lines.Count * LineHeight, MinWidth = 300,
        LineHeight = LineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(0, -2, 24, 2), HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>The standard place of the values: right of the longest of the lines.</summary>
    public static double Automatic(IEnumerable<string> lines)
    {
        var text = Lines([.. lines.OrderByDescending(l => l.Length).Take(3)]);
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(text.DesiredSize.Width);
    }

    public StatusArea AddArea(double left)
    {
        double caption = HasColumns ? CaptionHeight : 0;
        Area = new StatusArea { Margin = new Thickness(left, -caption, 0, 0), Height = _lines * LineHeight + caption };
        Children.Add(Area);
        return Area;
    }

    /// <summary>Puts an element beside a line; -1: above the first line.</summary>
    public void Place(FrameworkElement value, double left, int line)
    {
        value.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double top = line < 0 ? 0 : line * LineHeight + (HasColumns ? CaptionHeight : 0), height = line < 0 ? CaptionHeight : LineHeight;
        Canvas.SetLeft(value, left);
        Canvas.SetTop(value, top + (height - value.DesiredSize.Height) / 2);
        Area!.Values.Children.Add(value);
        if (double.IsNaN(Area.Values.Width)) Area.Values.Width = 0;
        Area.Values.Width = Math.Max(Area.Values.Width, left + value.DesiredSize.Width);
    }

    /// <summary>Adds the columns with their values, given per line and key of the column.</summary>
    public void AddColumns(StatusColumns columns, double automatic, IReadOnlyDictionary<int, Dictionary<string, StatusCell>> cells)
    {
        AddArea(columns.Left(automatic));
        double left = 0;
        foreach (var column in columns.Visible)
        {
            Place(new TextBlock { Text = column.Caption, Foreground = Muted, FontSize = 11, ToolTip = column.Description, Margin = new Thickness(4, 0, 4, 0) }, left, -1);
            var shown = cells.Where(c => c.Value.ContainsKey(column.Key)).Select(c => (Line: c.Key, Cell: c.Value[column.Key])).Select(c => (c.Line, Border: Cell(c.Cell))).ToList();
            double needed = 0;
            foreach (var (_, border) in shown)
            {
                border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                needed = Math.Max(needed, border.DesiredSize.Width);
            }
            double width = columns.Fit(column, needed);
            foreach (var (line, border) in shown)
            {
                border.Width = width;
                Place(border, left, line);
            }
            Area!.Values.Width = Math.Max(Area.Values.Width, left + width);
            left += width + 4;
        }
    }

    private static Border Cell(StatusCell cell) => new()
    {
        Height = LineHeight - 1, Padding = new Thickness(4, 0, 4, 0), BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1), ToolTip = cell.ToolTip,
        Background = cell.Changed ? ChangedBg : cell.State switch { true => TrueBg, false => FalseBg, null => Brushes.Transparent },
        Child = new TextBlock
        {
            Text = cell.Text, FontFamily = Mono, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = cell.State is not null || cell.Changed ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = cell.State switch { true => TrueFg, false => FalseFg, null => cell.Text == "TRUE" ? TrueFg : cell.Text == "FALSE" ? FalseFg : Ink },
        },
    };
}
