using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>The networks of a block read from the CPU, LAD and FBD drawn as diagrams; with a sample of the program
/// status the signal flow and the values are shown in them.</summary>
public sealed class NetworkDiagrams
{
    private readonly List<(OnlineNetwork Network, XElement? Xml)> _networks;
    private readonly IReadOnlyDictionary<string, NetworkOperand> _operands;
    private readonly StackPanel _list = new() { Margin = new Thickness(12, 8, 12, 12) };
    private Dictionary<string, string> _previous = new();
    private readonly Dictionary<int, Size> _room = new();

    public NetworkDiagrams(OnlineBlockNetworks block)
    {
        _operands = block.Operands;
        _networks = [.. block.Networks.Select(n => (n, Parse(n.Xml)))];
        Scroller = new ZoomScrollViewer
        {
            Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.White,
        };
        var zoom = ZoomScrollViewer.CreateBox();
        zoom.Margin = new Thickness(0, 6, 12, 2);
        zoom.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(zoom, Dock.Top);
        View = new DockPanel { Background = Brushes.White, Children = { zoom, Scroller } };
        Show(null);
    }

    /// <summary>The networks with a zoom box above them.</summary>
    public DockPanel View { get; }

    /// <summary>The scrolling area alone (the program status has a zoom box of its own).</summary>
    public ZoomScrollViewer Scroller { get; }

    /// <summary>Header and body of every network.</summary>
    public StackPanel List => _list;

    /// <summary>At least one network is drawn as a diagram.</summary>
    public bool HasDiagrams => _networks.Any(n => Drawable(n.Xml));

    private static XElement? Parse(string xml)
    {
        try { return XElement.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
    }

    private static bool Drawable(XElement? xml) => xml != null && (LadDiagram.CanDraw(xml) || FbdDiagram.CanDraw(xml));

    /// <summary>Draws the networks; <paramref name="status"/> is a sample of the program status or null for the plain
    /// structure. Values that changed since the previous sample are highlighted.</summary>
    public void Show(IReadOnlyList<MonitoredNetwork>? status)
    {
        var current = new Dictionary<string, string>();
        if (status == null) _room.Clear();
        if (!ReferenceEquals(Scroller.Content, _list)) Scroller.Content = _list;
        _list.Children.Clear();
        foreach (var (network, xml) in _networks)
        {
            var state = status?.FirstOrDefault(s => s.Number == network.Number);
            _list.Children.Add(Header(network, state));
            var body = Body(network, xml, state, current, status != null);
            if (status != null)
            {
                // a network keeps the largest size it had while monitoring: nothing below it moves from sample to sample
                body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var room = body.DesiredSize;
                if (_room.TryGetValue(network.Number, out var most)) room = new Size(Math.Max(room.Width, most.Width), Math.Max(room.Height, most.Height));
                _room[network.Number] = room;
                body.MinHeight = Math.Max(0, room.Height - body.Margin.Top - body.Margin.Bottom);
            }
            _list.Children.Add(body);
        }
        if (_networks.Count == 0) _list.Children.Add(Note("The block has no networks."));
        _previous = current;
    }

    /// <summary>Shows the steps and transitions of a GRAPH block in place of the networks.</summary>
    public void ShowGraph(IReadOnlyList<MonitoredStep> steps, IReadOnlyList<MonitoredTransition> transitions)
    {
        var current = new Dictionary<string, string>();
        Scroller.Content = new StatusRows(_previous, current).Graph(steps, transitions);
        _previous = current;
    }

    private static UIElement Header(OnlineNetwork network, MonitoredNetwork? state)
    {
        var text = new TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.SemiBold,
            Text = $"Network {network.Number}:" + (network.Title is { } title ? " " + title : ""),
        };
        var language = new TextBlock
        {
            FontSize = 11, Margin = new Thickness(10, 1, 0, 0), Foreground = LadDiagram.MutedInk,
            Text = Language(network) + (state is { Executed: false } ? "  ·  not executed" : ""),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(language);
        var band = new Border { Background = LadDiagram.Fill("#E6E8EC"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 8, 0, 0), Child = row };
        if (network.Comment is not { } comment) return band;
        var head = new StackPanel();
        head.Children.Add(band);
        head.Children.Add(new TextBlock { Text = comment, FontSize = 12, Margin = new Thickness(14, 5, 8, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 700, HorizontalAlignment = HorizontalAlignment.Left });
        return head;
    }

    private FrameworkElement Body(OnlineNetwork network, XElement? xml, MonitoredNetwork? state, Dictionary<string, string> current, bool monitoring)
    {
        if (Drawable(xml))
        {
            try
            {
                var elements = state?.Elements ?? [];
                string key = $"N{network.Number}";
                FrameworkElement diagram;
                Dictionary<string, string> values;
                if (LadDiagram.CanDraw(xml!))
                {
                    var lad = new LadDiagram(xml!, elements, _operands, state?.Executed, _previous, key, monitoring);
                    (diagram, values) = (lad, lad.Values);
                }
                else
                {
                    var fbd = new FbdDiagram(xml!, elements, _operands, state?.Executed, _previous, key, monitoring);
                    (diagram, values) = (fbd, fbd.Values);
                }
                foreach (var value in values) current[value.Key] = value.Value;
                diagram.Margin = new Thickness(14, 6, 0, 4);
                diagram.HorizontalAlignment = HorizontalAlignment.Left;
                return diagram;
            }
            catch (Exception ex)
            {
                return Note("The network cannot be drawn: " + ex.Message);
            }
        }
        if (state is { Elements.Count: > 0 } or { Statements.Count: > 0 })
        {
            var rows = new StatusRows(_previous, current);
            var lines = new StackPanel { Margin = new Thickness(14, 6, 0, 4) };
            int i = 0;
            foreach (var element in state.Elements) lines.Children.Add(rows.Element(element, $"N{network.Number}.E{i++}", Language(network) == "STL"));
            i = 0;
            foreach (var statement in state.Statements) lines.Children.Add(rows.Statement(statement, $"N{network.Number}.S{i++}"));
            return lines;
        }
        return Note(Language(network) is "LAD" or "FBD" ? "The network cannot be drawn." : $"{Language(network)} network: see the tab Source.");
    }

    /// <summary>Language as the block editor names it (the CPU says e.g. LAD_CLASSIC).</summary>
    private static string Language(OnlineNetwork network) => network.Language.Split('_')[0];

    private static TextBlock Note(string text) => new()
    {
        Text = text, Margin = new Thickness(14, 6, 0, 4), Foreground = LadDiagram.MutedInk, FontSize = 12, TextWrapping = TextWrapping.Wrap,
    };
}
