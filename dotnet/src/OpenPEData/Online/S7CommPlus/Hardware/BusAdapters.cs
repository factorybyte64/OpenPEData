using System.Globalization;
using System.Text.RegularExpressions;
using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The bus adapter of an ET 200SP interface. It is no object of the CPU: its type is a property of the interface, its identification data
/// are stored with the first port. The CPU holds neither its name nor its comment.
/// </summary>
internal static class BusAdapters
{
    const ulong Adapter = 47;

    static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["6AG1 193-6AF00-7AA0"] = "BA 2xFC SIPLUS",
        ["6AG1 193-6AG00-2AA0"] = "BA 2xLC SIPLUS",
        ["6AG1 193-6AG20-2AA0"] = "BA LC/RJ45 SIPLUS",
        ["6AG1 193-6AG50-2AA0"] = "BA 2xLC-LD SIPLUS",
        ["6AG1 193-6AM00-7AA0"] = "BA 2xM12 SIPLUS",
        ["6AG1 193-6AP00-2AA0"] = "BA 2xSCRJ SIPLUS",
        ["6AG1 193-6AR00-7AA0"] = "BA 2xRJ45 SIPLUS",
        ["6AG2 193-6AF00-4AA0"] = "BA 2xFC SIPLUS RAIL",
        ["6AG2 193-6AM00-4AA0"] = "BA 2xM12 SIPLUS RAIL",
        ["6AG2 193-6AR00-4AA0"] = "BA 2xRJ45 SIPLUS RAIL",
        ["6DL1 193-6AG00-0AA0"] = "BA 2xLC",
        ["6DL1 193-6AG20-0AA0"] = "BA LCxRJ45",
        ["6DL1 193-6AG40-0AA0"] = "BA LCxFC",
        ["6ES7 193-6AF00-0AA0"] = "BA 2xFC",
        ["6ES7 193-6AG00-0AA0"] = "BA 2xLC",
        ["6ES7 193-6AG20-0AA0"] = "BA LC/RJ45",
        ["6ES7 193-6AG40-0AA0"] = "BA LC/FC",
        ["6ES7 193-6AG50-0AA0"] = "BA 2xLC-LD",
        ["6ES7 193-6AG60-0AA0"] = "BA LC-LD/RJ45",
        ["6ES7 193-6AG70-0AA0"] = "BA LC-LD/M12",
        ["6ES7 193-6AM00-0AA0"] = "BA 2xM12",
        ["6ES7 193-6AP00-0AA0"] = "BA 2xSCRJ",
        ["6ES7 193-6AP20-0AA0"] = "BA SCRJ/RJ45",
        ["6ES7 193-6AP40-0AA0"] = "BA SCRJ/FC",
        ["6ES7 193-6AR00-0AA0"] = "BA 2xRJ45",
    };

    /// <summary>The bus adapters with their ports as submodules, one for two ports; none when the interface has ports of its own.</summary>
    public static List<HardwareModule> Find(PObject networkInterface, IEnumerable<PObject> portObjects, IReadOnlyList<HardwareModule> ports)
    {
        const int SubSlot = 0x807F, PortsPerAdapter = 2;
        var properties = HardwareObject.Properties(networkInterface.Bytes(Ids.SubmoduleProperties));
        // a number, then slot and type of each adapter
        string[] parts = (properties.GetValueOrDefault(Adapter) ?? properties.GetValueOrDefault(HardwareObject.Extended | Adapter))?.Split(';') ?? [];
        var result = new List<HardwareModule>();
        for (int at = 1; at + 1 < parts.Length; at += 2)
        {
            if (!int.TryParse(parts[at], NumberStyles.None, CultureInfo.InvariantCulture, out int slot) || ArticleNumber.Match(parts[at + 1]) is not { Success: true } m) return [];
            int index = result.Count;
            bool single = parts.Length == 3;
            bool IsOwn(int subSlot) => single || ((subSlot & 0xFF) - 1) / PortsPerAdapter == index;
            string order = $"{m.Groups[1].Value} {m.Groups[2].Value}";
            var parameters = new List<HardwareParameter>();
            foreach (var port in portObjects.Where(p => IsOwn((int)(p.Member(Ids.Position, Ids.PositionSubSlot) ?? 0)))) SettingRecords.Identification(port, parameters);
            string name = Names.GetValueOrDefault(order, "BusAdapter");
            result.Add(new()
            {
                Name = name,
                TypeName = name,
                OrderNumber = order,
                Slot = slot,
                SubSlot = SubSlot,
                Position = parts[at],
                Parameters = parameters,
                Submodules = [.. ports.Where(p => IsOwn(p.SubSlot))],
            });
        }
        return result;
    }

    static readonly Regex ArticleNumber = new("MDD_(6[A-Z0-9]{3})[- _]([0-9]{3}-[A-Z0-9]{5}-[A-Z0-9]{4})", RegexOptions.CultureInvariant);
}
