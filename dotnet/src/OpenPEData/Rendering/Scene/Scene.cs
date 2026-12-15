using System.Globalization;

namespace OpenPEData.Rendering.Scene;

/// <summary>A color with alpha (0 transparent, 255 opaque).</summary>
public readonly record struct ArgbColor(byte A, byte R, byte G, byte B)
{
    /// <summary>The color as #RRGGBB.</summary>
    public string ToHex() => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");
}

/// <summary>An affine transform: x' = M11·x + M21·y + OffsetX, y' = M12·x + M22·y + OffsetY (the order of the SVG
/// matrix(a b c d e f)).</summary>
public readonly record struct Matrix2D(double M11, double M12, double M21, double M22, double OffsetX, double OffsetY)
{
    /// <summary>The transform that changes nothing.</summary>
    public static Matrix2D Identity { get; } = new(1, 0, 0, 1, 0, 0);

    /// <summary>True for the transform that changes nothing.</summary>
    public bool IsIdentity => M11 == 1 && M12 == 0 && M21 == 0 && M22 == 1 && OffsetX == 0 && OffsetY == 0;

    /// <summary>A shift by x and y.</summary>
    public static Matrix2D Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    /// <summary>A scaling around the origin.</summary>
    public static Matrix2D Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    /// <summary>A clockwise rotation (y axis down) by an angle in degrees around a point.</summary>
    public static Matrix2D Rotate(double degrees, double centerX = 0, double centerY = 0)
    {
        var r = degrees * Math.PI / 180;
        double c = Math.Cos(r), s = Math.Sin(r);
        return new Matrix2D(c, s, -s, c, centerX - c * centerX + s * centerY, centerY - s * centerX - c * centerY);
    }

    /// <summary>The transform that applies this transform first and then <paramref name="next"/>.</summary>
    public Matrix2D Then(Matrix2D next) => new(
        M11 * next.M11 + M12 * next.M21, M11 * next.M12 + M12 * next.M22,
        M21 * next.M11 + M22 * next.M21, M21 * next.M12 + M22 * next.M22,
        OffsetX * next.M11 + OffsetY * next.M21 + next.OffsetX, OffsetX * next.M12 + OffsetY * next.M22 + next.OffsetY);

    /// <summary>The transform that undoes this one; null when there is none (a scale of 0).</summary>
    public Matrix2D? Invert()
    {
        var det = M11 * M22 - M12 * M21;
        if (det == 0 || double.IsNaN(det)) return null;
        return new Matrix2D(M22 / det, -M12 / det, -M21 / det, M11 / det,
            (M21 * OffsetY - M22 * OffsetX) / det, (M12 * OffsetX - M11 * OffsetY) / det);
    }

    /// <summary>The transformed point.</summary>
    public (double X, double Y) Apply(double x, double y) => (x * M11 + y * M21 + OffsetX, x * M12 + y * M22 + OffsetY);
}

/// <summary>What an area or an outline is painted with.</summary>
public abstract record Paint
{
    /// <summary>Opacity of the paint, 0 to 1.</summary>
    public double Opacity { get; init; } = 1;
}

/// <summary>One color.</summary>
public sealed record SolidPaint(ArgbColor Color) : Paint;

/// <summary>A color at a position of a gradient (0 start, 1 end).</summary>
public readonly record struct GradientStop(double Offset, ArgbColor Color);

/// <summary>How a gradient continues outside its start and end.</summary>
public enum GradientSpread
{
    /// <summary>The first and the last color continue.</summary>
    Pad,

    /// <summary>The gradient repeats mirrored.</summary>
    Reflect,

    /// <summary>The gradient repeats.</summary>
    Repeat,
}

/// <summary>A gradient.</summary>
public abstract record GradientPaint : Paint
{
    /// <summary>The colors along the gradient.</summary>
    public IReadOnlyList<GradientStop> Stops { get; init; } = [];

    /// <summary>True: the coordinates are fractions of the bounding box of the painted shape; false: coordinates of
    /// the shape.</summary>
    public bool RelativeToBounds { get; init; } = true;

