using System.Globalization;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Step7;

public static partial class Step7Diagram
{
    private const double StepWidth = 96, StepHeight = 36, ActionRow = 18, Axis = StepWidth / 2;

    /// <summary>Where a step or a transition stands: its column and row of the chart.</summary>
    private sealed class Place
    {
        public int Column, Row;
    }

    /// <summary>The drawing of a sequencer: the steps as boxes with their actions beside them, the transitions as
    /// bars with their conditions, chained from the initial steps downward. The interlock of a step stands below
    /// its actions marked with C, its supervision marked with V. A branch stands in the column to the right; where
    /// a transition leads to a step that is drawn elsewhere, an arrow names it.</summary>
    public static SceneDrawing Draw(Step7Sequence sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var steps = sequence.Steps.ToDictionary(s => s.Number);
        var placedSteps = new Dictionary<int, Place>();
        var placedTransitions = new Dictionary<int, Place>();
        var columns = 0;

        void PlaceStep(int number, int column, int row)
        {
            placedSteps[number] = new Place { Column = column, Row = row };
            columns = Math.Max(columns, column + 1);
            var first = true;
            foreach (var t in sequence.Transitions.Where(t => t.From.Count > 0 && t.From[0] == number))
            {
                var at = first ? column : columns;
                first = false;
                placedTransitions[t.Number] = new Place { Column = at, Row = row + 1 };
                columns = Math.Max(columns, at + 1);
                if (t.IsJump)
                    continue;
                for (var i = 0; i < t.To.Count; i++)
                    if (steps.ContainsKey(t.To[i]) && !placedSteps.ContainsKey(t.To[i]))
                        PlaceStep(t.To[i], i == 0 ? at : columns, row + 2);
            }
        }

        foreach (var s in sequence.Steps.Where(s => s.IsInitial))
            if (!placedSteps.ContainsKey(s.Number))
                PlaceStep(s.Number, columns, 0);
        foreach (var s in sequence.Steps)
            if (!placedSteps.ContainsKey(s.Number))
                PlaceStep(s.Number, columns, 0);

        // the size of the columns and rows
        string ConditionText(Step7SequenceTransition t) => t.Name + (t.Condition is null ? "" : ": " + t.Condition);
        var rows = Math.Max(placedSteps.Values.Select(p => p.Row + 1).DefaultIfEmpty(0).Max(), placedTransitions.Values.Select(p => p.Row + 2).DefaultIfEmpty(0).Max());
        var widths = new double[columns];
        var heights = new double[rows];
        foreach (var (number, place) in placedSteps)
        {
            var step = steps[number];
            var actions = step.Actions.Count == 0 ? 0 : 10 + ActionWidths(step).Sum();
            var conditions = Conditions(step);
            var beside = Math.Max(actions, conditions.Count == 0 ? 0 : 10 + conditions.Max(TextWidth));
            widths[place.Column] = Math.Max(widths[place.Column], StepWidth + beside);
            heights[place.Row] = Math.Max(heights[place.Row], Math.Max(StepHeight, (step.Actions.Count + conditions.Count) * ActionRow));
        }
        foreach (var t in sequence.Transitions)
        {
            if (!placedTransitions.TryGetValue(t.Number, out var place))
                continue;
            widths[place.Column] = Math.Max(widths[place.Column], Axis + 14 + TextWidth(ConditionText(t)));
            heights[place.Row] = Math.Max(heights[place.Row], 22);
            if (place.Row + 1 < rows)
                heights[place.Row + 1] = Math.Max(heights[place.Row + 1], 14);
        }
        const double margin = 12, gapX = 28, gapY = 16;
        var lefts = new double[columns];
        var tops = new double[rows];
        for (var c = 1; c < columns; c++)
            lefts[c] = lefts[c - 1] + widths[c - 1] + gapX;
        for (var r = 1; r < rows; r++)
            tops[r] = tops[r - 1] + heights[r - 1] + gapY;
        double X(int column) => margin + lefts[column] + Axis;
        double Top(int row) => margin + tops[row];
        double Bottom(int row) => Top(row) + heights[row];

        var nodes = new List<SceneNode>();
        foreach (var (number, place) in placedSteps)
        {
            var step = steps[number];
            double x = X(place.Column), top = Top(place.Row), left = x - Axis;
            nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {left} {top} H {left + StepWidth} V {top + StepHeight} H {left} Z")) { Fill = Face, Stroke = Pen });
            if (step.IsInitial)
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {left + 3} {top + 3} H {left + StepWidth - 3} V {top + StepHeight - 3} H {left + 3} Z")) { Stroke = Pen });
            nodes.Add(Label("S" + number.ToString(CultureInfo.InvariantCulture), x, top + 15, TextAnchor.Middle));
            nodes.Add(Label(Fit(step.Name, StepWidth - 10), x, top + 29, TextAnchor.Middle));
            // from the box down to the end of the row
            nodes.Add(Line(x, top + StepHeight, x, Bottom(place.Row) + gapY / 2));
            if (step.Actions.Count > 0)
            {
                var w = ActionWidths(step);
                double ax = left + StepWidth + 10, tall = step.Actions.Count * ActionRow;
                nodes.Add(Line(left + StepWidth, top + ActionRow / 2, ax, top + ActionRow / 2));
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {ax} {top} H {ax + w.Sum()} V {top + tall} H {ax} Z")) { Stroke = Pen });
                nodes.Add(Line(ax + w[0], top, ax + w[0], top + tall));
                for (var i = 0; i < step.Actions.Count; i++)
                {
                    if (i > 0)
                        nodes.Add(Line(ax, top + i * ActionRow, ax + w.Sum(), top + i * ActionRow));
                    nodes.Add(Label(Mark(step.Actions[i]), ax + 5, top + i * ActionRow + 13, TextAnchor.Start));
                    nodes.Add(Label(Instruction(step.Actions[i]), ax + w[0] + 5, top + i * ActionRow + 13, TextAnchor.Start));
                }
            }
            var conditions = Conditions(step);
            for (var i = 0; i < conditions.Count; i++)
                nodes.Add(Label(conditions[i], left + StepWidth + 10, top + (step.Actions.Count + i) * ActionRow + 14, TextAnchor.Start));
        }
        foreach (var t in sequence.Transitions)
        {
            if (!placedTransitions.TryGetValue(t.Number, out var place))
                continue;
            double x = X(place.Column), top = Top(place.Row), bar = top + heights[place.Row] / 2, above = top - gapY / 2, below = Bottom(place.Row) + gapY / 2;
            // from the step: straight down, or as a branch from the column of the step
            if (placedSteps.TryGetValue(t.From[0], out var from) && from.Column != place.Column)
                nodes.Add(Line(X(from.Column), above, x, above));
            nodes.Add(Line(x, above, x, below));
            nodes.Add(Line(x - 9, bar, x + 9, bar));
            nodes.Add(Label("T" + t.Number.ToString(CultureInfo.InvariantCulture), x - 13, bar + 4, TextAnchor.End));
            nodes.Add(Label(ConditionText(t), x + 14, bar + 4, TextAnchor.Start));
            // the further steps of a simultaneous branch that ends here
            foreach (var other in t.From.Skip(1))
                if (placedSteps.TryGetValue(other, out var joined) && joined.Row == place.Row - 1)
                {
                    nodes.Add(Line(Math.Min(x, X(joined.Column)), above, Math.Max(x, X(joined.Column)), above));
                    nodes.Add(Line(Math.Min(x, X(joined.Column)), above + 3, Math.Max(x, X(joined.Column)), above + 3));
                }

            var drawn = t.IsJump ? [] : t.To.Where(s => placedSteps.TryGetValue(s, out var p) && p.Row == place.Row + 1).ToList();
            var named = t.To.Except(drawn).ToList();
            if (drawn.Count > 1)
            {
                // a simultaneous branch begins: a double line to its steps
                double l = drawn.Min(s => X(placedSteps[s].Column)), r = drawn.Max(s => X(placedSteps[s].Column));
                nodes.Add(Line(Math.Min(l, x), below, Math.Max(r, x), below));
                nodes.Add(Line(Math.Min(l, x), below - 3, Math.Max(r, x), below - 3));
            }
            else if (drawn.Count == 1 && placedSteps[drawn[0]].Column != place.Column)
                nodes.Add(Line(x, below, X(placedSteps[drawn[0]].Column), below));
            foreach (var s in drawn)
                nodes.Add(Line(X(placedSteps[s].Column), below, X(placedSteps[s].Column), Top(place.Row + 1)));
            if (named.Count > 0 || t.To.Count == 0)
            {
                // the steps drawn elsewhere, or the end of the sequencer
                var y = below + 6;
                nodes.Add(Line(x, below, x, y));
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {x - 5} {y} L {x + 5} {y} L {x} {y + 7} Z")) { Fill = Ink, Stroke = Pen });
                var text = t.To.Count == 0 ? "end" : string.Join(", ", named.Select(s => "S" + s.ToString(CultureInfo.InvariantCulture)));
                nodes.Add(Label(text, x + 10, y + 8, TextAnchor.Start));
            }
        }
        var width = margin * 2 + (columns == 0 ? 0 : lefts[^1] + widths[^1]);
        var height = margin * 2 + (rows == 0 ? 0 : tops[^1] + heights[^1]) + 10;
        return new SceneDrawing(Math.Ceiling(width), Math.Ceiling(height), new SceneGroup { Children = nodes });
    }

