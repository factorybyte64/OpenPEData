using System.Globalization;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>The networks of NetPro: subnets with their nodes from the network file, connections from the connection
/// tables (folder conn: a connection list per CPU or CP in VERBTAB, S7 connections in CO_&lt;list&gt;\HOMOVERB, the
/// connections of a CP by protocol in S7WN&lt;protocol&gt;\&lt;protocol&gt;VERB).</summary>
internal sealed partial class HardwareBuilder
{
    /// <summary>The link of a connection list to the module that holds it.</summary>
    private const int ListOwnerRelation = 53;
    /// <summary>The link of an S7 connection to the connection at the partner.</summary>
    private const int PartnerConnectionRelation = 62;

    private static readonly Dictionary<string, string> Protocols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FDL"] = "FDL connection",
        ["ISO"] = "ISO transport connection",
        ["FMS"] = "FMS connection",
        ["TCP"] = "TCP connection",
        ["UDP"] = "UDP connection",
        ["IPT"] = "ISO-on-TCP connection",
        ["RFC"] = "ISO-on-TCP connection",
        ["MAIL"] = "E-mail connection",
    };

    public Step7Networks BuildNetworks(string projectFolder, Action<string, string> issue)
    {
        var subnets = new List<Step7Subnet>();
        foreach (var subnet in _subnets.Values.OrderBy(s => s.Ref.Type).ThenBy(s => s.Text("ObjName"), StringComparer.CurrentCultureIgnoreCase))
        {
            var nodes = new List<Step7Node>();
            foreach (var node in _nodes.Values.Where(n => Subnet(n) == subnet))
            {
                if (!_owners.TryGetValue(node.Ref, out var owner))
                    continue;
                var i = Interface(node);
                nodes.Add(new Step7Node
                {
                    Station = StationOf(owner)?.Name ?? "",
                    Module = ModuleName(owner),
                    Address = i.Address?.ToString(CultureInfo.InvariantCulture) ?? (i.IpAddress.Length > 0 ? i.IpAddress : i.MacAddress),
                    Interface = i,
                });
            }
            subnets.Add(new Step7Subnet
            {
                Kind = subnet.Ref.Type switch
                {
                    NetworkFile.MpiSubnet => "MPI",
                    NetworkFile.ProfibusSubnet => "PROFIBUS",
                    NetworkFile.EthernetSubnet => "Industrial Ethernet",
                    _ => "",
                },
                Name = subnet.Text("ObjName"),
                HighestAddress = subnet.Ref.Type == NetworkFile.EthernetSubnet ? null : subnet.Byte("HIGHEST_ADR"),
                Nodes = [.. nodes.OrderBy(n => n.Interface.Address ?? int.MaxValue).ThenBy(n => n.Address, StringComparer.Ordinal)
                    .ThenBy(n => n.Station, StringComparer.CurrentCultureIgnoreCase)],
            });
        }
        return new Step7Networks { Subnets = subnets, Connections = Connections(projectFolder, issue) };
    }

    /// <summary>The station an object belongs to.</summary>
    private HwObject? StationOf(HwObject o)
    {
        for (var depth = 0; depth < 10; depth++)
        {
            if (IsStation(o))
                return o;
            if (_tables.Get(o.Unit) is not { } parent)
                return null;
            o = parent;
        }
        return null;
    }

    /// <summary>The module an interface belongs to, as NetPro names it: a DP slave or IO device by its own name.</summary>
    private string ModuleName(HwObject o)
    {
        for (var (x, depth) = (o, 0); depth < 4 && x is not null; (x, depth) = (_tables.Get(x.Unit), depth + 1))
            if (x.Level == 3 && _tables.Get(x.Unit) is { Level: 4 })
                return x.Memos.TryGetValue(DeviceNameAttribute, out var name) && Text(name) is { Length: > 0 } text ? text : x.Name;
        return o.Level == 1 && _tables.Get(o.Unit) is { Level: 2 } module ? module.Name : o.Name;
    }

    private List<Step7Connection> Connections(string projectFolder, Action<string, string> issue)
    {
        var result = new List<Step7Connection>();
        if (ProjectFiles.Find(projectFolder, "conn") is not { } folder)
            return result;
        try
        {
            // the connection lists and the modules that hold them
            var lists = new Dictionary<int, HwObject>();
            if (ProjectFiles.Find(folder, "VERBTAB.DBF") is { } table && ProjectFiles.Find(folder, "LINKVL.dbf") is { } links)
            {
                var linkFile = LinkFile.Read(links);
                foreach (var row in DbfTable.Read(table).Records.Where(r => !r.Deleted))
                    foreach (var link in linkFile.At(row.Int("LINKID")).Where(l => l.Relation == ListOwnerRelation))
                        if (_tables.Get(new HwRef(link.TargetType, link.TargetId)) is { } module)
                            lists[row.Int("ID")] = module;
            }
            result.AddRange(S7Connections(folder, lists));
            foreach (var protocol in Directory.EnumerateDirectories(folder, "S7WN*"))
                result.AddRange(ProtocolConnections(protocol, lists));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            issue("conn", e.Message);
        }
        return [.. result.OrderBy(c => c.Station, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Module, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.LocalId).ThenBy(c => c.Type, StringComparer.Ordinal)];
    }

    /// <summary>The S7 connections: one folder CO_&lt;list&gt; per connection list.</summary>
    private IEnumerable<Step7Connection> S7Connections(string folder, Dictionary<int, HwObject> lists)
    {
        var rows = new Dictionary<(int List, int Id), (DbfRecord Row, IReadOnlyList<ObjectLink> Links)>();
        foreach (var list in Directory.EnumerateDirectories(folder, "CO_*"))
        {
            if (!int.TryParse(Path.GetFileName(list)[3..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var listId) ||
                ProjectFiles.Find(list, "HOMOVERB.DBF") is not { } table)
                continue;
            var linkFile = ProjectFiles.Find(list, "HOMOLINK.dbf") is { } l ? LinkFile.Read(l) : null;
            foreach (var row in DbfTable.Read(table).Records.Where(r => !r.Deleted))
                rows[(listId, row.Int("ID"))] = (row, linkFile?.At(row.Int("LINKID")) ?? []);
        }
        foreach (var ((list, _), (row, links)) in rows)
        {
            var partner = links.FirstOrDefault(l => l.Relation == PartnerConnectionRelation);
            var other = partner.Relation == 0 ? (DbfRecord?)null : rows.GetValueOrDefault((partner.UnitId, partner.TargetId)).Row;
            yield return Connection("S7 connection", row, lists.GetValueOrDefault(list),
                partner.Relation == 0 ? null : lists.GetValueOrDefault(partner.UnitId), other?.Int("LOCALID"), null,
                active: row.Int("AUFBAU") == 1);
        }
    }

    /// <summary>The connections of a CP by protocol: a table &lt;protocol&gt;VERB.DBF, each row with its list (UNITID)
    /// and the partner connection (C2C_TOI in the list C2C_TUI).</summary>
    private IEnumerable<Step7Connection> ProtocolConnections(string folder, Dictionary<int, HwObject> lists)
    {
        var protocol = Path.GetFileName(folder)[4..];
        if (ProjectFiles.Find(folder, protocol + "VERB.DBF") is not { } file)
            yield break;
        var type = Protocols.GetValueOrDefault(protocol, protocol + " connection");
        var rows = DbfTable.Read(file).Records.Where(r => !r.Deleted).ToList();
        var byId = rows.GroupBy(r => r.Int("ID")).ToDictionary(g => g.Key, g => g.First());
        var table = rows.FirstOrDefault()?.Table;
        var hasAddress = table?.HasField("REM_L2_ADR") == true;
        var hasPartner = table?.HasField("C2C_TOI") == true;
        foreach (var row in rows)
        {
            var partnerId = hasPartner ? row.Int("C2C_TOI") : 0;
            var partner = partnerId > 0 ? byId.GetValueOrDefault(partnerId) : null;
            yield return Connection(type, row, lists.GetValueOrDefault(row.Int("UNITID")),
                partner is null ? null : lists.GetValueOrDefault(row.Int("C2C_TUI")), partner?.Int("LOCALID"),
                hasAddress && type == "FDL connection" ? row.Int("REM_L2_ADR") : null, active: row.Int("AUFBAU") == 1);
        }
    }

    private Step7Connection Connection(string type, DbfRecord row, HwObject? module, HwObject? partner, int? partnerId,
        int? partnerAddress, bool active) => new()
    {
        Type = type,
        Name = Clean(row.Text("NAME")),
        Station = module is null ? "" : StationOf(module)?.Name ?? "",
        Module = module?.Name ?? "",
        LocalId = row.Int("LOCALID"),
        PartnerStation = partner is null ? "" : StationOf(partner)?.Name ?? "",
        PartnerModule = partner?.Name ?? "",
        PartnerId = partnerId,
        PartnerAddress = partnerAddress,
        Active = active,
        Comment = row.Table.HasField("COMMENT") ? Clean(row.Text("COMMENT")) : "",
    };

    /// <summary>A text column without the fill bytes (0xCD) NetPro leaves after the text.</summary>
    private static string Clean(string text) => text.Split('\u00CD')[0].Trim();
}