    /// <summary>How the gradient continues outside its start and end.</summary>
    public GradientSpread Spread { get; init; }

    /// <summary>Transform of the gradient coordinates; null: none.</summary>
    public Matrix2D? Transform { get; init; }
}

/// <summary>A gradient along the line from (X1, Y1) to (X2, Y2).</summary>
public sealed record LinearGradientPaint(double X1, double Y1, double X2, double Y2) : GradientPaint;

/// <summary>A gradient from the focus (FocusX, FocusY) to the circle or ellipse around (CenterX, CenterY).</summary>
public sealed record RadialGradientPaint(double CenterX, double CenterY, double RadiusX, double RadiusY, double FocusX, double FocusY) : GradientPaint;

/// <summary>An image repeated in both directions from the origin of the shape, one image pixel per unit.</summary>
public sealed record TilePaint(SceneImage Tile) : Paint;

/// <summary>End of an open line.</summary>
public enum LineCap
{
    /// <summary>Ends at the end point.</summary>
    Flat,

    /// <summary>Half a square beyond the end point.</summary>
    Square,

    /// <summary>Half a circle beyond the end point.</summary>
    Round,
}

/// <summary>Corner between two line segments.</summary>
public enum LineJoin
{
    /// <summary>Pointed corner.</summary>
    Miter,

    /// <summary>Cut corner.</summary>
    Bevel,

    /// <summary>Round corner.</summary>
    Round,
}

/// <summary>An outline: paint, width and line style.</summary>
public sealed record Stroke(Paint Paint, double Width)
{
    /// <summary>Start and end of open lines.</summary>
    public LineCap Cap { get; init; } = LineCap.Flat;

    /// <summary>Corners.</summary>
    public LineJoin Join { get; init; } = LineJoin.Miter;

    /// <summary>Lengths of dashes and gaps in turn, in the unit of the shape; null: a solid line.</summary>
    public IReadOnlyList<double>? Dashes { get; init; }

    /// <summary>Limit of the length of pointed corners in line widths.</summary>
    public double MiterLimit { get; init; } = 10;
}

