using System.Buffers.Binary;
using System.Text;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>The small file in the root of a project folder that makes it a project (.s7p) or a library (.s7l): name,
/// identifier, type number and the two time stamps.</summary>
internal sealed class ProjectFile
{
    public string Name { get; private init; } = "";
    public Guid? Id { get; private init; }
    public bool IsLibrary { get; private init; }
    public DateTime? Created { get; private init; }
    public DateTime? Modified { get; private init; }

    public static ProjectFile Read(string path)
    {
        var data = SharedFile.ReadAllBytes(path);
        // four zero bytes, then the name with its length in one byte
        if (data.Length < 6 || data[4] == 0 || 5 + data[4] > data.Length)
            throw new InvalidDataException($"{path}: no project file");
        var name = Ansi.Default.GetString(data, 5, data[4]).Trim();

        Guid? id = null;
        var text = Encoding.Latin1.GetString(data);
        var open = text.IndexOf('{');
        if (open >= 0 && open + 38 <= text.Length && Guid.TryParse(text.AsSpan(open, 38), out var g))
            id = g;

        // the type number (project or library) is followed by the time stamps of creation and last change
        DateTime? created = null, modified = null;
        var library = string.Equals(System.IO.Path.GetExtension(path), ".s7l", StringComparison.OrdinalIgnoreCase);
        for (var o = 5 + data[4]; o + 16 <= data.Length; o++)
        {
            var type = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o));
            if (type != ObjectType.Project && type != ObjectType.Library)
                continue;
            created = Step7Time.Read(data.AsSpan(o + 4, 6));
            modified = Step7Time.Read(data.AsSpan(o + 10, 6));
            if (created is null && modified is null)
                continue;
            library = type == ObjectType.Library;
            break;
        }
        return new ProjectFile { Name = name, Id = id, IsLibrary = library, Created = created, Modified = modified };
    }
}

/// <summary>Time stamps of STEP 7: milliseconds of the day (4 bytes) and days since 1984-01-01 (2 bytes), big endian.</summary>
internal static class Step7Time
{
    private static readonly DateTime Epoch = new(1984, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    /// <summary>The time stamp in 6 bytes; null when they are all zero or hold no time of day.</summary>
    public static DateTime? Read(ReadOnlySpan<byte> six)
    {
        if (six.Length < 6)
            return null;
        var ms = BinaryPrimitives.ReadUInt32BigEndian(six);
        var days = BinaryPrimitives.ReadUInt16BigEndian(six[4..]);
        if ((ms == 0 && days == 0) || ms >= 86_400_000)
            return null;
        return Epoch.AddDays(days).AddMilliseconds(ms);
    }
}
