using System.Collections.ObjectModel;
using OpenPEData.Projects.Tia.Rendering.Imaging;
using OpenPEData.Graphics;
using OpenPEData.Projects.Tia.Rendering.Text;

namespace OpenPEData.Projects.Tia.Rendering.Layout;

// The layout tree: panels, a frame, text, shapes and images with the sizing and alignment rules the screen renderers
// are written for (explicit or automatic size, margin, alignment in the slot the parent gives). Measure and Arrange
// fix the positions, Compose writes the tree as scene nodes.

internal abstract class ImageSource
{
    public abstract double Width { get; }
    public abstract double Height { get; }

    public void Freeze()
    {
    }
}

/// <summary>An image file (any type of <see cref="ImageCodecs.MediaType"/>) or pixels.</summary>
internal sealed class BitmapSource : ImageSource
{
    private byte[]? _file;
    private byte[]? _bgra;

    public int PixelWidth { get; private init; }
    public int PixelHeight { get; private init; }
    public string MediaType { get; private init; } = "image/png";
    public override double Width => PixelWidth;
    public override double Height => PixelHeight;

    /// <summary>An image file; null when it is no image file or its size cannot be read.</summary>
    public static BitmapSource? Load(byte[] file)
    {
        if (ImageCodecs.MediaType(file) is not { } type || ImageCodecs.Size(file) is not { Width: > 0, Height: > 0 } size) return null;
        return new BitmapSource { _file = file, MediaType = type, PixelWidth = size.Width, PixelHeight = size.Height };
    }

    /// <summary>An image of BGRA rows from the top.</summary>
    public static BitmapSource Create(int width, int height, byte[] bgra) => new() { _bgra = bgra, PixelWidth = width, PixelHeight = height };

    /// <summary>The pixels as BGRA rows from the top; null for a file type that is not decoded (jpeg, tiff, metafiles).</summary>
    public byte[]? Pixels()
    {
        if (_bgra == null && _file != null && ImageCodecs.Decode(_file) is { } d && d.Width == PixelWidth && d.Height == PixelHeight) _bgra = d.Bgra;
        return _bgra;
    }

    /// <summary>The image as a file (pixels as png).</summary>
    public byte[] Encoded() => _file ??= ImageCodecs.EncodePng(PixelWidth, PixelHeight, _bgra!);
}

/// <summary>A vector drawing; its natural size is <paramref name="box"/>, everything outside is cut off.</summary>
internal sealed class DrawingImage(IReadOnlyList<SceneNode> nodes, Rect box) : ImageSource
{
    public IReadOnlyList<SceneNode> Nodes => nodes;
    public Rect Box => box;
    public override double Width => box.Width;
    public override double Height => box.Height;
}

internal sealed class FontFamily(string source)
{
    public string Source => source;
}

internal readonly struct FontWeight(int weight)
{
    public int Value => weight == 0 ? 400 : weight;

    public static FontWeight FromOpenTypeWeight(int weight) => new(weight);
    public int ToOpenTypeWeight() => Value;
    public static bool operator ==(FontWeight a, FontWeight b) => a.Value == b.Value;
    public static bool operator !=(FontWeight a, FontWeight b) => a.Value != b.Value;
    public override bool Equals(object? obj) => obj is FontWeight w && w.Value == Value;
    public override int GetHashCode() => Value;
}

internal static class FontWeights
{
    public static FontWeight Thin => new(100);
    public static FontWeight Light => new(300);
    public static FontWeight Normal => new(400);
    public static FontWeight Medium => new(500);
    public static FontWeight SemiBold => new(600);
    public static FontWeight Bold => new(700);
    public static FontWeight Black => new(900);

