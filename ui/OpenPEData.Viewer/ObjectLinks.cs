using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Graphics;

namespace OpenPEData.Viewer;

/// <summary>An object shown in a view, which a click selects and a double click opens.</summary>
/// <param name="Text">Its name as the program writes it; empty when <paramref name="Node"/> alone names it.</param>
internal sealed record ObjectLink(string Text, TreeNode? Node = null)
{
    /// <summary>The text calls a block.</summary>
    public bool IsCall { get; init; }
    /// <summary>A double click has another meaning there.</summary>
    public bool SelectOnly { get; init; }
    /// <summary>The item of a screen.</summary>
    public string? Item { get; init; }
    /// <summary>The text has German mnemonics.</summary>
    public bool German { get; init; }
    /// <summary>The place in the object to show.</summary>
    public Location? At { get; init; }
}

/// <summary>A drawing or text whose objects can be clicked.</summary>
internal interface IObjectLinks
{
    ObjectLink? LinkAt(Point point);
}

/// <summary>Finds the object under the mouse in the views of an editor. The views only say what they show where; the main window
/// selects and opens it.</summary>
internal static class ObjectLinks
{
    /// <summary>The object selected last, as written; the diagrams mark every place that shows it.</summary>
    public static string? Selected { get; set; }

    /// <summary>The entries of a context menu for the object under the mouse; set by the main window.</summary>
    public static Func<object, IReadOnlyList<Control>>? MenuItems { get; set; }

    private sealed class Rows(Func<object, DataGridColumn?, ObjectLink?> link) { public Func<object, DataGridColumn?, ObjectLink?> Link { get; } = link; }

    private sealed class Code(CodeLanguage language)
    {
        private string? _text;
        private List<CodeReference> _references = [];

        public bool German => language.German;

        public CodeReference? At(string text, int position)
        {
            if (text != _text) (_text, _references) = (text, CodeReferences.Read(text, language));
            return CodeReferences.At(_references, position);
        }
    }

    private static readonly ConditionalWeakTable<DependencyObject, Rows> Tables = [];
    private static readonly ConditionalWeakTable<DependencyObject, Code> Texts = [];
    private static readonly ConditionalWeakTable<DependencyObject, Func<Location, bool>> Places = [];

    /// <summary>The rows of a table stand for objects.</summary>
    public static T WithRows<T>(T grid, Func<object, DataGridColumn?, ObjectLink?> link) where T : DependencyObject
    {
        Tables.AddOrUpdate(grid, new Rows(link));
        return grid;
    }

    /// <summary>The text is a program: the objects in it can be clicked.</summary>
    public static T WithCode<T>(T text, CodeLanguage language) where T : DependencyObject
    {
        Texts.AddOrUpdate(text, new Code(language));
        return text;
    }

    /// <summary>The view can show a place of its object.</summary>
    public static T WithPlaces<T>(T view, Func<Location, bool> show) where T : DependencyObject
    {
        Places.AddOrUpdate(view, show);
        return view;
    }

