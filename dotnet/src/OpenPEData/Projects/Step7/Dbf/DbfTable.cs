using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenPEData.Projects.Step7.Dbf;

/// <summary>One column of a table file.</summary>
internal sealed record DbfField(string Name, char Type, int Length, int Decimals, int Offset);

/// <summary>A table file of a STEP 7 project (.DBF, dBASE III and IV layout) with its memo file (.DBT) if it has one.
/// The whole table is read into memory; index files (.MDX) are not needed and not read.</summary>
internal sealed class DbfTable
{
    private readonly byte[] _data;
    private readonly int _headerLength;
    private readonly int _recordLength;
    private readonly Dictionary<string, DbfField> _byName;
    private readonly DbtFile? _memo;

    public string Path { get; }
    /// <summary>First byte of the file: 0x03 without memo file, 0x83 and 0x8B with one.</summary>
    public byte Version { get; }
    public IReadOnlyList<DbfField> Fields { get; }
    /// <summary>All records in file order, the ones marked as deleted included.</summary>
    public IReadOnlyList<DbfRecord> Records { get; }
    public Encoding TextEncoding { get; }

    private DbfTable(string path, byte[] data, DbtFile? memo, Encoding encoding)
    {
        Path = path;
        _data = data;
        _memo = memo;
        TextEncoding = encoding;
        if (data.Length < 33)
            throw new InvalidDataException($"{path}: too short for a table file ({data.Length} bytes)");
        Version = data[0];
        var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        _headerLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        _recordLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
        if (_headerLength < 33 || _headerLength > data.Length || _recordLength < 1 || count < 0)
            throw new InvalidDataException($"{path}: no table header (header {_headerLength}, record {_recordLength}, records {count})");

        var fields = new List<DbfField>();
        var offset = 1;   // byte 0 of a record is the deletion mark
        for (var o = 32; o + 32 <= _headerLength && data[o] != 0x0D; o += 32)
        {
            var nameEnd = Array.IndexOf(data, (byte)0, o, 11);
            var name = Encoding.ASCII.GetString(data, o, (nameEnd < 0 ? o + 11 : nameEnd) - o).Trim();
            var field = new DbfField(name, (char)data[o + 11], data[o + 16], data[o + 17], offset);
            fields.Add(field);
            offset += field.Length;
        }
        if (fields.Count == 0 || offset > _recordLength)
            throw new InvalidDataException($"{path}: columns need {offset} bytes, a record has {_recordLength}");
        Fields = fields;
        _byName = new Dictionary<string, DbfField>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
            _byName.TryAdd(f.Name, f);

        // a file that was cut off still gives the records that are complete
        var present = Math.Min(count, (data.Length - _headerLength) / _recordLength);
        var records = new DbfRecord[present];
        for (var i = 0; i < present; i++)
            records[i] = new DbfRecord(this, i);
        Records = records;
    }

    /// <summary>Reads a table and, if the table has memo columns, the .DBT next to it.</summary>
    public static DbfTable Read(string path, Encoding? encoding = null)
    {
        var data = SharedFile.ReadAllBytes(path);
        DbtFile? memo = null;
        if (data.Length > 0 && (data[0] & 0x80) != 0)
        {
            var dbt = FindMemoFile(path);
            if (dbt is not null)
                memo = new DbtFile(dbt, SharedFile.ReadAllBytes(dbt), dBase4: (data[0] & 0x08) != 0);
        }
        return new DbfTable(path, data, memo, encoding ?? Ansi.Default);
    }

