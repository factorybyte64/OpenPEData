using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>Rows of the program status that are not diagrams: SCL statements and STL lines with their values, and the
/// steps and transitions of a GRAPH block. Values that changed since the previous sample are highlighted.</summary>
internal sealed class StatusRows(IReadOnlyDictionary<string, string> previous, Dictionary<string, string> current)
{
    private static readonly Brush Muted = LadDiagram.Fill("#5F6B7A"), LineBrush = LadDiagram.Fill("#D5DAE1"), TextBrush = LadDiagram.Fill("#1F2933"),
        ChipBg = LadDiagram.Fill("#F3F5F8"), ChangedBg = LadDiagram.Fill("#FFF1C2"), ComputedFg = LadDiagram.Fill("#6B4FBB"),
        ComputedBg = LadDiagram.Fill("#F1EDFB"), TrueFg = LadDiagram.Fill("#1E7B45"), FalseFg = LadDiagram.Fill("#2F5BB7"),
        Green = LadDiagram.Fill("#2E9E5B"), Blue = LadDiagram.Fill("#3B6FD8"), Gray = LadDiagram.Fill("#A3ACB8"), Amber = LadDiagram.Fill("#C98204");
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    /// <summary>Signal state like in the block editor: solid green = 1, dashed blue = 0, gray = unknown.</summary>
    private static FrameworkElement Power(bool? on)
    {
        var line = new Line
        {
            X1 = 0, X2 = 26, Y1 = 8, Y2 = 8, StrokeThickness = on == true ? 3 : 2,
            Stroke = on switch { true => Green, false => Blue, null => Gray },
            StrokeDashArray = on == false ? [2, 2] : null,
        };
        return new Canvas
        {
            Width = 30, Height = 16, Children = { line }, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = on switch { true => "signal state 1", false => "signal state 0", null => "unknown" },
        };
    }

