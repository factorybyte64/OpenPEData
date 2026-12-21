using System.Globalization;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Tia.Rendering.Layout;

// Value types, colors, brushes and transforms of the layout tree the screen renderers build. The layout tree is
// measured and arranged without any UI framework and then written as a SceneDrawing (Compose).

internal struct Point(double x, double y)
{
    public double X = x, Y = y;

    public static Vector operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
    public static Point operator +(Point a, Vector b) => new(a.X + b.X, a.Y + b.Y);
    public static Point operator -(Point a, Vector b) => new(a.X - b.X, a.Y - b.Y);
}

internal struct Vector(double x, double y)
{
    public double X = x, Y = y;

    public readonly double Length => Math.Sqrt(X * X + Y * Y);

    public void Normalize()
    {
        var l = Length;
        if (l > 0) (X, Y) = (X / l, Y / l);
    }

    public static Vector operator *(Vector v, double f) => new(v.X * f, v.Y * f);
    public static Vector operator *(double f, Vector v) => new(v.X * f, v.Y * f);
    public static Vector operator +(Vector a, Vector b) => new(a.X + b.X, a.Y + b.Y);
    public static Vector operator -(Vector a, Vector b) => new(a.X - b.X, a.Y - b.Y);
    public static Vector operator -(Vector a) => new(-a.X, -a.Y);
}

internal struct Size(double width, double height)
{
    public double Width = width, Height = height;
}

internal struct Rect
{
    public double X, Y, Width, Height;

    public Rect(double x, double y, double width, double height) => (X, Y, Width, Height) = (x, y, width, height);

    public Rect(Point a, Point b) =>
        (X, Y, Width, Height) = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public Rect(Point location, Size size) => (X, Y, Width, Height) = (location.X, location.Y, size.Width, size.Height);

    public readonly double Left => X;
    public readonly double Top => Y;
    public readonly double Right => X + Width;
    public readonly double Bottom => Y + Height;
    public static Rect Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
    public readonly bool IsEmpty => Width < 0;

    public void Union(Point p)
    {
        if (IsEmpty)
        {
            (X, Y, Width, Height) = (p.X, p.Y, 0, 0);
            return;
        }
        double l = Math.Min(X, p.X), t = Math.Min(Y, p.Y), r = Math.Max(Right, p.X), b = Math.Max(Bottom, p.Y);
        (X, Y, Width, Height) = (l, t, r - l, b - t);
    }
}

internal struct Thickness
{
    public double Left, Top, Right, Bottom;

    public Thickness(double uniform) => Left = Top = Right = Bottom = uniform;

    public Thickness(double left, double top, double right, double bottom) => (Left, Top, Right, Bottom) = (left, top, right, bottom);

    public readonly bool IsUniform => Left == Top && Top == Right && Right == Bottom;
}

internal struct CornerRadius
{
    public double TopLeft, TopRight, BottomRight, BottomLeft;

    public CornerRadius(double uniform) => TopLeft = TopRight = BottomRight = BottomLeft = uniform;

    public CornerRadius(double topLeft, double topRight, double bottomRight, double bottomLeft) =>
        (TopLeft, TopRight, BottomRight, BottomLeft) = (topLeft, topRight, bottomRight, bottomLeft);

    public readonly bool IsUniform => TopLeft == TopRight && TopRight == BottomRight && BottomRight == BottomLeft;
}

internal enum HorizontalAlignment { Left, Center, Right, Stretch }

internal enum VerticalAlignment { Top, Center, Bottom, Stretch }

internal enum TextAlignment { Left, Right, Center, Justify }

internal enum TextWrapping { WrapWithOverflow, NoWrap, Wrap }

internal enum TextTrimming { None, CharacterEllipsis, WordEllipsis }

internal enum LineStackingStrategy { MaxHeight, BlockLineHeight }

internal enum Stretch { None, Fill, Uniform, UniformToFill }

internal enum StretchDirection { UpOnly, DownOnly, Both }

internal enum PenLineCap { Flat, Square, Round, Triangle }

internal enum PenLineJoin { Miter, Bevel, Round }

internal enum FillRule { EvenOdd, Nonzero }

internal enum SweepDirection { Counterclockwise, Clockwise }

internal enum BrushMappingMode { Absolute, RelativeToBoundingBox }

internal enum GradientSpreadMethod { Pad, Reflect, Repeat }

