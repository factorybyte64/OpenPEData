using System.Buffers.Binary;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>One record of SUBBLK.DBF with its three memos.</summary>
internal sealed class RawSubBlock(DbfRecord row)
{
    public int Type { get; } = row.Int("SUBBLKTYP");
    public int Number { get; } = row.Int("BLKNUMBER");
    public int Language { get; } = row.Int("BLKLANG");
    public DbfRecord Row => row;
    public byte[] Code { get; } = row.Memo("MC5CODE") ?? [];
    public byte[] Interface { get; } = row.Memo("SSBPART") ?? [];
    public byte[] Additional { get; } = row.Memo("ADDINFO") ?? [];
}

/// <summary>A block as the block folder stores it: the records of SUBBLK.DBF that share one object id. Part numbers:
/// compiled 8 OB, 10 DB, 11 SDB, 12 FC, 13 SFC, 14 FB, 15 SFB; declaration 1 data type, 3 OB, 4 FB, 5 FC, 6 DB, 7 SFC,
/// 9 SFB; comments 17 OB, 18 FB, 19 FC, 20 DB, 21 SFB, 22 SFC, 39 data type; references 64 to 71; 27 variable table.</summary>
internal sealed class RawBlock
{
    public int ObjectId { get; init; }
    /// <summary>Type number of the block: 8 OB, 10 DB, 11 SDB, 12 FC, 13 SFC, 14 FB, 15 SFB, 27 variable table,
    /// 0 data type.</summary>
    public int TypeCode { get; init; }
    public int Number { get; init; }
    /// <summary>The compiled block: code, interface description, network lengths.</summary>
    public RawSubBlock? Compiled { get; init; }
    /// <summary>The declaration as text.</summary>
    public RawSubBlock? Declaration { get; init; }
    /// <summary>Titles and comments of the block and its networks.</summary>
    public RawSubBlock? Comments { get; init; }
    /// <summary>The blocks and data types this block was compiled against.</summary>
    public RawSubBlock? References { get; init; }
}

/// <summary>A block folder of a project (ombstx\offline\&lt;id&gt;): SUBBLK.DBF holds the parts of every block; in older
/// projects and libraries BAUSTEIN.DBF does.</summary>
internal static class BlockFolder
{
    public static IReadOnlyList<RawBlock> Read(string folder)
    {
        // older projects and libraries keep the parts in BAUSTEIN.DBF, which then has the columns of SUBBLK.DBF
        var path = ProjectFiles.Find(folder, "SUBBLK.DBF") ?? ProjectFiles.Find(folder, "BAUSTEIN.DBF")
            ?? throw new FileNotFoundException("The block table SUBBLK.DBF is missing.", System.IO.Path.Combine(folder, "SUBBLK.DBF"));
        var table = DbfTable.Read(path);
        if (!table.HasField("SUBBLKTYP") || !table.HasField("OBJECTID"))
            throw new InvalidDataException($"{path}: no block table");
        var blocks = new List<RawBlock>();
        foreach (var group in table.Records.Where(r => !r.Deleted).GroupBy(r => r.Int("OBJECTID")))
        {
            var parts = group.Select(r => new RawSubBlock(r)).ToList();
            var compiled = parts.FirstOrDefault(p => p.Type is 8 or (>= 10 and <= 15));
            var declaration = parts.FirstOrDefault(p => p.Type is (>= 1 and <= 7) or 9);
            var comments = parts.FirstOrDefault(p => p.Type is (>= 17 and <= 22) or 39);
            var references = parts.FirstOrDefault(p => p.Type is >= 64 and <= 71);
            var table27 = parts.FirstOrDefault(p => p.Type == 27);
            var first = compiled ?? declaration ?? table27 ?? parts[0];
            blocks.Add(new RawBlock
            {
                ObjectId = group.Key,
                TypeCode = compiled?.Type ?? (table27 is not null ? 27 : TypeOfDeclaration(declaration?.Type)),
                Number = first.Number,
                Compiled = compiled,
                Declaration = declaration,
                Comments = comments,
                References = references,
            });
        }
        return blocks;
    }

    /// <summary>A block without compiled part is known by its declaration: 1 data type, 3 OB, 4 FB, 5 FC, 6 DB, 7 SFC,
    /// 9 SFB.</summary>
    private static int TypeOfDeclaration(int? declaration) => declaration switch
    {
        3 => 8,
        4 => 14,
        5 => 12,
        6 => 10,
        7 => 13,
        9 => 15,
        _ => 0,
    };

    /// <summary>Lengths of the networks from the additional part of a compiled block or of a comment record: a count and
    /// one 16 bit length per network.</summary>
    public static IReadOnlyList<int> NetworkLengths(byte[] additional)
    {
        if (additional.Length < 2)
            return [];
        var count = BinaryPrimitives.ReadUInt16LittleEndian(additional);
        if (2 + count * 2 > additional.Length)
            return [];
        var lengths = new int[count];
        for (var i = 0; i < count; i++)
            lengths[i] = BinaryPrimitives.ReadUInt16LittleEndian(additional.AsSpan(2 + i * 2));
        return lengths;
    }

    /// <summary>Title and comment of the block from the interface part of the comment record: 03, offset of the comment,
    /// title, comment; both end with a zero byte.</summary>
    public static (string Title, string Comment) BlockTitle(byte[] part)
    {
        if (part.Length < 4)
            return ("", "");
        int header = part[0];
        var comment = BinaryPrimitives.ReadUInt16LittleEndian(part.AsSpan(1));
        if (header < 3 || header > part.Length)
            return ("", "");
        return (Text(part, header), comment > header && comment < part.Length ? Text(part, comment) : "");
    }

    /// <summary>Titles and comments of the networks from the code part of the comment record; one entry per network:
    /// header length, offset of the comment, length of the entry, then title and comment.</summary>
    public static IReadOnlyList<(string Title, string Comment)> NetworkTitles(byte[] part, IReadOnlyList<int> lengths)
    {
        var result = new List<(string, string)>(lengths.Count);
        var o = 0;
        foreach (var length in lengths)
        {
            if (length < 5 || o + length > part.Length)
            {
                result.Add(("", ""));
                o += Math.Max(length, 0);
                continue;
            }
            var entry = part.AsSpan(o, length).ToArray();
            int header = entry[0];
            var comment = BinaryPrimitives.ReadUInt16LittleEndian(entry.AsSpan(1));
            var title = header >= 5 && header < entry.Length ? Text(entry, header) : "";
            result.Add((title, comment > header && comment < entry.Length ? Text(entry, comment) : ""));
            o += length;
        }
        return result;
    }

    private static string Text(byte[] data, int start)
    {
        var end = Array.IndexOf(data, (byte)0, start);
        return Ansi.Default.GetString(data, start, (end < 0 ? data.Length : end) - start);
    }
}

/// <summary>Finds files of a project by name without telling upper and lower case apart: STEP 7 writes the names in
/// both ways, and a project may lie on a file system that tells them apart.</summary>
internal static class ProjectFiles
{
    /// <summary>The existing file or folder below root, or null.</summary>
    public static string? Find(string root, params string[] parts)
    {
        var current = root;
        foreach (var part in parts)
        {
            var direct = System.IO.Path.Combine(current, part);
            if (File.Exists(direct) || Directory.Exists(direct))
            {
                current = direct;
                continue;
            }
            if (!Directory.Exists(current))
                return null;
            var match = Directory.EnumerateFileSystemEntries(current)
                .FirstOrDefault(e => string.Equals(System.IO.Path.GetFileName(e), part, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return null;
            current = match;
        }
        return current;
    }
}
