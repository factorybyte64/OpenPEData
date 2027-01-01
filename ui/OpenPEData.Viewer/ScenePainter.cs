using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenPEData.Graphics;

namespace OpenPEData.Viewer;

/// <summary>Paints a <see cref="SceneDrawing"/> of the rendering library with WPF: as an element for the preview and
/// as a bitmap for the PNG export. <see cref="Compare"/> serves the comparison with runtime / editor screenshots
/// (options --screen-png, --compare).</summary>
internal static class ScenePainter
{
    /// <summary>The drawing as an element of exactly its size; the tooltip names the screen item under the mouse.</summary>
    /// <param name="code">The drawing shows a program, whose names can be clicked; null: a screen, whose items can.</param>
    public static FrameworkElement Element(SceneDrawing drawing, CodeLanguage? code = null) => new Host(drawing, code);

    private sealed class Host : FrameworkElement, IObjectLinks
    {
        private readonly CodeLanguage? _code;
        private List<ObjectLinks.DrawnText>? _texts;
        private readonly SceneDrawing _drawing;
        private readonly Visual _visual;
        private readonly ToolTip _tip = new();
        private SceneGroup? _hit;

        public Host(SceneDrawing drawing, CodeLanguage? code)
        {
            _drawing = drawing;
            _code = code;
            _visual = Visual(drawing);
            (Width, Height) = (drawing.Width, drawing.Height);
            AddVisualChild(_visual);
            ToolTipService.SetInitialShowDelay(this, 400);
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _visual;

        public ObjectLink? LinkAt(Point point)
        {
            if (_code is null) return ItemAt(_drawing.Root, point.X, point.Y) is { } item ? new ObjectLink("") { Item = item } : null;
            return ObjectLinks.At(_texts ??= ObjectLinks.TextsOf(_drawing), point, _code) is var (name, _) ? new ObjectLink(name.Text) { German = _code.German, IsCall = name.Access == Access.Call } : null;
        }

        /// <summary>The topmost item of the screen at a point; not the parts it is drawn with or what a screen window shows.</summary>
        private static string? ItemAt(SceneGroup group, double x, double y)
        {
            if (group.Transform is { } m)
            {
                if (m.Invert() is not { } inverse) return null;
                (x, y) = inverse.Apply(x, y);
            }
            // the title starts with the name of the item
            if (group.Area is { } area && (group.Name ?? group.Title?.Split('\n')[0]) is { Length: > 0 } name) return area.Contains(x, y) ? name : null;
            for (var i = group.Children.Count - 1; i >= 0; i--)
                if (group.Children[i] is SceneGroup child && ItemAt(child, x, y) is { } item) return item;
            return null;
        }

        // below the drawing: the object selected
        protected override void OnRender(DrawingContext dc)
        {
            if (_code is null || ObjectLinks.Selected is not { } selected) return;
            foreach (var text in _texts ??= ObjectLinks.TextsOf(_drawing))
                foreach (var name in CodeReferences.Read(text.Text, _code).Where(r => r.Text == selected))
                {
                    var per = text.Area.Width / text.Text.Length;
                    dc.DrawRectangle(ObjectLinks.Mark, null, new Rect(text.Area.X + name.Start * per - 1, text.Area.Y, name.Text.Length * per + 2, text.Area.Height));
                }
        }

        // the whole area takes the mouse, also where nothing is drawn
        protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            var at = e.GetPosition(this);
            var hit = _drawing.HitTest(at.X, at.Y);
            while (hit is { Title: null }) hit = null;
            if (ReferenceEquals(hit, _hit)) return;
            _hit = hit;
            _tip.IsOpen = false;
            _tip.Content = hit?.Title;
            ToolTip = hit?.Title == null ? null : _tip;
        }
    }

