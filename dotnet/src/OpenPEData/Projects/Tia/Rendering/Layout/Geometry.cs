using System.Globalization;
using System.Text;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Tia.Rendering.Layout;

internal abstract class PathSegment
{
    public Point Point;
    public bool IsStroked = true;
}

internal sealed class LineSegment : PathSegment
{
    public LineSegment(Point point, bool isStroked) => (Point, IsStroked) = (point, isStroked);
}

internal sealed class BezierSegment : PathSegment
{
    public Point Point1, Point2;

    public BezierSegment(Point point1, Point point2, Point point3, bool isStroked) => (Point1, Point2, Point, IsStroked) = (point1, point2, point3, isStroked);
}

internal sealed class QuadraticBezierSegment : PathSegment
{
    public Point Point1;

    public QuadraticBezierSegment(Point point1, Point point2, bool isStroked) => (Point1, Point, IsStroked) = (point1, point2, isStroked);
}

internal sealed class ArcSegment : PathSegment
{
    public Size Size;
    public double RotationAngle;
    public bool IsLargeArc;
    public SweepDirection SweepDirection;

    public ArcSegment(Point point, Size size, double rotationAngle, bool isLargeArc, SweepDirection sweepDirection, bool isStroked) =>
        (Point, Size, RotationAngle, IsLargeArc, SweepDirection, IsStroked) = (point, size, rotationAngle, isLargeArc, sweepDirection, isStroked);
}

internal sealed class PathFigure
{
    public Point StartPoint { get; set; }
    public List<PathSegment> Segments { get; } = [];
    public bool IsClosed { get; set; }
    public bool IsFilled { get; set; } = true;
}

/// <summary>An outline. <see cref="Data"/> gives it as SVG path data.</summary>
internal abstract class Geometry
{
    public Transform? Transform { get; set; }
    public virtual FillRule FillRule { get; set; } = FillRule.EvenOdd;
    public bool IsFrozen => false;

    public Geometry Clone() => this;

    public void Freeze()
    {
    }

    /// <summary>The figures of the outline without <see cref="Transform"/>.</summary>
    protected abstract IEnumerable<PathFigure> GetFigures();

    /// <summary>The figures with <see cref="Transform"/> and <paramref name="outer"/> applied (arcs become curves
    /// when a transform is not a plain shift).</summary>
    public IEnumerable<PathFigure> Flatten(Matrix2D? outer = null)
    {
        var m = Transform?.Value ?? Matrix2D.Identity;
        if (outer is { } o) m = m.Then(o);
        return m.IsIdentity ? GetFigures() : GetFigures().Select(f => Transformed(f, m));
    }

    /// <summary>SVG path data of the outline, <see cref="Transform"/> and <paramref name="outer"/> applied.</summary>
    public string Data(Matrix2D? outer = null)
    {
        var sb = new StringBuilder();
        foreach (var f in Flatten(outer)) Write(f, sb);
        return sb.ToString();
    }

    /// <summary>The box around all end and control points (arcs as curves): never smaller than the outline.</summary>
    public Rect Bounds
    {
        get
        {
            var r = Rect.Empty;
            foreach (var f in Flatten())
            {
                r.Union(f.StartPoint);
                var cur = f.StartPoint;
                foreach (var s in f.Segments)
                {
                    foreach (var c in s is ArcSegment a ? ArcToCurves(cur, a) : [s])
                    {
                        if (c is BezierSegment b)
                        {
                            r.Union(b.Point1);
                            r.Union(b.Point2);
                        }
                        else if (c is QuadraticBezierSegment q) r.Union(q.Point1);
                        r.Union(c.Point);
                    }
                    cur = s.Point;
                }
            }
            return r.IsEmpty ? new Rect(0, 0, 0, 0) : r;
        }
    }

    /// <summary>True when some figure is filled.</summary>
    public bool HasFilledFigures => GetFigures().Any(f => f.IsFilled);

