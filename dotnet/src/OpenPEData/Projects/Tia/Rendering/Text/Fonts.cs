using System.Buffers.Binary;
using System.Text;

namespace OpenPEData.Projects.Tia.Rendering.Text;

/// <summary>Metrics of one font face (advance widths, ascent, line spacing) in units of the font size. Read from a
/// TrueType / OpenType file of the system, or estimated when the system has no font file.</summary>
internal sealed class FontFace
{
    public string Family { get; private init; } = "";
    public int Weight { get; private init; } = 400;
    public bool Italic { get; private init; }
    /// <summary>Distance from the top of a line to the baseline.</summary>
    public double Ascent { get; private set; } = 0.905;
    public double Descent { get; private set; } = 0.212;
    /// <summary>Height of a line.</summary>
    public double LineSpacing { get; private set; } = 1.15;

    private readonly string? _file;
    private readonly int _offset;
    private Dictionary<int, ushort>? _glyphs;
    private ushort[] _advances = [];
    private int _unitsPerEm = 1000;
    private bool _loaded;

    private FontFace(string? file, int offset) => (_file, _offset) = (file, offset);

    /// <summary>The face used when no font file is found: widths estimated per character class.</summary>
    public static FontFace Estimated { get; } = new(null, 0) { Family = "sans-serif", _loaded = true };

    /// <summary>Advance width of a character.</summary>
    public double Advance(int codePoint)
    {
        Load();
        if (_glyphs == null) return EstimatedAdvance(codePoint);
        // a character the font lacks is drawn from another font: estimated
        if (!_glyphs.TryGetValue(codePoint, out var glyph)) return EstimatedAdvance(codePoint);
        if (_advances.Length == 0) return EstimatedAdvance(codePoint);
        return (double)_advances[Math.Min(glyph, _advances.Length - 1)] / _unitsPerEm;
    }

    /// <summary>Width of a text in one line.</summary>
    public double Width(ReadOnlySpan<char> text, double size)
    {
        double w = 0;
        for (var i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = char.ConvertToUtf32(text[i], text[++i]);
            if (cp is '\r' or '\n') continue;
            w += Advance(cp);
        }
        return w * size;
    }

    private static double EstimatedAdvance(int cp) => cp switch
    {
        ' ' or ' ' => 0.28,
        'i' or 'j' or 'l' or 'I' or '.' or ',' or ':' or ';' or '!' or '\'' or '|' => 0.26,
        'f' or 't' or 'r' or '(' or ')' or '[' or ']' or '-' or '/' or '\\' or '"' => 0.34,
        'm' or 'w' or 'M' or 'W' or '%' or '@' => 0.86,
        >= '0' and <= '9' => 0.55,
        >= 'A' and <= 'Z' => 0.66,
        >= 0x2E80 => 1.0,
        _ => 0.54,
    };

    // ---------- reading font files ----------

