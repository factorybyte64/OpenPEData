using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>Title and comment of one network, as the CPU stores them (all languages, one picked).</summary>
internal sealed record NetworkText(string? Title, string? Comment);

/// <summary>
/// Network titles (attribute 2585 NetworkTitles) and network comments (attribute 2584 NetworkComments) of a block,
/// read from the CPU: sparse blob arrays, one zlib entry per network part, each
/// <c>&lt;Comment RefID="n"&gt;&lt;DictEntry Language="de-DE"&gt;text&lt;/DictEntry&gt;…&lt;/Comment&gt;</c>, where n is the
/// network's RefID. No project is involved.
/// </summary>
internal static class NetworkTexts
{
    public const uint CommentsAttr = 2584, TitlesAttr = 2585;

    /// <summary>Texts per network RefID; empty when the block has none.</summary>
    public static async Task<Dictionary<string, NetworkText>> ReadAsync(S7CommPlusClient client, BlockInfo block, BlobDecompressor decomp,
        string? language = null, CancellationToken ct = default)
    {
        var (_, objs) = await client.ExploreAsync(block.RelationId, new[] { CommentsAttr, TitlesAttr }, false, ct).ConfigureAwait(false);
        var titles = new List<string>();
        var comments = new List<string>();
        if (objs.Count > 0)
            foreach (var (id, v) in objs[0].Attributes)
            {
                var target = id == TitlesAttr ? titles : id == CommentsAttr ? comments : null;
                if (target is null) continue;
                var blobs = v.Scalar is byte[] one ? new List<byte[]> { one } : v.Items?.OfType<byte[]>().ToList() ?? new List<byte[]>();
                foreach (var b in blobs)
                    if (b.Length > 4 && BlobDecompressor.DictId(b) is not null)
                        try { target.Add(Encoding.UTF8.GetString(decomp.Decompress(b))); } catch { /* not a text */ }
            }
        return Merge(titles, comments, language);
    }

    /// <summary>The same from a block dump folder (2585_*_NetworkTitles.xml, 2584_*_NetworkComments.xml).</summary>
    public static Dictionary<string, NetworkText> FromDirectory(string dir, string? language = null)
    {
        static List<string> Read(string dir, string id) =>
            Directory.GetFiles(dir, id + "_*.xml").Select(File.ReadAllText).ToList();
        return Merge(Read(dir, "2585"), Read(dir, "2584"), language);
    }

    private static Dictionary<string, NetworkText> Merge(List<string> titles, List<string> comments, string? language)
    {
        var t = Parse(titles, language);
        var c = Parse(comments, language);
        return t.Keys.Union(c.Keys).ToDictionary(k => k, k => new NetworkText(t.GetValueOrDefault(k), c.GetValueOrDefault(k)));
    }

    /// <summary>RefID → text in the wanted language, else the first non-empty one.</summary>
    private static Dictionary<string, string> Parse(IEnumerable<string> xmls, string? language)
    {
        var result = new Dictionary<string, string>();
        foreach (var x in xmls)
        {
            XElement root;
            try { root = XElement.Parse("<r>" + x.Trim().TrimEnd('\0') + "</r>"); } catch { continue; }
            foreach (var c in root.Descendants().Where(e => e.Name.LocalName == "Comment"))
            {
                if ((string?)c.Attribute("RefID") is not { } rid) continue;
                var entries = c.Elements().Where(e => e.Name.LocalName == "DictEntry" && e.Value.Trim().Length > 0).ToList();
                var pick = entries.FirstOrDefault(e => language is not null && (string?)e.Attribute("Language") == language) ?? entries.FirstOrDefault();
                if (pick is not null) result[rid] = pick.Value.Trim();
            }
        }
        return result;
    }
}