    /// <summary>The interlock (C) and the supervision (V) of a step as lines of text.</summary>
    private static List<string> Conditions(Step7SequenceStep step)
    {
        var lines = new List<string>();
        if (step.Interlock is not null)
            lines.Add("C: " + step.Interlock);
        if (step.Supervision is not null)
            lines.Add("V: " + step.Supervision);
        return lines;
    }

    private static string Mark(Step7SequenceAction a) => (a.Event.Length > 0 ? a.Event + " " : "") + a.Qualifier;

    private static string Instruction(Step7SequenceAction a) =>
        a.Qualifier.Length == 0 && a.Operand.Length == 0 ? string.Join("; ", a.Statements)
        : a.Operand + (a.Time.Length > 0 ? "  " + a.Time : "") + (a.Condition.Length > 0 ? "  if " + a.Condition : "");

    /// <summary>The widths of the two columns of the actions of a step.</summary>
    private static double[] ActionWidths(Step7SequenceStep step) =>
        [Math.Max(26, step.Actions.Max(a => TextWidth(Mark(a))) + 10), step.Actions.Max(a => TextWidth(Instruction(a))) + 10];

    private static string Fit(string text, double width)
    {
        var count = (int)(width / CharWidth);
        return text.Length <= count ? text : text[..Math.Max(1, count - 1)] + "…";
    }
}