    /// <summary>A weight name (Bold, SemiBold, ...) or number; null when unknown.</summary>
    public static FontWeight? Parse(string text) => text.Trim().ToLowerInvariant() switch
    {
        "thin" => Thin, "extralight" or "ultralight" => new(200), "light" => Light, "normal" or "regular" => Normal, "medium" => Medium,
        "semibold" or "demibold" => SemiBold, "bold" => Bold, "extrabold" or "ultrabold" => new(800), "black" or "heavy" => Black,
        "bolder" => Bold, "lighter" => Light,
        var t when int.TryParse(t, out var n) && n is >= 1 and <= 999 => new(n),
        _ => null,
    };
}

internal enum FontStyle { Normal, Italic }

internal static class FontStyles
{
    public const FontStyle Normal = FontStyle.Normal;
    public const FontStyle Italic = FontStyle.Italic;
}

internal enum TextDecoration { Underline, Strikethrough }

internal static class TextDecorations
{
    public const TextDecoration Underline = TextDecoration.Underline;
    public const TextDecoration Strikethrough = TextDecoration.Strikethrough;
}

internal sealed class TextDecorationCollection : List<TextDecoration>;

internal sealed class ElementCollection(FrameworkElement owner) : Collection<FrameworkElement>
{
    protected override void InsertItem(int index, FrameworkElement item)
    {
        item.Parent = owner;
        base.InsertItem(index, item);
    }

    protected override void SetItem(int index, FrameworkElement item)
    {
        item.Parent = owner;
        base.SetItem(index, item);
    }
}

internal abstract class FrameworkElement
{
    public double Width { get; set; } = double.NaN;
    public double Height { get; set; } = double.NaN;
    public Thickness Margin { get; set; }
    public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Stretch;
    public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Stretch;
    public double Opacity { get; set; } = 1;
    public Transform? RenderTransform { get; set; }
    public Transform? LayoutTransform { get; set; }
    public bool ClipToBounds { get; set; }
    public Geometry? Clip { get; set; }
    public bool SnapsToDevicePixels { get; set; }
    public object? Tag { get; set; }
    public object? ToolTip { get; set; }
    public bool IsHitTestVisible { get; set; } = true;
    public FrameworkElement? Parent { get; internal set; }

    /// <summary>Name of the screen item the element draws (name of its scene group).</summary>
    public string? ItemName { get; set; }

    /// <summary>The scene group of the element after <see cref="Compose"/>; null when it draws nothing or needs no group.</summary>
    public SceneGroup? Composed { get; private set; }

    /// <summary>Position in a <see cref="Canvas"/>; NaN: not set (0).</summary>
    internal double CanvasLeft = double.NaN, CanvasTop = double.NaN;

    public Size DesiredSize { get; private set; }
    public Size RenderSize { get; private set; }
    public double ActualWidth => RenderSize.Width;
    public double ActualHeight => RenderSize.Height;

    private Size _unclipped;
    private Point _offset;
    private Rect? _layoutClip;

    private (double X, double Y) LayoutScale => LayoutTransform?.Value is { } m ? (Math.Abs(m.M11), Math.Abs(m.M22)) : (1, 1);

    protected abstract Size MeasureOverride(Size constraint);

    protected virtual Size ArrangeOverride(Size finalSize) => finalSize;

    /// <summary>True for elements that are not cut to their slot when they are larger.</summary>
    protected virtual bool OverflowsSlot => false;

    public void Measure(Size available)
    {
        var (sx, sy) = LayoutScale;
        double aw = Math.Max(0, available.Width - Margin.Left - Margin.Right), ah = Math.Max(0, available.Height - Margin.Top - Margin.Bottom);
        var constraint = new Size(double.IsNaN(Width) ? (sx > 0 ? aw / sx : aw) : Math.Max(0, Width), double.IsNaN(Height) ? (sy > 0 ? ah / sy : ah) : Math.Max(0, Height));
        var size = MeasureOverride(constraint);
        if (!double.IsNaN(Width)) size.Width = Math.Max(0, Width);
        if (!double.IsNaN(Height)) size.Height = Math.Max(0, Height);
        _unclipped = size;
        DesiredSize = new Size(Math.Min(size.Width * sx, aw) + Margin.Left + Margin.Right, Math.Min(size.Height * sy, ah) + Margin.Top + Margin.Bottom);
    }