internal enum BitmapScalingMode { Unspecified, Linear, HighQuality, NearestNeighbor }

internal enum Orientation { Horizontal, Vertical }

internal struct Color
{
    public byte A, R, G, B;

    public static Color FromArgb(byte a, byte r, byte g, byte b) => new() { A = a, R = r, G = g, B = b };

    public static Color FromRgb(byte r, byte g, byte b) => new() { A = 255, R = r, G = g, B = b };

    public readonly ArgbColor ToScene() => new(A, R, G, B);

    public static bool operator ==(Color a, Color b) => a.A == b.A && a.R == b.R && a.G == b.G && a.B == b.B;
    public static bool operator !=(Color a, Color b) => !(a == b);
    public override readonly bool Equals(object? obj) => obj is Color c && c == this;
    public override readonly int GetHashCode() => (A << 24) | (R << 16) | (G << 8) | B;
}

/// <summary>The named colors of CSS / SVG.</summary>
internal static class Colors
{
    private static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aliceblue"] = 0xF0F8FF, ["antiquewhite"] = 0xFAEBD7, ["aqua"] = 0x00FFFF, ["aquamarine"] = 0x7FFFD4, ["azure"] = 0xF0FFFF,
        ["beige"] = 0xF5F5DC, ["bisque"] = 0xFFE4C4, ["black"] = 0x000000, ["blanchedalmond"] = 0xFFEBCD, ["blue"] = 0x0000FF,
        ["blueviolet"] = 0x8A2BE2, ["brown"] = 0xA52A2A, ["burlywood"] = 0xDEB887, ["cadetblue"] = 0x5F9EA0, ["chartreuse"] = 0x7FFF00,
        ["chocolate"] = 0xD2691E, ["coral"] = 0xFF7F50, ["cornflowerblue"] = 0x6495ED, ["cornsilk"] = 0xFFF8DC, ["crimson"] = 0xDC143C,
        ["cyan"] = 0x00FFFF, ["darkblue"] = 0x00008B, ["darkcyan"] = 0x008B8B, ["darkgoldenrod"] = 0xB8860B, ["darkgray"] = 0xA9A9A9,
        ["darkgreen"] = 0x006400, ["darkgrey"] = 0xA9A9A9, ["darkkhaki"] = 0xBDB76B, ["darkmagenta"] = 0x8B008B, ["darkolivegreen"] = 0x556B2F,
        ["darkorange"] = 0xFF8C00, ["darkorchid"] = 0x9932CC, ["darkred"] = 0x8B0000, ["darksalmon"] = 0xE9967A, ["darkseagreen"] = 0x8FBC8F,
        ["darkslateblue"] = 0x483D8B, ["darkslategray"] = 0x2F4F4F, ["darkslategrey"] = 0x2F4F4F, ["darkturquoise"] = 0x00CED1,
        ["darkviolet"] = 0x9400D3, ["deeppink"] = 0xFF1493, ["deepskyblue"] = 0x00BFFF, ["dimgray"] = 0x696969, ["dimgrey"] = 0x696969,
        ["dodgerblue"] = 0x1E90FF, ["firebrick"] = 0xB22222, ["floralwhite"] = 0xFFFAF0, ["forestgreen"] = 0x228B22, ["fuchsia"] = 0xFF00FF,
        ["gainsboro"] = 0xDCDCDC, ["ghostwhite"] = 0xF8F8FF, ["gold"] = 0xFFD700, ["goldenrod"] = 0xDAA520, ["gray"] = 0x808080,
        ["green"] = 0x008000, ["greenyellow"] = 0xADFF2F, ["grey"] = 0x808080, ["honeydew"] = 0xF0FFF0, ["hotpink"] = 0xFF69B4,
        ["indianred"] = 0xCD5C5C, ["indigo"] = 0x4B0082, ["ivory"] = 0xFFFFF0, ["khaki"] = 0xF0E68C, ["lavender"] = 0xE6E6FA,
        ["lavenderblush"] = 0xFFF0F5, ["lawngreen"] = 0x7CFC00, ["lemonchiffon"] = 0xFFFACD, ["lightblue"] = 0xADD8E6, ["lightcoral"] = 0xF08080,
        ["lightcyan"] = 0xE0FFFF, ["lightgoldenrodyellow"] = 0xFAFAD2, ["lightgray"] = 0xD3D3D3, ["lightgreen"] = 0x90EE90,
        ["lightgrey"] = 0xD3D3D3, ["lightpink"] = 0xFFB6C1, ["lightsalmon"] = 0xFFA07A, ["lightseagreen"] = 0x20B2AA, ["lightskyblue"] = 0x87CEFA,
        ["lightslategray"] = 0x778899, ["lightslategrey"] = 0x778899, ["lightsteelblue"] = 0xB0C4DE, ["lightyellow"] = 0xFFFFE0,
        ["lime"] = 0x00FF00, ["limegreen"] = 0x32CD32, ["linen"] = 0xFAF0E6, ["magenta"] = 0xFF00FF, ["maroon"] = 0x800000,
        ["mediumaquamarine"] = 0x66CDAA, ["mediumblue"] = 0x0000CD, ["mediumorchid"] = 0xBA55D3, ["mediumpurple"] = 0x9370DB,
        ["mediumseagreen"] = 0x3CB371, ["mediumslateblue"] = 0x7B68EE, ["mediumspringgreen"] = 0x00FA9A, ["mediumturquoise"] = 0x48D1CC,
        ["mediumvioletred"] = 0xC71585, ["midnightblue"] = 0x191970, ["mintcream"] = 0xF5FFFA, ["mistyrose"] = 0xFFE4E1,
        ["moccasin"] = 0xFFE4B5, ["navajowhite"] = 0xFFDEAD, ["navy"] = 0x000080, ["oldlace"] = 0xFDF5E6, ["olive"] = 0x808000,
        ["olivedrab"] = 0x6B8E23, ["orange"] = 0xFFA500, ["orangered"] = 0xFF4500, ["orchid"] = 0xDA70D6, ["palegoldenrod"] = 0xEEE8AA,
        ["palegreen"] = 0x98FB98, ["paleturquoise"] = 0xAFEEEE, ["palevioletred"] = 0xDB7093, ["papayawhip"] = 0xFFEFD5,
        ["peachpuff"] = 0xFFDAB9, ["peru"] = 0xCD853F, ["pink"] = 0xFFC0CB, ["plum"] = 0xDDA0DD, ["powderblue"] = 0xB0E0E6,
        ["purple"] = 0x800080, ["rebeccapurple"] = 0x663399, ["red"] = 0xFF0000, ["rosybrown"] = 0xBC8F8F, ["royalblue"] = 0x4169E1,
        ["saddlebrown"] = 0x8B4513, ["salmon"] = 0xFA8072, ["sandybrown"] = 0xF4A460, ["seagreen"] = 0x2E8B57, ["seashell"] = 0xFFF5EE,
        ["sienna"] = 0xA0522D, ["silver"] = 0xC0C0C0, ["skyblue"] = 0x87CEEB, ["slateblue"] = 0x6A5ACD, ["slategray"] = 0x708090,
        ["slategrey"] = 0x708090, ["snow"] = 0xFFFAFA, ["springgreen"] = 0x00FF7F, ["steelblue"] = 0x4682B4, ["tan"] = 0xD2B48C,
        ["teal"] = 0x008080, ["thistle"] = 0xD8BFD8, ["tomato"] = 0xFF6347, ["turquoise"] = 0x40E0D0, ["violet"] = 0xEE82EE,
        ["wheat"] = 0xF5DEB3, ["white"] = 0xFFFFFF, ["whitesmoke"] = 0xF5F5F5, ["yellow"] = 0xFFFF00, ["yellowgreen"] = 0x9ACD32,
    };

    private static Color Rgb(uint v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    public static Color Black => Rgb(0x000000);
    public static Color White => Rgb(0xFFFFFF);
    public static Color Gray => Rgb(0x808080);
    public static Color DimGray => Rgb(0x696969);
    public static Color LightGray => Rgb(0xD3D3D3);
    public static Color Gainsboro => Rgb(0xDCDCDC);
    public static Color Silver => Rgb(0xC0C0C0);
    public static Color Red => Rgb(0xFF0000);
    public static Color Lime => Rgb(0x00FF00);
    public static Color Green => Rgb(0x008000);
    public static Color Blue => Rgb(0x0000FF);
    public static Color Yellow => Rgb(0xFFFF00);
    public static Color Cyan => Rgb(0x00FFFF);
    public static Color Transparent => Color.FromArgb(0, 255, 255, 255);

    /// <summary>A color name, #RGB, #RRGGBB or #AARRGGBB; null when the text is none of them.</summary>
    public static Color? Parse(string text)
    {
        text = text.Trim();
        if (text.StartsWith('#'))
        {
            var hex = text[1..];
            if (hex.Length == 3) hex = string.Concat(hex.Select(ch => $"{ch}{ch}"));
            if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
            return hex.Length == 6 ? Rgb(v) : Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }
        if (text.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return Transparent;
        return Named.TryGetValue(text, out var n) ? Rgb(n) : null;
    }
}

internal abstract class Brush
{
    public double Opacity { get; set; } = 1;
    public Transform? Transform { get; set; }
    public Transform? RelativeTransform { get; set; }

    public void Freeze()
    {
    }

    /// <summary>The brush as scene paint.</summary>
    public abstract Paint ToPaint();
}

internal sealed class SolidColorBrush(Color color) : Brush
{
    public Color Color { get; set; } = color;

    public override Paint ToPaint() => new SolidPaint(Color.ToScene()) { Opacity = Opacity };
}

internal struct GradientStop(Color color, double offset)
{
    public Color Color = color;
    public double Offset = offset;
}

internal sealed class GradientStopCollection : List<GradientStop>
{
    public GradientStopCollection()
    {
    }

    public GradientStopCollection(IEnumerable<GradientStop> stops) : base(stops)
    {
    }
}

internal abstract class GradientBrush : Brush
{
    public GradientStopCollection GradientStops { get; set; } = [];
    public BrushMappingMode MappingMode { get; set; } = BrushMappingMode.RelativeToBoundingBox;
    public GradientSpreadMethod SpreadMethod { get; set; }

    protected T Fill<T>(T paint) where T : GradientPaint => paint with
    {
        Opacity = Opacity,
        // stops in rising order, as SVG needs them
        Stops = GradientStops.OrderBy(s => s.Offset).Select(s => new Graphics.GradientStop(Math.Clamp(s.Offset, 0, 1), s.Color.ToScene())).ToList(),
        RelativeToBounds = MappingMode == BrushMappingMode.RelativeToBoundingBox,
        Spread = SpreadMethod switch { GradientSpreadMethod.Reflect => GradientSpread.Reflect, GradientSpreadMethod.Repeat => GradientSpread.Repeat, _ => GradientSpread.Pad },
        Transform = (MappingMode == BrushMappingMode.RelativeToBoundingBox ? RelativeTransform : Transform)?.Value,
    };
}

internal sealed class LinearGradientBrush : GradientBrush
{
    public Point StartPoint { get; set; } = new(0, 0);
    public Point EndPoint { get; set; } = new(1, 1);

    public LinearGradientBrush()
    {
    }

    public LinearGradientBrush(GradientStopCollection stops, double angle)
    {
        GradientStops = stops;
        EndPoint = new Point(Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180));
    }

    public LinearGradientBrush(GradientStopCollection stops, Point start, Point end) => (GradientStops, StartPoint, EndPoint) = (stops, start, end);

    public LinearGradientBrush(Color from, Color to, double angle) : this([new GradientStop(from, 0), new GradientStop(to, 1)], angle)
    {
    }

    public LinearGradientBrush(Color from, Color to, Point start, Point end) : this([new GradientStop(from, 0), new GradientStop(to, 1)], start, end)
    {
    }

    public override Paint ToPaint() => Fill(new LinearGradientPaint(StartPoint.X, StartPoint.Y, EndPoint.X, EndPoint.Y));
}

