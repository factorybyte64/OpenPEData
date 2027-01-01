using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>One attribute of a block object as read by Explore, with its decompressed XML if any.</summary>
internal sealed record BlockAttribute(uint Id, string Suffix, PValue Value, byte[]? Blob, string? Kind, string? Xml, string? Error);

/// <summary>A block read completely from the CPU.</summary>
internal sealed record BlockSource(BlockInfo Block, uint ClassId, List<BlockAttribute> Attributes, string? Source, string? SourceError)
{
    public string? Xml(string key) => Attributes.FirstOrDefault(a => a.Id + a.Suffix == key)?.Xml;

    /// <summary>
    /// The compiler's debug information as the CPU serves it (attribute 2589, XML <c>&lt;DebugInfo&gt;</c>): per language
    /// element the code point (sac) and location of every value TIA shows in program status. Null when the CPU has none
    /// for this block (system and know-how protected blocks carry an empty blob).
    /// </summary>
    /// <summary>
    /// Know-how protection (attribute 2524 KnowhowProtected, struct 0xD77: 3448 Mode, 3449 password hash; all zero =
    /// not protected). The CPU still serves the debug information of a protected block in clear while the network bodies are encrypted; TIA shows no program status without the password,
    /// so such a block is treated as not observable.
    /// </summary>
    public bool IsKnowHowProtected => Attributes.FirstOrDefault(a => a.Id == 2524)?.Value.Members is { } m &&
        m.Values.Any(v => v.Scalar switch
        {
            byte[] b => b.Any(x => x != 0),
            null => v.Items?.Any(i => i is not null && Convert.ToInt64(i) != 0) == true,
            var x => Convert.ToInt64(x) != 0,
        });

    public string? DebugInfoXml => Attributes.FirstOrDefault(a => a.Id == 2589 && a.Suffix == "" && a.Xml is not null &&
                                                                  a.Xml.Contains("<DebugInfo"))?.Xml;
}

/// <summary>
/// Reads one block completely (Explore on its RelId with an empty attribute list returns all
/// attributes), inflates the zlib blobs to XML and renders the source text (<see cref="SclRenderer"/>).
/// </summary>
internal static class BlockSourceReader
{
    public static async Task<BlockSource> ReadAsync(S7CommPlusClient client, BlockInfo blk, IReadOnlyList<BlockInfo> allBlocks,
        BlobDecompressor decomp, CancellationToken ct = default, string? language = null)
    {
        var (rv, objs) = await client.ExploreAsync(blk.RelationId, Array.Empty<uint>(), false, ct).ConfigureAwait(false);
        if (objs.Count == 0) throw new System.IO.IOException($"Explore of {blk.Type}{blk.Number} returned nothing (returnValue=0x{rv:X})");
        var o = objs[0];
        var attrs = new List<BlockAttribute>();
        foreach (var (id, v) in o.Attributes)
        {
            var blobs = new List<(string suffix, byte[] data)>();
            if (v.Scalar is byte[] b1) blobs.Add(("", b1));
            else if (v.Datatype == S7Datatype.Blob && v.Items is { } its)
                for (int i = 0; i < its.Count; i++)
                    if (its[i] is byte[] bi) blobs.Add(($"_{(v.SparseKeys is { } k ? k[i] : (uint)i)}", bi));
            if (blobs.Count == 0) { attrs.Add(new BlockAttribute(id, "", v, null, null, null, null)); continue; }
            foreach (var (suffix, data) in blobs)
            {
                string? kind = null, xml = null, err = null;
                if (BlobDecompressor.DictId(data) is uint did)
                {
                    kind = BlobDecompressor.KindOf(did, id);
                    try { xml = System.Text.Encoding.UTF8.GetString(decomp.Decompress(data)); }
                    catch (Exception ex) { err = ex.Message; }
                }
                attrs.Add(new BlockAttribute(id, suffix, v, data, kind, xml, err));
            }
        }

        string? Join(string prefix) =>
            attrs.Where(a => (a.Id + a.Suffix).StartsWith(prefix, StringComparison.Ordinal) && a.Xml is not null)
                 .Select(a => a.Xml!).DefaultIfEmpty(null).Aggregate((x, y) => x + y);
        var bodies = attrs.Where(a => a.Id == 2533 && a.Xml is not null && a.Xml.Contains("<Network"))
                          .OrderBy(a => uint.Parse(a.Suffix.TrimStart('_'))).Select(a => a.Xml!).ToList();
        var typeNames = allBlocks.Where(b => b.IsProgramBlock).ToDictionary(b => b.RelationId, b => b.Name);
        string? comments = attrs.Where(a => a.Id == 2546 && a.Xml is not null).Select(a => a.Xml).FirstOrDefault();
        try
        {
            string src = SclRenderer.RenderBlock(blk.Type, blk.Number, blk.Name,
                attrs.FirstOrDefault(a => a.Id == 2544 && a.Suffix == "")?.Xml, CommentLanguage.Only(comments, language), bodies,
                rid => typeNames.TryGetValue(rid, out var n) ? n : null,
                attrs.FirstOrDefault(a => a.Id == 2583 && a.Xml is not null)?.Xml,
                CommentLanguage.Only(Join("2585"), language));
            return new BlockSource(blk, o.ClassId, attrs, src, null);
        }
        catch (Exception ex)
        {
            return new BlockSource(blk, o.ClassId, attrs, null, ex.Message);
        }
    }
}
