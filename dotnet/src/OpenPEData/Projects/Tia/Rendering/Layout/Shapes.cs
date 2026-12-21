using OpenPEData.Graphics;

namespace OpenPEData.Projects.Tia.Rendering.Layout.Shapes;

/// <summary>A filled and / or outlined outline.</summary>
internal abstract class Shape : FrameworkElement
{
    public Brush? Fill { get; set; }
    public Brush? Stroke { get; set; }
    public double StrokeThickness { get; set; } = 1;
    public PenLineCap StrokeStartLineCap { get; set; }
    public PenLineCap StrokeEndLineCap { get; set; }
    public PenLineJoin StrokeLineJoin { get; set; }
    public DoubleCollection? StrokeDashArray { get; set; }

    /// <summary>Line width that counts: 0 without a stroke brush.</summary>
    protected double Pen => Stroke != null && StrokeThickness > 0 ? StrokeThickness : 0;

    /// <summary>The outline in the coordinates of the element; null: nothing to draw.</summary>
    protected abstract Geometry? Outline();

    protected virtual bool Fills => true;

    // shapes draw beyond their size (half the line width, points outside): they are not cut to their slot
    protected override bool OverflowsSlot => true;

    protected override Size MeasureOverride(Size constraint)
    {
        if (Outline() is not { } g) return new Size(0, 0);
        var b = g.Bounds;
        return new Size(Math.Max(0, b.Right + Pen / 2), Math.Max(0, b.Bottom + Pen / 2));
    }

    protected override void Render(List<SceneNode> nodes)
    {
        if (Outline() is not { } g) return;
        var fill = Fills && g.HasFilledFigures ? Fill?.ToPaint() : null;
        var stroke = Strokes.Create(Stroke, StrokeThickness, StrokeStartLineCap, StrokeLineJoin, StrokeDashArray);
        if (fill == null && stroke == null) return;
        nodes.Add(new ScenePath(g.Data()) { Fill = fill, Stroke = stroke, EvenOdd = g.FillRule == FillRule.EvenOdd });
    }
}

/// <summary>A rectangle that fills the element; the outline lies inside the element.</summary>
internal sealed class Rectangle : Shape
{
    public double RadiusX { get; set; }
    public double RadiusY { get; set; }

    protected override bool OverflowsSlot => false;

    protected override Size MeasureOverride(Size constraint) => new(Pen, Pen);

    protected override Geometry? Outline()
    {
        double w = RenderSize.Width - Pen, h = RenderSize.Height - Pen;
        return w < 0 || h < 0 ? null : new RectangleGeometry(new Rect(Pen / 2, Pen / 2, w, h), RadiusX, RadiusY);
    }
}

/// <summary>An ellipse that fills the element; the outline lies inside the element.</summary>
internal sealed class Ellipse : Shape
{
    protected override bool OverflowsSlot => false;

    protected override Size MeasureOverride(Size constraint) => new(Pen, Pen);

    protected override Geometry? Outline()
    {
        double w = RenderSize.Width - Pen, h = RenderSize.Height - Pen;
        return w < 0 || h < 0 ? null : new EllipseGeometry(new Rect(Pen / 2, Pen / 2, w, h));
    }
}

internal sealed class Line : Shape
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    protected override bool Fills => false;

    protected override Geometry Outline() => new LineGeometry(new Point(X1, Y1), new Point(X2, Y2));
}

internal sealed class Polyline : Shape
{
    public PointCollection Points { get; set; } = [];

    protected override Geometry? Outline()
    {
        if (Points.Count < 2) return null;
        var f = new PathFigure { StartPoint = Points[0] };
        foreach (var p in Points.Skip(1)) f.Segments.Add(new LineSegment(p, true));
        return new PathGeometry([f]);
    }
}

internal sealed class Polygon : Shape
{
    public PointCollection Points { get; set; } = [];

    protected override Geometry? Outline()
    {
        if (Points.Count < 2) return null;
        var f = new PathFigure { StartPoint = Points[0], IsClosed = true };
        foreach (var p in Points.Skip(1)) f.Segments.Add(new LineSegment(p, true));
        return new PathGeometry([f]);
    }
}

internal sealed class Path : Shape
{
    public Geometry? Data { get; set; }

    protected override Geometry? Outline() => Data;
}
