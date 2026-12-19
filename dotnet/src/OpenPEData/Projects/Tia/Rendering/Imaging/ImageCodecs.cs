using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenPEData.Projects.Tia.Rendering.Imaging;

/// <summary>Image files without an imaging library: size of png, jpeg, gif, bmp, tiff, emf and wmf files; pixels of
/// png, bmp and gif files (first frame); writing png files.</summary>
internal static class ImageCodecs
{
    /// <summary>Media type of a file by its first bytes; null: no known image file.</summary>
    public static string? MediaType(ReadOnlySpan<byte> d)
    {
        if (d.Length >= 8 && d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G') return "image/png";
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d.Length >= 6 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F' && d[3] == '8') return "image/gif";
        if (d.Length >= 26 && d[0] == 'B' && d[1] == 'M') return "image/bmp";
        if (d.Length >= 8 && ((d[0] == 'I' && d[1] == 'I' && d[2] == 42 && d[3] == 0) || (d[0] == 'M' && d[1] == 'M' && d[2] == 0 && d[3] == 42))) return "image/tiff";
        if (d.Length >= 88 && BinaryPrimitives.ReadUInt32LittleEndian(d) == 1 && BinaryPrimitives.ReadUInt32LittleEndian(d[40..]) == 0x464D4520) return "image/emf";
        if (d.Length >= 22 && BinaryPrimitives.ReadUInt32LittleEndian(d) == 0x9AC6CDD7) return "image/wmf";
        return null;
    }

    /// <summary>Width and height in pixels (metafiles: at 96 dpi); null when the header cannot be read.</summary>
    public static (int Width, int Height)? Size(ReadOnlySpan<byte> d)
    {
        try
        {
            switch (MediaType(d))
            {
                case "image/png":
                    return (BinaryPrimitives.ReadInt32BigEndian(d[16..]), BinaryPrimitives.ReadInt32BigEndian(d[20..]));
                case "image/gif":
                    return (BinaryPrimitives.ReadUInt16LittleEndian(d[6..]), BinaryPrimitives.ReadUInt16LittleEndian(d[8..]));
                case "image/bmp":
                    return BinaryPrimitives.ReadInt32LittleEndian(d[14..]) == 12
                        ? (BinaryPrimitives.ReadUInt16LittleEndian(d[18..]), BinaryPrimitives.ReadUInt16LittleEndian(d[20..]))
                        : (BinaryPrimitives.ReadInt32LittleEndian(d[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(d[22..])));
                case "image/jpeg":
                    for (var i = 2; i + 9 < d.Length;)
                    {
                        if (d[i] != 0xFF) { i++; continue; }
                        var marker = d[i + 1];
                        if (marker is 0xFF or 0x00 or 0x01 or (>= 0xD0 and <= 0xD9)) { i += marker == 0xFF ? 1 : 2; continue; }
                        // start of frame markers (not DHT C4, JPG C8, DAC CC) carry the size
                        if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                            return (BinaryPrimitives.ReadUInt16BigEndian(d[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(d[(i + 5)..]));
                        i += 2 + BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
                    }
                    return null;
                case "image/tiff":
                {
                    var le = d[0] == 'I';
                    uint U32(ReadOnlySpan<byte> s) => le ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
                    ushort U16(ReadOnlySpan<byte> s) => le ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
                    var ifd = (int)U32(d[4..]);
                    int n = U16(d[ifd..]), w = 0, h = 0;
                    for (var i = 0; i < n; i++)
                    {
                        var e = d.Slice(ifd + 2 + i * 12, 12);
                        var v = U16(e[2..]) == 3 ? U16(e[8..]) : (int)U32(e[8..]);
                        if (U16(e) == 256) w = v;
                        else if (U16(e) == 257) h = v;
                    }
                    return w > 0 && h > 0 ? (w, h) : null;
                }
                case "image/emf":
                {
                    // ENHMETAHEADER: rclFrame (0.01 mm) at 24, szlDevice (pixels) at 72, szlMillimeters at 80
                    var i = new int[22];
                    for (var k = 0; k < 22; k++) i[k] = BinaryPrimitives.ReadInt32LittleEndian(d[(k * 4)..]);
                    if (i[20] <= 0 || i[21] <= 0) return null;
                    return ((int)Math.Round((i[8] - i[6]) / 100.0 * i[18] / i[20]), (int)Math.Round((i[9] - i[7]) / 100.0 * i[19] / i[21]));
                }
                case "image/wmf":
                {
                    // placeable header: bounding box (int16 left, top, right, bottom) at 6, units per inch at 14
                    var inch = BinaryPrimitives.ReadUInt16LittleEndian(d[14..]);
                    if (inch == 0) return null;
                    return ((int)Math.Round((BinaryPrimitives.ReadInt16LittleEndian(d[10..]) - BinaryPrimitives.ReadInt16LittleEndian(d[6..])) * 96.0 / inch),
                        (int)Math.Round((BinaryPrimitives.ReadInt16LittleEndian(d[12..]) - BinaryPrimitives.ReadInt16LittleEndian(d[8..])) * 96.0 / inch));
                }
            }
        }
        catch (Exception) { /* cut off file */ }
        return null;
    }

    /// <summary>The pixels of a png, bmp or gif file as BGRA rows from the top (alpha not premultiplied); null for
    /// other files and for files that cannot be read.</summary>
    public static (int Width, int Height, byte[] Bgra)? Decode(byte[] d)
    {
        try
        {
            return MediaType(d) switch
            {
                "image/png" => Png(d),
                "image/bmp" => Bmp(d),
                "image/gif" => Gif(d),
                _ => null,
            };
        }
        catch (Exception) { return null; }
    }

    // ---------- png ----------

    private static (int, int, byte[])? Png(byte[] d)
    {
        int w = 0, h = 0, depth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null, trns = null;
        using var idat = new MemoryStream();
        for (var p = 8; p + 12 <= d.Length;)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p));
            var type = System.Text.Encoding.ASCII.GetString(d, p + 4, 4);
            var body = d.AsSpan(p + 8, Math.Min(len, d.Length - p - 8));
            switch (type)
            {
                case "IHDR":
                    (w, h, depth, colorType, interlace) = (BinaryPrimitives.ReadInt32BigEndian(body), BinaryPrimitives.ReadInt32BigEndian(body[4..]), body[8], body[9], body[12]);
                    break;
                case "PLTE": palette = body.ToArray(); break;
                case "tRNS": trns = body.ToArray(); break;
                case "IDAT": idat.Write(body); break;
            }
            if (type == "IEND") break;
            p += 12 + len;
        }
        if (w <= 0 || h <= 0 || (long)w * h > 64_000_000) return null;
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var data = raw.ToArray();
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0) return null;
        var bpp = Math.Max(1, channels * depth / 8);
        var res = new byte[w * h * 4];
        var pos = 0;

        void Pass(int x0, int y0, int dx, int dy)
        {
            int pw = (w - x0 + dx - 1) / dx, ph = (h - y0 + dy - 1) / dy;
            if (pw <= 0 || ph <= 0) return;
            var stride = (pw * channels * depth + 7) / 8;
            var prev = new byte[stride];
            var line = new byte[stride];
            for (var y = 0; y < ph; y++)
            {
                var filter = data[pos++];
                Array.Copy(data, pos, line, 0, stride);
                pos += stride;
                for (var i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? line[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    line[i] = (byte)(line[i] + filter switch
                    {
                        1 => a, 2 => b, 3 => (a + b) / 2,
                        4 => Math.Abs(b - c) <= Math.Abs(a - c) && Math.Abs(b - c) <= Math.Abs(a + b - 2 * c) ? a
                            : Math.Abs(a - c) <= Math.Abs(a + b - 2 * c) ? b : c,
                        _ => 0,
                    });
                }
                for (var x = 0; x < pw; x++)
                {
                    int Sample(int ch)
                    {
                        var index = x * channels + ch;
                        if (depth == 8) return line[index];
                        if (depth == 16) return line[index * 2];
                        var bit = index * depth;
                        return (line[bit / 8] >> (8 - depth - bit % 8)) & ((1 << depth) - 1);
                    }
                    int Sample16(int ch) => depth == 16 ? (line[(x * channels + ch) * 2] << 8) | line[(x * channels + ch) * 2 + 1] : Sample(ch);
                    byte r, g, bl, al = 255;
                    switch (colorType)
                    {
                        case 0:
                        {
                            var v = Sample(0);
                            r = g = bl = (byte)(depth < 8 ? v * 255 / ((1 << depth) - 1) : v);
                            if (trns is { Length: >= 2 } && Sample16(0) == ((trns[0] << 8) | trns[1])) al = 0;
                            break;
                        }
                        case 2:
                            (r, g, bl) = ((byte)Sample(0), (byte)Sample(1), (byte)Sample(2));
                            if (trns is { Length: >= 6 } && Sample16(0) == ((trns[0] << 8) | trns[1]) && Sample16(1) == ((trns[2] << 8) | trns[3])
                                && Sample16(2) == ((trns[4] << 8) | trns[5])) al = 0;
                            break;
                        case 3:
                        {
                            var i = Sample(0);
                            (r, g, bl) = palette != null && i * 3 + 2 < palette.Length ? (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]) : ((byte)0, (byte)0, (byte)0);
                            if (trns != null && i < trns.Length) al = trns[i];
                            break;
                        }
                        case 4:
                            r = g = bl = (byte)Sample(0);
                            al = (byte)Sample(1);
                            break;
                        default:
                            (r, g, bl, al) = ((byte)Sample(0), (byte)Sample(1), (byte)Sample(2), (byte)Sample(3));
                            break;
                    }
                    var o = ((y0 + y * dy) * w + x0 + x * dx) * 4;
                    (res[o], res[o + 1], res[o + 2], res[o + 3]) = (bl, g, r, al);
                }
                (prev, line) = (line, prev);
            }
        }

        if (interlace == 0) Pass(0, 0, 1, 1);
        else
            foreach (var (x0, y0, dx, dy) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
                Pass(x0, y0, dx, dy);
        return (w, h, res);
    }

    private static readonly uint[] CrcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    /// <summary>A png file (8 bit RGBA, not interlaced) of BGRA rows from the top.</summary>
    public static byte[] EncodePng(int w, int h, ReadOnlySpan<byte> bgra)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        void Chunk(string type, ReadOnlySpan<byte> body)
        {
            Span<byte> head = stackalloc byte[8];
            BinaryPrimitives.WriteInt32BigEndian(head, body.Length);
            System.Text.Encoding.ASCII.GetBytes(type, head[4..]);
            ms.Write(head);
            ms.Write(body);
            var crc = 0xFFFFFFFF;
            foreach (var b in head[4..]) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            foreach (var b in body) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            Span<byte> tail = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(tail, crc ^ 0xFFFFFFFF);
            ms.Write(tail);
        }
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], h);
        (ihdr[8], ihdr[9]) = (8, 6);
        Chunk("IHDR", ihdr);
        using (var data = new MemoryStream())
        {
            using (var z = new ZLibStream(data, CompressionLevel.Optimal, true))
            {
                var row = new byte[1 + w * 4];
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var o = (y * w + x) * 4;
                        (row[1 + x * 4], row[2 + x * 4], row[3 + x * 4], row[4 + x * 4]) = (bgra[o + 2], bgra[o + 1], bgra[o], bgra[o + 3]);
                    }
                    z.Write(row);
                }
            }
            Chunk("IDAT", data.GetBuffer().AsSpan(0, (int)data.Length));
        }
        Chunk("IEND", default);
        return ms.ToArray();
    }

    // ---------- bmp ----------

    private static (int, int, byte[])? Bmp(byte[] d)
    {
        var pixels = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(10));
        var header = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(14));
        if (header < 40) return null;
        int w = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(18)), hRaw = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(22));
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(28)), compression = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(30));
        var colors = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(46));
        var h = Math.Abs(hRaw);
        if (w <= 0 || h <= 0 || (long)w * h > 64_000_000 || compression is not (0 or 3)) return null;
        uint mr = 0, mg = 0, mb = 0, ma = 0;
        if (compression == 3 || (bits is 16 or 32 && header >= 52))
        {
            var m = 14 + 40;
            (mr, mg, mb) = (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(m)), BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(m + 4)), BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(m + 8)));
            if (header >= 56) ma = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(m + 12));
        }
        if (compression == 0 && bits == 16) (mr, mg, mb) = (0x7C00, 0x03E0, 0x001F);
        var paletteAt = 14 + header + (compression == 3 && header == 40 ? 12 : 0);
        if (bits <= 8 && colors == 0) colors = 1 << bits;
        static byte Channel(uint v, uint mask)
        {
            if (mask == 0) return 0;
            var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
            var max = mask >> shift;
            return (byte)(((v & mask) >> shift) * 255 / max);
        }
        var res = new byte[w * h * 4];
        var stride = (w * bits + 31) / 32 * 4;
        var anyAlpha = false;
        for (var y = 0; y < h; y++)
        {
            var row = d.AsSpan(pixels + (hRaw > 0 ? h - 1 - y : y) * stride, stride);
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                switch (bits)
                {
                    case 1 or 4 or 8:
                    {
                        var bit = x * bits;
                        var i = (row[bit / 8] >> (8 - bits - bit % 8)) & ((1 << bits) - 1);
                        var pe = paletteAt + Math.Min(i, colors - 1) * 4;
                        (res[o], res[o + 1], res[o + 2], res[o + 3]) = (d[pe], d[pe + 1], d[pe + 2], 255);
                        break;
                    }
                    case 24:
                        (res[o], res[o + 1], res[o + 2], res[o + 3]) = (row[x * 3], row[x * 3 + 1], row[x * 3 + 2], 255);
                        break;
                    case 16 or 32:
                    {
                        var v = bits == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                        if (bits == 32 && mr == 0)
                        {
                            (res[o], res[o + 1], res[o + 2], res[o + 3]) = ((byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24));
                            anyAlpha |= res[o + 3] != 0;
                        }
                        else
                        {
                            (res[o], res[o + 1], res[o + 2]) = (Channel(v, mb), Channel(v, mg), Channel(v, mr));
                            res[o + 3] = ma != 0 ? Channel(v, ma) : (byte)255;
                            anyAlpha = true;
                        }
                        break;
                    }
                    default:
                        return null;
                }
            }
        }
        // 32 bit without masks: the fourth byte is alpha only when some pixel uses it
        if (bits == 32 && mr == 0 && !anyAlpha)
            for (var i = 3; i < res.Length; i += 4) res[i] = 255;
        return (w, h, res);
    }

    // ---------- gif (first frame) ----------

    private static (int, int, byte[])? Gif(byte[] d)
    {
        int sw = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(6)), sh = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(8));
        if (sw <= 0 || sh <= 0 || (long)sw * sh > 64_000_000) return null;
        var p = 13;
        ReadOnlySpan<byte> global = default;
        if ((d[10] & 0x80) != 0)
        {
            var n = 3 << ((d[10] & 7) + 1);
            global = d.AsSpan(p, n);
            p += n;
        }
        var transparent = -1;
        var res = new byte[sw * sh * 4];
        while (p < d.Length)
        {
            var block = d[p++];
            if (block == 0x3B) break;
            if (block == 0x21)
            {
                var label = d[p++];
                if (label == 0xF9 && d[p] == 4 && (d[p + 1] & 1) != 0) transparent = d[p + 4];
                while (d[p] != 0) p += d[p] + 1;
                p++;
                continue;
            }
            if (block != 0x2C) return null;
            int fx = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p)), fy = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 2));
            int fw = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 4)), fh = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 6));
            var flags = d[p + 8];
            p += 9;
            var palette = global;
            if ((flags & 0x80) != 0)
            {
                var n = 3 << ((flags & 7) + 1);
                palette = d.AsSpan(p, n);
                p += n;
            }
            int minCode = d[p++];
            using var packed = new MemoryStream();
            while (d[p] != 0)
            {
                packed.Write(d, p + 1, d[p]);
                p += d[p] + 1;
            }
            var indexes = Lzw(packed.GetBuffer().AsSpan(0, (int)packed.Length), minCode, fw * fh);
            var rows = new int[fh];
            if ((flags & 0x40) != 0)
            {
                var r = 0;
                foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
                    for (var y = start; y < fh; y += step) rows[r++] = y;
            }
            else
                for (var y = 0; y < fh; y++) rows[y] = y;
            for (var r = 0; r < fh; r++)
                for (var x = 0; x < fw; x++)
                {
                    int ty = fy + rows[r], tx = fx + x;
                    if (tx >= sw || ty >= sh) continue;
                    int i = indexes[r * fw + x], o = (ty * sw + tx) * 4;
                    if (i * 3 + 2 >= palette.Length) continue;
                    (res[o], res[o + 1], res[o + 2], res[o + 3]) = (palette[i * 3 + 2], palette[i * 3 + 1], palette[i * 3], (byte)(i == transparent ? 0 : 255));
                }
            return (sw, sh, res);
        }
        return null;
    }

    private static byte[] Lzw(ReadOnlySpan<byte> data, int minCode, int count)
    {
        var res = new byte[count];
        int clear = 1 << minCode, end = clear + 1, size = minCode + 1, next = end + 1, prev = -1, n = 0;
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var stack = new byte[4097];
        int bits = 0, have = 0, pos = 0;
        byte first = 0;
        while (n < count)
        {
            while (have < size && pos < data.Length)
            {
                bits |= data[pos++] << have;
                have += 8;
            }
            if (have < size) break;
            var code = bits & ((1 << size) - 1);
            bits >>= size;
            have -= size;
            if (code == clear)
            {
                (size, next, prev) = (minCode + 1, end + 1, -1);
                continue;
            }
            if (code == end) break;
            if (prev == -1)
            {
                if (code >= clear) break;
                res[n++] = first = (byte)code;
                prev = code;
                continue;
            }
            var sp = 0;
            var c = code;
            if (code >= next)
            {
                stack[sp++] = first;
                c = prev;
            }
            while (c >= clear && sp < 4096)
            {
                stack[sp++] = suffix[c];
                c = prefix[c];
            }
            stack[sp++] = first = (byte)c;
            while (sp > 0 && n < count) res[n++] = stack[--sp];
            if (next < 4096)
            {
                prefix[next] = (short)prev;
                suffix[next] = first;
                next++;
                if (next == 1 << size && size < 12) size++;
            }
            prev = code;
        }
        return res;
    }
}