    private static string N(double v) => (Math.Round(v, 3) + 0.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static void Write(PathFigure f, StringBuilder sb)
    {
        sb.Append('M').Append(N(f.StartPoint.X)).Append(' ').Append(N(f.StartPoint.Y));
        foreach (var s in f.Segments)
            switch (s)
            {
                case LineSegment:
                    sb.Append('L').Append(N(s.Point.X)).Append(' ').Append(N(s.Point.Y));
                    break;
                case BezierSegment b:
                    sb.Append('C').Append(N(b.Point1.X)).Append(' ').Append(N(b.Point1.Y)).Append(' ').Append(N(b.Point2.X)).Append(' ')
                        .Append(N(b.Point2.Y)).Append(' ').Append(N(b.Point.X)).Append(' ').Append(N(b.Point.Y));
                    break;
                case QuadraticBezierSegment q:
                    sb.Append('Q').Append(N(q.Point1.X)).Append(' ').Append(N(q.Point1.Y)).Append(' ').Append(N(q.Point.X)).Append(' ').Append(N(q.Point.Y));
                    break;
                case ArcSegment a:
                    sb.Append('A').Append(N(a.Size.Width)).Append(' ').Append(N(a.Size.Height)).Append(' ').Append(N(a.RotationAngle)).Append(' ')
                        .Append(a.IsLargeArc ? '1' : '0').Append(' ').Append(a.SweepDirection == SweepDirection.Clockwise ? '1' : '0').Append(' ')
                        .Append(N(a.Point.X)).Append(' ').Append(N(a.Point.Y));
                    break;
            }
        if (f.IsClosed) sb.Append('Z');
    }

    private static PathFigure Transformed(PathFigure f, Matrix2D m)
    {
        Point T(Point p)
        {
            var (x, y) = m.Apply(p.X, p.Y);
            return new Point(x, y);
        }
        var shift = m.M11 == 1 && m.M12 == 0 && m.M21 == 0 && m.M22 == 1;
        var res = new PathFigure { StartPoint = T(f.StartPoint), IsClosed = f.IsClosed, IsFilled = f.IsFilled };
        var cur = f.StartPoint;
        foreach (var s in f.Segments)
        {
            foreach (var c in s is ArcSegment a && !shift ? ArcToCurves(cur, a) : [s])
                res.Segments.Add(c switch
                {
                    BezierSegment b => new BezierSegment(T(b.Point1), T(b.Point2), T(b.Point), b.IsStroked),
                    QuadraticBezierSegment q => new QuadraticBezierSegment(T(q.Point1), T(q.Point), q.IsStroked),
                    ArcSegment arc => new ArcSegment(T(arc.Point), arc.Size, arc.RotationAngle, arc.IsLargeArc, arc.SweepDirection, arc.IsStroked),
                    _ => new LineSegment(T(c.Point), c.IsStroked),
                });
            cur = s.Point;
        }
        return res;
    }

    /// <summary>An elliptical arc as cubic curves of at most a quarter turn (SVG implementation notes F.6.5).</summary>
    private static IEnumerable<PathSegment> ArcToCurves(Point from, ArcSegment a)
    {
        double rx = Math.Abs(a.Size.Width), ry = Math.Abs(a.Size.Height);
        if (rx == 0 || ry == 0 || (from.X == a.Point.X && from.Y == a.Point.Y))
        {
            yield return new LineSegment(a.Point, a.IsStroked);
            yield break;
        }
        var phi = a.RotationAngle * Math.PI / 180;
        double cosPhi = Math.Cos(phi), sinPhi = Math.Sin(phi);
        double dx = (from.X - a.Point.X) / 2, dy = (from.Y - a.Point.Y) / 2;
        double x1 = cosPhi * dx + sinPhi * dy, y1 = -sinPhi * dx + cosPhi * dy;
        var lambda = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }
        var sweep = a.SweepDirection == SweepDirection.Clockwise;
        var num = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1;
        var den = rx * rx * y1 * y1 + ry * ry * x1 * x1;
        var co = (a.IsLargeArc == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, num / den));
        double cxp = co * rx * y1 / ry, cyp = -co * ry * x1 / rx;
        double cx = cosPhi * cxp - sinPhi * cyp + (from.X + a.Point.X) / 2, cy = sinPhi * cxp + cosPhi * cyp + (from.Y + a.Point.Y) / 2;
        static double Angle(double ux, double uy, double vx, double vy)
        {
            var ang = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return ang;
        }
        var theta = Angle(1, 0, (x1 - cxp) / rx, (y1 - cyp) / ry);
        var delta = Angle((x1 - cxp) / rx, (y1 - cyp) / ry, (-x1 - cxp) / rx, (-y1 - cyp) / ry);
        if (!sweep && delta > 0) delta -= 2 * Math.PI;
        else if (sweep && delta < 0) delta += 2 * Math.PI;
        var n = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2) - 1e-9));
        var step = delta / n;
        var t = 4.0 / 3 * Math.Tan(step / 4);
        Point At(double ang) => new(cx + rx * Math.Cos(ang) * cosPhi - ry * Math.Sin(ang) * sinPhi, cy + rx * Math.Cos(ang) * sinPhi + ry * Math.Sin(ang) * cosPhi);
        Vector Tangent(double ang) => new(-rx * Math.Sin(ang) * cosPhi - ry * Math.Cos(ang) * sinPhi, -rx * Math.Sin(ang) * sinPhi + ry * Math.Cos(ang) * cosPhi);
        for (var i = 0; i < n; i++)
        {
            double a0 = theta + i * step, a1 = a0 + step;
            var p3 = i == n - 1 ? a.Point : At(a1);
            yield return new BezierSegment(At(a0) + Tangent(a0) * t, p3 - Tangent(a1) * t, p3, a.IsStroked);
        }
    }

    /// <summary>Reads SVG path data (all commands, absolute and relative; numbers may follow each other without a
    /// separator) with an optional leading fill rule F0 (even-odd) or F1 (nonzero).</summary>
    public static PathGeometry Parse(string data)
    {
        var g = new PathGeometry { FillRule = FillRule.EvenOdd };
        var i = 0;
        var n = data.Length;
        void SkipSeparators()
        {
            while (i < n && (char.IsWhiteSpace(data[i]) || data[i] == ',')) i++;
        }
        double Number()
        {
            SkipSeparators();
            var start = i;
            if (i < n && data[i] is '+' or '-') i++;
            while (i < n && char.IsAsciiDigit(data[i])) i++;
            if (i < n && data[i] == '.')
            {
                i++;
                while (i < n && char.IsAsciiDigit(data[i])) i++;
            }
            if (i < n && data[i] is 'e' or 'E' && i + 1 < n && (char.IsAsciiDigit(data[i + 1]) || data[i + 1] is '+' or '-'))
            {
                i += 2;
                while (i < n && char.IsAsciiDigit(data[i])) i++;
            }
            if (i == start) throw new FormatException("number expected in path data at " + start.ToString(CultureInfo.InvariantCulture));
            return double.Parse(data.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        bool Flag()
        {
            SkipSeparators();
            if (i < n && data[i] is '0' or '1') return data[i++] == '1';
            throw new FormatException("flag expected in path data");
        }
        bool MoreNumbers()
        {
            SkipSeparators();
            return i < n && (char.IsAsciiDigit(data[i]) || data[i] is '+' or '-' or '.');
        }
        PathFigure? fig = null;
        Point cur = default, start0 = default, lastControl = default;
        var lastCommand = ' ';
        SkipSeparators();
        if (i + 1 < n && data[i] == 'F' && data[i + 1] is '0' or '1')
        {
            g.FillRule = data[i + 1] == '1' ? FillRule.Nonzero : FillRule.EvenOdd;
            i += 2;
        }
        while (true)
        {
            SkipSeparators();
            if (i >= n) break;
            var cmd = data[i++];
            var rel = char.IsLower(cmd);
            Point P()
            {
                double x = Number(), y = Number();
                return rel ? new Point(cur.X + x, cur.Y + y) : new Point(x, y);
            }
            void Ensure()
            {
                if (fig != null) return;
                fig = new PathFigure { StartPoint = cur };
                start0 = cur;
                g.Figures.Add(fig);
            }
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                    cur = P();
                    fig = new PathFigure { StartPoint = cur };
                    start0 = cur;
                    g.Figures.Add(fig);
                    // further coordinate pairs are lines
                    while (MoreNumbers())
                    {
                        cur = P();
                        fig.Segments.Add(new LineSegment(cur, true));
                    }
                    break;
                case 'L':
                    do
                    {
                        Ensure();
                        cur = P();
                        fig!.Segments.Add(new LineSegment(cur, true));
                    } while (MoreNumbers());
                    break;
                case 'H':
                    do
                    {
                        Ensure();
                        var x = Number();
                        cur = new Point(rel ? cur.X + x : x, cur.Y);
                        fig!.Segments.Add(new LineSegment(cur, true));
                    } while (MoreNumbers());
                    break;
                case 'V':
                    do
                    {
                        Ensure();
                        var y = Number();
                        cur = new Point(cur.X, rel ? cur.Y + y : y);
                        fig!.Segments.Add(new LineSegment(cur, true));
                    } while (MoreNumbers());
                    break;
                case 'C':
                    do
                    {
                        Ensure();
                        Point c1 = P(), c2 = P(), p = P();
                        fig!.Segments.Add(new BezierSegment(c1, c2, p, true));
                        (lastControl, cur) = (c2, p);
                    } while (MoreNumbers());
                    break;
                case 'S':
                    do
                    {
                        Ensure();
                        var c1 = lastCommand is 'C' or 'S' ? new Point(2 * cur.X - lastControl.X, 2 * cur.Y - lastControl.Y) : cur;
                        Point c2 = P(), p = P();
                        fig!.Segments.Add(new BezierSegment(c1, c2, p, true));
                        (lastControl, cur) = (c2, p);
                        lastCommand = 'S';
                    } while (MoreNumbers());
                    break;
                case 'Q':
                    do
                    {
                        Ensure();
                        Point c = P(), p = P();
                        fig!.Segments.Add(new QuadraticBezierSegment(c, p, true));
                        (lastControl, cur) = (c, p);
                    } while (MoreNumbers());
                    break;
                case 'T':
                    do
                    {
                        Ensure();
                        var c = lastCommand is 'Q' or 'T' ? new Point(2 * cur.X - lastControl.X, 2 * cur.Y - lastControl.Y) : cur;
                        var p = P();
                        fig!.Segments.Add(new QuadraticBezierSegment(c, p, true));
                        (lastControl, cur) = (c, p);
                        lastCommand = 'T';
                    } while (MoreNumbers());
                    break;
                case 'A':
                    do
                    {
                        Ensure();
                        double rx = Number(), ry = Number(), rot = Number();
                        bool large = Flag(), sweep = Flag();
                        cur = P();
                        fig!.Segments.Add(new ArcSegment(cur, new Size(rx, ry), rot, large, sweep ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
                    } while (MoreNumbers());
                    break;
                case 'Z':
                    if (fig != null) fig.IsClosed = true;
                    cur = start0;
                    fig = null;
                    break;
                default:
                    throw new FormatException("unknown path command " + cmd);
            }
            lastCommand = char.ToUpperInvariant(cmd);
        }
        return g;
    }
}

internal sealed class PathGeometry : Geometry
{
    public List<PathFigure> Figures { get; } = [];

    public PathGeometry()
    {
    }

    public PathGeometry(IEnumerable<PathFigure> figures) => Figures.AddRange(figures);

    protected override IEnumerable<PathFigure> GetFigures() => Figures;
}

internal sealed class LineGeometry(Point start, Point end) : Geometry
{
    protected override IEnumerable<PathFigure> GetFigures() =>
        [new PathFigure { StartPoint = start, IsFilled = false, Segments = { new LineSegment(end, true) } }];
}

internal sealed class RectangleGeometry(Rect rect, double radiusX = 0, double radiusY = 0) : Geometry
{
    public Rect Rect => rect;

    protected override IEnumerable<PathFigure> GetFigures() => [Rounded(rect, radiusX, radiusY)];

    /// <summary>A rectangle with one corner radius (limited to half the sides).</summary>
    public static PathFigure Rounded(Rect r, double rx, double ry)
    {
        rx = Math.Min(Math.Abs(rx), r.Width / 2);
        ry = Math.Min(Math.Abs(ry), r.Height / 2);
        var f = new PathFigure { IsClosed = true };
        if (!(rx > 0) || !(ry > 0))
        {
            f.StartPoint = new Point(r.Left, r.Top);
            f.Segments.Add(new LineSegment(new Point(r.Right, r.Top), true));
            f.Segments.Add(new LineSegment(new Point(r.Right, r.Bottom), true));
            f.Segments.Add(new LineSegment(new Point(r.Left, r.Bottom), true));
            return f;
        }
        var size = new Size(rx, ry);
        f.StartPoint = new Point(r.Left + rx, r.Top);
        f.Segments.Add(new LineSegment(new Point(r.Right - rx, r.Top), true));
        f.Segments.Add(new ArcSegment(new Point(r.Right, r.Top + ry), size, 0, false, SweepDirection.Clockwise, true));
        f.Segments.Add(new LineSegment(new Point(r.Right, r.Bottom - ry), true));
        f.Segments.Add(new ArcSegment(new Point(r.Right - rx, r.Bottom), size, 0, false, SweepDirection.Clockwise, true));
        f.Segments.Add(new LineSegment(new Point(r.Left + rx, r.Bottom), true));
        f.Segments.Add(new ArcSegment(new Point(r.Left, r.Bottom - ry), size, 0, false, SweepDirection.Clockwise, true));
        f.Segments.Add(new LineSegment(new Point(r.Left, r.Top + ry), true));
        f.Segments.Add(new ArcSegment(new Point(r.Left + rx, r.Top), size, 0, false, SweepDirection.Clockwise, true));
        return f;
    }

    /// <summary>A rectangle with a radius per corner.</summary>
    public static PathFigure Rounded(Rect r, CornerRadius c)
    {
        // radii that do not fit are scaled down together
        double Limit(double a, double b, double side) => a + b > side && a + b > 0 ? side / (a + b) : 1;
        var k = Math.Min(Math.Min(Limit(c.TopLeft, c.TopRight, r.Width), Limit(c.BottomLeft, c.BottomRight, r.Width)),
            Math.Min(Limit(c.TopLeft, c.BottomLeft, r.Height), Limit(c.TopRight, c.BottomRight, r.Height)));
        double tl = Math.Max(0, c.TopLeft) * k, tr = Math.Max(0, c.TopRight) * k, br = Math.Max(0, c.BottomRight) * k, bl = Math.Max(0, c.BottomLeft) * k;
        var f = new PathFigure { IsClosed = true, StartPoint = new Point(r.Left + tl, r.Top) };
        void Corner(Point to, double radius)
        {
            if (radius > 0) f.Segments.Add(new ArcSegment(to, new Size(radius, radius), 0, false, SweepDirection.Clockwise, true));
        }
        f.Segments.Add(new LineSegment(new Point(r.Right - tr, r.Top), true));
        Corner(new Point(r.Right, r.Top + tr), tr);
        f.Segments.Add(new LineSegment(new Point(r.Right, r.Bottom - br), true));
        Corner(new Point(r.Right - br, r.Bottom), br);
        f.Segments.Add(new LineSegment(new Point(r.Left + bl, r.Bottom), true));
        Corner(new Point(r.Left, r.Bottom - bl), bl);
        f.Segments.Add(new LineSegment(new Point(r.Left, r.Top + tl), true));
        Corner(new Point(r.Left + tl, r.Top), tl);
        return f;
    }
}

internal sealed class EllipseGeometry(Point center, double radiusX, double radiusY) : Geometry
{
    public EllipseGeometry(Rect r) : this(new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2)
    {
    }

    protected override IEnumerable<PathFigure> GetFigures()
    {
        double rx = Math.Abs(radiusX), ry = Math.Abs(radiusY);
        var size = new Size(rx, ry);
        return
        [
            new PathFigure
            {
                StartPoint = new Point(center.X + rx, center.Y), IsClosed = true,
                Segments =
                {
                    new ArcSegment(new Point(center.X - rx, center.Y), size, 0, false, SweepDirection.Clockwise, true),
                    new ArcSegment(new Point(center.X + rx, center.Y), size, 0, false, SweepDirection.Clockwise, true),
                },
            },
        ];
    }
}

/// <summary>Several outlines as one.</summary>
internal sealed class GeometryGroup : Geometry
{
    public List<Geometry> Children { get; } = [];

    protected override IEnumerable<PathFigure> GetFigures() => Children.SelectMany(c => c.Flatten());
}
