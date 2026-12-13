using System.Text;
using OpenPEData.Online;
using OpenPEData.Online.Blocks;
using OpenPEData.Online.Protocol;

namespace OpenPEData.Cli;

/// <summary>Commands of "OpenPEData online" that work on the objects and attributes of the CPU.</summary>
static class OnlineTools
{
    /// <summary>The networks <paramref name="from"/> to <paramref name="to"/> of a program status text.</summary>
    public static string Networks(string text, int from, int to)
    {
        var kept = new StringBuilder();
        bool keep = true;
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith("Network ", StringComparison.Ordinal))
            {
                string number = new(line.Skip(8).TakeWhile(char.IsDigit).ToArray());
                keep = int.TryParse(number, out int n) && n >= from && n <= to;
            }
            if (keep) kept.Append(line.TrimEnd('\r')).Append('\n');
        }
        return kept.ToString();
    }

    /// <summary>A value of the CPU as one line.</summary>
    public static string Describe(PValue v)
    {
        if (v.Items is { } items)
        {
            var parts = items.Select((x, i) => (v.SparseKeys is { } k ? k[i] + ":" : "") + (x is byte[] b ? Convert.ToHexString(b) : x?.ToString()));
            string joined = string.Join(", ", parts);
            return $"{v.Datatype}[{items.Count}] {{{(joined.Length > 200 ? joined[..200] + "…" : joined)}}}";
        }
        if (v.Scalar is byte[] blob) return $"Blob[{blob.Length}] {Convert.ToHexString(blob.AsSpan(0, Math.Min(blob.Length, 48)))}";
        if (v.Members is { } members)
        {
            string inner = string.Join(", ", members.Select(m => $"{m.Key}: {Describe(m.Value)}"));
            return $"Struct(0x{v.StructId:X}){{{(inner.Length > 300 ? inner[..300] + "…" : inner)}}}";
        }
        return v.ToString() ?? "";
    }

    static string AttributeName(uint id) => id switch
    {
        233 => "Name",
        2449 => "IdentES",
        2521 => "BlockNumber",
        2544 => "InterfaceDescription",
        2546 => "LineComments",
        2589 => "DebugInfo",
        2548 => "DB.ValueInitial",
        2550 => "DB.ValueActual",
        4288 => "Comment",
        _ => "",
    };

    /// <summary>block --out: every attribute of one block; compressed parts as XML files, the source text as .scl.</summary>
    public static async Task<int> DumpBlockAsync(PlcConnection plc, string type, int number, string folder, Action<string> output,
        Action<string> error, CancellationToken ct)
    {
        var client = plc.Client;
        var decomp = plc.Dictionaries;
        var allBlocks = await client.ListBlocksAsync(ct);
        var blk = allBlocks.FirstOrDefault(b => b.Type == type && b.Number == number);
        if (blk is null)
        {
            error($"error: {type}{number} not found in the CPU");
            return 1;
        }
        var (rv, objs) = await client.ExploreAsync(blk.RelationId, [], false, ct);
        if (objs.Count == 0)
        {
            error($"error: the CPU returned nothing for the block (return value 0x{rv:X})");
            return 1;
        }
        var o = objs[0];
        Directory.CreateDirectory(folder);
        var xmlByAttr = new Dictionary<string, string>();
        output($"{type}{number} \"{blk.Name}\"  relation 0x{o.RelationId:X8}  class {o.ClassId}  {o.Attributes.Count} attributes  (dictionaries: {decomp.DictionaryCount})");
        foreach (var (id, v) in o.Attributes)
        {
            var blobs = new List<(string Suffix, byte[] Data)>();
            if (v.Scalar is byte[] b1) blobs.Add(("", b1));
            else if (v.Datatype == S7Datatype.Blob && v.Items is { } its)
                for (int i = 0; i < its.Count; i++)
                    if (its[i] is byte[] bi) blobs.Add(($"_{(v.SparseKeys is { } k ? k[i] : (uint)i)}", bi));
            if (blobs.Count == 0)
            {
                output($"  {id,5} {AttributeName(id),-24} {Describe(v)}");
                continue;
            }
            foreach (var (suffix, data) in blobs)
            {
                string info = $"Blob[{data.Length}]";
                if (BlobDecompressor.DictId(data) is uint did)
                {
                    string kind = BlobDecompressor.KindOf(did, id);
                    try
                    {
                        byte[] plain = decomp.Decompress(data);
                        xmlByAttr[$"{id}{suffix}"] = Encoding.UTF8.GetString(plain);
                        string file = Path.Combine(folder, $"{id}{suffix}_{kind}.xml");
                        File.WriteAllBytes(file, plain);
                        info += $" {kind} -> {plain.Length} B  {file}";
                    }
                    catch (Exception ex) { info += $" {kind}: {ex.Message}"; }
                }
                else if (data.Length > 0)
                {
                    File.WriteAllBytes(Path.Combine(folder, $"{id}{suffix}.bin"), data);
                    info += $" raw {Convert.ToHexString(data.AsSpan(0, Math.Min(16, data.Length)))}…";
                }
                output($"  {id,5}{suffix} {AttributeName(id),-24} {info}");
            }
        }
        string? Xml(string key) => xmlByAttr.TryGetValue(key, out var x) ? x : null;
        var bodies = xmlByAttr.Where(kv => kv.Key.StartsWith("2533_", StringComparison.Ordinal) && kv.Value.Contains("<Network"))
            .OrderBy(kv => uint.Parse(kv.Key[5..])).Select(kv => kv.Value);
        string comments = string.Join("", xmlByAttr.Where(kv => kv.Key.StartsWith("2546", StringComparison.Ordinal)).Select(kv => kv.Value));
        var typeNames = allBlocks.Where(b => b.IsProgramBlock).ToDictionary(b => b.RelationId, b => b.Name);
        try
        {
            string scl = SclRenderer.RenderBlock(type, number, blk.Name, Xml("2544"),
                comments.Length > 0 ? (xmlByAttr.Count(kv => kv.Key.StartsWith("2546", StringComparison.Ordinal)) == 1 ? comments : Xml("2546_1")) : null,
                bodies, rid => typeNames.TryGetValue(rid, out var n) ? n : null,
                xmlByAttr.Where(kv => kv.Key.StartsWith("2583", StringComparison.Ordinal)).Select(kv => kv.Value).FirstOrDefault(),
                string.Concat(xmlByAttr.Where(kv => kv.Key.StartsWith("2585", StringComparison.Ordinal)).Select(kv => kv.Value)));
            string sclFile = Path.Combine(folder, $"{type}{number}.scl");
            File.WriteAllText(sclFile, scl);
            output($"Source: {sclFile}");
        }
        catch (Exception ex)
        {
            error("note: no source text: " + ex.Message);
        }
        return 0;
    }
}
