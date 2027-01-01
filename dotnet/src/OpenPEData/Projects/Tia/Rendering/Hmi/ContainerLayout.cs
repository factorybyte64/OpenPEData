using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Tia.Rendering;

/// <summary>Place of an item on the screen in screen pixels; outside <see cref="Clip"/> it is not visible.</summary>
internal readonly record struct Placement(double Left, double Top, double Width, double Height, Area Clip);

/// <summary>A rectangle in screen pixels.</summary>
internal readonly record struct Area(double Left, double Top, double Right, double Bottom)
{
    public double Width => Math.Max(0, Right - Left);
    public double Height => Math.Max(0, Bottom - Top);

    public Area Intersect(Area o) =>
        new(Math.Max(Left, o.Left), Math.Max(Top, o.Top), Math.Min(Right, o.Right), Math.Min(Bottom, o.Bottom));
}

/// <summary>Arranges the objects of responsive containers (grid, stack and wrap container) like the screen editor of TIA
/// Portal V21.1 does with the viewport "Default": the stored position of an object in a container is not used.
/// Breakpoints of a grid and scrolling are not evaluated.</summary>
internal static class ContainerLayout
{
    /// <summary>Places of all items that are in a container; empty for a screen without containers.</summary>
    /// <param name="items">Items of the screen by name.</param>
    /// <param name="bounds">Stored left, top, width and height of an item.</param>
    public static Dictionary<string, Placement> Arrange(IReadOnlyDictionary<string, JsonNode> items, Func<JsonNode, (double Left, double Top, double Width, double Height)> bounds)
    {
        var placed = new Dictionary<string, Placement>();
        var everything = new Area(double.MinValue, double.MinValue, double.MaxValue, double.MaxValue);
        foreach (var (name, item) in items)
            if (item["container"] is JsonObject && !InContainer(item, items))
            {
                double left = 0, top = 0;
                var (_, _, w, h) = bounds(item);
                JsonNode? up = item;
                for (var depth = 0; up != null && depth < 16; depth++)
                {
                    var b = bounds(up);
                    (left, top) = (left + b.Left, top + b.Top);
                    up = JsonValues.Str(up["parent"]) is { } parent ? items.GetValueOrDefault(parent) : null;
                }
                Fill(name, new Placement(left, top, w, h, everything), 0);
            }
        return placed;

        void Fill(string name, Placement place, int depth)
        {
            if (depth > 16 || items[name]["container"] is not JsonObject c) return;
            var spacing = c["spacing"];
            var inner = new Area(place.Left + Num(spacing, "left"), place.Top + Num(spacing, "top"),
                place.Left + place.Width - Num(spacing, "right"), place.Top + place.Height - Num(spacing, "bottom"));
            var clip = place.Clip.Intersect(inner);
            var objects = JsonValues.Arr(c["objects"]).Where(o => JsonValues.Str(o["name"]) is { } n && items.ContainsKey(n)).ToList();
            if (c["columns"] != null) Grid(c, objects, inner, clip, depth);
            else Row(c, objects, inner, clip, depth, JsonValues.Str(items[name]["type"]) == "HmiWrapContainer");
        }

        void Grid(JsonObject c, List<JsonNode> objects, Area inner, Area clip, int depth)
        {
            var columns = Tracks(JsonValues.Str(c["columns"]), inner.Left, inner.Width);
            var rows = Tracks(JsonValues.Str(c["rows"]), inner.Top, inner.Height);
            var cells = (JsonValues.Str(c["areas"]) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .SelectMany((r, y) => r.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((n, x) => (Name: n, X: x, Y: y)))
                .Where(t => t.X < columns.Count - 1 && t.Y < rows.Count - 1).ToLookup(t => t.Name);
            foreach (var o in objects)
            {
                var own = cells[JsonValues.Str(o["area"]) ?? ""].ToList();
                if (own.Count == 0) continue; // the area does not exist
                var cell = new Area(columns[own.Min(t => t.X)], rows[own.Min(t => t.Y)], columns[own.Max(t => t.X) + 1], rows[own.Max(t => t.Y) + 1]);
                Put(JsonValues.Str(o["name"])!, cell, true, true, clip.Intersect(cell), depth);
            }
        }

        // stack: one line over the whole height or width; wrap: a new line when the next object does not fit, each as
        // high or wide as its largest object. An object is aligned only across the line
        void Row(JsonObject c, List<JsonNode> objects, Area inner, Area clip, int depth, bool wrap)
        {
            var horizontal = JsonValues.Str(c["orientation"]) == "Horizontal";
            var (start, end) = horizontal ? (inner.Left, inner.Right) : (inner.Top, inner.Bottom);
            var lines = new List<List<(string Name, double From, double To, double Across)>> { new() };
            var at = start;
            foreach (var o in objects)
            {
                var name = JsonValues.Str(o["name"])!;
                var (w, h) = Outer(items[name]);
                var (along, across) = horizontal ? (w, h) : (h, w);
                if (wrap && lines[^1].Count > 0 && at + along > end)
                {
                    lines.Add([]);
                    at = start;
                }
                lines[^1].Add((name, at, at + along, across));
                at += along;
            }
            var edge = horizontal ? inner.Top : inner.Left;
            foreach (var line in lines.Where(l => l.Count > 0))
            {
                var far = wrap ? edge + line.Max(o => o.Across) : horizontal ? inner.Bottom : inner.Right;
                foreach (var o in line)
                    Put(o.Name, horizontal ? new Area(o.From, edge, o.To, far) : new Area(edge, o.From, far, o.To), !horizontal, horizontal, clip, depth);
                edge = far;
            }
        }

        // size of an object with its margin
        (double, double) Outer(JsonNode item)
        {
            var (_, _, w, h) = bounds(item);
            var l = item["layout"];
            var m = l?["margin"];
            return (Limit(w, l, "minWidth", "maxWidth") + Num(m, "left") + Num(m, "right"),
                Limit(h, l, "minHeight", "maxHeight") + Num(m, "top") + Num(m, "bottom"));
        }

        void Put(string name, Area slot, bool alignX, bool alignY, Area clip, int depth)
        {
            var item = items[name];
            var (_, _, w, h) = bounds(item);
            var l = item["layout"];
            var m = l?["margin"];
            var free = new Area(slot.Left + Num(m, "left"), slot.Top + Num(m, "top"), slot.Right - Num(m, "right"), slot.Bottom - Num(m, "bottom"));
            var horizontal = alignX ? JsonValues.Str(l?["horizontalAlignment"]) : null;
            var vertical = alignY ? JsonValues.Str(l?["verticalAlignment"]) : null;
            w = Limit(horizontal == "Stretch" ? free.Width : w, l, "minWidth", "maxWidth");
            h = Limit(vertical == "Stretch" ? free.Height : h, l, "minHeight", "maxHeight");
            var left = horizontal switch
            {
                "Center" => free.Left + (free.Width - w) / 2,
                "Right" => free.Right - w,
                _ => free.Left,
            };
            var top = vertical switch
            {
                "Center" => free.Top + (free.Height - h) / 2,
                "Bottom" => free.Bottom - h,
                _ => free.Top,
            };
            var place = new Placement(left, top, w, h, clip);
            if (placed.TryAdd(name, place)) Fill(name, place, depth + 1);
        }
    }

    private static bool InContainer(JsonNode item, IReadOnlyDictionary<string, JsonNode> items)
    {
        for (var depth = 0; depth < 16 && JsonValues.Str(item["parent"]) is { } p && items.TryGetValue(p, out var up); depth++, item = up)
            if (up["container"] is JsonObject) return true;
        return false;
    }

    /// <summary>Edges of the columns or rows of a definition such as "150 2* *": pixels, or shares of the rest.</summary>
    private static List<double> Tracks(string? definition, double start, double size)
    {
        var tracks = (definition ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t =>
        {
            var share = t.EndsWith('*');
            var number = share ? t[..^1] : t;
            var known = double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var v);
            return (Share: share || !known, Value: known ? v : 1);
        }).ToList();
        var shares = tracks.Where(t => t.Share).Sum(t => t.Value);
        var rest = Math.Max(0, size - tracks.Where(t => !t.Share).Sum(t => t.Value));
        var edges = new List<double> { start };
        foreach (var t in tracks)
            edges.Add(edges[^1] + (t.Share ? shares > 0 ? rest * t.Value / shares : 0 : t.Value));
        return edges;
    }

    private static double Limit(double value, JsonNode? layout, string min, string max)
    {
        if (Num(layout, max) is > 0 and var upper) value = Math.Min(value, upper);
        return Math.Max(value, Num(layout, min));
    }

    private static double Num(JsonNode? o, string name) => o?[name] is JsonValue v && v.TryGetValue<double>(out var d) ? d
        : o?[name] is JsonValue i && i.TryGetValue<long>(out var l) ? l : 0;
}