    public void Arrange(Rect final)
    {
        var (sx, sy) = LayoutScale;
        double slotW = Math.Max(0, final.Width - Margin.Left - Margin.Right), slotH = Math.Max(0, final.Height - Margin.Top - Margin.Bottom);
        // sizes in the element's own units (before the layout transform)
        double lw = sx > 0 ? slotW / sx : slotW, lh = sy > 0 ? slotH / sy : slotH;
        var size = new Size(lw, lh);
        var clip = false;
        if (_unclipped.Width > lw + 1e-9) (size.Width, clip) = (_unclipped.Width, true);
        if (_unclipped.Height > lh + 1e-9) (size.Height, clip) = (_unclipped.Height, true);
        if (HorizontalAlignment != HorizontalAlignment.Stretch) size.Width = _unclipped.Width;
        if (VerticalAlignment != VerticalAlignment.Stretch) size.Height = _unclipped.Height;
        if (!double.IsNaN(Width)) size.Width = Math.Max(0, Width);
        if (!double.IsNaN(Height)) size.Height = Math.Max(0, Height);
        var render = ArrangeOverride(size);
        RenderSize = render;
        double rw = render.Width * sx, rh = render.Height * sy;
        if (rw > slotW + 1e-9 || rh > slotH + 1e-9) clip = true;
        var ox = rw > slotW ? 0 : HorizontalAlignment switch
        {
            HorizontalAlignment.Left => 0, HorizontalAlignment.Right => slotW - rw, _ => (slotW - rw) / 2,
        };
        var oy = rh > slotH ? 0 : VerticalAlignment switch
        {
            VerticalAlignment.Top => 0, VerticalAlignment.Bottom => slotH - rh, _ => (slotH - rh) / 2,
        };
        _offset = new Point(final.X + Margin.Left + ox, final.Y + Margin.Top + oy);
        _layoutClip = clip && !OverflowsSlot ? new Rect(-ox / (sx > 0 ? sx : 1), -oy / (sy > 0 ? sy : 1), lw, lh) : null;
    }

    /// <summary>What the element itself and its children draw, in its own coordinates.</summary>
    protected abstract void Render(List<SceneNode> nodes);

    protected static string RectData(Rect r) => new RectangleGeometry(r).Data();

    /// <summary>The scene nodes of the element in the coordinates of its parent.</summary>
    public IEnumerable<SceneNode> Compose()
    {
        var nodes = new List<SceneNode>();
        Render(nodes);
        Composed = null;
        if (nodes.Count == 0) return [];
        var m = Matrix2D.Identity;
        if (RenderTransform != null) m = m.Then(RenderTransform.Value);
        if (LayoutTransform != null) m = m.Then(LayoutTransform.Value);
        m = m.Then(Matrix2D.Translate(_offset.X, _offset.Y));
        var clips = new List<string>();
        if (ClipToBounds) clips.Add(RectData(new Rect(0, 0, RenderSize.Width, RenderSize.Height)));
        if (Clip != null) clips.Add(Clip.Data());
        if (_layoutClip is { } lc && !ClipToBounds) clips.Add(RectData(lc));
        // one group per clip, the transform and the opacity on the outermost one
        IReadOnlyList<SceneNode> content = nodes;
        for (var i = clips.Count - 1; i >= 1; i--) content = [new SceneGroup { Children = content, Clip = clips[i] }];
        if (clips.Count == 0 && Opacity >= 1 && m.IsIdentity && ItemName == null && ToolTip is not string) return content;
        Composed = new SceneGroup
        {
            Children = content, Transform = m.IsIdentity ? null : m, Clip = clips.Count > 0 ? clips[0] : null,
            Opacity = Math.Clamp(Opacity, 0, 1), Name = ItemName, Title = ToolTip as string,
            Area = ItemName != null || ToolTip is string ? new SceneRect(0, 0, RenderSize.Width, RenderSize.Height) : null,
        };
        return [Composed];
    }