    /// <summary>The memo file of a table; its name may differ in case on a file system that tells case apart.</summary>
    private static string? FindMemoFile(string dbfPath)
    {
        var direct = System.IO.Path.ChangeExtension(dbfPath, ".DBT");
        if (File.Exists(direct))
            return direct;
        var dir = System.IO.Path.GetDirectoryName(dbfPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return null;
        var wanted = System.IO.Path.GetFileNameWithoutExtension(dbfPath) + ".dbt";
        return Directory.EnumerateFiles(dir).FirstOrDefault(f => string.Equals(System.IO.Path.GetFileName(f), wanted, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasField(string name) => _byName.ContainsKey(name);

    internal DbfField Field(string name) =>
        _byName.TryGetValue(name, out var f) ? f : throw new InvalidDataException($"{Path}: no column {name}");

    internal ReadOnlySpan<byte> Raw(int record, DbfField field) =>
        _data.AsSpan(_headerLength + record * _recordLength + field.Offset, field.Length);

    internal bool IsDeleted(int record) => _data[_headerLength + record * _recordLength] == (byte)'*';

    internal byte[]? Memo(int block) => _memo?.Read(block);
}

/// <summary>One record of a <see cref="DbfTable"/>.</summary>
internal sealed class DbfRecord(DbfTable table, int index)
{
    public int Index => index;
    public DbfTable Table => table;
    /// <summary>The record is marked as deleted; STEP 7 leaves such records in the file until it reorganizes the project.</summary>
    public bool Deleted => table.IsDeleted(index);

    /// <summary>The bytes of a column as they are in the file.</summary>
    public byte[] Bytes(string field) => table.Raw(index, table.Field(field)).ToArray();

    /// <summary>A column as text, without the padding.</summary>
    public string Text(string field)
    {
        var raw = table.Raw(index, table.Field(field));
        var end = raw.IndexOf((byte)0);
        return table.TextEncoding.GetString(end < 0 ? raw : raw[..end]).Trim(' ');
    }

    /// <summary>A numeric column; null when it is empty or holds no number.</summary>
    public long? Number(string field)
    {
        var text = Encoding.ASCII.GetString(table.Raw(index, table.Field(field))).Trim(' ', '\0');
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
            return n;
        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : null;
    }

    /// <summary>A numeric column, 0 when it is empty.</summary>
    public int Int(string field) => (int)(Number(field) ?? 0);

    /// <summary>The content of a memo column; null when the column points to no block or the table has no memo file.</summary>
    public byte[]? Memo(string field)
    {
        var block = Number(field);
        return block is > 0 and <= int.MaxValue ? table.Memo((int)block) : null;
    }
}

/// <summary>A memo file (.DBT). dBASE IV: blocks of the size given in the header, each entry starts with FF FF 08 00 and
/// its length. dBASE III: blocks of 512 bytes, an entry ends at 1A 1A.</summary>
internal sealed class DbtFile
{
    private readonly byte[] _data;
    private readonly bool _dBase4;
    private readonly int _blockSize;

    public string Path { get; }

    public DbtFile(string path, byte[] data, bool dBase4)
    {
        Path = path;
        _data = data;
        _dBase4 = dBase4;
        _blockSize = 512;
        if (dBase4 && data.Length >= 22)
        {
            var size = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(20));
            if (size > 0)
                _blockSize = size;
        }
    }

    public byte[]? Read(int block)
    {
        var start = (long)block * _blockSize;
        if (block < 1 || start + 8 > _data.Length)
            return null;
        var o = (int)start;
        if (_dBase4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(o)) != 0x0008FFFF)
                return null;
            var length = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(o + 4)) - 8;
            if (length < 0 || (long)o + 8 + length > _data.Length)
                return null;
            return _data.AsSpan(o + 8, length).ToArray();
        }
        var end = o;
        while (end < _data.Length && !(_data[end] == 0x1A && (end + 1 >= _data.Length || _data[end + 1] == 0x1A)))
            end++;
        return _data.AsSpan(o, end - o).ToArray();
    }
}

/// <summary>The text encoding of STEP 7 project files where the project names no other one.</summary>
internal static class Ansi
{
    public static readonly Encoding Default = Create();

    private static Encoding Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }
}

/// <summary>Reads files that another program, e.g. STEP 7 with the project open, may have open for writing.</summary>
internal static class SharedFile
{
    public static byte[] ReadAllBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }
}