/// <summary>A rectangle.</summary>
public readonly record struct SceneRect(double X, double Y, double Width, double Height)
{
    /// <summary>True when the point lies in the rectangle.</summary>
    public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

/// <summary>A node of a <see cref="SceneDrawing"/>.</summary>
public abstract record SceneNode;

/// <summary>Nodes drawn in order (the last on top) with a common transform, clip and opacity.</summary>
public sealed record SceneGroup : SceneNode
{
    /// <summary>The nodes of the group, the last on top.</summary>
    public IReadOnlyList<SceneNode> Children { get; init; } = [];

    /// <summary>Transform of the group; null: none.</summary>
    public Matrix2D? Transform { get; init; }

    /// <summary>Area outside of which nothing of the group is drawn, as SVG path data in the coordinates of the
    /// group; null: no clip.</summary>
    public string? Clip { get; init; }

    /// <summary>True: <see cref="Clip"/> fills by the even-odd rule.</summary>
    public bool ClipEvenOdd { get; init; }

    /// <summary>Opacity of the group as a whole, 0 to 1.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>Name of the screen item the group draws; null for groups inside an item.</summary>
    public string? Name { get; init; }

    /// <summary>Description of the screen item for a tooltip (name, type, position); null: none.</summary>
    public string? Title { get; init; }

    /// <summary>The area of the screen item in the coordinates of the group (for hit tests); null for groups inside
    /// an item.</summary>
    public SceneRect? Area { get; init; }
}

/// <summary>A filled and / or outlined shape.</summary>
/// <param name="Data">The outline as SVG path data.</param>
public sealed record ScenePath(string Data) : SceneNode
{
    /// <summary>Paint of the area; null: not filled.</summary>
    public Paint? Fill { get; init; }

    /// <summary>The outline; null: none.</summary>
    public Stroke? Stroke { get; init; }

    /// <summary>True: the area fills by the even-odd rule, else by the nonzero rule.</summary>
    public bool EvenOdd { get; init; }

    /// <summary>False: drawn without smoothing of the edges (pixel exact horizontal and vertical edges).</summary>
    public bool Antialias { get; init; } = true;
}

/// <summary>Horizontal position of a text relative to its X.</summary>
public enum TextAnchor
{
    /// <summary>The text starts at X.</summary>
    Start,

    /// <summary>The text is centered on X.</summary>
    Middle,

    /// <summary>The text ends at X.</summary>
    End,
}

/// <summary>A font.</summary>
/// <param name="Family">Font family names, the preferred one first, separated by commas.</param>
/// <param name="Size">Font size in pixels.</param>
public sealed record SceneFont(string Family, double Size)
{
    /// <summary>Weight, 400 normal, 700 bold.</summary>
    public int Weight { get; init; } = 400;

    /// <summary>Italic.</summary>
    public bool Italic { get; init; }

    /// <summary>Underlined.</summary>
    public bool Underline { get; init; }

    /// <summary>Struck through.</summary>
    public bool Strikethrough { get; init; }
}

/// <summary>One line of text.</summary>
/// <param name="Text">The text.</param>
/// <param name="X">Position of the anchor.</param>
/// <param name="Y">Position of the baseline.</param>
/// <param name="Font">The font.</param>
public sealed record SceneText(string Text, double X, double Y, SceneFont Font) : SceneNode
{
    /// <summary>Paint of the text.</summary>
    public Paint Fill { get; init; } = new SolidPaint(new ArgbColor(255, 0, 0, 0));

    /// <summary>Horizontal position relative to X.</summary>
    public TextAnchor Anchor { get; init; }

    /// <summary>Width of the text as measured for the layout; 0: not measured.</summary>
    public double Width { get; init; }

    /// <summary>The glyphs sit on whole pixels (text of a panel with pixel fonts); a hint for painters that can do so.</summary>
    public bool PixelAligned { get; init; }
}

/// <summary>An image file drawn into a rectangle.</summary>
/// <param name="Data">The file content.</param>
/// <param name="MediaType">Media type of the file: image/png, image/jpeg, image/gif, image/bmp, image/tiff,
/// image/emf or image/wmf.</param>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Width the image is stretched to.</param>
/// <param name="Height">Height the image is stretched to.</param>
public sealed record SceneImage(byte[] Data, string MediaType, double X, double Y, double Width, double Height) : SceneNode
{
    /// <summary>False: scaled by repeating or dropping pixels (nearest neighbor), true: scaled smoothly.</summary>
    public bool Smooth { get; init; } = true;

    /// <summary>Width of the image in pixels; 0: not known.</summary>
    public int PixelWidth { get; init; }

    /// <summary>Height of the image in pixels; 0: not known.</summary>
    public int PixelHeight { get; init; }
}

/// <summary>A drawing: nodes on an area of Width × Height, the origin at the top left, y down. Everything outside the
/// area is cut off.</summary>
/// <param name="Width">Width of the area.</param>
/// <param name="Height">Height of the area.</param>
/// <param name="Root">The nodes.</param>
public sealed record SceneDrawing(double Width, double Height, SceneGroup Root)
{
    /// <summary>The drawing as an SVG document. <paramref name="scale"/>: pixels per unit of the drawing (width and
    /// height of the document; the viewBox keeps the units of the drawing).</summary>
    public string ToSvg(double scale = 1) => SvgWriter.Write(this, scale);

    /// <summary>The innermost group with an <see cref="SceneGroup.Area"/> that holds the point (x, y), the topmost
    /// first; null when no screen item lies there.</summary>
    public SceneGroup? HitTest(double x, double y)
    {
        static SceneGroup? Hit(SceneGroup g, double x, double y)
        {
            if (g.Transform is { } m)
            {
                if (m.Invert() is not { } inverse) return null;
                (x, y) = inverse.Apply(x, y);
            }
            for (var i = g.Children.Count - 1; i >= 0; i--)
                if (g.Children[i] is SceneGroup child && Hit(child, x, y) is { } hit) return hit;
            return g.Area is { } area && area.Contains(x, y) ? g : null;
        }
        return x < 0 || y < 0 || x >= Width || y >= Height ? null : Hit(Root, x, y);
    }
}
