using System.Buffers.Binary;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>An object reference of the hardware tables: object type and id. Ids count per type.</summary>
internal readonly record struct HwRef(int Type, int Id)
{
    public bool IsEmpty => Type == 0 && Id == 0;
}

/// <summary>A relation of a hardware object: relation number and the object it points to with that object's unit.</summary>
internal readonly record struct HwRelation(int Relation, HwRef Target, HwRef TargetUnit);

/// <summary>One address area of a module: start byte and length in bytes; length 0 is a diagnostic address.</summary>
internal readonly record struct HwAddress(HwRef Module, bool Output, int Start, int Length, int Flags);

/// <summary>One object of the hardware configuration (station, rack, module, submodule, DP master system, slave).</summary>
internal sealed class HwObject
{
    public HwRef Ref { get; init; }
    public HwRef Unit { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Number of the DP master or IO system (stored with an offset of 21), -1 for none.</summary>
    public int Subsystem { get; init; }
    /// <summary>Index of the rack, slave or device in the station or subsystem.</summary>
    public int SubStation { get; init; }
    public int Slot { get; init; }
    public int SubSlot { get; init; }
    /// <summary>5 station, 4 subsystem, 3 rack or slave, 2 module, 1 submodule, 0 helper objects.</summary>
    public int Level { get; init; }
    public string Folder { get; init; } = "";
    /// <summary>For a slave or module from a GSD or type file: the file and the entry in it, e.g. META\SI0001AX.200\16DI.</summary>
    public string ExternalType { get; init; } = "";
    public List<HwRelation> Relations { get; } = [];
    public Dictionary<int, string> Texts { get; } = [];
    public Dictionary<int, int> Numbers { get; } = [];
    public Dictionary<int, byte[]> Memos { get; } = [];

    public override string ToString() => $"{Name} ({Ref.Type}/{Ref.Id})";
}

/// <summary>The hardware configuration of a project: the tables of the folder hOmSave7, one subfolder per object
/// family (HOBJECT1 objects, HRELATI1 relations, HATTRIB1 texts, HATTARY1 number lists, HATTRME1 binary attributes,
/// HADDRES3 the address lists of a station).</summary>
internal sealed class HardwareTables
{
    /// <summary>The object's own text attribute that names its class in the catalog.</summary>
    public const int ClassAttribute = 4098;
    public const int CommentAttribute = 4101;

    public Dictionary<HwRef, HwObject> Objects { get; } = [];
    public List<HwAddress> Addresses { get; } = [];

    public static HardwareTables Read(string folder, Action<string, string> issue)
    {
        var result = new HardwareTables();
        foreach (var unit in Directory.EnumerateDirectories(folder).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = System.IO.Path.GetFileName(unit);
            var key = @"hOmSave7\" + name;
            try
            {
                result.ReadUnit(unit, name);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException)
            {
                issue(key, e.Message);
            }
        }
        return result;
    }

    private static DbfTable? Table(string folder, string file) =>
        ProjectFiles.Find(folder, file) is { } path ? DbfTable.Read(path) : null;