    /// <summary>One element of a network (or one STL line) with its operands.</summary>
    public UIElement Element(NetworkElementStatus e, string key, bool stl = false)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!stl) left.Children.Add(Power(e.PowerIn));
        left.Children.Add(new TextBlock
        {
            Text = e.Text, FontFamily = Mono, Width = 230, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), ToolTip = $"{e.Kind}  {e.Text}",
        });
        left.Children.Add(Power(e.PowerOut));
        if (stl) left.Children.Add(new TextBlock { Text = "RLO", Foreground = Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        DockPanel.SetDock(left, Dock.Left);
        row.Children.Add(left);
        var operands = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var pin in e.Pins)
        {
            // the single operand of a contact or coil needs no pin name; a constant needs no "= value"
            string label = string.IsNullOrEmpty(pin.Pin) || pin.Pin == "operand" ? "" : pin.Pin + ": ";
            operands.Children.Add(pin.Name == pin.Value ? Chip(label, pin.Value, null) : Chip($"{label}{pin.Name} = ", pin.Value, $"{key}.{pin.Pin}.{pin.Name}"));
        }
        row.Children.Add(operands);
        return row;
    }

    /// <summary>One SCL statement with the values it read and assigned.</summary>
    public UIElement Statement(MonitoredStatement s, string key)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var mark = new TextBlock
        {
            Text = s.Executed ? "●" : "○", Width = 16, VerticalAlignment = VerticalAlignment.Center, FontSize = 10,
            Foreground = s.Executed ? Green : Gray, ToolTip = s.Executed ? "executed" : "not executed",
        };
        var text = new TextBlock
        {
            Text = new string(' ', 2 * s.Depth) + s.Text, FontFamily = Mono, Width = 420, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Foreground = s.Executed ? TextBrush : Muted,
            ToolTip = s.Text + (s.Executed ? "" : "\n(not executed in this sample)"),
        };
        DockPanel.SetDock(mark, Dock.Left);
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(mark);
        row.Children.Add(text);
        var values = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        if (s.Result is { } result) values.Children.Add(Chip("Result = ", result ? "TRUE" : "FALSE", key + ".rlo"));
        if (s.Target is { } target) values.Children.Add(Chip($"{target.Name} := ", target.Value, key + ".t." + target.Name, bold: true));
        foreach (var read in s.Reads.Where(r => r.Name != r.Value)) values.Children.Add(Chip($"{read.Name} = ", read.Value, key + ".r." + read.Name));
        row.Children.Add(values);
        return row;
    }

    /// <summary>Steps and transitions of a GRAPH block.</summary>
    public UIElement Graph(IReadOnlyList<MonitoredStep> steps, IReadOnlyList<MonitoredTransition> transitions)
    {
        var panel = new StackPanel { Margin = new Thickness(14, 12, 14, 14) };
        panel.Children.Add(Heading("Steps"));
        foreach (var s in steps)
        {
            var card = Card(s.Active == true ? Green : Gray, out var body);
            var head = new WrapPanel();
            head.Children.Add(new TextBlock { Text = $"S{s.Number}  {s.Name}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
            head.Children.Add(State(s.Active switch { true => "active", false => "inactive", null => "?" }, s.Active));
            if (s.Initial) head.Children.Add(Chip("initial step", null, null));
            if (s.TimeMs is { } t) head.Children.Add(Chip($"T = {t} ms", null, $"S{s.Number}.T"));
            if (s.UninterruptedMs is { } u) head.Children.Add(Chip($"U = {u} ms", null, $"S{s.Number}.U"));
            body.Children.Add(head);
            foreach (var a in s.Actions)
            {
                var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
                row.Children.Add(new TextBlock { Text = $"{a.Qualifier,-3} {a.Operand}", FontFamily = Mono, Width = 260, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(Chip(a.Value, null, $"S{s.Number}.{a.Qualifier}.{a.Operand}"));
                body.Children.Add(row);
            }
            foreach (var e in s.Interlock) body.Children.Add(Element(e, $"S{s.Number}.I"));
            foreach (var e in s.Supervision) body.Children.Add(Element(e, $"S{s.Number}.V"));
            panel.Children.Add(card);
        }
        panel.Children.Add(Heading("Transitions"));
        foreach (var t in transitions)
        {
            var card = Card(t.Fulfilled == true ? Green : Gray, out var body);
            var head = new WrapPanel();
            head.Children.Add(new TextBlock { Text = $"T{t.Number}  {t.Name}  → {t.Target}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
            head.Children.Add(State(t.Valid == true ? "valid" : "not valid", t.Valid));
            head.Children.Add(State(t.Fulfilled == true ? "fulfilled" : "not fulfilled", t.Fulfilled));
            body.Children.Add(head);
            foreach (var e in t.Condition) body.Children.Add(Element(e, $"T{t.Number}"));
            panel.Children.Add(card);
        }
        return panel;
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 8) };

    private static Border Card(Brush bar, out StackPanel body)
    {
        body = new StackPanel { Margin = new Thickness(12, 8, 12, 10) };
        var dock = new DockPanel();
        var stripe = new Border { Width = 4, Background = bar, CornerRadius = new CornerRadius(3, 0, 0, 3) };
        DockPanel.SetDock(stripe, Dock.Left);
        dock.Children.Add(stripe);
        dock.Children.Add(body);
        return new Border
        {
            Background = Brushes.White, BorderBrush = LineBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 0, 10), Child = dock,
        };
    }

    private static TextBlock State(string text, bool? state) => new()
    {
        Text = text, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        Foreground = state switch { true => TrueFg, false => Muted, null => Amber },
        FontWeight = state == true ? FontWeights.SemiBold : FontWeights.Normal,
    };

    /// <summary>A value. "(computed)" and "(not observable)" are shown as kinds of their own.</summary>
    private Border Chip(string label, string? value, string? key, bool bold = false)
    {
        string shown = value ?? "";
        bool computed = shown.EndsWith(" (computed)", StringComparison.Ordinal);
        bool notObservable = shown == "(not observable)";
        if (computed) shown = shown[..^" (computed)".Length];
        bool changed = false;
        if (key is not null && value is not null)
        {
            current[key] = value;
            changed = previous.TryGetValue(key, out var old) && old != value;
        }
        var text = new TextBlock { FontFamily = Mono, FontSize = 12 };
        text.Inlines.Add(new System.Windows.Documents.Run(label) { Foreground = Muted });
        text.Inlines.Add(new System.Windows.Documents.Run(notObservable ? "not observable" : shown)
        {
            FontWeight = bold || changed ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = notObservable ? Muted : computed ? ComputedFg : shown == "TRUE" ? TrueFg : shown == "FALSE" ? FalseFg : TextBrush,
            FontStyle = notObservable || computed ? FontStyles.Italic : FontStyles.Normal,
        });
        if (computed) text.Inlines.Add(new System.Windows.Documents.Run("  computed") { Foreground = ComputedFg, FontSize = 10 });
        return new Border
        {
            Background = changed ? ChangedBg : computed ? ComputedBg : ChipBg,
            BorderBrush = computed ? ComputedFg : LineBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 1, 6, 1), Child = text,
            ToolTip = computed ? "Computed from recorded values (temp or FC parameter): not read from the CPU."
                : notObservable ? "Lives only in a CPU register: cannot be recorded."
                : changed ? "Changed since the previous sample" : null,
        };
    }
}