    /// <summary>Measures and arranges the element at its own size and returns it as a drawing.</summary>
    public SceneDrawing ToDrawing()
    {
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = new Size(double.IsNaN(Width) ? DesiredSize.Width : Width, double.IsNaN(Height) ? DesiredSize.Height : Height);
        Arrange(new Rect(0, 0, size.Width, size.Height));
        return new SceneDrawing(size.Width, size.Height, new SceneGroup { Children = Compose().ToList() });
    }
}

internal abstract class Panel : FrameworkElement
{
    protected Panel() => Children = new ElementCollection(this);

    public ElementCollection Children { get; }
    public Brush? Background { get; set; }

    protected override void Render(List<SceneNode> nodes)
    {
        if (Background != null && RenderSize.Width > 0 && RenderSize.Height > 0)
            nodes.Add(new ScenePath(RectData(new Rect(0, 0, RenderSize.Width, RenderSize.Height))) { Fill = Background.ToPaint() });
        foreach (var c in Children) nodes.AddRange(c.Compose());
    }
}

/// <summary>Children at fixed positions (SetLeft / SetTop); children may lie outside the canvas.</summary>
internal sealed class Canvas : Panel
{
    public static void SetLeft(FrameworkElement e, double v) => e.CanvasLeft = v;
    public static void SetTop(FrameworkElement e, double v) => e.CanvasTop = v;
    public static double GetLeft(FrameworkElement e) => e.CanvasLeft;
    public static double GetTop(FrameworkElement e) => e.CanvasTop;

    protected override bool OverflowsSlot => true;

    protected override Size MeasureOverride(Size constraint)
    {
        foreach (var c in Children) c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            c.Arrange(new Rect(double.IsNaN(c.CanvasLeft) ? 0 : c.CanvasLeft, double.IsNaN(c.CanvasTop) ? 0 : c.CanvasTop, c.DesiredSize.Width, c.DesiredSize.Height));
        return finalSize;
    }
}

/// <summary>Children on top of each other, each aligned in the whole area.</summary>
internal sealed class Grid : Panel
{
    protected override Size MeasureOverride(Size constraint)
    {
        var res = new Size(0, 0);
        foreach (var c in Children)
        {
            c.Measure(constraint);
            res = new Size(Math.Max(res.Width, c.DesiredSize.Width), Math.Max(res.Height, c.DesiredSize.Height));
        }
        return res;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children) c.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        return finalSize;
    }
}

/// <summary>A frame with background and rounded corners around one child.</summary>
internal sealed class Border : FrameworkElement
{
    private FrameworkElement? _child;

    public FrameworkElement? Child
    {
        get => _child;
        set
        {
            _child = value;
            if (value != null) value.Parent = this;
        }
    }

    public Brush? Background { get; set; }
    public Brush? BorderBrush { get; set; }
    public Thickness BorderThickness { get; set; }
    public CornerRadius CornerRadius { get; set; }
    public Thickness Padding { get; set; }

    private Thickness Insets => new(BorderThickness.Left + Padding.Left, BorderThickness.Top + Padding.Top,
        BorderThickness.Right + Padding.Right, BorderThickness.Bottom + Padding.Bottom);