internal sealed class RadialGradientBrush : GradientBrush
{
    public Point Center { get; set; } = new(0.5, 0.5);
    public Point GradientOrigin { get; set; } = new(0.5, 0.5);
    public double RadiusX { get; set; } = 0.5;
    public double RadiusY { get; set; } = 0.5;

    public RadialGradientBrush()
    {
    }

    public RadialGradientBrush(GradientStopCollection stops) => GradientStops = stops;

    public override Paint ToPaint() => Fill(new RadialGradientPaint(Center.X, Center.Y, RadiusX, RadiusY, GradientOrigin.X, GradientOrigin.Y));
}

/// <summary>A bitmap repeated in both directions (one pixel per unit).</summary>
internal sealed class TileBrush(BitmapSource tile) : Brush
{
    public override Paint ToPaint() =>
        new TilePaint(new SceneImage(tile.Encoded(), tile.MediaType, 0, 0, tile.PixelWidth, tile.PixelHeight)
        { Smooth = false, PixelWidth = tile.PixelWidth, PixelHeight = tile.PixelHeight }) { Opacity = Opacity };
}

internal static class Brushes
{
    public static SolidColorBrush Black => new(Colors.Black);
    public static SolidColorBrush White => new(Colors.White);
    public static SolidColorBrush Gray => new(Colors.Gray);
    public static SolidColorBrush DimGray => new(Colors.DimGray);
    public static SolidColorBrush Silver => new(Colors.Silver);
    public static SolidColorBrush Green => new(Colors.Green);
    public static SolidColorBrush Red => new(Colors.Red);
    public static SolidColorBrush LightGray => new(Colors.LightGray);
    public static SolidColorBrush Transparent => new(Colors.Transparent);
}

