using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OpenPEData.Viewer;

/// <summary>"Devices &amp; networks" of a project: the network view with the devices and their subnets, and the tables of the
/// devices, subnets, IO systems, connections and port interconnections.</summary>
internal static class NetworkView
{
    /// <summary>An interface of a device; <paramref name="Subnet"/> is empty when it is not networked.</summary>
    internal sealed record Interface(string Name, bool Profibus, string Address, string Mask, string Router, string DeviceName, string Subnet);
    internal sealed record Device(string Name, string Type, IReadOnlyList<Interface> Interfaces);
    internal sealed record Subnet(string Name, string Type, string Color);

    private static string Text(JsonNode? node) => TreeBuilder.Str(node) ?? "";

    internal static List<Device> Devices(JsonNode project) =>
        [.. TreeBuilder.Arr(project["devices"]).Where(d => DetailViews.Scalar(d["hiddenModuleDevice"]) != "true").Select(d =>
        {
            var interfaces = new List<Interface>();
            void Collect(JsonNode? items)
            {
                foreach (var item in TreeBuilder.Arr(items))
                {
                    if (!TreeBuilder.IsVirtual(item))
                        foreach (var n in TreeBuilder.Arr(item["nodes"]))
                        {
                            var profibus = Text(n["profibusAddress"]).Length > 0;
                            interfaces.Add(new(Text(item["typeName"]) is { Length: > 0 and < 5 } label ? label : Text(item["name"]), profibus,
                                profibus ? Text(n["profibusAddress"]) : Text(n["ipAddress"]), Text(n["subnetMask"]), Text(n["router"]), Text(n["profinetDeviceName"]), Text(n["subnet"])));
                        }
                    Collect(item["items"]);
                }
            }
            Collect(d["hardware"]?["items"]);
            var stations = TreeBuilder.Arr(d["plcs"]).Concat(TreeBuilder.Arr(d["hmi"])).ToList();
            return new Device(Text(d["name"]), Text(stations.Count == 1 ? stations[0]["typeName"] : d["typeName"]), interfaces);
        })];

    internal static List<Subnet> Subnets(JsonNode project) =>
        [.. TreeBuilder.Arr(project["network"]?["subnets"]).Select(s => Text(s["catalog"]) switch
        {
            "SubnetIE" => new Subnet(Text(s["name"]), "PN/IE", "#2E9E5B"),
            "SubnetPB" => new Subnet(Text(s["name"]), "PROFIBUS", "#8A4FA0"),
            "SubnetMPI" => new Subnet(Text(s["name"]), "MPI", "#C9771A"),
            _ => new Subnet(Text(s["name"]), "", "#64717F"),
        })];

    public static List<(string Header, Func<UIElement> Create)> Tabs(TreeNode node, JsonNode project)
    {
        var tabs = new List<(string, Func<UIElement>)>();
        var devices = Devices(project);
        var subnets = Subnets(project);
        void Table(string header, List<Dictionary<string, string?>> rows, string? device = null)
        {
            if (rows.Count > 0) tabs.Add(($"{header} ({rows.Count})", () => DetailViews.OpenOnDoubleClick(DetailViews.Grid(DetailViews.ToTable(rows), false),
                row => device is null ? null : Station(node, row["c0"] as string))));
        }
        tabs.Add(("Network view", () => Draw(devices, subnets, name => Station(node, name))));
        Table("Devices", DeviceRows(devices), "Device");
        Table("Subnets", [.. subnets.Select(s => new Dictionary<string, string?>
        {
            ["Subnet"] = s.Name, ["Type"] = s.Type, ["Devices"] = string.Join(", ", devices.Where(d => d.Interfaces.Any(i => i.Subnet == s.Name)).Select(d => d.Name)),
        })]);
        var net = project["network"];
        static string First(JsonNode? path) => Text(path).Split('/')[0];
        static string Path(JsonNode? path) => Text(path).Replace("/", " › ");
        Table("IO systems", [.. TreeBuilder.Arr(net?["ioSystems"]).Select(s => new Dictionary<string, string?>
        {
            ["IO system"] = Text(s["name"]), ["Number"] = Text(s["number"]), ["Subnet"] = Text(s["subnet"]), ["Controller"] = First(s["master"]),
            ["Devices"] = string.Join(", ", TreeBuilder.Arr(s["devices"]).Select(First)),
        })]);
        Table("Connections", [.. TreeBuilder.Arr(net?["connections"]).Select(c => new Dictionary<string, string?>
        {
            ["Connection"] = Text(c["name"]), ["Type"] = Text(c["kind"]).Replace("ConnectionPoint", " connection"), ["Local end point"] = Text(c["target"]),
            ["Local interface"] = string.Join(", ", TreeBuilder.Arr(c["nodes"]).Select(Path)), ["Partner"] = string.Join(", ", TreeBuilder.Arr(c["partnerNodes"]).Select(Path)),
            ["Local ID"] = Text(c["connectionId"]) is { Length: > 0 } id ? "16#" + id : "",
        })]);
        Table("Port interconnections", [.. TreeBuilder.Arr(net?["portLinks"]).OfType<JsonArray>().Where(l => l.Count == 2).Select(l => new Dictionary<string, string?>
        {
            ["Port"] = Path(l[0]), ["Partner port"] = Path(l[1]),
        })]);
        Table("Domains", [.. TreeBuilder.Arr(net?["syncDomains"]).Select(d => new Dictionary<string, string?>
        {
            ["Domain"] = Text(d["name"]), ["Type"] = Text(d["catalog"]) switch { "SyncDomain" => "Sync domain", "MediaRedDomain" => "MRP domain", var other => other },
            ["Subnet"] = Text(d["subnet"]), ["Devices"] = string.Join(", ", TreeBuilder.Arr(d["participants"]).Select(First)),
        })]);
        return tabs;
    }