    protected override Size MeasureOverride(Size constraint)
    {
        var i = Insets;
        var size = new Size(i.Left + i.Right, i.Top + i.Bottom);
        if (_child == null) return size;
        _child.Measure(new Size(Math.Max(0, constraint.Width - size.Width), Math.Max(0, constraint.Height - size.Height)));
        return new Size(size.Width + _child.DesiredSize.Width, size.Height + _child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var i = Insets;
        _child?.Arrange(new Rect(i.Left, i.Top, Math.Max(0, finalSize.Width - i.Left - i.Right), Math.Max(0, finalSize.Height - i.Top - i.Bottom)));
        return finalSize;
    }

    protected override void Render(List<SceneNode> nodes)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        var b = BorderThickness;
        var c = CornerRadius;
        var hasBorder = BorderBrush != null && (b.Left > 0 || b.Top > 0 || b.Right > 0 || b.Bottom > 0);
        var inner = new Rect(b.Left, b.Top, Math.Max(0, w - b.Left - b.Right), Math.Max(0, h - b.Top - b.Bottom));
        if (b.IsUniform && c.IsUniform)
        {
            // the frame as a line centered on half the frame width, the background inside the frame
            if (hasBorder && w > 0 && h > 0)
            {
                var half = b.Left / 2;
                var line = new Rect(half, half, Math.Max(0, w - b.Left), Math.Max(0, h - b.Left));
                if (Background != null && inner.Width > 0 && inner.Height > 0)
                {
                    var ir = Math.Max(0, c.TopLeft - half);
                    nodes.Add(new ScenePath(new RectangleGeometry(inner, ir, ir).Data()) { Fill = Background.ToPaint() });
                }
                nodes.Add(new ScenePath(new RectangleGeometry(line, c.TopLeft, c.TopLeft).Data())
                    { Stroke = new Stroke(BorderBrush!.ToPaint(), b.Left) });
            }
            else if (Background != null && inner.Width > 0 && inner.Height > 0)
            {
                var ir = Math.Max(0, c.TopLeft - b.Left / 2);
                nodes.Add(new ScenePath(new RectangleGeometry(inner, ir, ir).Data()) { Fill = Background.ToPaint() });
            }
        }
        else
        {
            // frame widths or corners differ: the frame is the area between the outer and the inner outline
            var outerRadii = new CornerRadius(c.TopLeft + Math.Max(b.Left, b.Top) / 2, c.TopRight + Math.Max(b.Right, b.Top) / 2,
                c.BottomRight + Math.Max(b.Right, b.Bottom) / 2, c.BottomLeft + Math.Max(b.Left, b.Bottom) / 2);
            if (c.TopLeft == 0) outerRadii.TopLeft = 0;
            if (c.TopRight == 0) outerRadii.TopRight = 0;
            if (c.BottomRight == 0) outerRadii.BottomRight = 0;
            if (c.BottomLeft == 0) outerRadii.BottomLeft = 0;
            var innerRadii = new CornerRadius(Math.Max(0, c.TopLeft - Math.Max(b.Left, b.Top) / 2), Math.Max(0, c.TopRight - Math.Max(b.Right, b.Top) / 2),
                Math.Max(0, c.BottomRight - Math.Max(b.Right, b.Bottom) / 2), Math.Max(0, c.BottomLeft - Math.Max(b.Left, b.Bottom) / 2));
            var innerPath = new PathGeometry([RectangleGeometry.Rounded(inner, innerRadii)]);
            if (Background != null && inner.Width > 0 && inner.Height > 0)
                nodes.Add(new ScenePath(innerPath.Data()) { Fill = Background.ToPaint() });
            if (hasBorder && w > 0 && h > 0)
            {
                var outer = new PathGeometry([RectangleGeometry.Rounded(new Rect(0, 0, w, h), outerRadii)]);
                var data = outer.Data() + (inner.Width > 0 && inner.Height > 0 ? innerPath.Data() : "");
                nodes.Add(new ScenePath(data) { Fill = BorderBrush!.ToPaint(), EvenOdd = true });
            }
        }
        if (_child != null) nodes.AddRange(_child.Compose());
    }
}

/// <summary>Scales its child to its own size, keeping the proportions.</summary>
internal sealed class Viewbox : FrameworkElement
{
    private FrameworkElement? _child;
    private double _scale = 1;

