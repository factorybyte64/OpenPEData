using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Finds the calls of the communication blocks and the connection each call addresses by its ID.</summary>
internal static class ConnectionUses
{
    /// <summary>The communication blocks by name: the system function blocks of the S7-400 by number, the blocks of
    /// the standard library by the name in their header.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "AG_SEND", "AG_RECV", "AG_LSEND", "AG_LRECV", "AG_SSEND", "AG_SRECV",
        "BSEND", "BRCV", "USEND", "URCV", "PUT", "GET",
    };

    private static readonly Dictionary<int, string> SystemBlocks = new()
    {
        [8] = "USEND", [9] = "URCV", [12] = "BSEND", [13] = "BRCV", [14] = "GET", [15] = "PUT",
    };

    private static readonly Regex CallTargetPattern = new(@"^(FC|FB|SFB)\s*(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex ParameterPattern = new(@"^(\w+)\s*:=\s*(.*)$", RegexOptions.CultureInvariant);

    public static List<Step7ConnectionUse> Find(Step7ProjectContent content, Step7Hardware hardware, Step7Networks networks)
    {
        // The station of each program: the station of the CPU the program belongs to.
        var stations = new Dictionary<int, string>();
        foreach (var st in hardware.Stations)
            foreach (var m in st.AllModules().Where(m => m.ProgramId > 0))
                stations.TryAdd(m.ProgramId, st.Name);
        var uses = new List<Step7ConnectionUse>();
        foreach (var program in content.Programs)
        {
            var headers = program.Blocks.Where(b => b.HeaderName.Length > 0)
                .GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().HeaderName, StringComparer.OrdinalIgnoreCase);
            var station = stations.GetValueOrDefault(program.Id);
            foreach (var block in program.Blocks)
                foreach (var network in block.Networks)
                    for (var i = 0; i < network.Lines.Count; i++)
                    {
                        var line = network.Lines[i];
                        if (!line.Operation.StartsWith("CALL", StringComparison.OrdinalIgnoreCase) ||
                            CallTargetPattern.Match(line.Operand) is not { Success: true } target)
                            continue;
                        var type = target.Groups[1].Value;
                        var number = int.Parse(target.Groups[2].Value, CultureInfo.InvariantCulture);
                        var name = type == "SFB" ? SystemBlocks.GetValueOrDefault(number) : headers.GetValueOrDefault(type + number);
                        if (name is null || !Names.Contains(name))
                            continue;
                        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (var j = i + 1; j < network.Lines.Count && network.Lines[j].Operation.Length == 0; j++)
                            if (ParameterPattern.Match(network.Lines[j].Operand) is { Success: true } p)
                                parameters[p.Groups[1].Value] = p.Groups[2].Value.Trim();
                        if (!parameters.TryGetValue("ID", out var id))
                            continue;
                        uses.Add(new Step7ConnectionUse
                        {
                            Program = program.Name,
                            Block = block.Name,
                            Network = network.Number,
                            Call = $"{type} {number} ({name.ToUpperInvariant()})",
                            Id = id,
                            Address = parameters.GetValueOrDefault("LADDR") ?? "",
                            Connection = station is null || Constant(id) is not { } value ? null : Match(networks, station, value),
                        });
                    }
        }
        return uses;
    }

    /// <summary>The connection of the station with the ID: an S7 connection by its local ID; a connection of a CP
    /// (FDL, ISO transport, ISO-on-TCP, TCP, UDP) by the upper 16 bits of its local ID, which is the ID of the block
    /// parameters (NetPro shows 0001 A000 for ID 1).</summary>
    private static Step7Connection? Match(Step7Networks networks, string station, int id)
    {
        var candidates = networks.Connections.Where(c => c.Station == station &&
            (c.Type == "S7 connection" ? c.LocalId == id : c.LocalId >> 16 == id)).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// <summary>A constant ID: decimal, W#16#.. or 16#...</summary>
    private static int? Constant(string text)
    {
        var t = text.Trim();
        var hex = t.StartsWith("W#16#", StringComparison.OrdinalIgnoreCase) ? t[5..]
            : t.StartsWith("16#", StringComparison.Ordinal) ? t[3..] : null;
        if (hex is not null)
            return int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
        return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