    private static ushort U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b[o..]);
    private static short S16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadInt16BigEndian(b[o..]);
    private static uint U32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt32BigEndian(b[o..]);

    private static Dictionary<string, (int Offset, int Length)> Tables(ReadOnlySpan<byte> file, int offset)
    {
        var res = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        if (offset + 12 > file.Length) return res;
        int n = U16(file, offset + 4);
        for (var i = 0; i < n; i++)
        {
            var e = offset + 12 + i * 16;
            if (e + 16 > file.Length) break;
            var tag = Encoding.ASCII.GetString(file.Slice(e, 4));
            long o = U32(file, e + 8), l = U32(file, e + 12);
            if (o + l <= file.Length) res[tag] = ((int)o, (int)l);
        }
        return res;
    }

    /// <summary>The faces of a font file (one, or the faces of a collection) with family, weight and style.</summary>
    public static IEnumerable<FontFace> ReadFile(string path)
    {
        byte[] data;
        try
        {
            if (new FileInfo(path).Length > 64 * 1024 * 1024) yield break;
            data = File.ReadAllBytes(path);
        }
        catch (Exception) { yield break; }
        var offsets = new List<int>();
        if (data.Length >= 12 && Encoding.ASCII.GetString(data, 0, 4) == "ttcf")
        {
            var n = (int)Math.Min(U32(data, 8), 64);
            for (var i = 0; i < n && 12 + i * 4 + 4 <= data.Length; i++) offsets.Add((int)U32(data, 12 + i * 4));
        }
        else offsets.Add(0);
        foreach (var off in offsets)
        {
            FontFace? face = null;
            try { face = Describe(data, path, off); }
            catch (Exception) { /* a damaged font file: left out */ }
            if (face != null) yield return face;
        }
    }

    private static FontFace? Describe(byte[] data, string path, int offset)
    {
        var tables = Tables(data, offset);
        if (!tables.TryGetValue("name", out var name) || !tables.ContainsKey("hmtx") || !tables.ContainsKey("cmap")) return null;
        string? family = null, typographic = null;
        var nb = data.AsSpan(name.Offset, name.Length);
        int count = U16(nb, 2), strings = U16(nb, 4);
        for (var i = 0; i < count; i++)
        {
            var r = 6 + i * 12;
            if (r + 12 > nb.Length) break;
            int platform = U16(nb, r), id = U16(nb, r + 6), len = U16(nb, r + 8), so = U16(nb, r + 10);
            if (id is not (1 or 16) || strings + so + len > nb.Length) continue;
            var raw = nb.Slice(strings + so, len);
            var text = platform is 0 or 3 ? Encoding.BigEndianUnicode.GetString(raw) : platform == 1 ? Encoding.Latin1.GetString(raw) : null;
            if (string.IsNullOrWhiteSpace(text)) continue;
            // the Windows English name wins over other languages
            var english = platform == 3 && U16(nb, r + 4) == 0x409;
            if (id == 1 && (family == null || english)) family = text;
            if (id == 16 && (typographic == null || english)) typographic = text;
        }
        if (family == null && typographic == null) return null;
        int weight = 400;
        var italic = false;
        if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64)
        {
            weight = U16(data, os2.Offset + 4);
            italic = (U16(data, os2.Offset + 62) & 1) != 0;
        }
        return new FontFace(path, offset) { Family = typographic ?? family!, LegacyFamily = family ?? typographic!, Weight = weight is >= 1 and <= 1000 ? weight : 400, Italic = italic };
    }

    /// <summary>Family name of the name table entry 1 (the typographic family carries weights like Light as faces).</summary>
    public string LegacyFamily { get; private init; } = "";

    private void Load()
    {
        if (_loaded) return;
        lock (this)
        {
            if (_loaded) return;
            try
            {
                var data = File.ReadAllBytes(_file!);
                var t = Tables(data, _offset);
                var head = t["head"];
                var hhea = t["hhea"];
                var hmtx = t["hmtx"];
                _unitsPerEm = Math.Max(1, (int)U16(data, head.Offset + 18));
                double asc = S16(data, hhea.Offset + 4), desc = -S16(data, hhea.Offset + 6), gap = S16(data, hhea.Offset + 8);
                if (t.TryGetValue("OS/2", out var os2) && os2.Length >= 78)
                {
                    // fonts that ask for it (fsSelection bit 7) use the typographic metrics, fonts without hhea values the Windows ones
                    if ((U16(data, os2.Offset + 62) & 0x80) != 0)
                        (asc, desc, gap) = (S16(data, os2.Offset + 68), -S16(data, os2.Offset + 70), S16(data, os2.Offset + 72));
                    else if (asc + desc == 0)
                        (asc, desc, gap) = (U16(data, os2.Offset + 74), U16(data, os2.Offset + 76), 0);
                }
                if (asc + desc > 0)
                {
                    Ascent = asc / _unitsPerEm;
                    Descent = desc / _unitsPerEm;
                    LineSpacing = (asc + desc + Math.Max(0, gap)) / _unitsPerEm;
                }
                int metrics = U16(data, hhea.Offset + 34);
                var adv = new ushort[Math.Min(metrics, hmtx.Length / 4)];
                for (var i = 0; i < adv.Length; i++) adv[i] = U16(data, hmtx.Offset + i * 4);
                var glyphs = Cmap(data.AsSpan(t["cmap"].Offset, t["cmap"].Length));
                (_advances, _glyphs) = (adv, glyphs.Count > 0 ? glyphs : null);
            }
            catch (Exception)
            {
                _glyphs = null;  // unreadable: estimated widths
            }
            _loaded = true;
        }
    }

    private static Dictionary<int, ushort> Cmap(ReadOnlySpan<byte> cmap)
    {
        var res = new Dictionary<int, ushort>();
        int n = U16(cmap, 2);
        int best = -1, bestRank = -1;
        for (var i = 0; i < n; i++)
        {
            int platform = U16(cmap, 4 + i * 8), encoding = U16(cmap, 6 + i * 8);
            var off = (int)U32(cmap, 8 + i * 8);
            if (off + 4 > cmap.Length) continue;
            int format = U16(cmap, off);
            var rank = (platform, encoding, format) switch
            {
                (3, 10, 12) => 5, (0, _, 12) => 4, (3, 1, 4) => 3, (0, _, 4) => 2, (3, 0, 4) => 1, _ => -1,
            };
            if (rank > bestRank) (best, bestRank) = (off, rank);
        }
        if (best < 0) return res;
        var t = cmap[best..];
        if (U16(t, 0) == 12)
        {
            var groups = (int)Math.Min(U32(t, 12), (uint)((t.Length - 16) / 12));
            for (var g = 0; g < groups; g++)
            {
                uint start = U32(t, 16 + g * 12), end = U32(t, 20 + g * 12), glyph = U32(t, 24 + g * 12);
                if (end < start || end - start > 0x20000) continue;
                for (var c = start; c <= end; c++) res[(int)c] = (ushort)Math.Min(glyph + (c - start), ushort.MaxValue);
            }
            return res;
        }
        int segs = U16(t, 6) / 2;
        int endCodes = 14, startCodes = 16 + segs * 2, deltas = startCodes + segs * 2, ranges = deltas + segs * 2;
        for (var s = 0; s < segs; s++)
        {
            int end = U16(t, endCodes + s * 2), start = U16(t, startCodes + s * 2), delta = S16(t, deltas + s * 2), range = U16(t, ranges + s * 2);
            if (start > end) continue;
            for (var c = start; c <= end && c < 0xFFFF; c++)
            {
                int glyph;
                if (range == 0) glyph = (c + delta) & 0xFFFF;
                else
                {
                    var p = ranges + s * 2 + range + (c - start) * 2;
                    if (p + 2 > t.Length) continue;
                    glyph = U16(t, p);
                    if (glyph != 0) glyph = (glyph + delta) & 0xFFFF;
                }
                if (glyph != 0) res[c] = (ushort)glyph;
            }
        }
        return res;
    }
}