    public FrameworkElement? Child
    {
        get => _child;
        set
        {
            _child = value;
            if (value != null) value.Parent = this;
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (_child == null) return new Size(0, 0);
        _child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var f = Image.ScaleFactor(constraint, _child.DesiredSize, Stretch.Uniform, StretchDirection.Both);
        return new Size(_child.DesiredSize.Width * f.Width, _child.DesiredSize.Height * f.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_child == null) return finalSize;
        var f = Image.ScaleFactor(finalSize, _child.DesiredSize, Stretch.Uniform, StretchDirection.Both);
        _scale = f.Width;
        _child.Arrange(new Rect(0, 0, _child.DesiredSize.Width, _child.DesiredSize.Height));
        return new Size(_child.DesiredSize.Width * f.Width, _child.DesiredSize.Height * f.Height);
    }

    protected override void Render(List<SceneNode> nodes)
    {
        if (_child == null) return;
        var inner = _child.Compose().ToList();
        if (inner.Count > 0) nodes.Add(new SceneGroup { Children = inner, Transform = Matrix2D.Scale(_scale, _scale) });
    }
}

/// <summary>An image scaled into the element by <see cref="Stretch"/>.</summary>
internal sealed class Image : FrameworkElement
{
    public ImageSource? Source { get; set; }
    public Stretch Stretch { get; set; } = Stretch.Uniform;
    public StretchDirection StretchDirection { get; set; } = StretchDirection.Both;
    public BitmapScalingMode ScalingMode { get; set; }

    /// <summary>Scale of a content of natural size <paramref name="content"/> in <paramref name="available"/>.</summary>
    public static Size ScaleFactor(Size available, Size content, Stretch stretch, StretchDirection direction)
    {
        double sx = 1, sy = 1;
        bool wInf = double.IsPositiveInfinity(available.Width), hInf = double.IsPositiveInfinity(available.Height);
        if (stretch != Stretch.None && (!wInf || !hInf))
        {
            sx = content.Width == 0 ? 0 : available.Width / content.Width;
            sy = content.Height == 0 ? 0 : available.Height / content.Height;
            if (wInf) sx = sy;
            else if (hInf) sy = sx;
            else if (stretch == Stretch.Uniform) sx = sy = Math.Min(sx, sy);
            else if (stretch == Stretch.UniformToFill) sx = sy = Math.Max(sx, sy);
            if (direction == StretchDirection.UpOnly) (sx, sy) = (Math.Max(1, sx), Math.Max(1, sy));
            else if (direction == StretchDirection.DownOnly) (sx, sy) = (Math.Min(1, sx), Math.Min(1, sy));
        }
        return new Size(sx, sy);
    }

    private Size Scaled(Size area)
    {
        if (Source == null) return new Size(0, 0);
        var natural = new Size(Source.Width, Source.Height);
        var f = ScaleFactor(area, natural, Stretch, StretchDirection);
        return new Size(natural.Width * f.Width, natural.Height * f.Height);
    }

    protected override Size MeasureOverride(Size constraint) => Scaled(constraint);

    protected override Size ArrangeOverride(Size finalSize) => Scaled(finalSize);

    protected override void Render(List<SceneNode> nodes)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        if (Source == null || !(w > 0) || !(h > 0)) return;
        if (Source is BitmapSource b)
            nodes.Add(new SceneImage(b.Encoded(), b.MediaType, 0, 0, w, h)
                { Smooth = ScalingMode != BitmapScalingMode.NearestNeighbor, PixelWidth = b.PixelWidth, PixelHeight = b.PixelHeight });
        else if (Source is DrawingImage d && d.Box.Width > 0 && d.Box.Height > 0 && d.Nodes.Count > 0)
            nodes.Add(new SceneGroup
            {
                Children = d.Nodes, Clip = RectData(d.Box),
                Transform = Matrix2D.Translate(-d.Box.X, -d.Box.Y).Then(Matrix2D.Scale(w / d.Box.Width, h / d.Box.Height)),
            });
    }
}

internal enum TextFormattingMode { Ideal, Display }

internal enum TextRenderingMode { Auto, ClearType }

/// <summary>Hints of the renderers for text on a pixel grid.</summary>
internal static class TextOptions
{
    public static void SetTextFormattingMode(object target, TextFormattingMode mode)
    {
        if (target is TextBlock tb) tb.PixelAligned = mode == TextFormattingMode.Display;
    }

