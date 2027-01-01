using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>A PLC tag table as the CPU holds it.</summary>
/// <param name="Name">Name of the table.</param>
/// <param name="IsDefault">The default tag table.</param>
/// <param name="Groups">Groups the table is in, from the outside to the inside; empty for a table without a group.</param>
/// <param name="Tags">Keys of its tags (<see cref="TagTableReader.Key"/>).</param>
internal sealed record CpuTagTable(string Name, bool IsDefault, IReadOnlyList<string> Groups, IReadOnlySet<string> Tags);

/// <summary>
/// Reads the tag tables and the comments of the tags. The tables are in the content information of the program (object
/// 0x8A11FFFF, attribute 4275: XML <c>PlcContentInfo</c>, zlib), the comments in attribute 2546 of the memory areas. A CPU
/// without this information has no tables: its tags are known all the same.
/// </summary>
internal static class TagTableReader
{
    private const uint ContentInfoRid = 0x8A11FFFF, ContentInfoAttribute = 4275, CommentsAttribute = 2546;
    private static readonly (uint Rid, string Area)[] Areas = [(80, "I"), (81, "Q"), (82, "M")];

    /// <summary>Key of a tag: its area (I, Q, M) and its number in the area.</summary>
    public static string Key(string area, uint lid) => area + lid.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static async Task<(List<CpuTagTable> Tables, Dictionary<string, string> Comments)> ReadAsync(S7CommPlusClient client,
        BlobDecompressor dictionaries, string? language = null, CancellationToken ct = default)
    {
        var (_, content) = await client.ExploreAsync(ContentInfoRid, [ContentInfoAttribute], false, ct).ConfigureAwait(false);
        var tables = content.FirstOrDefault()?.Attributes.GetValueOrDefault(ContentInfoAttribute)?.Scalar is byte[] data ? Tables(Unpack(data)) : [];
        var comments = new Dictionary<string, string>();
        foreach (var (rid, area) in Areas)
        {
            var (_, objects) = await client.ExploreAsync(rid, [CommentsAttribute], false, ct).ConfigureAwait(false);
            var value = objects.FirstOrDefault()?.Attributes.GetValueOrDefault(CommentsAttribute);
            foreach (byte[] part in (value?.Items ?? [value?.Scalar]).OfType<byte[]>())
                if (BlobDecompressor.DictId(part) is not null)
                    foreach (var (lid, text) in Comments(Encoding.UTF8.GetString(dictionaries.Decompress(part)), language)) comments.TryAdd(Key(area, lid), text);
        }
        return (tables, comments);
    }

    private static string Unpack(byte[] data)
    {
        if (data is not [0x78, ..]) return "";
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var text = new MemoryStream();
        zlib.CopyTo(text);
        return Encoding.UTF8.GetString(text.ToArray());
    }

    /// <summary>The tag tables of the content information, the default table first, then by name.</summary>
    internal static List<CpuTagTable> Tables(string contentInfo)
    {
        if (Parse(contentInfo) is not { } root) return [];
        var groups = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        void Walk(XElement parent, List<string> path)
        {
            foreach (var child in parent.Elements())
                if (child.Name.LocalName == "Group") Walk(child, [.. path, (string?)child.Attribute("Name") ?? ""]);
                else if (path.Count > 0) groups.TryAdd(XmlConvert.DecodeName((string?)child.Attribute("Name") ?? child.Value) ?? "", path);
        }
        foreach (var structure in root.Descendants("PlcTagTables")) Walk(structure, []);
        return [.. root.Descendants("TagTable").Select(table =>
        {
            string name = (string?)table.Attribute("Name") ?? "";
            var tags = table.Elements("Area").SelectMany(area => area.Elements("T")
                .Where(t => (string?)area.Attribute("Val") is "1" or "2" or "3" && uint.TryParse((string?)t.Attribute("LID"), out _))
                .Select(t => Key("IQM"[(int)area.Attribute("Val")! - 1].ToString(), (uint)t.Attribute("LID")!)));
            return new CpuTagTable(name, (string?)table.Attribute("Default") == "True", groups.GetValueOrDefault(name) ?? [], tags.ToHashSet());
        }).OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The comment of every tag: in the language given, without one in that of the system, else in English, else in the first language it has.</summary>
    internal static Dictionary<uint, string> Comments(string comments, string? language = null)
    {
        string own = language ?? System.Globalization.CultureInfo.CurrentUICulture.Name;
        var result = new Dictionary<uint, string>();
        foreach (var comment in Parse(comments)?.Descendants("Comment") ?? [])
        {
            var texts = comment.Elements("DictEntry").Where(e => e.Value.Length > 0).ToList();
            var text = texts.FirstOrDefault(e => (string?)e.Attribute("Language") == own) ?? texts.FirstOrDefault(e => (string?)e.Attribute("Language") == "en-US") ?? texts.FirstOrDefault();
            if (text is not null && uint.TryParse((string?)comment.Attribute("RefID"), out uint lid)) result.TryAdd(lid, text.Value);
        }
        return result;
    }

    private static XElement? Parse(string xml)
    {
        try { return XElement.Parse(xml.TrimStart('\uFEFF').TrimEnd('\0')); }
        catch (XmlException) { return null; }
    }
}