/// <summary>The font files of the system by family name.</summary>
internal static class FontCatalog
{
    private static readonly Lazy<Dictionary<string, List<FontFace>>> Families = new(Scan);
    private static readonly Dictionary<string, FontFace> Resolved = new(StringComparer.Ordinal);

    /// <summary>Families tried when none of the wanted ones is installed, the first installed one is taken.</summary>
    private static readonly string[] Fallbacks =
        ["Segoe UI", "Arial", "Liberation Sans", "Helvetica Neue", "Helvetica", "DejaVu Sans", "Noto Sans", "FreeSans", "Verdana", "Tahoma"];

    private static IEnumerable<string> Folders()
    {
        if (Environment.GetEnvironmentVariable("OPENPEDATA_FONTS") is { Length: > 0 } extra)
            foreach (var p in extra.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) yield return p;
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            yield break;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return Path.Combine(home, "Library", "Fonts");
            yield break;
        }
        yield return "/usr/share/fonts";
        yield return "/usr/local/share/fonts";
        yield return Path.Combine(home, ".fonts");
        yield return Path.Combine(home, ".local", "share", "fonts");
    }

    private static Dictionary<string, List<FontFace>> Scan()
    {
        var res = new Dictionary<string, List<FontFace>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Folders())
        {
            IEnumerable<string> files;
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 });
            }
            catch (Exception) { continue; }
            try
            {
                foreach (var file in files)
                {
                    if (Path.GetExtension(file).ToLowerInvariant() is not (".ttf" or ".otf" or ".ttc" or ".otc")) continue;
                    foreach (var face in FontFace.ReadFile(file))
                        foreach (var name in new[] { face.Family, face.LegacyFamily }.Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            if (!res.TryGetValue(name, out var list)) res[name] = list = [];
                            list.Add(face);
                        }
                }
            }
            catch (Exception) { /* a folder that cannot be read to its end: what was found stays */ }
        }
        return res;
    }

    /// <summary>The face for the first installed family of a comma separated list, by weight and style; without any
    /// installed family a common sans serif font, without font files estimated metrics.</summary>
    public static FontFace Resolve(string families, int weight = 400, bool italic = false)
    {
        var key = families + "|" + weight.ToString(System.Globalization.CultureInfo.InvariantCulture) + (italic ? "i" : "");
        lock (Resolved)
        {
            if (Resolved.TryGetValue(key, out var hit)) return hit;
            var all = Families.Value;
            FontFace? face = null;
            foreach (var name in families.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(Fallbacks))
                if (all.TryGetValue(name.Trim('\'', '"'), out var faces) && faces.Count > 0)
                {
                    face = faces.OrderBy(f => f.Italic == italic ? 0 : 1).ThenBy(f => Math.Abs(f.Weight - weight))
                        // a legacy family holds one face per style; the typographic family may hold more weights
                        .ThenBy(f => string.Equals(f.LegacyFamily, name, StringComparison.OrdinalIgnoreCase) ? 0 : 1).First();
                    break;
                }
            return Resolved[key] = face ?? FontFace.Estimated;
        }
    }
}