    public static void SetTextRenderingMode(object target, TextRenderingMode mode)
    {
    }
}

internal static class RenderOptions
{
    public static void SetBitmapScalingMode(object target, BitmapScalingMode mode)
    {
        if (target is Image i) i.ScalingMode = mode;
    }
}

/// <summary>Text in one font, in one or more lines.</summary>
internal sealed class TextBlock : FrameworkElement
{
    public string Text { get; set; } = "";
    public bool PixelAligned { get; set; }
    public Brush? Foreground { get; set; }
    public FontFamily FontFamily { get; set; } = new("Segoe UI");
    public double FontSize { get; set; } = 12;
    public FontWeight FontWeight { get; set; } = FontWeights.Normal;
    public FontStyle FontStyle { get; set; }
    public TextDecorationCollection? TextDecorations { get; set; }
    public TextAlignment TextAlignment { get; set; }
    public TextWrapping TextWrapping { get; set; } = TextWrapping.NoWrap;
    public TextTrimming TextTrimming { get; set; }
    public double LineHeight { get; set; } = double.NaN;
    public LineStackingStrategy LineStackingStrategy { get; set; }
    public Thickness Padding { get; set; }
    public Brush? Background { get; set; }

    private List<(string Text, double Width)> _lines = [];

    private FontFace Face => FontCatalog.Resolve(FontFamily.Source, FontWeight.Value, FontStyle == FontStyle.Italic);

    private double LineAdvance => !double.IsNaN(LineHeight) && LineHeight > 0
        ? LineStackingStrategy == LineStackingStrategy.BlockLineHeight ? LineHeight : Math.Max(LineHeight, Face.LineSpacing * FontSize)
        : Face.LineSpacing * FontSize;

    private Size Layout(double width, bool trim)
    {
        var face = Face;
        var inner = Math.Max(0, width - Padding.Left - Padding.Right);
        _lines = TextLayout.Lines(Text ?? "", face, FontSize, TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : inner,
            TextWrapping == TextWrapping.Wrap);
        if (trim && TextTrimming != TextTrimming.None && !double.IsPositiveInfinity(inner))
            for (var i = 0; i < _lines.Count; i++)
                if (_lines[i].Width > inner + 0.01)
                    _lines[i] = TextLayout.Trim(_lines[i].Text, face, FontSize, inner, TextTrimming == TextTrimming.WordEllipsis);
        var w = _lines.Count == 0 ? 0 : _lines.Max(l => l.Width);
        return new Size(w + Padding.Left + Padding.Right, Math.Max(1, _lines.Count) * LineAdvance + Padding.Top + Padding.Bottom);
    }

