using System.Globalization;
using System.Text;

namespace OpenPEData.Rendering.Scene;

/// <summary>Writes a <see cref="SceneDrawing"/> as an SVG 1.1 document (gradients, clips and tile patterns in defs).</summary>
internal static class SvgWriter
{
    private sealed class State
    {
        public readonly StringBuilder Defs = new();
        public readonly Dictionary<string, string> Ids = new(StringComparer.Ordinal);
        public int Next;

        /// <summary>The id of a definition; equal definitions share one id.</summary>
        public string Id(string prefix, Func<string, string> definition)
        {
            var key = definition("?");
            if (Ids.TryGetValue(key, out var id)) return id;
            id = prefix + (++Next).ToString(CultureInfo.InvariantCulture);
            Ids[key] = id;
            Defs.Append(definition(id));
            return id;
        }
    }

    public static string Write(SceneDrawing drawing, double scale)
    {
        var st = new State();
        var body = new StringBuilder();
        foreach (var n in drawing.Root.Children) Node(n, body, st);
        var outer = new StringBuilder();
        outer.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"")
            .Append(N(Math.Ceiling(drawing.Width * scale))).Append("\" height=\"").Append(N(Math.Ceiling(drawing.Height * scale)))
            .Append("\" viewBox=\"0 0 ").Append(N(drawing.Width)).Append(' ').Append(N(drawing.Height)).Append("\">\n");
        var rootClip = st.Id("c", id => $"<clipPath id=\"{id}\"><path d=\"M0 0H{N(drawing.Width)}V{N(drawing.Height)}H0Z\"/></clipPath>\n");
        if (st.Defs.Length > 0) outer.Append("<defs>\n").Append(st.Defs).Append("</defs>\n");
        outer.Append("<g clip-path=\"url(#").Append(rootClip).Append(")\"").Append(GroupAttributes(drawing.Root, st)).Append(">\n")
            .Append(body).Append("</g>\n</svg>\n");
        return outer.ToString();
    }

    private static string GroupAttributes(SceneGroup g, State st)
    {
        var sb = new StringBuilder();
        if (g.Transform is { IsIdentity: false } m) sb.Append(" transform=\"").Append(Matrix(m)).Append('"');
        if (g.Opacity < 1) sb.Append(" opacity=\"").Append(N(Math.Max(0, g.Opacity))).Append('"');
        return sb.ToString();
    }

    private static void Node(SceneNode node, StringBuilder sb, State st)
    {
        switch (node)
        {
            case SceneGroup g:
                if (g.Children.Count == 0) return;
                sb.Append("<g");
                if (g.Name != null) sb.Append(" data-name=\"").Append(Esc(g.Name)).Append('"');
                sb.Append(GroupAttributes(g, st));
                if (g.Clip != null)
                {
                    var rule = g.ClipEvenOdd ? " clip-rule=\"evenodd\"" : "";
                    var data = g.Clip;
                    sb.Append(" clip-path=\"url(#").Append(st.Id("c", id => $"<clipPath id=\"{id}\"><path d=\"{data}\"{rule}/></clipPath>\n")).Append(")\"");
                }
                sb.Append(">\n");
                if (g.Title != null) sb.Append("<title>").Append(Esc(g.Title)).Append("</title>\n");
                foreach (var c in g.Children) Node(c, sb, st);
                sb.Append("</g>\n");
                break;
            case ScenePath p:
                if (p.Fill == null && p.Stroke == null) return;
                sb.Append("<path d=\"").Append(p.Data).Append('"');
                Fill(p.Fill, sb, st);
                if (p.EvenOdd && p.Fill != null) sb.Append(" fill-rule=\"evenodd\"");
                if (p.Stroke is { } s)
                {
                    PaintAttributes("stroke", s.Paint, sb, st);
                    sb.Append(" stroke-width=\"").Append(N(s.Width)).Append('"');
                    if (s.Cap != LineCap.Flat) sb.Append(" stroke-linecap=\"").Append(s.Cap == LineCap.Round ? "round" : "square").Append('"');
                    if (s.Join != LineJoin.Miter) sb.Append(" stroke-linejoin=\"").Append(s.Join == LineJoin.Round ? "round" : "bevel").Append('"');
                    else if (s.MiterLimit != 4) sb.Append(" stroke-miterlimit=\"").Append(N(s.MiterLimit)).Append('"');
                    if (s.Dashes is { Count: > 0 } d) sb.Append(" stroke-dasharray=\"").Append(string.Join(' ', d.Select(N))).Append('"');
                }
                if (!p.Antialias) sb.Append(" shape-rendering=\"crispEdges\"");
                sb.Append("/>\n");
                break;
            case SceneText t:
                if (t.Text.Length == 0) return;
                sb.Append("<text x=\"").Append(N(t.X)).Append("\" y=\"").Append(N(t.Y)).Append("\" font-family=\"").Append(Esc(Families(t.Font.Family)))
                    .Append("\" font-size=\"").Append(N(t.Font.Size)).Append('"');
                if (t.Font.Weight != 400) sb.Append(" font-weight=\"").Append(t.Font.Weight.ToString(CultureInfo.InvariantCulture)).Append('"');
                if (t.Font.Italic) sb.Append(" font-style=\"italic\"");
                if (t.Font.Underline || t.Font.Strikethrough)
                    sb.Append(" text-decoration=\"").Append(t.Font.Underline ? "underline" : "").Append(t.Font.Underline && t.Font.Strikethrough ? " " : "")
                        .Append(t.Font.Strikethrough ? "line-through" : "").Append('"');
                if (t.Anchor != TextAnchor.Start) sb.Append(" text-anchor=\"").Append(t.Anchor == TextAnchor.Middle ? "middle" : "end").Append('"');
                Fill(t.Fill, sb, st);
                sb.Append(" xml:space=\"preserve\">").Append(Esc(t.Text)).Append("</text>\n");
                break;
            case SceneImage i:
                Image(i, sb);
                break;
        }
    }

    private static void Image(SceneImage i, StringBuilder sb)
    {
        if (i.Width <= 0 || i.Height <= 0) return;
        if (i.MediaType is "image/emf" or "image/wmf")
        {
            // metafiles are no SVG image format: a frame in their place
            sb.Append("<path d=\"M").Append(N(i.X + 0.5)).Append(' ').Append(N(i.Y + 0.5)).Append('h').Append(N(Math.Max(0, i.Width - 1)))
                .Append('v').Append(N(Math.Max(0, i.Height - 1))).Append('h').Append(N(-Math.Max(0, i.Width - 1)))
                .Append("Z\" fill=\"none\" stroke=\"#808080\" stroke-width=\"1\" stroke-dasharray=\"3 2\"/>\n");
            return;
        }
        sb.Append("<image x=\"").Append(N(i.X)).Append("\" y=\"").Append(N(i.Y)).Append("\" width=\"").Append(N(i.Width))
            .Append("\" height=\"").Append(N(i.Height)).Append("\" preserveAspectRatio=\"none\"");
        if (!i.Smooth) sb.Append(" image-rendering=\"pixelated\"");
        sb.Append(" xlink:href=\"data:").Append(i.MediaType).Append(";base64,").Append(Convert.ToBase64String(i.Data)).Append("\"/>\n");
    }

    private static void Fill(Paint? paint, StringBuilder sb, State st)
    {
        if (paint == null) sb.Append(" fill=\"none\"");
        else PaintAttributes("fill", paint, sb, st);
    }

    private static void PaintAttributes(string attribute, Paint paint, StringBuilder sb, State st)
    {
        var opacity = Math.Clamp(paint.Opacity, 0, 1);
        switch (paint)
        {
            case SolidPaint s:
                sb.Append(' ').Append(attribute).Append("=\"").Append(s.Color.ToHex()).Append('"');
                opacity *= s.Color.A / 255.0;
                break;
            case GradientPaint g:
                sb.Append(' ').Append(attribute).Append("=\"url(#").Append(st.Id("g", id => Gradient(g, id))).Append(")\"");
                break;
            case TilePaint t:
                sb.Append(' ').Append(attribute).Append("=\"url(#").Append(st.Id("p", id =>
                {
                    var img = new StringBuilder();
                    Image(t.Tile with { X = 0, Y = 0 }, img);
                    return $"<pattern id=\"{id}\" patternUnits=\"userSpaceOnUse\" width=\"{N(t.Tile.Width)}\" height=\"{N(t.Tile.Height)}\">{img.ToString().TrimEnd()}</pattern>\n";
                })).Append(")\"");
                break;
        }
        if (opacity < 1) sb.Append(' ').Append(attribute).Append("-opacity=\"").Append(N(opacity)).Append('"');
    }

    private static string Gradient(GradientPaint g, string id)
    {
        var sb = new StringBuilder();
        var common = (g.RelativeToBounds ? "" : " gradientUnits=\"userSpaceOnUse\"")
            + (g.Spread == GradientSpread.Pad ? "" : $" spreadMethod=\"{(g.Spread == GradientSpread.Reflect ? "reflect" : "repeat")}\"")
            + (g.Transform is { IsIdentity: false } m ? $" gradientTransform=\"{Matrix(m)}\"" : "");
        string tag;
        if (g is LinearGradientPaint l)
        {
            tag = "linearGradient";
            sb.Append($"<linearGradient id=\"{id}\" x1=\"{N(l.X1)}\" y1=\"{N(l.Y1)}\" x2=\"{N(l.X2)}\" y2=\"{N(l.Y2)}\"{common}>");
        }
        else
        {
            var r = (RadialGradientPaint)g;
            tag = "radialGradient";
            // SVG knows one radius: an elliptical gradient scales the y axis around the center
            var t = common;
            var radius = r.RadiusX;
            if (r.RadiusX != r.RadiusY && r.RadiusX > 0)
            {
                var f = r.RadiusY / r.RadiusX;
                var squeeze = new Matrix2D(1, 0, 0, f, 0, r.CenterY - f * r.CenterY);
                var all = g.Transform is { } gm ? squeeze.Then(gm) : squeeze;
                t = (g.RelativeToBounds ? "" : " gradientUnits=\"userSpaceOnUse\"")
                    + (g.Spread == GradientSpread.Pad ? "" : $" spreadMethod=\"{(g.Spread == GradientSpread.Reflect ? "reflect" : "repeat")}\"")
                    + $" gradientTransform=\"{Matrix(all)}\"";
            }
            sb.Append($"<radialGradient id=\"{id}\" cx=\"{N(r.CenterX)}\" cy=\"{N(r.CenterY)}\" r=\"{N(radius)}\" fx=\"{N(r.FocusX)}\" fy=\"{N(r.FocusY)}\"{t}>");
        }
        foreach (var s in g.Stops)
        {
            sb.Append($"<stop offset=\"{N(s.Offset)}\" stop-color=\"{s.Color.ToHex()}\"");
            if (s.Color.A < 255) sb.Append($" stop-opacity=\"{N(s.Color.A / 255.0)}\"");
            sb.Append("/>");
        }
        sb.Append("</").Append(tag).Append(">\n");
        return sb.ToString();
    }

    /// <summary>Family names for the font-family attribute: names with blanks in quotes, a generic family last.</summary>
    private static string Families(string family)
    {
        var names = family.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.Trim('\'', '"')).Where(n => n.Length > 0).ToList();
        if (!names.Any(n => n is "sans-serif" or "serif" or "monospace")) names.Add("sans-serif");
        return string.Join(", ", names.Select(n => n.Contains(' ') ? "'" + n + "'" : n));
    }

    private static string Matrix(Matrix2D m) =>
        $"matrix({G(m.M11)} {G(m.M12)} {G(m.M21)} {G(m.M22)} {G(m.OffsetX)} {G(m.OffsetY)})";

    private static string N(double v) => (Math.Round(v, 3) + 0.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static string G(double v) => (Math.Round(v, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture);

    private static string Esc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            switch (ch)
            {
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '&': sb.Append("&amp;"); break;
                case '"': sb.Append("&quot;"); break;
                // other control characters are not allowed in XML 1.0
                case '\n': sb.Append("&#10;"); break;
                default: if (ch >= ' ' || ch == '\t') sb.Append(ch); break;
            }
        return sb.ToString();
    }
}
