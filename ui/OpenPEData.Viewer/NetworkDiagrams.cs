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
    private readonly IReadOnlyDictionary<int, string>? _code;
    private readonly bool _numbered, _monitored;
    private readonly OnlineBlockNetworks _block;
    private readonly StackPanel _list = new() { Margin = new Thickness(12, 8, 12, 12) };
    private Dictionary<string, string> _previous = new();
    private readonly Dictionary<int, Size> _room = new();
    private readonly StatusColumns _columns;
    private readonly double _automatic;
    private IReadOnlyList<MonitoredNetwork>? _status;

    /// <param name="code">Text of SCL and STL networks by their number, when it is known.</param>
    /// <param name="numbered">False: the title alone names a network (the conditions of a GRAPH block).</param>
    /// <param name="monitored">The view gets a program status: the diagrams keep the room for its values from the start, so
    /// nothing moves when the monitoring is switched on.</param>
    public NetworkDiagrams(OnlineBlockNetworks block, IReadOnlyDictionary<int, string>? code = null, bool numbered = true, bool monitored = false)
        : this(block, code, numbered, monitored, StatusColumns.Tia) { }

    internal NetworkDiagrams(OnlineBlockNetworks block, IReadOnlyDictionary<int, string>? code, bool numbered, bool monitored, StatusColumns columns)
    {
        _columns = columns;
        _block = block;
        _monitored = monitored;
        _numbered = numbered;
        _code = code;
        _operands = block.Operands;
        _networks = [.. block.Networks.Select(n => (n, Parse(n.Xml)))];
        Scroller = new ZoomScrollViewer
        {
            Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.White,
        };
        _automatic = StatementGrid.Automatic(_networks.SelectMany(n => n.Network.Lines ?? []));
        _columns.Attach(Scroller, () => { if (_status != null) Show(_status); });
        ObjectLinks.WithPlaces(Scroller, ShowPlace);
        Show(null);
    }

    /// <summary>Brings a network into sight, with its line when it is a text.</summary>
    private bool ShowPlace(Location at)
    {
        var index = _networks.FindIndex(n => n.Network.Number == at.Network);
        if (index < 0 || _list.Children.OfType<FrameworkElement>().Where(c => c.Tag is int number && number == at.Network).ToList() is not { Count: > 0 } parts) return false;
        Scroller.ScrollToEnd();   // so that the network comes to the top
        Scroller.UpdateLayout();
        parts[0].BringIntoView();
        if (at.Line > 0 && parts[^1] is TextBox text) ObjectLinks.ShowLine(text, at.Line);
        return true;
    }

    /// <summary>The networks with a zoom box above them.</summary>
    public DockPanel View
    {
        get
        {
            if (_view is not null) return _view;
            var zoom = ZoomScrollViewer.CreateBox();
            zoom.Margin = new Thickness(0, 6, 12, 2);
            zoom.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(zoom, Dock.Top);
            return _view = new DockPanel { Background = Brushes.White, Children = { zoom, Scroller } };
        }
    }

    private DockPanel? _view;

    /// <summary>The networks alone (the program status has the zoom box in its bar).</summary>
    public ZoomScrollViewer Scroller { get; }

    /// <summary>Header and body of every network.</summary>
    public StackPanel List => _list;

    /// <summary>At least one network is drawn as a diagram.</summary>
    public bool HasDiagrams => _block.Steps.Count > 0 || _networks.Any(n => Drawable(n.Xml) || n.Network.Lines != null);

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
        if (_block.Steps.Count > 0)
        {
            Scroller.Content = WithInstructions(new StatusRows(_previous, []).Graph(_block.Steps, _block.Transitions, monitoring: false));
            _previous = [];
            return;
        }
        var current = new Dictionary<string, string>();
        _status = status;
        if (status == null) _room.Clear();
        if (!ReferenceEquals(Scroller.Content, _list)) Scroller.Content = _list;
        _list.Children.Clear();
        foreach (var (network, xml) in _networks)
        {
            var state = status?.FirstOrDefault(s => s.Number == network.Number);
            // an SCL block has no networks in the block editor
            if (_networks.Count > 1 || network.Lines == null || Language(network) != "SCL" || network.Title != null)
            {
                var header = Header(network, state);
                header.Tag = network.Number;
                _list.Children.Add(header);
            }
            var body = Body(network, xml, state, current, status != null);
            body.Tag = network.Number;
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
        Scroller.Content = WithInstructions(new StatusRows(_previous, current).Graph(steps, transitions));
        _previous = current;
    }

    /// <summary>Adds the permanent instructions of a GRAPH block below its sequence; they get no status.</summary>
    private StackPanel WithInstructions(StackPanel sequence)
    {
        foreach (var (network, xml) in _networks)
        {
            if ((string?)xml?.Attribute("ProgrammingContext") is not ("PreOperation" or "PostOperation") || !Drawable(xml) && network.Lines is not { Count: > 0 }) continue;
            string title = (string?)xml!.Attribute("ProgrammingContext") == "PreOperation" ? "Permanent pre-instructions" : "Permanent post-instructions";
            sequence.Children.Add(Header(network with { Title = network.Title is { } own ? $"{title}: {own}" : title }, null));
            sequence.Children.Add(Body(network, xml, null, [], false));
        }
        return sequence;
    }

    private FrameworkElement Header(OnlineNetwork network, MonitoredNetwork? state)
    {
        var text = new TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.SemiBold,
            Text = !_numbered ? network.Title : $"Network {network.Number}:" + (network.Title is { } title ? " " + title : ""),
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
                    var lad = new LadDiagram(xml!, elements, _operands, state?.Executed, _previous, key, monitoring || _monitored);
                    (diagram, values) = (lad, lad.Values);
                }
                else
                {
                    var fbd = new FbdDiagram(xml!, elements, _operands, state?.Executed, _previous, key, monitoring || _monitored);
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
        if (network.Lines is { } text)
            return text.Count == 0 ? Note("The network is empty.") : new StatusRows(_previous, current).Lines(network, state, monitoring, $"N{network.Number}", _columns, _automatic);
        if (state is { Elements.Count: > 0 })
        {
            var rows = new StatusRows(_previous, current);
            var lines = new StackPanel { Margin = new Thickness(14, 6, 0, 4) };
            int i = 0;
            foreach (var element in state.Elements) lines.Children.Add(rows.Element(element, $"N{network.Number}.E{i++}"));
            return lines;
        }
        if (_code?.GetValueOrDefault(network.Number) is { } source)
            return ObjectLinks.WithCode(new TextBox
            {
                Text = source, IsReadOnly = true, BorderThickness = new Thickness(0), Margin = new Thickness(14, 6, 0, 4), Background = Brushes.Transparent,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, HorizontalAlignment = HorizontalAlignment.Left,
            }, new CodeLanguage(Statements: Language(network) == "STL"));
        if (_code != null) return Note("The network is empty.");
        return Note("The network cannot be drawn.");
    }

    /// <summary>Language as the block editor names it (the CPU says e.g. LAD_CLASSIC).</summary>
    private static string Language(OnlineNetwork network) => network.Language.Split('_')[0];

    private static TextBlock Note(string text) => new()
    {
        Text = text, Margin = new Thickness(14, 6, 0, 4), Foreground = LadDiagram.MutedInk, FontSize = 12, TextWrapping = TextWrapping.Wrap,
    };
}