    protected override Size MeasureOverride(Size constraint) => Layout(constraint.Width, true);

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = Layout(finalSize.Width, true);
        return new Size(Math.Max(finalSize.Width, size.Width), Math.Max(finalSize.Height, size.Height));
    }

    protected override void Render(List<SceneNode> nodes)
    {
        if (Background != null && RenderSize.Width > 0 && RenderSize.Height > 0)
            nodes.Add(new ScenePath(RectData(new Rect(0, 0, RenderSize.Width, RenderSize.Height))) { Fill = Background.ToPaint() });
        if (_lines.Count == 0 || Foreground == null) return;
        var face = Face;
        var advance = LineAdvance;
        var natural = face.LineSpacing * FontSize;
        // a fixed line height moves the baseline in proportion
        var baseline = LineStackingStrategy == LineStackingStrategy.BlockLineHeight && !double.IsNaN(LineHeight) && LineHeight > 0 && natural > 0
            ? face.Ascent * FontSize * advance / natural
            : face.Ascent * FontSize + (advance - natural);
        var font = new SceneFont(FontFamily.Source, FontSize)
        {
            Weight = FontWeight.Value, Italic = FontStyle == FontStyle.Italic,
            Underline = TextDecorations?.Contains(TextDecoration.Underline) == true,
            Strikethrough = TextDecorations?.Contains(TextDecoration.Strikethrough) == true,
        };
        var paint = Foreground.ToPaint();
        double left = Padding.Left, right = RenderSize.Width - Padding.Right;
        // the anchor follows the text alignment, or for left aligned text the placement of the block itself, so that
        // centered and right aligned text keeps its place when it is drawn in a font of other widths
        var blockWidth = _lines.Max(l => l.Width);
        var tight = Math.Abs(right - left - blockWidth) < 0.01;
        for (var i = 0; i < _lines.Count; i++)
        {
            var (text, width) = _lines[i];
            if (text.Length == 0) continue;
            var y = Padding.Top + i * advance + baseline;
            var (x, anchor) = TextAlignment switch
            {
                TextAlignment.Center => ((left + right) / 2, TextAnchor.Middle),
                TextAlignment.Right => (right, TextAnchor.End),
                _ when tight && _lines.Count == 1 && HorizontalAlignment == HorizontalAlignment.Center => ((left + right) / 2, TextAnchor.Middle),
                _ when tight && _lines.Count == 1 && HorizontalAlignment == HorizontalAlignment.Right => (right, TextAnchor.End),
                _ => (left, TextAnchor.Start),
            };
            nodes.Add(new SceneText(text, x, y, font) { Fill = paint, Anchor = anchor, Width = width, PixelAligned = PixelAligned });
        }
    }

    public void SetTextDecorations(TextDecoration d) => (TextDecorations ??= []).Add(d);
}

/// <summary>Line breaking and trimming of text by the widths of a font.</summary>
internal static class TextLayout
{
    /// <summary>The lines of a text: line breaks in the text, and when <paramref name="maxWidth"/> is finite breaks
    /// after blanks (words that do not fit are broken inside when <paramref name="breakWords"/>).</summary>
    public static List<(string Text, double Width)> Lines(string text, FontFace face, double size, double maxWidth, bool breakWords)
    {
        var res = new List<(string, double)>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (double.IsPositiveInfinity(maxWidth) || face.Width(paragraph, size) <= maxWidth + 0.01)
            {
                res.Add((paragraph, face.Width(paragraph, size)));
                continue;
            }
            var start = 0;
            while (start < paragraph.Length)
            {
                // the longest run of words that fits; trailing blanks stay on the line and do not count
                int end = start, lastBreak = -1;
                double w = 0;
                while (end < paragraph.Length)
                {
                    var cw = face.Advance(paragraph[end]) * size;
                    if (paragraph[end] != ' ' && w + cw > maxWidth + 0.01 && end > start) break;
                    w += cw;
                    end++;
                    if (paragraph[end - 1] is ' ' or '-') lastBreak = end;
                }
                if (end < paragraph.Length)
                {
                    if (lastBreak > start) end = lastBreak;
                    else if (!breakWords)
                    {
                        // a word longer than the line overflows up to its end
                        while (end < paragraph.Length && paragraph[end] != ' ') end++;
                        while (end < paragraph.Length && paragraph[end] == ' ') end++;
                    }
                }
                var line = paragraph[start..end];
                var shown = line.TrimEnd(' ');
                res.Add((shown, face.Width(shown, size)));
                start = end;
            }
        }
        return res;
    }

    /// <summary>A line cut to <paramref name="maxWidth"/> with an ellipsis at its end.</summary>
    public static (string Text, double Width) Trim(string line, FontFace face, double size, double maxWidth, bool atWords)
    {
        const string ellipsis = "…";
        var ew = face.Width(ellipsis, size);
        var n = 0;
        double w = 0;
        while (n < line.Length && w + face.Advance(line[n]) * size + ew <= maxWidth + 0.01)
        {
            w += face.Advance(line[n]) * size;
            n++;
        }
        if (atWords)
        {
            var cut = line.LastIndexOf(' ', Math.Max(0, n - 1), Math.Max(0, n));
            if (cut > 0) n = cut;
        }
        var text = line[..n].TrimEnd(' ') + ellipsis;
        return (text, face.Width(text, size));
    }
}
