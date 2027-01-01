using System.Globalization;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// Length of the cable or signal delay between two ports. The CPU holds the sum of the delay of the cable, of the sending port and of the
/// receiving port; the resource <c>port-delays.txt</c> lists the delays of the ports in nanoseconds.
/// </summary>
internal static class PortDelays
{
    const string LineDelay = "MonitoredLineDelay", Selection = "SignalDelaySelection", Length = "CableLength", Group = "Port options";
    const string Time = "SignalDelayTime";
    const int NanosecondsPerMeter = 6;

    static readonly Lazy<Dictionary<string, (int Send, int Receive)>> All = new(Load);

    /// <summary>The configuration with the cable length or the signal delay of every port whose device and partner are both in the table.</summary>
    /// <param name="c">The configuration.</param>
    /// <param name="partners">The port and the PROFINET device name of the partner for the hardware identifier of a port.</param>
    /// <param name="oneSided">The ports whose partner does not tell of the link.</param>
    public static HardwareConfiguration WithCables(HardwareConfiguration c, IReadOnlyDictionary<int, (string Port, string Station)> partners, IReadOnlySet<int>? oneSided = null)
    {
        var stations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // PROFINET device name -> type
        foreach (var m in c.Modules)
            foreach (var part in m.WithSubmodules())
                if (part.Network is { DeviceName.Length: > 0 } network) stations[network.DeviceName] = Type(m);
        foreach (var d in c.IoSystems.SelectMany(s => s.Devices))
            if (d.Network.DeviceName.Length > 0 && d.Modules.Count > 0) stations[d.Network.DeviceName] = Type(d.Modules[0]);
        // the setting needs both ports; the CPU keeps the delay of the default length where the partner does not have it
        var with = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in c.Modules)
            if (HasSelection(m)) with.UnionWith(m.WithSubmodules().Select(p => p.Network?.DeviceName ?? ""));
        with.UnionWith(c.IoSystems.SelectMany(s => s.Devices).Where(d => d.Modules.Any(HasSelection)).Select(d => d.Network.DeviceName));
        // a port connected to an interface without a device name in the project has no partner by name: only the other side tells of the link
        var unnamed = new Dictionary<(string Station, string Port), (string Type, HardwareModule Port)>();
        foreach (var m in c.Modules.Where(HasSelection))
            foreach (var port in m.WithSubmodules())
                if (port.HardwareId is int id && partners.TryGetValue(id, out var other)) unnamed[(other.Station.ToUpperInvariant(), other.Port)] = (Type(m), port);
        // where only this side tells of the link the partner does not have the setting in the CPU: its interface has no name to refer to, or the port of the partner is off
        oneSided ??= new HashSet<int>();
        with.UnionWith(oneSided.Where(partners.ContainsKey).Select(id => partners[id].Station).Where(s => stations.TryGetValue(s, out var t) && Find(t) is not null));
        return c with
        {
            Modules = [.. c.Modules.Select(m => Of(m, Type(m)))],
            IoSystems = [.. c.IoSystems.Select(s => s with { Devices = [.. s.Devices.Select(d => d with { Modules = [.. d.Modules.Select(m => Of(m, Type(d.Modules[0]), d.Network.DeviceName))] })] })],
        };

        HardwareModule Of(HardwareModule m, string station, string device = "")
        {
            string? name = m.HardwareId is int id && partners.TryGetValue(id, out var partner) ? partner.Station : null;
            var link = name is null ? unnamed.GetValueOrDefault((device.ToUpperInvariant(), PortName(m.Position))) : default;
            string? type = name is null ? link.Type : stations.GetValueOrDefault(name, "");
            var parameters = m.Parameters;
            // both ports of a line have the same setting: a port that does not know its partner has it from the other side
            if (link.Port is { HardwareId: int linked } peer && oneSided.Contains(linked) && Find(station) is not null && parameters.All(p => p.Id != Selection)) parameters = [.. parameters, .. peer.Parameters.Where(p => p.Id is Selection or Length or Time)];
            if (name is null ? type is null : !with.Contains(name)) parameters = [.. parameters.Where(p => p.Id is not (Length or Time))];
            if (type is not null && Cable(m.Parameters, station, type) is { } cable) parameters = [.. parameters, cable];
            string own = m.Network?.DeviceName ?? device;
            return m with { Parameters = parameters, Submodules = [.. m.Submodules.Select(s => Of(s, station, own))] };
        }