internal sealed class Pen(Brush brush, double thickness)
{
    public Brush Brush { get; set; } = brush;
    public double Thickness { get; set; } = thickness;
    public PenLineCap StartLineCap { get; set; }
    public PenLineCap EndLineCap { get; set; }
    public PenLineJoin LineJoin { get; set; }
    public DoubleCollection? DashArray { get; set; }

    public Stroke ToStroke() => Strokes.Create(Brush, Thickness, StartLineCap, LineJoin, DashArray)!;
}

internal sealed class DoubleCollection : List<double>
{
    public DoubleCollection()
    {
    }

    public DoubleCollection(IEnumerable<double> values) : base(values)
    {
    }
}

internal sealed class PointCollection : List<Point>
{
    public PointCollection()
    {
    }

    public PointCollection(IEnumerable<Point> points) : base(points)
    {
    }
}

internal static class Strokes
{
    /// <summary>Scene stroke of a brush; dash lengths are multiples of the line width as in the layout tree.</summary>
    public static Stroke? Create(Brush? brush, double thickness, PenLineCap cap, PenLineJoin join, IReadOnlyList<double>? dashes)
    {
        if (brush == null || !(thickness > 0)) return null;
        return new Stroke(brush.ToPaint(), thickness)
        {
            Cap = cap switch { PenLineCap.Round => LineCap.Round, PenLineCap.Square or PenLineCap.Triangle => LineCap.Square, _ => LineCap.Flat },
            Join = join switch { PenLineJoin.Round => LineJoin.Round, PenLineJoin.Bevel => LineJoin.Bevel, _ => LineJoin.Miter },
            Dashes = dashes is { Count: > 0 } ? dashes.Select(d => d * thickness).ToList() : null,
        };
    }
}