    /// <summary>Shows a place in the first view that knows it.</summary>
    public static bool Show(DependencyObject view, Location at)
    {
        if (Places.TryGetValue(view, out var show) && show(at)) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(view); i++)
            if (Show(VisualTreeHelper.GetChild(view, i), at)) return true;
        return false;
    }

    /// <summary>Selects a line of a text and brings it into sight.</summary>
    public static bool ShowLine(TextBox text, int line)
    {
        if (line < 1 || line > text.LineCount) return false;
        text.Focus();
        text.Select(text.GetCharacterIndexFromLineIndex(line - 1), text.GetLineLength(line - 1));
        text.ScrollToLine(line - 1);
        return true;
    }

    /// <summary>Selects a row of a table and brings it into sight.</summary>
    public static bool ShowRow(DataGrid grid, object? row)
    {
        if (row is null) return false;
        grid.UpdateLayout();
        grid.ScrollIntoView(row);
        grid.Focus();
        if (grid.SelectionUnit == DataGridSelectionUnit.FullRow) grid.SelectedItem = row;
        else
        {
            grid.UnselectAllCells();
            foreach (var column in grid.Columns.Where(c => c.Visibility == Visibility.Visible)) grid.SelectedCells.Add(new DataGridCellInfo(row, column));
        }
        return true;
    }

    /// <summary>The object under the mouse.</summary>
    /// <param name="source">The element the mouse is over.</param>
    /// <param name="position">The place of the mouse in an element.</param>
    /// <param name="inTable">The object is a row of a table.</param>
    /// <param name="inDrawing">The mouse is over a drawing or text, whether there is an object or not.</param>
    public static ObjectLink? Find(object? source, Func<IInputElement, Point> position, out bool inTable, out bool inDrawing)
    {
        inTable = inDrawing = false;
        DataGridCell? cell = null;
        for (var at = source as DependencyObject; at is not null; at = Parent(at))
            switch (at)
            {
                case StatusArea or System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.ButtonBase:
                    return null;
                case IObjectLinks links:
                    inDrawing = true;
                    return links.LinkAt(position((IInputElement)at));
                case TextBox box when Texts.TryGetValue(box, out var code):
                {
                    var place = box.GetCharacterIndexFromPoint(position(box), false);
                    return place >= 0 && code.At(box.Text, place) is { } found ? new ObjectLink(found.Text) { German = code.German, IsCall = found.Access == Access.Call } : null;
                }
                case DataGridCell c:
                    cell = c;
                    break;
                case DataGrid grid:
                    if (cell is null || !Tables.TryGetValue(grid, out var rows)) return null;
                    inTable = true;
                    return rows.Link(cell.DataContext, cell.Column);
                case TabControl:
                    return null;
            }
        return null;
    }

    private static DependencyObject? Parent(DependencyObject at) => at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);

    /// <summary>Draws the diagrams again, so that they mark the object selected.</summary>
    public static void Redraw(DependencyObject view)
    {
        if (view is UIElement element and IObjectLinks) element.InvalidateVisual();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(view); i++) Redraw(VisualTreeHelper.GetChild(view, i));
    }

    internal static readonly Brush Mark = LadDiagram.Fill("#BFDDF7");

    // ---------- drawings ----------

    /// <summary>A text of a drawing with its place.</summary>
    internal sealed record DrawnText(string Text, Rect Area);

    /// <summary>The texts of a drawing that names objects of a STEP 7 program or a sequencer.</summary>
    public static List<DrawnText> TextsOf(SceneDrawing drawing)
    {
        var found = new List<DrawnText>();
        void Walk(SceneNode node, Matrix2D m)
        {
            if (node is SceneGroup g)
            {
                var inner = g.Transform is { } own ? own.Then(m) : m;
                foreach (var child in g.Children) Walk(child, inner);
            }
            else if (node is SceneText t && t.Text.Length > 0)
            {
                var (x, y) = m.Apply(t.X, t.Y);
                var width = (t.Width > 0 ? t.Width : t.Text.Length * t.Font.Size * 0.55) * m.M11;
                found.Add(new(t.Text, new Rect(x - t.Anchor switch { TextAnchor.Middle => width / 2, TextAnchor.End => width, _ => 0 }, y - t.Font.Size * m.M22, width, t.Font.Size * 1.3 * m.M22)));
            }
        }
        Walk(drawing.Root, Matrix2D.Identity);
        return found;
    }

    /// <summary>The object named in a text of a drawing, the nearest to the mouse when it names several.</summary>
    public static (CodeReference Name, Rect Area)? At(IEnumerable<DrawnText> texts, Point point, CodeLanguage language)
    {
        foreach (var text in texts)
        {
            var area = text.Area;
            area.Inflate(2, 2);
            if (!area.Contains(point)) continue;
            var per = text.Area.Width / text.Text.Length;
            var at = (point.X - text.Area.X) / per;
            if (CodeReferences.Read(text.Text, language).MinBy(r => at < r.Start ? r.Start - at : Math.Max(0, at - r.Start - r.Text.Length)) is { } name)
                return (name, new Rect(text.Area.X + name.Start * per, text.Area.Y, name.Text.Length * per, text.Area.Height));
        }
        return null;
    }

    /// <summary>The place of a click in a text of fixed width.</summary>
    public static int Column(double x, FontFamily font, double size)
    {
        var ten = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, 1.0);
        return (int)Math.Floor(x / (ten.WidthIncludingTrailingWhitespace / 10));
    }
}
