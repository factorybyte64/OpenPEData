using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Online.S7CommPlus.Blocks.Export;

namespace OpenPEData.Viewer;

/// <summary>A code block as the block editor of TIA Portal shows it: the interface on top, which can be closed, the
/// program below it.</summary>
internal static class BlockView
{
    // kept from block to block
    private static Split _split = Split.Both;
    private static double _interfaceHeight = 250;

    public static UIElement Create(JsonObject block)
    {
        var program = Program(block);
        return block["interface"] is JsonArray sections && TreeBuilder.Str(block["type"]) is { } type && (sections.Count > 0 || type is "OB" or "FB" or "FC")
            ? WithInterface(sections, program, type, TreeBuilder.Str(block["name"])) : program;
    }

    /// <summary>The interface of a block in a CPU in the form the project parser has; sections without members are left out.</summary>
    internal static JsonArray Sections(BlockInterface read, string? block = null)
    {
        static JsonArray Members(IEnumerable<ExportMember> members) => new([.. members.Where(m => !m.Internal).Select(m =>
        {
            var member = new JsonObject { ["name"] = m.Name, ["dataType"] = m.Type };
            if ((m.StartValue ?? (m.ArrayValues is { } list ? "[" + string.Join(", ", list) + "]" : null)) is { } value) member["startValue"] = value;
            if (m.Retain) member["retain"] = true;
            foreach (var (culture, text) in m.Comments) member["comment." + culture] = text;
            if (m.Children.Count > 0) member["members"] = Members(m.Children);
            return (JsonNode)member;
        })]);
        var sections = new JsonArray([.. read.Sections.Where(s => s.Members.Any(m => !m.Internal))
            .Select(s => (JsonNode)new JsonObject { ["section"] = s.Kind, ["members"] = Members(s.Members) })]);
        // the return value of a function has the name of the function
        if (block is not null && read.FcReturnType is { } result && !sections.Any(s => (string?)s!["section"] == "Return"))
            sections.Add(new JsonObject { ["section"] = "Return", ["members"] = new JsonArray(new JsonObject { ["name"] = block, ["dataType"] = result }) });
        return sections;
    }

    internal static UIElement WithInterface(JsonArray sections, UIElement program, string type, string? name, bool step7 = false, string? language = null) =>
        WithInterface(StructureTable.View(StructureTable.Sections(sections, type, name, step7), type, language), program);

    /// <summary>The bar between interface and program has the two buttons of the block editor: up closes the interface,
    /// down shows it alone; from there the other button shows both again.</summary>
    internal static UIElement WithInterface(UIElement table, UIElement program)
    {
        var ink = new SolidColorBrush(Color.FromRgb(0x3C, 0x46, 0x52));
        Button Arrow(string points, string tip) => new()
        {
            Content = new System.Windows.Shapes.Polygon { Points = PointCollection.Parse(points), Fill = ink }, ToolTip = tip,
            Width = 34, Height = 11, Padding = new Thickness(0), Margin = new Thickness(1, 0, 1, 0), Focusable = false,
            Style = Application.Current?.TryFindResource("FlatButton") as Style, Background = new SolidColorBrush(Color.FromRgb(0xC9, 0xD0, 0xD9)),
        };
        var up = Arrow("0,5 4.5,0 9,5", "Minimize the interface");
        var down = Arrow("0,0 9,0 4.5,5", "Enlarge the interface");
        var splitter = new GridSplitter { Height = 11, HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Color.FromRgb(0xE1, 0xE5, 0xEA)) };
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { up, down } };
        var view = new Grid { ClipToBounds = true };
        var top = new RowDefinition();
        var bottom = new RowDefinition();
        view.RowDefinitions.Add(top);
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(bottom);
        foreach (var (part, row) in new[] { (table, 0), (splitter, 1), (arrows, 1), (program, 2) })
        {
            Grid.SetRow(part, row);
            view.Children.Add(part);
        }
        void Show()
        {
            table.Visibility = _split == Split.Program ? Visibility.Collapsed : Visibility.Visible;
            program.Visibility = _split == Split.Interface ? Visibility.Collapsed : Visibility.Visible;
            top.Height = _split switch { Split.Program => new GridLength(0), Split.Interface => new GridLength(1, GridUnitType.Star), _ => new GridLength(_interfaceHeight) };
            bottom.Height = _split == Split.Interface ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            bottom.MinHeight = _split == Split.Both ? 60 : 0;
            up.IsEnabled = _split != Split.Program;
            down.IsEnabled = _split != Split.Interface;
        }
        void Move(bool larger)
        {
            _split = Next(_split, larger);
            Show();
        }
        up.Click += (_, _) => Move(false);
        down.Click += (_, _) => Move(true);
        // dragging the bar shows both again
        splitter.DragStarted += (_, _) => table.Visibility = program.Visibility = Visibility.Visible;
        splitter.DragCompleted += (_, _) =>
        {
            if (top.ActualHeight < 30) _split = Split.Program;
            else if (bottom.ActualHeight < 30) _split = Split.Interface;
            else (_split, _interfaceHeight) = (Split.Both, top.ActualHeight);
            Show();
        };
        Show();
        return view;
    }

    internal enum Split { Program, Both, Interface }

    internal static Split Next(Split now, bool larger) => (Split)Math.Clamp((int)now + (larger ? 1 : -1), 0, 2);

    internal static UIElement Program(JsonObject block)
    {
        var networks = TreeBuilder.Arr(block["networks"]).ToList();
        if (ProjectNetworks.Sequences(block) is { Count: > 0 } sequences)
        {
            if (sequences.Count == 1) return Step7Views.Sequencer(sequences[0], new CodeLanguage());
            var tabs = new TabControl();
            for (var i = 0; i < sequences.Count; i++) tabs.Items.Add(new TabItem { Header = $"Sequence {i + 1}", Content = Step7Views.Sequencer(sequences[i], new CodeLanguage()) });
            return tabs;
        }
        // a block written in SCL has one network, which the editor does not show as such
        if (networks.Count == 1 && TreeBuilder.Str(networks[0]["scl"]) is { } scl)
        {
            var text = ObjectLinks.WithCode((TextBox)DetailViews.Text(scl, mono: true), new CodeLanguage());
            return ObjectLinks.WithPlaces(text, at => ObjectLinks.ShowLine(text, at.Line));
        }
        var read = ProjectNetworks.Read(block);
        return new NetworkDiagrams(read.Networks, read.Code).View;
    }
}