internal abstract class Transform
{
    public abstract Matrix2D Value { get; }
}

internal sealed class TranslateTransform(double x, double y) : Transform
{
    public override Matrix2D Value => Matrix2D.Translate(x, y);
}

internal sealed class ScaleTransform(double scaleX, double scaleY, double centerX = 0, double centerY = 0) : Transform
{
    public double ScaleX => scaleX;
    public double ScaleY => scaleY;

    public override Matrix2D Value => new(scaleX, 0, 0, scaleY, centerX - scaleX * centerX, centerY - scaleY * centerY);
}

internal sealed class RotateTransform(double angle, double centerX = 0, double centerY = 0) : Transform
{
    public override Matrix2D Value => Matrix2D.Rotate(angle, centerX, centerY);
}

internal sealed class SkewTransform(double angleX, double angleY) : Transform
{
    public override Matrix2D Value => new(1, Math.Tan(angleY * Math.PI / 180), Math.Tan(angleX * Math.PI / 180), 1, 0, 0);
}

internal sealed class MatrixTransform(double m11, double m12, double m21, double m22, double offsetX, double offsetY) : Transform
{
    public MatrixTransform(Matrix2D m) : this(m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY)
    {
    }

    public override Matrix2D Value => new(m11, m12, m21, m22, offsetX, offsetY);
}

/// <summary>Transforms applied one after the other, the first child first.</summary>
internal sealed class TransformGroup : Transform
{
    public List<Transform> Children { get; } = [];

    public override Matrix2D Value => Children.Aggregate(Matrix2D.Identity, (m, t) => m.Then(t.Value));
}