    public static DrawingVisual Visual(SceneDrawing drawing)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, drawing.Width, drawing.Height)));
            Paint(drawing.Root, dc);
            dc.Pop();
        }
        return visual;
    }

    /// <summary>Renders the drawing at 96 dpi (1 screen pixel = 1 image pixel at scale 1) to a bitmap.</summary>
    public static BitmapSource ToBitmap(SceneDrawing drawing, double scale = 1)
    {
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(drawing.Width * scale), (int)Math.Ceiling(drawing.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(Visual(drawing));
        bmp.Freeze();
        return bmp;
    }

    private static void Paint(SceneNode node, DrawingContext dc)
    {
        switch (node)
        {
            case SceneGroup g:
            {
                var pops = 0;
                if (g.Transform is { IsIdentity: false } m)
                {
                    dc.PushTransform(new MatrixTransform(m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY));
                    pops++;
                }
                if (g.Clip != null && Outline(g.Clip, g.ClipEvenOdd) is { } clip)
                {
                    dc.PushClip(clip);
                    pops++;
                }
                if (g.Opacity < 1)
                {
                    dc.PushOpacity(Math.Max(0, g.Opacity));
                    pops++;
                }
                foreach (var c in g.Children) Paint(c, dc);
                for (; pops > 0; pops--) dc.Pop();
                break;
            }
            case ScenePath p:
            {
                if (Outline(p.Data, p.EvenOdd) is not { } geometry) return;
                Pen? pen = null;
                if (p.Stroke is { } s && Brush(s.Paint) is { } sb)
                {
                    var cap = s.Cap switch { LineCap.Round => PenLineCap.Round, LineCap.Square => PenLineCap.Square, _ => PenLineCap.Flat };
                    pen = new Pen(sb, s.Width)
                    {
                        StartLineCap = cap, EndLineCap = cap, DashCap = PenLineCap.Flat, MiterLimit = s.MiterLimit,
                        LineJoin = s.Join switch { LineJoin.Round => PenLineJoin.Round, LineJoin.Bevel => PenLineJoin.Bevel, _ => PenLineJoin.Miter },
                    };
                    if (s.Dashes is { Count: > 0 } d && s.Width > 0) pen.DashStyle = new DashStyle(d.Select(v => v / s.Width), 0);
                    pen.Freeze();
                }
                dc.DrawGeometry(p.Fill == null ? null : Brush(p.Fill), pen, geometry);
                break;
            }
            case SceneText t:
            {
                if (t.Text.Length == 0 || Brush(t.Fill) is not { } brush) return;
                var typeface = new Typeface(new FontFamily(t.Font.Family), t.Font.Italic ? FontStyles.Italic : FontStyles.Normal,
                    FontWeight.FromOpenTypeWeight(Math.Clamp(t.Font.Weight, 1, 999)), FontStretches.Normal);
                var ft = new FormattedText(t.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, t.Font.Size, brush, null,
                    t.PixelAligned ? TextFormattingMode.Display : TextFormattingMode.Ideal, 1.0);
                if (t.Font.Underline || t.Font.Strikethrough)
                {
                    var deco = new TextDecorationCollection();
                    if (t.Font.Underline) deco.Add(TextDecorations.Underline);
                    if (t.Font.Strikethrough) deco.Add(TextDecorations.Strikethrough);
                    ft.SetTextDecorations(deco);
                }
                var x = t.X - t.Anchor switch { TextAnchor.Middle => ft.WidthIncludingTrailingWhitespace / 2, TextAnchor.End => ft.WidthIncludingTrailingWhitespace, _ => 0 };
                dc.DrawText(ft, new Point(x, t.Y - ft.Baseline));
                break;
            }
            case SceneImage i:
            {
                if (i.Width <= 0 || i.Height <= 0 || Bitmap(i) is not { } source) return;
                var image = new ImageDrawing(source, new Rect(i.X, i.Y, i.Width, i.Height));
                var group = new DrawingGroup { Children = { image } };
                RenderOptions.SetBitmapScalingMode(group, i.Smooth ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);
                group.Freeze();
                dc.DrawDrawing(group);
                break;
            }
        }
    }

    private static Geometry? Outline(string data, bool evenOdd)
    {
        try
        {
            var g = Geometry.Parse((evenOdd ? "F0 " : "F1 ") + data);
            return g;
        }
        catch (FormatException) { return null; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], BitmapSource> Images = new();

    /// <summary>The image file as a bitmap: emf and wmf through GDI (MetafileImage), other files through WPF.</summary>
    internal static BitmapSource? Bitmap(SceneImage i)
    {
        if (Images.TryGetValue(i.Data, out var cached)) return cached;
        BitmapSource? res = null;
        try
        {
            if (i.MediaType is "image/emf" or "image/wmf") res = MetafileImage.Load(i.Data);
            else
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(i.Data);
                bi.EndInit();
                bi.Freeze();
                res = bi;
            }
        }
        catch (Exception) { res = null; }
        if (res != null) Images.AddOrUpdate(i.Data, res);
        return res;
    }

    private static Color C(ArgbColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private static Brush? Brush(Paint paint)
    {
        Brush brush;
        switch (paint)
        {
            case SolidPaint s:
                brush = new SolidColorBrush(C(s.Color));
                break;
            case GradientPaint g:
            {
                var stops = new GradientStopCollection(g.Stops.Select(x => new System.Windows.Media.GradientStop(C(x.Color), x.Offset)));
                GradientBrush gb = g switch
                {
                    LinearGradientPaint l => new LinearGradientBrush(stops, new Point(l.X1, l.Y1), new Point(l.X2, l.Y2)),
                    RadialGradientPaint r => new RadialGradientBrush(stops)
                    {
                        Center = new Point(r.CenterX, r.CenterY), GradientOrigin = new Point(r.FocusX, r.FocusY), RadiusX = r.RadiusX, RadiusY = r.RadiusY,
                    },
                    _ => throw new NotSupportedException(),
                };
                gb.MappingMode = g.RelativeToBounds ? BrushMappingMode.RelativeToBoundingBox : BrushMappingMode.Absolute;
                gb.SpreadMethod = g.Spread switch { GradientSpread.Reflect => GradientSpreadMethod.Reflect, GradientSpread.Repeat => GradientSpreadMethod.Repeat, _ => GradientSpreadMethod.Pad };
                if (g.Transform is { } m)
                {
                    var t = new MatrixTransform(m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY);
                    if (g.RelativeToBounds) gb.RelativeTransform = t;
                    else gb.Transform = t;
                }
                brush = gb;
                break;
            }
            case TilePaint t:
            {
                if (Bitmap(t.Tile) is not { } bmp) return null;
                var ib = new ImageBrush(bmp)
                {
                    TileMode = TileMode.Tile, Viewport = new Rect(0, 0, t.Tile.Width, t.Tile.Height), ViewportUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                };
                RenderOptions.SetBitmapScalingMode(ib, BitmapScalingMode.NearestNeighbor);
                brush = ib;
                break;
            }
            default:
                return null;
        }
        brush.Opacity = Math.Clamp(paint.Opacity, 0, 1);
        brush.Freeze();
        return brush;
    }

    // ---------- PNG export and comparison ----------

    public static void SavePng(BitmapSource bmp, string file)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    /// <summary>Compares the viewer image with a reference (cropped at its top left corner to the viewer size).
    /// Writes <paramref name="outFile"/> as "reference | viewer | difference" (differing pixels red) and returns the
    /// share of pixels whose largest channel difference exceeds <paramref name="tolerance"/>.</summary>
    public static double Compare(BitmapSource viewer, string referenceFile, string outFile, int tolerance = 24)
    {
        var refImg = new FormatConvertedBitmap(new BitmapImage(new Uri(Path.GetFullPath(referenceFile))), PixelFormats.Bgra32, null, 0);
        var vImg = new FormatConvertedBitmap(viewer, PixelFormats.Bgra32, null, 0);
        int w = vImg.PixelWidth, h = vImg.PixelHeight;
        var a = Pixels(refImg, w, h);
        var b = Pixels(vImg, w, h);
        var d = new byte[w * h * 4];
        long diff = 0;
        for (var i = 0; i < w * h; i++)
        {
            var o = i * 4;
            var m = Math.Max(Math.Abs(a[o] - b[o]), Math.Max(Math.Abs(a[o + 1] - b[o + 1]), Math.Abs(a[o + 2] - b[o + 2])));
            var bad = m > tolerance;
            if (bad) diff++;
            // difference image: matching pixels as a faint grey copy, differing ones red
            var g = (byte)(200 + (a[o] + a[o + 1] + a[o + 2]) / 3 * 55 / 255);
            d[o] = bad ? (byte)0 : g;
            d[o + 1] = bad ? (byte)0 : g;
            d[o + 2] = bad ? (byte)255 : g;
            d[o + 3] = 255;
        }
        const int gap = 8;
        var all = new WriteableBitmap(w * 3 + gap * 2, h, 96, 96, PixelFormats.Bgra32, null);
        all.WritePixels(new Int32Rect(0, 0, w, h), a, w * 4, 0);
        all.WritePixels(new Int32Rect(w + gap, 0, w, h), b, w * 4, 0);
        all.WritePixels(new Int32Rect(2 * (w + gap), 0, w, h), d, w * 4, 0);
        SavePng(all, outFile);
        return (double)diff / (w * h);
    }

    /// <summary>BGRA pixels of the top left w×h area; outside the source (smaller reference) white.</summary>
    internal static byte[] Pixels(BitmapSource src, int w, int h)
    {
        var res = new byte[w * h * 4];
        Array.Fill(res, (byte)255);
        int cw = Math.Min(w, src.PixelWidth), ch = Math.Min(h, src.PixelHeight);
        var row = new byte[cw * 4];
        for (var y = 0; y < ch; y++)
        {
            src.CopyPixels(new Int32Rect(0, y, cw, 1), row, cw * 4, 0);
            Buffer.BlockCopy(row, 0, res, y * w * 4, cw * 4);
        }
        return res;
    }
}
