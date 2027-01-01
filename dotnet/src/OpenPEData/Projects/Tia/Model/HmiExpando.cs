using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia.Model;

/// <summary>Structured values in the expando attributes of a WinCC Unified object: lists of entries, each with named
/// fields, and references to other objects by key.</summary>
internal static class HmiExpando
{
    /// <summary>Name of the object a field refers to: the attribute with the key of the link holds its position among the
    /// references of the owner.</summary>
    public static string? Reference(Project p, string owner, string set, byte[]? raw)
    {
        if (Text(raw) is not { } key || p.Sets(owner).Set(set).Get(key) is not byte[] { Length: >= 5 } link)
            return null;
        var links = p.Links(owner, "ExpandoReferences");
        var i = Bin.U16(link, 3);
        return i < links.Count && p.Objects.ContainsKey(links[i].Key) ? p.Name(links[i].Key) : null;
    }

    /// <summary>Fields of an entry by name.</summary>
    public static Dictionary<string, byte[]> Fields(byte[]? blob)
    {
        var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (blob is { Length: > 0 })
            foreach (var (name, _, value) in Hmi.Nested(blob))
                d[Py.Utf8(name)] = value;
        return d;
    }

    /// <summary>Text with its length (one more than the number of bytes) in front.</summary>
    public static string? Text(byte[]? raw)
    {
        if (raw is not { Length: > 0 })
            return null;
        try
        {
            var (n, o) = Attrs.Varint(raw, 0);
            return n > 0 ? Py.Utf8(Py.Slice(raw, o, o + n - 1)) : null;
        }
        catch (Exception e) when (Attrs.IsDecodeError(e))
        {
            return null;
        }
    }

    /// <summary>Entries of a list: size, count, start of every entry.</summary>
    public static List<byte[]> Items(byte[]? b)
    {
        var outl = new List<byte[]>();
        if (b is not { Length: > 8 })
            return outl;
        try
        {
            var size = Math.Min(Bin.U32(b, 0), b.Length);
            var starts = Bin.U32s(b, 8, Bin.U32(b, 4));
            for (var i = 0; i < starts.Length; i++)
                outl.Add(Py.Slice(b, starts[i], i + 1 < starts.Length ? starts[i + 1] : size));
        }
        catch (Exception e) when (Attrs.IsDecodeError(e))
        {
        }
        return outl;
    }
}
