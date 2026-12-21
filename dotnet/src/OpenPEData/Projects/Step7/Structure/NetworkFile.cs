using System.Buffers.Binary;
using OpenPEData.Projects.Step7.Dbf;
using System.Text;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>One object of the network file: a subnet, a node (the connection of an interface to a subnet) or a
/// station, with its attributes by name.</summary>
internal sealed class NetObject
{
    public HwRef Ref { get; init; }
    public Dictionary<string, NetValue> Attributes { get; } = new(StringComparer.Ordinal);

    public string Text(string name) => Attributes.TryGetValue(name, out var v) ? v.Text : "";
    public int? Byte(string name) => Attributes.TryGetValue(name, out var v) && v.Raw.Length > 0 ? v.Raw[0] : null;
    public int? Int(string name) =>
        Attributes.TryGetValue(name, out var v) && v.Raw.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(v.Raw) : null;
}

/// <summary>The value of an attribute: its first bytes and, read as a string with a length byte, its text.</summary>
internal readonly record struct NetValue(byte[] Raw, string Text);

/// <summary>The network file of a project (S7Netze\S7NONFGX.tab): the subnets of NetPro and the nodes on them,
/// serialized object by object. An object starts with its class (a new class: FF FF, schema, length, name; a class
/// seen before: a reference with the bit 0x8000), then type number and id. Its attributes follow, each as id (twice),
/// name with a length byte, ten bytes of flags and the value; a byte value is its first byte, a text a length byte and
/// the characters.</summary>
internal sealed class NetworkFile
{
    public const int MpiSubnet = 1331457;
    public const int ProfibusSubnet = 1331458;
    public const int EthernetSubnet = 1331459;
    public const int MpiNode = 1331713;
    public const int ProfibusNode = 1331714;
    public const int EthernetNode = 1331715;

    public List<NetObject> Objects { get; } = [];
    /// <summary>The subnets a module (or submodule) is connected to, from the link file next to the network file
    /// (S7NONFGX.lnk): a block per node with the module (relation 65) and the subnet (relation 9).</summary>
    public List<(HwRef Module, HwRef Subnet)> Links { get; } = [];

    private const int ModuleRelation = 65;
    private const int SubnetRelation = 9;

    public static bool IsSubnet(int type) => type is >= 1331457 and < 1331713;
    public static bool IsNode(int type) => type is >= 1331713 and < 1331969;

    /// <summary>Attribute ids with the name the library uses for them. A file names an attribute where it first stores
    /// it and later gives only the id; some ids have other names in older files.</summary>
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x835] = "HIGHEST_ADR", [0x899] = "HIGHEST_ADR",
        [0x836] = "TS_ADR", [0x89A] = "TS_ADR",
        [0x838] = "Baudrate", [0x89C] = "Baudrate",
        [0xFA2] = "H1 Adresse",
        [0xFDF] = "IP-Aktiv Flag",
        [0xFE0] = "IP-Adresse",
        [0xFE3] = "IP-Defaultrouter",
        [0xFE5] = "IP-Subnetzmaske",
        [0xFE8] = "IP-Router Unterstuetzung",
        [0x1001] = "ObjName",
        [0x1006] = "Comment",
        [0xA001] = "Netz-Id",
        [0xB003] = "Rack",
        [0xB004] = "Slot",
        [0xB007] = "Submodul",
        [0xB008] = "Stationstyp",
        [0xB00B] = "LOC_SUBNET_NB",
    };

    public static NetworkFile Read(string path)
    {
        var data = SharedFile.ReadAllBytes(path);
        // first the names the file gives, then the objects with their attributes
        var names = new Dictionary<int, string>(Names);
        for (var o = 0; o + 10 <= data.Length; o++)
            if (Attribute(data, o, null) is { } named && named.Name.Length > 0)
                names.TryAdd(named.Id, named.Name);
        var file = new NetworkFile();
        var lnk = System.IO.Path.ChangeExtension(path, ".lnk");
        if (File.Exists(lnk))
            foreach (var block in LinkFile.Read(lnk).All())
                foreach (var module in block.Where(l => l.Relation == ModuleRelation))
                    foreach (var subnet in block.Where(l => l.Relation == SubnetRelation && IsSubnet(l.TargetType)))
                        file.Links.Add((new HwRef(module.TargetType, module.TargetId), new HwRef(subnet.TargetType, subnet.TargetId)));
        NetObject? current = null;
        for (var o = 0; o + 10 <= data.Length; o++)
        {
            if (Header(data, o) is { } header)
            {
                current = new NetObject { Ref = header.Ref };
                file.Objects.Add(current);
                o = header.End - 1;
                continue;
            }
            if (current is null || Attribute(data, o, names) is not { } a)
                continue;
            current.Attributes.TryAdd(names.GetValueOrDefault(a.Id, a.Name), a.Value);
            o = a.ValueStart - 1;
        }
        return file;
    }

    private static bool Known(int type) =>
        type is >= 0x145000 and < 0x146000 or >= 0x141000 and < 0x142000;

    /// <summary>An object header at o: class tag, type and id.</summary>
    private static (HwRef Ref, int End)? Header(byte[] d, int o)
    {
        int p;
        if (d[o] == 0xFF && d[o + 1] == 0xFF)
        {
            // new class: schema, length of the name, name
            if (o + 6 > d.Length)
                return null;
            var length = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 4));
            if (length is 0 or > 40 || o + 6 + length + 8 > d.Length)
                return null;
            for (var i = 0; i < length; i++)
                if (!IsNameChar(d[o + 6 + i]))
                    return null;
            p = o + 6 + length;
        }
        else if ((d[o + 1] & 0x80) != 0 && d[o + 1] < 0x90 && (d[o] | d[o + 1] << 8) != 0x8000)
            p = o + 2;
        else
            return null;
        if (p + 8 > d.Length)
            return null;
        var type = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p));
        var id = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p + 4));
        if (!Known(type) || id is <= 0 or > 1_000_000)
            return null;
        return (new HwRef(type, id), p + 8);
    }

    private static bool IsNameChar(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or (byte)'_';

    /// <summary>An attribute at o: id twice, name (empty when the file named the attribute before), flags, value. Without
    /// a name it is taken only for an id of <paramref name="known"/>.</summary>
    private static (int Id, string Name, NetValue Value, int ValueStart)? Attribute(byte[] d, int o, Dictionary<int, string>? known)
    {
        if (o + 9 > d.Length || d[o + 2] != 0 || d[o + 3] != 0 || d[o + 6] != 0 || d[o + 7] != 0)
            return null;
        if (d[o] != d[o + 4] || d[o + 1] != d[o + 5] || (d[o] == 0 && d[o + 1] == 0))
            return null;
        var id = d[o] | d[o + 1] << 8;
        int length = d[o + 8];
        if (length > 64 || o + 9 + length + 10 > d.Length || (length == 0 && known?.ContainsKey(id) != true))
            return null;
        for (var i = 0; i < length; i++)
            if (d[o + 9 + i] is < 0x20 or > 0x7E)
                return null;
        var name = Encoding.ASCII.GetString(d, o + 9, length);
        var start = o + 9 + length + 10;
        var raw = d.AsSpan(start, Math.Min(8, d.Length - start)).ToArray();
        var text = "";
        int textLength = d[start];
        if (textLength > 0 && start + 1 + textLength <= d.Length)
        {
            var ok = true;
            for (var i = 0; i < textLength && ok; i++)
                ok = d[start + 1 + i] >= 0x20;
            if (ok)
                text = Ansi.Default.GetString(d, start + 1, textLength);
        }
        return (id, name, new NetValue(raw, text), start);
    }
}
