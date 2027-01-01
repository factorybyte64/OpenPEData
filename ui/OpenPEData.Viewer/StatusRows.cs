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

    /// <summary>The lines of an STL or SCL network with the values beside them.</summary>
    /// <param name="automatic">Place of the values until they are moved.</param>
    public StatementGrid Lines(OnlineNetwork network, MonitoredNetwork? state, bool monitoring, string key, StatusColumns columns, double automatic)
    {
        bool stl = network.Language.StartsWith("STL", StringComparison.Ordinal);
        var view = new StatementGrid(network.Lines ?? [], stl);
        if (!monitoring) return view;
        int Line(int statement) => statement < network.StatementLines.Count ? network.StatementLines[statement] : -1;
        if (stl)
        {
            var cells = new Dictionary<int, Dictionary<string, StatusCell>>();
            for (int i = 0; i < (state?.Elements.Count ?? 0); i++)
            {
                if (Line(i) is not (>= 0 and var line)) continue;
                var statement = state!.Elements[i];
                var values = cells[line] = [];
                if (statement.PowerOut is { } rlo) values[StatusColumns.Rlo] = new(rlo ? "1" : "0", rlo);
                if (statement.Pins.FirstOrDefault(p => p.Pin == "operand") is { } pin)
                    values[StatusColumns.Value] = new(pin.Value, null, Changed(pin.Value, $"{key}.S{i}"), pin.Name.Length > 0 ? $"{pin.Name} = {pin.Value}" : null);
                if (statement.Pins.FirstOrDefault(p => p.Pin == "extra") is { } extra)
                    values[StatusColumns.Extra] = new(extra.Value, null, Changed(extra.Value, $"{key}.S{i}.extra"));
            }
            view.AddColumns(columns, automatic, cells);
            return view;
        }
        view.AddArea(columns.Left(automatic));
        // the values a statement assigned and read; a statement that was not executed has none
        foreach (var line in (state?.Statements ?? []).Select((s, i) => (Statement: s, Index: i, Line: Line(i))).Where(s => s.Line >= 0 && s.Statement.Executed).GroupBy(s => s.Line))
        {
            var chips = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (s, i, _) in line)
            {
                if (s.Result is { } result) chips.Children.Add(Chip("Result = ", result ? "TRUE" : "FALSE", $"{key}.S{i}.rlo"));
                if (s.Target is { } target) chips.Children.Add(Chip($"{target.Name} := ", target.Value, $"{key}.S{i}.t.{target.Name}", bold: true));
                foreach (var read in s.Reads.Where(r => r.Name != r.Value)) chips.Children.Add(Chip($"{read.Name} = ", read.Value, $"{key}.S{i}.r.{read.Name}"));
            }
            if (chips.Children.Count > 0) view.Place(chips, 0, line.Key);
        }
        return view;
    }

    private bool Changed(string value, string key)
    {
        current[key] = value;
        return previous.TryGetValue(key, out var old) && old != value;
    }

    /// <summary>One element of a network with its operands.</summary>
    public UIElement Element(NetworkElementStatus e, string key, bool monitoring = true)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), MinHeight = 22, LastChildFill = true };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Power(e.PowerIn));
        left.Children.Add(new TextBlock
        {
            Text = e.Text, FontFamily = Mono, Width = 230, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), ToolTip = $"{e.Kind}  {e.Text}",
        });
        left.Children.Add(Power(e.PowerOut));
        DockPanel.SetDock(left, Dock.Left);
        row.Children.Add(left);
        var operands = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var pin in e.Pins)
        {
            // the single operand of a contact or coil needs no pin name; a constant needs no "= value"
            string label = string.IsNullOrEmpty(pin.Pin) || pin.Pin == "operand" ? "" : pin.Pin + ": ";
            if (!monitoring) operands.Children.Add(Chip(label, pin.Name, null));
            else operands.Children.Add(pin.Name == pin.Value ? Chip(label, pin.Value, null) : Chip($"{label}{pin.Name} = ", pin.Value, $"{key}.{pin.Pin}.{pin.Name}"));
        }
        row.Children.Add(operands);
        return row;
    }

    /// <summary>Steps and transitions of a GRAPH block; without <paramref name="monitoring"/> the structure alone, in the same places.</summary>
    public StackPanel Graph(IReadOnlyList<MonitoredStep> steps, IReadOnlyList<MonitoredTransition> transitions, bool monitoring = true)
    {
        var panel = new StackPanel { Margin = new Thickness(14, 12, 14, 14) };
        panel.Children.Add(Heading("Steps"));
        foreach (var s in steps)
        {
            var card = Card(s.Active == true ? Green : Gray, out var body);
            var head = new WrapPanel { MinHeight = 22 };
            head.Children.Add(new TextBlock { Text = $"S{s.Number}  {s.Name}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
            if (s.Initial) head.Children.Add(Chip("initial step", null, null));
            if (monitoring) head.Children.Add(State(s.Active switch { true => "active", false => "inactive", null => "?" }, s.Active));
            if (s.TimeMs is { } t) head.Children.Add(Chip($"T = {t} ms", null, $"S{s.Number}.T"));
            if (s.UninterruptedMs is { } u) head.Children.Add(Chip($"U = {u} ms", null, $"S{s.Number}.U"));
            body.Children.Add(head);
            foreach (var a in s.Actions)
            {
                var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 0), MinHeight = 22 };
                row.Children.Add(new TextBlock { Text = $"{a.Qualifier,-3} {a.Operand}", FontFamily = Mono, Width = 260, VerticalAlignment = VerticalAlignment.Center });
                if (monitoring) row.Children.Add(Chip(a.Value, null, $"S{s.Number}.{a.Qualifier}.{a.Operand}"));
                body.Children.Add(row);
            }
            foreach (var e in s.Interlock) body.Children.Add(Element(e, $"S{s.Number}.I", monitoring));
            foreach (var e in s.Supervision) body.Children.Add(Element(e, $"S{s.Number}.V", monitoring));
            panel.Children.Add(card);
        }
        panel.Children.Add(Heading("Transitions"));
        foreach (var t in transitions)
        {
            var card = Card(t.Fulfilled == true ? Green : Gray, out var body);
            var head = new WrapPanel { MinHeight = 22 };
            head.Children.Add(new TextBlock { Text = $"T{t.Number}  {t.Name}  → {t.Target}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
            if (monitoring) head.Children.Add(State(t.Valid == true ? "valid" : "not valid", t.Valid));
            if (monitoring) head.Children.Add(State(t.Fulfilled == true ? "fulfilled" : "not fulfilled", t.Fulfilled));
            body.Children.Add(head);
            foreach (var e in t.Condition) body.Children.Add(Element(e, $"T{t.Number}", monitoring));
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
        bool changed = key is not null && value is not null && Changed(value, key);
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
