using System.Buffers.Binary;

using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>One relation of an object to another one: the type number and id of the other object, the number of the
/// relation and how often it may occur, and the object the other one belongs to (its unit; zero when it has none).</summary>
internal readonly record struct ObjectLink(int TargetType, int TargetId, int Relation, int Kind, int UnitType = 0, int UnitId = 0);

/// <summary>A link file of a STEP 7 project (*.lnk, starts with "KNIL"): blocks of 512 bytes, one per object, that list
/// the relations of this object. A table names the block of an object by its byte offset in the file.</summary>
internal sealed class LinkFile
{
    private const int BlockSize = 512;
    private const int BlockHeader = 16;
    private const int EntrySize = 24;

    private readonly byte[] _data;

    public string Path { get; }

    private LinkFile(string path, byte[] data)
    {
        Path = path;
        _data = data;
    }

    public static LinkFile Read(string path)
    {
        var data = SharedFile.ReadAllBytes(path);
        if (data.Length < BlockSize || data[0] != 'K' || data[1] != 'N' || data[2] != 'I' || data[3] != 'L')
            throw new InvalidDataException($"{path}: no link file");
        return new LinkFile(path, data);
    }

    /// <summary>The relations of all blocks.</summary>
    public IEnumerable<IReadOnlyList<ObjectLink>> All()
    {
        for (long offset = BlockSize; offset + BlockSize <= _data.Length; offset += BlockSize)
            if (At(offset) is { Count: > 0 } links)
                yield return links;
    }

    /// <summary>The relations stored in the block at a byte offset; empty when there is no such block.</summary>
    public IReadOnlyList<ObjectLink> At(long offset)
    {
        if (offset < BlockSize || offset % BlockSize != 0 || offset + BlockSize > _data.Length)
            return [];
        var o = (int)offset;
        if (BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(o)) != o)
            return [];   // a block starts with its own offset
        var count = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(o + 8));
        if (count < 0 || count > (BlockSize - BlockHeader) / EntrySize)
            return [];
        var links = new ObjectLink[count];
        for (var i = 0; i < count; i++)
        {
            var unit = _data.AsSpan(o + BlockHeader + i * EntrySize);
            var e = unit[8..];
            links[i] = new ObjectLink(
                BinaryPrimitives.ReadInt32LittleEndian(e),
                BinaryPrimitives.ReadInt32LittleEndian(e[4..]),
                BinaryPrimitives.ReadInt32LittleEndian(e[8..]),
                BinaryPrimitives.ReadInt32LittleEndian(e[12..]),
                BinaryPrimitives.ReadInt32LittleEndian(unit),
                BinaryPrimitives.ReadInt32LittleEndian(unit[4..]));
        }
        return links;
    }
}

/// <summary>Type numbers of the objects of a STEP 7 project, as tables and link files use them.</summary>
internal static class ObjectType
{
    public const int Project = 1122305;
    public const int Library = 1122306;
    public const int SourceFolder = 1122308;
    public const int StlSource = 1122309;
    public const int SclSource = 1122310;
    public const int GraphSource = 1122311;
    public const int SymbolTable = 1126401;
    public const int BlockFolder = 1138689;
    public const int S7Program = 1327361;
    public const int S7ProgramOnline = 1327363;
}
