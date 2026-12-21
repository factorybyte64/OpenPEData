using System.Globalization;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Step7;

public static partial class Step7Diagram
{
    private const double StationTop = 10;
    private const double StationHeight = 44;
    private const double InterfacePitch = 92;
    private const double SubnetPitch = 34;

    private static readonly Dictionary<string, ArgbColor> SubnetColors = new(StringComparer.Ordinal)
    {
        ["MPI"] = new ArgbColor(255, 0xB0, 0x3A, 0x8E),
        ["PROFIBUS"] = new ArgbColor(255, 0x6A, 0x2C, 0x91),
        ["Industrial Ethernet"] = new ArgbColor(255, 0x1E, 0x8C, 0x3A),
    };

    /// <summary>The networks as NetPro shows them: the stations side by side, the subnets as lines below them, and a
    /// line from every connected interface to its subnet with the address of the node. Null when the project has no
    /// subnet.</summary>
    public static SceneDrawing? Draw(Step7Networks networks)
    {
        ArgumentNullException.ThrowIfNull(networks);
        if (networks.Subnets.Count == 0)
            return null;
        const double margin = 10;

        // stations in the order of their first node, each with its connected interfaces
        var stations = new List<(string Name, List<(string Module, string Kind)> Interfaces)>();
        foreach (var subnet in networks.Subnets)
            foreach (var node in subnet.Nodes)
            {
                var station = stations.FindIndex(s => s.Name == node.Station);
                if (station < 0)
                {
                    stations.Add((node.Station, []));
                    station = stations.Count - 1;
                }
                if (!stations[station].Interfaces.Contains((node.Module, subnet.Kind)))
                    stations[station].Interfaces.Add((node.Module, subnet.Kind));
            }

        var nodes = new List<SceneNode>();
        var slots = new Dictionary<(string Station, string Module, string Kind), double>();
        double x = margin + 150;
        foreach (var (name, interfaces) in stations)
        {
            var width = Math.Max(interfaces.Count * InterfacePitch, TextWidth(name) + 16);
            nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture,
                $"M {x} {StationTop} H {x + width} V {StationTop + StationHeight} H {x} Z")) { Fill = Face, Stroke = Pen });
            nodes.Add(Label(Fit(name, width - 8), x + width / 2, StationTop + 16, TextAnchor.Middle));
            for (var i = 0; i < interfaces.Count; i++)
            {
                var ix = x + (i + 0.5) * width / interfaces.Count;
                slots[(name, interfaces[i].Module, interfaces[i].Kind)] = ix;
                nodes.Add(Label(Fit(interfaces[i].Module, width / interfaces.Count - 4), ix, StationTop + 36, TextAnchor.Middle));
            }
            x += width + 24;
        }
        var right = x - 24 + margin;

        var lineTop = StationTop + StationHeight + 30;
        for (var s = 0; s < networks.Subnets.Count; s++)
        {
            var subnet = networks.Subnets[s];
            var y = lineTop + s * SubnetPitch;
            var color = new SolidPaint(SubnetColors.GetValueOrDefault(subnet.Kind, new ArgbColor(255, 0x40, 0x40, 0x40)));
            nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {margin} {y} H {right}"))
            {
                Stroke = new Stroke(color, 4),
            });
            nodes.Add(new SceneText(Fit(subnet.Name, 140), margin, y - 6, Font) { Fill = color, Width = TextWidth(Fit(subnet.Name, 140)) });
            foreach (var node in subnet.Nodes)
            {
                if (!slots.TryGetValue((node.Station, node.Module, subnet.Kind), out var nx))
                    continue;
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture, $"M {nx} {StationTop + StationHeight} V {y}"))
                {
                    Stroke = new Stroke(color, 2),
                });
                nodes.Add(new ScenePath(string.Create(CultureInfo.InvariantCulture,
                    $"M {nx - 3} {StationTop + StationHeight - 3} h 6 v 6 h -6 Z")) { Fill = color });
                if (node.Address.Length > 0)
                    nodes.Add(Label(node.Address, nx + 5, y - 6, TextAnchor.Start));
            }
        }
        var height = lineTop + (networks.Subnets.Count - 1) * SubnetPitch + margin + 4;
        return new SceneDrawing(Math.Ceiling(right), Math.Ceiling(height), new SceneGroup { Children = nodes });
    }
}