    private void ReadUnit(string folder, string name)
    {
        var objects = Table(folder, "HOBJECT1.DBF");
        if (objects is null)
            return;
        var byId = new Dictionary<int, HwObject>();
        var external = objects.HasField("CEXTTYPE");
        foreach (var r in objects.Records.Where(r => !r.Deleted))
        {
            var o = new HwObject
            {
                Ref = new HwRef(r.Int("OBJTYP"), r.Int("ID")),
                Unit = new HwRef(r.Int("UNITTYP"), r.Int("UNITID")),
                Name = r.Text("NAME").TrimEnd('\0', ' '),
                Subsystem = r.Int("DPSUBSN"),
                SubStation = r.Int("SUBSTATN"),
                Slot = r.Int("MODULN"),
                SubSlot = r.Int("SUBMODN"),
                Level = r.Int("OBJLEVEL"),
                Folder = name,
                ExternalType = external ? r.Text("CEXTTYPE") : "",
            };
            if (o.Ref.Type == 0)
                continue;
            Objects.TryAdd(o.Ref, o);
            byId.TryAdd(o.Ref.Id, o);
        }

        if (Table(folder, "HRELATI1.DBF") is { } relations)
            foreach (var r in relations.Records.Where(r => !r.Deleted))
                if (Objects.TryGetValue(new HwRef(r.Int("SOBJTYP"), r.Int("SOBJID")), out var o))
                    o.Relations.Add(new HwRelation(r.Int("RELID"), new HwRef(r.Int("TOBJTYP"), r.Int("TOBJID")), new HwRef(r.Int("TUNITTYP"), r.Int("TUNITID"))));

        if (Table(folder, "HATTRIB1.DBF") is { } texts)
            foreach (var r in texts.Records.Where(r => !r.Deleted))
                if (byId.TryGetValue(r.Int("IDA"), out var o))
                {
                    var value = r.Text("STRINGVAL").TrimEnd('\0', ' ');
                    if (value.Length > 0)
                        o.Texts.TryAdd(r.Int("ATTRIID"), value);
                    else if (r.Number("LONGVALUE") is { } number)
                        o.Numbers.TryAdd(r.Int("ATTRIID"), (int)number);
                }

        // a list of entries of 12 bytes: attribute number, format, value
        if (Table(folder, "HATTARY1.DBF") is { } lists)
            foreach (var r in lists.Records.Where(r => !r.Deleted))
                if (byId.TryGetValue(r.Int("IDY"), out var o) && r.Memo("MEMOAARRAY") is { } memo)
                {
                    var count = Math.Min(r.Int("COUNT"), memo.Length / 12);
                    for (var i = 0; i < count; i++)
                        o.Numbers.TryAdd(BinaryPrimitives.ReadInt32LittleEndian(memo.AsSpan(i * 12)),
                            BinaryPrimitives.ReadInt32LittleEndian(memo.AsSpan(i * 12 + 8)));
                }

        if (Table(folder, "HATTRME1.DBF") is { } binary)
            foreach (var r in binary.Records.Where(r => !r.Deleted))
                if (byId.TryGetValue(r.Int("IDM"), out var o) && r.Memo("MEMOARRAYM") is { } memo)
                    o.Memos.TryAdd(r.Int("ATTRIIDM"), memo);

        // the address lists of the station: entries of LISTLEN bytes with module, its unit, the station and the area
        if (Table(folder, "HADDRES3.DBF") is { } addresses)
            foreach (var r in addresses.Records.Where(r => !r.Deleted))
            {
                var length = r.Int("LISTLEN");
                if (length < 36 || r.Memo("MEMOARRAYA") is not { } memo)
                    continue;
                var output = r.Int("ADDRTYP") == 1;
                var count = Math.Min(r.Int("LISTCOUNT"), memo.Length / length);
                for (var i = 0; i < count; i++)
                {
                    var e = memo.AsSpan(i * length);
                    var module = new HwRef(BinaryPrimitives.ReadInt32LittleEndian(e), BinaryPrimitives.ReadInt32LittleEndian(e[4..]));
                    Addresses.Add(new HwAddress(module, output,
                        BinaryPrimitives.ReadUInt16LittleEndian(e[32..]),
                        BinaryPrimitives.ReadUInt16LittleEndian(e[34..]),
                        BinaryPrimitives.ReadUInt16LittleEndian(e[24..])));
                }
            }
    }

    /// <summary>The objects whose unit is the given object, in the order of their slot.</summary>
    public IEnumerable<HwObject> Children(HwRef unit) =>
        Objects.Values.Where(o => o.Unit == unit).OrderBy(o => o.SubStation).ThenBy(o => o.Slot).ThenBy(o => o.SubSlot).ThenBy(o => o.Ref.Id);

    public HwObject? Get(HwRef r) => Objects.GetValueOrDefault(r);
}
