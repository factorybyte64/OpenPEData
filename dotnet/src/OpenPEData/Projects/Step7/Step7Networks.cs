using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Step7;

/// <summary>The networks of a project as NetPro shows them: the subnets with the interfaces connected to them, and
/// the configured connections.</summary>
public sealed class Step7Networks
{
    internal Step7Networks() { }

    public IReadOnlyList<Step7Subnet> Subnets { get; internal init; } = [];
    public IReadOnlyList<Step7Connection> Connections { get; internal init; } = [];

    public JsonObject ToJson() => new()
    {
        ["subnets"] = new JsonArray([.. Subnets.Select(s => s.ToJson())]),
        ["connections"] = new JsonArray([.. Connections.Select(c => c.ToJson())]),
    };

    /// <summary>Subnets and connections as an indented text.</summary>
    public string ToText()
    {
        var text = new System.Text.StringBuilder();
        foreach (var subnet in Subnets)
        {
            text.Append(subnet.Name).Append("  ").Append(subnet.Kind);
            if (subnet.HighestAddress is { } h)
                text.Append("  highest address ").Append(h);
            text.Append('\n');
            foreach (var node in subnet.Nodes)
            {
                text.Append("  ").Append(node.Address);
                text.Append("  ").Append(node.Station).Append(" / ").Append(node.Module).Append('\n');
            }
        }
        if (Connections.Count > 0)
            text.Append("Connections\n");
        foreach (var c in Connections)
        {
            text.Append("  ").Append(c.Station).Append(" / ").Append(c.Module).Append("  ID ").Append(c.LocalIdText)
                .Append("  ").Append(c.Type).Append("  -> ");
            text.Append(c.PartnerStation.Length > 0 ? c.PartnerStation + " / " + c.PartnerModule : "unspecified");
            if (c.PartnerAddress is { } a)
                text.Append("  address ").Append(a);
            if (c.Active)
                text.Append("  active");
            text.Append('\n');
        }
        return text.ToString();
    }
}

/// <summary>An MPI, PROFIBUS or Industrial Ethernet subnet.</summary>
public sealed class Step7Subnet
{
    internal Step7Subnet() { }

    /// <summary>MPI, PROFIBUS or Industrial Ethernet.</summary>
    public string Kind { get; internal init; } = "";
    public string Name { get; internal init; } = "";
    /// <summary>The highest station address of an MPI or PROFIBUS subnet.</summary>
    public int? HighestAddress { get; internal init; }
    public IReadOnlyList<Step7Node> Nodes { get; internal init; } = [];

    public override string ToString() => Name;

    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["name"] = Name,
        ["highestAddress"] = HighestAddress,
        ["nodes"] = new JsonArray([.. Nodes.Select(n => n.ToJson())]),
    };
}

/// <summary>An interface of a module connected to a subnet.</summary>
public sealed class Step7Node
{
    internal Step7Node() { }

    public string Station { get; internal init; } = "";
    /// <summary>The module or submodule the interface belongs to.</summary>
    public string Module { get; internal init; } = "";
    /// <summary>The address as NetPro shows it: MPI or PROFIBUS address, IP address or MAC address.</summary>
    public string Address { get; internal init; } = "";
    public Step7Interface Interface { get; internal init; } = new();

    public override string ToString() => $"{Address} {Station} / {Module}";

    public JsonObject ToJson() => new()
    {
        ["station"] = Station,
        ["module"] = Module,
        ["address"] = Address,
        ["interface"] = Interface.ToJson(),
    };
}

/// <summary>A connection of the connection table of a CPU or CP.</summary>
public sealed class Step7Connection
{
    internal Step7Connection() { }

    /// <summary>S7 connection, FDL connection, ISO transport connection, FMS connection, ...</summary>
    public string Type { get; internal init; } = "";
    public string Name { get; internal init; } = "";
    public string Station { get; internal init; } = "";
    /// <summary>The module whose connection table holds the connection.</summary>
    public string Module { get; internal init; } = "";
    /// <summary>The local ID the program uses for the connection.</summary>
    public int LocalId { get; internal init; }
    /// <summary>The local ID as NetPro shows it, in hexadecimal digits.</summary>
    public string LocalIdText => LocalId.ToString("X", CultureInfo.InvariantCulture);
    /// <summary>Partner station and module; empty for an unspecified partner.</summary>
    public string PartnerStation { get; internal init; } = "";
    public string PartnerModule { get; internal init; } = "";
    /// <summary>The local ID of the connection at the partner.</summary>
    public int? PartnerId { get; internal init; }
    /// <summary>The PROFIBUS address of the partner of an FDL connection.</summary>
    public int? PartnerAddress { get; internal init; }
    /// <summary>This end establishes the connection.</summary>
    public bool Active { get; internal init; }
    public string Comment { get; internal init; } = "";

    public override string ToString() => $"{Station} {LocalIdText} {Type}";

    public JsonObject ToJson() => new()
    {
        ["type"] = Type,
        ["name"] = Name,
        ["station"] = Station,
        ["module"] = Module,
        ["localId"] = LocalId,
        ["partnerStation"] = PartnerStation,
        ["partnerModule"] = PartnerModule,
        ["partnerId"] = PartnerId,
        ["partnerAddress"] = PartnerAddress,
        ["active"] = Active,
        ["comment"] = Comment,
    };
}

/// <summary>A call of a communication block in a program and the connection it uses.</summary>
public sealed class Step7ConnectionUse
{
    internal Step7ConnectionUse() { }

    public string Program { get; internal init; } = "";
    /// <summary>The calling block, e.g. FC30.</summary>
    public string Block { get; internal init; } = "";
    /// <summary>The network of the call, counted from 1.</summary>
    public int Network { get; internal init; }
    /// <summary>The called block with its name, e.g. FC 5 (AG_SEND).</summary>
    public string Call { get; internal init; } = "";
    /// <summary>The actual parameter ID as written, e.g. 1 or W#16#1.</summary>
    public string Id { get; internal init; } = "";
    /// <summary>The actual parameter LADDR (address of the CP) as written; empty when the call has none.</summary>
    public string Address { get; internal init; } = "";
    /// <summary>The connection with this ID in the station of the CPU that runs the program; null when the ID is no
    /// constant or the station has no such connection.</summary>
    public Step7Connection? Connection { get; internal init; }

    public override string ToString() => $"{Program} {Block} network {Network}: {Call} ID {Id}";

    public JsonObject ToJson() => new()
    {
        ["program"] = Program,
        ["block"] = Block,
        ["network"] = Network,
        ["call"] = Call,
        ["id"] = Id,
        ["address"] = Address,
        ["connection"] = Connection is null ? null : new JsonObject
        {
            ["type"] = Connection.Type,
            ["station"] = Connection.Station,
            ["module"] = Connection.Module,
            ["localId"] = Connection.LocalId,
            ["partnerStation"] = Connection.PartnerStation,
            ["partnerModule"] = Connection.PartnerModule,
        },
    };
}