    /// <summary>A row for each interface; a device without interface has one row.</summary>
    internal static List<Dictionary<string, string?>> DeviceRows(IEnumerable<Device> devices) =>
        [.. devices.SelectMany(d => (d.Interfaces.Count == 0 ? new Interface?[] { null } : [.. d.Interfaces]).Select(i => new Dictionary<string, string?>
        {
            ["Device"] = d.Name, ["Type"] = d.Type, ["Interface"] = i?.Name, ["Address"] = i?.Address, ["Subnet mask"] = i?.Mask, ["Router"] = i?.Router,
            ["PROFINET device name"] = i?.DeviceName, ["Subnet"] = i is null ? null : i.Subnet.Length > 0 ? i.Subnet : "not networked",
        }))];

    /// <summary>The node of a device in the tree.</summary>
    private static TreeNode? Station(TreeNode node, string? name)
    {
        static TreeNode? Find(TreeNode? n, string? name) => n is null ? null
            : n.Children.FirstOrDefault(c => c.Name == name && c.Kind is NodeKind.Plc or NodeKind.Hmi or NodeKind.Device && c.Name == name)
                ?? n.Children.Where(c => c.Kind == NodeKind.Folder).Select(c => Find(c, name)).FirstOrDefault(f => f is not null);
        return Find(node.Parent, name);
    }

    private const double BoxWidth = 190, BoxHeight = 62, Gap = 30, Left = 24, Top = 24;

    private static UIElement Draw(IReadOnlyList<Device> devices, IReadOnlyList<Subnet> subnets, Func<string, TreeNode?> station)
    {
        var canvas = new Canvas { Background = Brushes.White };
        var muted = (Brush)Application.Current.FindResource("Muted");
        void Put(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvas.Children.Add(element);
        }
        var most = devices.Count == 0 ? 0 : devices.Max(d => d.Interfaces.Count);
        var firstLine = Top + BoxHeight + 34 + most * 16;
        double LineOf(int subnet) => firstLine + subnet * 46;
        var width = Left * 2 + devices.Count * (BoxWidth + Gap);

        for (var s = 0; s < subnets.Count; s++)
        {
            var brush = LadDiagram.Fill(subnets[s].Color);
            canvas.Children.Add(new Line { X1 = Left, X2 = width - Left, Y1 = LineOf(s), Y2 = LineOf(s), Stroke = brush, StrokeThickness = 3 });
            Put(new TextBlock { Text = subnets[s].Name + (subnets[s].Type.Length > 0 ? "  ·  " + subnets[s].Type : ""), Foreground = brush, FontWeight = FontWeights.SemiBold }, Left, LineOf(s) + 4);
        }
        for (var d = 0; d < devices.Count; d++)
        {
            var device = devices[d];
            var x = Left + d * (BoxWidth + Gap);
            var box = new Border
            {
                Width = BoxWidth, Height = BoxHeight, Background = LadDiagram.Fill("#F1F4F8"), BorderBrush = LadDiagram.Fill("#9AA5B1"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 8, 10, 4), Cursor = Cursors.Hand, ToolTip = $"{device.Name}\n{device.Type}\nDouble click opens the device",
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = device.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = device.Type, Foreground = muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            box.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2 && station(device.Name) is { } node) DetailViews.Open?.Invoke(node);
            };
            Put(box, x, Top);
            for (var i = 0; i < device.Interfaces.Count; i++)
            {
                var port = device.Interfaces[i];
                var at = -1;
                for (var s = 0; s < subnets.Count; s++) if (subnets[s].Name == port.Subnet) at = s;
                var brush = LadDiagram.Fill(at >= 0 ? subnets[at].Color : "#9AA5B1");
                var px = x + 14 + i * 16;
                if (at >= 0) canvas.Children.Add(new Line { X1 = px, X2 = px, Y1 = Top + BoxHeight, Y2 = LineOf(at), Stroke = brush, StrokeThickness = 2 });
                Put(new Rectangle { Width = 10, Height = 10, Fill = brush, Stroke = Brushes.White, ToolTip = $"{port.Name}\n{port.Address}\n{(at >= 0 ? port.Subnet : "not networked")}" }, px - 5, Top + BoxHeight - 5);
                Put(new TextBlock { Text = $"{port.Name}: {port.Address}", FontSize = 11.5, Foreground = at >= 0 ? brush : muted, MaxWidth = BoxWidth + Gap - device.Interfaces.Count * 16 - 6, TextTrimming = TextTrimming.CharacterEllipsis },
                    x + 14 + device.Interfaces.Count * 16 - 6, Top + BoxHeight + 10 + i * 16);
            }
        }
        canvas.Width = Math.Max(width, 200);
        canvas.Height = LineOf(Math.Max(subnets.Count, 1)) + 10;
        canvas.HorizontalAlignment = HorizontalAlignment.Left;
        canvas.VerticalAlignment = VerticalAlignment.Top;
        return new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
