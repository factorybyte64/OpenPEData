using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenPEData.Graphics;
using OpenPEData.Projects.Tia.Rendering.Text;

using OpenPEData.Projects.Tia.Rendering.Layout;

namespace OpenPEData.Projects.Tia.Rendering;

/// <summary>Minimal SVG reader for the project graphics of WinCC Unified (Z1.5 R3), without external libraries: svg
/// (viewBox), g, path, rect, circle, ellipse, line, polyline, polygon; fill, stroke, stroke-width, stroke-linecap/-join,
/// fill-rule, opacity, fill-/stroke-opacity, style attribute, transform (matrix, translate, scale, rotate, skewX/Y).
/// Linear and radial gradients (stops, units, gradientTransform, href), clip-path, use (also of a symbol), embedded
/// images (data URI), single-line text, nested svg viewports (x/y/width/height). The result is a
/// vector image whose natural size is the viewBox.</summary>
internal static class SvgRenderer
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    public static DrawingImage? Load(string svgText)
    {
        var doc = XDocument.Parse(svgText);
        var root = doc.Root;
        if (root == null || root.Name.LocalName != "svg") return null;
        var ids = root.Descendants().Where(e => e.Attribute("id") != null)
            .GroupBy(e => e.Attribute("id")!.Value).ToDictionary(g => g.Key, g => g.First());
        var gradients = ids.Where(kv => kv.Value.Name.LocalName is "linearGradient" or "radialGradient")
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var vb = Numbers(root.Attribute("viewBox")?.Value);
        Rect box = vb.Count == 4 ? new Rect(vb[0], vb[1], vb[2], vb[3])
            : new Rect(0, 0, Length(root.Attribute("width")?.Value) ?? 100, Length(root.Attribute("height")?.Value) ?? 100);
        var nodes = new List<SceneNode>();
        var style = new Style(gradients, ids).With(root);  // presentation attributes of the svg element itself (fill="none")
        foreach (var e in root.Elements()) Element(e, nodes, style);
        // the image keeps the viewBox as its size (Stretch then scales like the runtime), drawn parts outside are cut off
        return new DrawingImage(nodes, box);
    }

    /// <summary>Inherited presentation attributes.</summary>
    private sealed record Style(Dictionary<string, XElement> Gradients, Dictionary<string, XElement> Ids)
    {
        public string Fill = "black", Stroke = "none", FillRule = "nonzero", LineCap = "butt", LineJoin = "miter";
        public string? ClipPath;  // not inherited: set per element
        public double StrokeWidth = 1, Opacity = 1, FillOpacity = 1, StrokeOpacity = 1;

        public Style With(XElement e)
        {
            var s = this with { ClipPath = null };
            var attrs = e.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value);
            if (attrs.TryGetValue("style", out var css))
                foreach (var decl in css.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = decl.Split(':', 2);
                    if (kv.Length == 2) attrs[kv[0].Trim()] = kv[1].Trim();
                }
            if (attrs.TryGetValue("fill", out var v)) s.Fill = v;
            if (attrs.TryGetValue("stroke", out v)) s.Stroke = v;
            if (attrs.TryGetValue("fill-rule", out v)) s.FillRule = v;
            if (attrs.TryGetValue("stroke-linecap", out v)) s.LineCap = v;
            if (attrs.TryGetValue("stroke-linejoin", out v)) s.LineJoin = v;
            if (attrs.TryGetValue("stroke-width", out v) && Length(v) is { } sw) s.StrokeWidth = sw;
            if (attrs.TryGetValue("fill-opacity", out v) && Number(v) is { } fo) s.FillOpacity = fo;
            if (attrs.TryGetValue("stroke-opacity", out v) && Number(v) is { } so) s.StrokeOpacity = so;
            if (attrs.TryGetValue("clip-path", out v)) s.ClipPath = v;
            return s;
        }
    }

    private static void Element(XElement e, List<SceneNode> parent, Style inherited, int depth = 0)
    {
        var name = e.Name.LocalName;
        if (name is "defs" or "title" or "desc" or "metadata" or "clipPath" or "linearGradient" or "radialGradient"
            or "style" or "namedview" or "symbol" || depth > 16) return;
        if (e.Attribute("display")?.Value == "none" || e.Attribute("visibility")?.Value is "hidden" or "collapse") return;
        var st = inherited.With(e);
        var children = new List<SceneNode>();
        var opacity = Number(e.Attribute("opacity")?.Value) ?? 1;
        Matrix2D? transform = e.Attribute("transform")?.Value is { } tr ? Transform(tr) : null;
        string? clip = null;
        if (st.ClipPath != null && Regex.Match(st.ClipPath, @"url\(#([^)]+)\)") is { Success: true } cm
            && st.Ids.TryGetValue(cm.Groups[1].Value, out var clipElement) && Clip(clipElement, st.Ids) is { } cg)
            clip = cg;
        if (name == "svg" && depth > 0)
        {
            // nested svg (rendering templates): a viewport at x/y, clipped to width/height
            double sx = Length(e.Attribute("x")?.Value) ?? 0, sy = Length(e.Attribute("y")?.Value) ?? 0;
            transform = Matrix2D.Translate(sx, sy).Then(transform ?? Matrix2D.Identity);
            if (e.Attribute("overflow")?.Value != "visible"
                && Length(e.Attribute("width")?.Value) is { } sw && Length(e.Attribute("height")?.Value) is { } sh)
                clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, sw), Math.Max(0, sh))).Data();
        }
        if (name == "text")
        {
            if (TextNode(e, st) is { } text) children.Add(text);
        }
        else if (name is "g" or "svg" or "a" or "switch")
        {
            foreach (var c in e.Elements()) Element(c, children, st, depth + 1);
        }
        else if (name == "use")
        {
            // the referenced element (a symbol like a group) at x/y, styled by the use element
            if (Href(e) is { } id && st.Ids.TryGetValue(id, out var target))
            {
                var inner = new List<SceneNode>();
                double ux = Length(e.Attribute("x")?.Value) ?? 0, uy = Length(e.Attribute("y")?.Value) ?? 0;
                if (target.Name.LocalName == "symbol")
                    foreach (var c in target.Elements()) Element(c, inner, st, depth + 1);
                else
                    Element(target, inner, st, depth + 1);
                if (inner.Count > 0 && (ux != 0 || uy != 0)) children.Add(new SceneGroup { Children = inner, Transform = Matrix2D.Translate(ux, uy) });
                else children.AddRange(inner);
            }
        }
        else if (name == "image")
        {
            // embedded raster images only (data URI); external files are not part of the graphic
            var href = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
            var m = href == null ? null : Regex.Match(href, @"^data:image/[\w+.-]+;base64,(.*)$", RegexOptions.Singleline);
            if (m is { Success: true })
                try
                {
                    if (BitmapSource.Load(Convert.FromBase64String(Regex.Replace(m.Groups[1].Value, @"\s", ""))) is { } bi)
                        children.Add(new SceneImage(bi.Encoded(), bi.MediaType, Length(e.Attribute("x")?.Value) ?? 0, Length(e.Attribute("y")?.Value) ?? 0,
                            Length(e.Attribute("width")?.Value) ?? bi.Width, Length(e.Attribute("height")?.Value) ?? bi.Height)
                            { PixelWidth = bi.PixelWidth, PixelHeight = bi.PixelHeight });
                }
                catch (Exception) { /* unreadable image data: left out */ }
        }
        else if (Shape(e, name) is { } geo)
        {
            var fill = name is "line" or "polyline" && st.Fill == "black" && e.Attribute("fill") == null ? null : Paint(st.Fill, st.FillOpacity, st);
            Stroke? pen = null;
            if (Paint(st.Stroke, st.StrokeOpacity, st) is { } sb && st.StrokeWidth > 0)
                pen = new Stroke(sb, st.StrokeWidth)
                {
                    Cap = st.LineCap switch { "round" => LineCap.Round, "square" => LineCap.Square, _ => LineCap.Flat },
                    Join = st.LineJoin switch { "round" => LineJoin.Round, "bevel" => LineJoin.Bevel, _ => LineJoin.Miter },
                };
            if (fill != null || pen != null)
                children.Add(new ScenePath(geo.Data()) { Fill = fill, Stroke = pen, EvenOdd = st.FillRule == "evenodd" });
        }
        if (children.Count == 0) return;
        if (opacity >= 1 && transform == null && clip == null) parent.AddRange(children);
        else parent.Add(new SceneGroup { Children = children, Opacity = Math.Clamp(opacity, 0, 1), Transform = transform, Clip = clip });
    }

    /// <summary>clipPath (clipPathUnits userSpaceOnUse): union of its shapes, each with its own transform, as path data.</summary>
    private static string? Clip(XElement clip, Dictionary<string, XElement> ids)
    {
        var gg = new GeometryGroup { FillRule = FillRule.Nonzero };
        void Add(XElement x, Matrix2D outer, int depth)
        {
            if (depth > 8) return;
            var m = x.Attribute("transform")?.Value is { } tr ? Transform(tr).Then(outer) : outer;
            var name = x.Name.LocalName;
            if (name == "g")
            {
                foreach (var c in x.Elements()) Add(c, m, depth + 1);
                return;
            }
            if (name == "use" && Href(x) is { } id && ids.TryGetValue(id, out var target))
            {
                Add(target, m, depth + 1);
                return;
            }
            if (Shape(x, name) is not { } geo) return;
            geo.Transform = new MatrixTransform(m);
            gg.Children.Add(geo);
        }
        foreach (var c in clip.Elements()) Add(c, clip.Attribute("transform")?.Value is { } ct ? Transform(ct) : Matrix2D.Identity, 0);
        return gg.Children.Count > 0 ? gg.Data() : null;
    }

    private static Geometry? Shape(XElement e, string name)
    {
        double A(string a) => Length(e.Attribute(a)?.Value) ?? 0;
        try
        {
            switch (name)
            {
                case "path":
                    return e.Attribute("d")?.Value is { } d ? Geometry.Parse(d) : null;
                case "rect":
                    var rx = Length(e.Attribute("rx")?.Value) ?? Length(e.Attribute("ry")?.Value) ?? 0;
                    var ry = Length(e.Attribute("ry")?.Value) ?? rx;
                    return new RectangleGeometry(new Rect(A("x"), A("y"), A("width"), A("height")), rx, ry);
                case "circle":
                    return new EllipseGeometry(new Point(A("cx"), A("cy")), A("r"), A("r"));
                case "ellipse":
                    return new EllipseGeometry(new Point(A("cx"), A("cy")), A("rx"), A("ry"));
                case "line":
                    return new LineGeometry(new Point(A("x1"), A("y1")), new Point(A("x2"), A("y2")));
                case "polyline":
                case "polygon":
                    var n = Numbers(e.Attribute("points")?.Value);
                    if (n.Count < 4) return null;
                    var fig = new PathFigure { StartPoint = new Point(n[0], n[1]), IsClosed = name == "polygon" };
                    for (var i = 2; i + 1 < n.Count; i += 2) fig.Segments.Add(new LineSegment(new Point(n[i], n[i + 1]), true));
                    return new PathGeometry([fig]);
            }
        }
        catch (Exception) { /* unsupported path syntax: leave the element out */ }
        return null;
    }

    private static Paint? Paint(string v, double opacity, Style st)
    {
        v = v.Trim();
        if (v is "none" or "transparent" or "") return null;
        var m = Regex.Match(v, @"^url\(#([^)]+)\)");
        if (m.Success)
            return st.Gradients.TryGetValue(m.Groups[1].Value, out var grad) ? Gradient(grad, opacity, st.Gradients) : null;
        var c = ParseColor(v);
        if (c == null) return null;
        return new SolidPaint(c.Value.ToScene()) { Opacity = opacity };
    }

    /// <summary>linearGradient (x1, y1, x2, y2) and radialGradient (cx, cy, r, fx, fy) with stops (offset, stop-color,
    /// stop-opacity), gradientUnits (objectBoundingBox = relative, userSpaceOnUse = absolute), gradientTransform,
    /// spreadMethod; stops and attributes missing on the element come from the gradient named in xlink:href.</summary>
    private static Paint? Gradient(XElement g, double opacity, Dictionary<string, XElement> all)
    {
        var chain = new List<XElement> { g };
        for (var x = g; chain.Count < 8 && Href(x) is { } id && all.TryGetValue(id, out var next) && !chain.Contains(next); x = next)
            chain.Add(next);
        string? Attr(string n) => chain.Select(x => x.Attribute(n)?.Value).FirstOrDefault(a => a != null);
        var stopsOf = chain.FirstOrDefault(x => x.Elements().Any(s => s.Name.LocalName == "stop"));
        var stops = new List<Graphics.GradientStop>();
        foreach (var s in stopsOf?.Elements().Where(s => s.Name.LocalName == "stop") ?? [])
        {
            var sc = s.Attribute("stop-color")?.Value ?? StyleValue(s.Attribute("style")?.Value, "stop-color") ?? "black";
            var so = Number(s.Attribute("stop-opacity")?.Value ?? StyleValue(s.Attribute("style")?.Value, "stop-opacity")) ?? 1;
            var off = s.Attribute("offset")?.Value?.Trim() ?? "0";
            var o = (Number(off) ?? 0) / (off.EndsWith('%') ? 100 : 1);
            if (ParseColor(sc) is not { } col) continue;
            col.A = (byte)Math.Round(col.A * Math.Clamp(so, 0, 1));
            // offsets never fall: a stop takes at least the offset of the stop before it
            stops.Add(new Graphics.GradientStop(Math.Max(Math.Clamp(o, 0, 1), stops.Count > 0 ? stops[^1].Offset : 0), col.ToScene()));
        }
        if (stops.Count == 0) return null;
        var user = Attr("gradientUnits") == "userSpaceOnUse";
        double P(string n, double def)
        {
            var a = Attr(n);
            if (a == null || Number(a) is not { } num) return def;
            return a.Trim().EndsWith('%') ? num / 100 : num;
        }
        GradientPaint brush;
        if (g.Name.LocalName == "radialGradient")
        {
            double cx = P("cx", 0.5), cy = P("cy", 0.5), r = P("r", 0.5);
            brush = new RadialGradientPaint(cx, cy, r, r, P("fx", cx), P("fy", cy));
        }
        else
            brush = new LinearGradientPaint(P("x1", 0), P("y1", 0), P("x2", 1), P("y2", 0));
        return brush with
        {
            Stops = stops, RelativeToBounds = !user, Opacity = opacity,
            Spread = Attr("spreadMethod") switch { "reflect" => GradientSpread.Reflect, "repeat" => GradientSpread.Repeat, _ => GradientSpread.Pad },
            Transform = Attr("gradientTransform") is { } gt ? Transform(gt) : null,
        };
    }

    private static string? Href(XElement e)
    {
        var h = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
        return h != null && h.StartsWith('#') ? h[1..] : null;
    }

    private static string? StyleValue(string? css, string key) =>
        css?.Split(';').Select(x => x.Split(':', 2)).FirstOrDefault(kv => kv.Length == 2 && kv[0].Trim() == key)?[1].Trim();

    private static Color? ParseColor(string v)
    {
        var ma = Regex.Match(v, @"^rgba\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*([\d.]+)\s*\)$");
        if (ma.Success)
            return Color.FromArgb((byte)Math.Round(255 * Math.Clamp(double.Parse(ma.Groups[4].Value, CultureInfo.InvariantCulture), 0, 1)),
                byte.Parse(ma.Groups[1].Value), byte.Parse(ma.Groups[2].Value), byte.Parse(ma.Groups[3].Value));
        var m = Regex.Match(v, @"^rgb\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)$");
        if (m.Success)
            return Color.FromRgb(byte.Parse(m.Groups[1].Value), byte.Parse(m.Groups[2].Value), byte.Parse(m.Groups[3].Value));
        if (Regex.IsMatch(v, "^#[0-9a-fA-F]{3}$")) v = "#" + string.Concat(v.Skip(1).Select(ch => $"{ch}{ch}"));
        return Colors.Parse(v);
    }

    private static Matrix2D Transform(string t)
    {
        var res = Matrix2D.Identity;
        foreach (Match m in Regex.Matches(t, @"(\w+)\s*\(([^)]*)\)"))
        {
            var n = Numbers(m.Groups[2].Value);
            Matrix2D? x = m.Groups[1].Value switch
            {
                "matrix" when n.Count == 6 => new Matrix2D(n[0], n[1], n[2], n[3], n[4], n[5]),
                "translate" when n.Count >= 1 => Matrix2D.Translate(n[0], n.Count > 1 ? n[1] : 0),
                "scale" when n.Count >= 1 => Matrix2D.Scale(n[0], n.Count > 1 ? n[1] : n[0]),
                "rotate" when n.Count >= 1 => Matrix2D.Rotate(n[0], n.Count > 2 ? n[1] : 0, n.Count > 2 ? n[2] : 0),
                "skewX" when n.Count == 1 => new SkewTransform(n[0], 0).Value,
                "skewY" when n.Count == 1 => new SkewTransform(0, n[0]).Value,
                _ => null,
            };
            // SVG applies the list from right to left: the last transform acts first on the element
            if (x != null) res = x.Value.Then(res);
        }
        return res;
    }

    /// <summary>text (single line): x/y = start of the baseline, text-anchor start/middle/end, font-family, font-size,
    /// font-weight (number or name), font-style, text-decoration.</summary>
    private static SceneText? TextNode(XElement e, Style st)
    {
        var text = string.Concat(e.DescendantNodes().OfType<XText>().Select(t => t.Value)).Trim();
        if (text.Length == 0 || Paint(st.Fill, st.FillOpacity, st) is not { } fill) return null;
        string? A(string n) => e.Attribute(n)?.Value;
        var size = Length(A("font-size")) ?? 14;
        var weight = A("font-weight") is { } w ? (FontWeights.Parse(w) ?? FontWeights.Normal).Value : 400;
        var italic = A("font-style") is "italic" or "Italic";
        var family = TemplateExpr.FontFamilyOf(A("font-family") ?? "SiemensSans").Source;
        var deco = A("text-decoration");
        return new SceneText(text, Length(A("x")) ?? 0, Length(A("y")) ?? 0,
            new SceneFont(family, size) { Weight = weight, Italic = italic, Underline = deco == "underline", Strikethrough = deco == "line-through" })
        {
            Fill = fill,
            Anchor = A("text-anchor") switch { "middle" => TextAnchor.Middle, "end" => TextAnchor.End, _ => TextAnchor.Start },
            Width = FontCatalog.Resolve(family, weight, italic).Width(text, size),
        };
    }

    private static List<double> Numbers(string? s) =>
        s == null ? [] : Regex.Matches(s, @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")
            .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();

    private static double? Number(string? s) => Numbers(s) is { Count: > 0 } n ? n[0] : null;

    /// <summary>Length with unit; px/pt/mm only scale relative to each other, the viewBox decides the drawing.</summary>
    private static double? Length(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var n = Number(s);
        if (n == null) return null;
        return s.Trim().EndsWith('%') ? null : n;
    }
}