        // the name of a port in the check of the partner: "1 X1 P2" is port-002
        static string PortName(string position) => position.LastIndexOf(" P", StringComparison.Ordinal) is >= 0 and var at
            && int.TryParse(position[(at + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? $"port-{number:000}" : "";

        static bool HasSelection(HardwareModule m) => m.WithSubmodules().Any(s => s.Parameters.Any(p => p.Id == Selection));
    }

    /// <summary>The type a delay belongs to: article number and firmware of the module and, when its ports are on one, the bus adapter.</summary>
    static string Type(HardwareModule m)
    {
        string adapter = string.Join('/', m.WithSubmodules().Skip(1).Where(s => s.OrderNumber.Contains(BusAdapter, StringComparison.Ordinal)).Select(s => s.OrderNumber[(s.OrderNumber.IndexOf(' ') + 1)..]));
        return $"{m.OrderNumber}:{m.Firmware}{(adapter.Length > 0 ? "/" : "")}{adapter}";
    }

    /// <summary>The setting from the delay of the cable alone, which the CPU holds for a device without monitoring of the line delay.</summary>
    internal static HardwareParameter? Entered(string? selection, string nanoseconds) => selection switch
    {
        "0" when int.TryParse(nanoseconds, NumberStyles.None, CultureInfo.InvariantCulture, out int delay) => Meters(delay, Lengths),
        "1" when int.TryParse(nanoseconds, NumberStyles.None, CultureInfo.InvariantCulture, out int delay) => Microseconds(delay),
        "0" or "1" => new(Group, ParameterTexts.Name(selection == "0" ? Length : Time), PlainTextGaps.Mark, "", selection == "0" ? Length : Time, nanoseconds),
        _ => null,
    };

    // the lengths that can be selected; the ports in the table all have copper cables
    static readonly int[] Lengths = [20, 50, 100, 1000, 3000, 5000, 10000], CopperLengths = [20, 100];

    /// <summary>The selected length. A delay of no length to select is one entered earlier: the port then has no length, but the delay stays.</summary>
    static HardwareParameter Meters(int nanoseconds, int[] lengths) => nanoseconds % NanosecondsPerMeter == 0 && lengths.Contains(nanoseconds / NanosecondsPerMeter)
        ? ParameterTexts.Create(Group, Length, $"Length{nanoseconds / NanosecondsPerMeter}m")
        : new(Group, ParameterTexts.Name(Length), $"none selected, signal delay {Microseconds(nanoseconds).Value} µs", "", Length, "None");

    static HardwareParameter Microseconds(int nanoseconds) => ParameterTexts.Create(Group, Time, (nanoseconds / 1000m).ToString("0.###", CultureInfo.InvariantCulture));

    /// <summary>The cable length or signal delay, the reason when it cannot be determined, null when the port has none.</summary>
    internal static HardwareParameter? Cable(IReadOnlyList<HardwareParameter> parameters, string from, string to)
    {
        if (parameters.FirstOrDefault(p => p.Id == LineDelay) is not { } sum || parameters.FirstOrDefault(p => p.Id == Selection)?.RawValue is not { } selection) return null;
        if (Find(from) is not { } sender || Find(to) is not { } receiver) return Unknown("not known: the CPU holds the sum with the port delays, and those of this type or of the partner are not known");
        int cable = int.Parse(sum.RawValue, CultureInfo.InvariantCulture) - sender.Send - receiver.Receive;
        if (cable < 0) return Unknown(NoFit);
        if (selection == Time) return Microseconds(cable);
        return Meters(cable, CopperLengths);

        HardwareParameter Unknown(string reason) => new(Group, ParameterTexts.Name(selection), reason);
    }

    const string NoFit = "not known: the monitored line delay does not fit the port delays";

    const string BusAdapter = " 193-6A";

    /// <summary>The delays of a type; an entry with a firmware is only for that, one without for every firmware.</summary>
    static (int Send, int Receive)? Find(string type)
    {
        if (All.Value.TryGetValue(type, out var delays)) return delays;
        int firmware = type.IndexOf(':'), adapter = type.IndexOf('/');
        string any = firmware < 0 ? type : type[..firmware] + (adapter < 0 ? "" : type[adapter..]);
        return All.Value.TryGetValue(any, out delays) ? delays : null;
    }

    static Dictionary<string, (int, int)> Load()
    {
        using var stream = typeof(PortDelays).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.port-delays.txt")
            ?? throw new InvalidOperationException("The table of the port delays is missing.");
        using var reader = new StreamReader(stream);
        var result = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#' && line.Split(' ') is [var a, var b, var send, var receive]) // the article number has two words
                result[$"{a} {b}"] = (int.Parse(send, CultureInfo.InvariantCulture), int.Parse(receive, CultureInfo.InvariantCulture));
        return result;
    }
}
