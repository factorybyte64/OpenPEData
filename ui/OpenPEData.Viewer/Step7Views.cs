using System.Text.Json.Nodes;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Viewer;

/// <summary>Tree and detail views of a STEP 7 project (Step7Project of OpenPEData.dll) as the SIMATIC Manager lists it:
/// the stations with their CPUs, the subnets and the S7 programs with the folders Sources and Blocks and the symbol
/// table. A station shows its hardware configuration as HW Config does, the project and a subnet the networks as NetPro
/// does.</summary>
internal static class Step7Views
{
    /// <summary>The mnemonics of the statement lists; the choice holds for all blocks.</summary>
    internal static Mc7Mnemonics Mnemonics { get; set; } = Mc7Mnemonics.International;

    internal static bool IsStep7(NodeKind kind) => kind is NodeKind.Step7Project or NodeKind.Step7Program or NodeKind.Step7Sources
        or NodeKind.Step7Source or NodeKind.Step7Blocks or NodeKind.Step7Block or NodeKind.Step7Symbols
        or NodeKind.Step7Station or NodeKind.Step7Module or NodeKind.Step7Subnet;

    /// <summary>"Open": the project files of STEP 7.</summary>
    internal const string FileFilter = "STEP 7 projects (*.s7p;*.s7l;*.zip)|*.s7p;*.s7l;*.zip";

    private static readonly string[] BlockOrder = ["OB", "FB", "FC", "DB", "UDT", "VAT", "SFB", "SFC", "SDB"];

    private static int Rank(Step7Block b) => Array.IndexOf(BlockOrder, b.Type) is >= 0 and var i ? i : BlockOrder.Length;

    internal static IEnumerable<Step7Block> Ordered(IEnumerable<Step7Block> blocks) => blocks.OrderBy(Rank).ThenBy(b => b.Number);

    /// <summary>The project with its stations and subnets, sorted by name as the SIMATIC Manager sorts them. An S7
    /// program is placed below its CPU; a program without CPU is placed below the project.</summary>
    internal static TreeNode Build(Step7ProjectContent content, IReadOnlyList<Step7Issue> issues,
        Step7Hardware? hardware = null, Step7Networks? networks = null, IReadOnlyList<Step7ConnectionUse>? uses = null)
    {
        var nets = new Step7Nets(networks?.Subnets ?? [], networks?.Connections ?? [], networks, uses ?? [], hardware);
        var root = new TreeNode(content.Info.Name, NodeKind.Step7Project) { IsExpanded = true, Tag = new Step7Overview(content, issues, nets) };
        var placed = new HashSet<Step7Program>();
        var children = new List<TreeNode>();
        foreach (var station in hardware?.Stations ?? [])
        {
            var node = new TreeNode(station.Name, NodeKind.Step7Station) { IsExpanded = true, Tag = new Step7StationView(station, nets) };
            foreach (var module in station.AllModules().Where(m => m.Program.Length > 0))
            {
                var cpu = node.Add(new TreeNode(module.Name, NodeKind.Step7Module) { IsExpanded = true, Tag = new Step7ModuleView(station, module, nets) });
                foreach (var program in content.Programs.Where(p => (module.ProgramId > 0 ? p.Id == module.ProgramId : p.Name == module.Program) &&
                             !placed.Contains(p)).Take(1))
                {
                    placed.Add(program);
                    var programNode = cpu.Add(ProgramNode(program));
                    // below a CPU the program starts closed, as in the SIMATIC Manager
                    programNode.IsExpanded = false;
                }
            }
            children.Add(node);
        }
        foreach (var subnet in nets.Subnets)
            children.Add(new TreeNode(subnet.Name, NodeKind.Step7Subnet) { Tag = subnet });
        foreach (var program in content.Programs.Where(p => !placed.Contains(p)))
            children.Add(ProgramNode(program));
        foreach (var child in children.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            root.Add(child);
        return root;
    }

    private static TreeNode ProgramNode(Step7Program program)
    {
        var node = new TreeNode(program.Name, NodeKind.Step7Program) { IsExpanded = true, Tag = program };
        if (program.Sources.Count > 0)
        {
            var sources = node.Add(new TreeNode("Sources", NodeKind.Step7Sources) { Tag = program });
            foreach (var source in program.Sources)
                sources.Add(new TreeNode(source.Name, NodeKind.Step7Source, null, source.Language) { Tag = source });
        }
        var blocks = node.Add(new TreeNode("Blocks", NodeKind.Step7Blocks) { IsExpanded = true, Tag = program });
        foreach (var block in Ordered(program.Blocks))
            blocks.Add(new TreeNode(block.Name, NodeKind.Step7Block, null, block.Language is "" or "DB" ? null : block.Language) { Tag = block });
        if (program.Symbols.Count > 0)
            node.Add(new TreeNode("Symbols", NodeKind.Step7Symbols) { Tag = program });
        return node;
    }

    /// <summary>The subnets and connections of the project (Step7Project.GetNetworks).</summary>
    internal sealed record Step7Nets(IReadOnlyList<Step7Subnet> Subnets, IReadOnlyList<Step7Connection> Connections,
        Step7Networks? All = null, IReadOnlyList<Step7ConnectionUse>? Uses = null, Step7Hardware? Hardware = null);
    internal sealed record Step7Overview(Step7ProjectContent Content, IReadOnlyList<Step7Issue> Issues, Step7Nets Networks);
    internal sealed record Step7StationView(Step7Station Station, Step7Nets Networks);
    internal sealed record Step7ModuleView(Step7Station Station, Step7Module Module, Step7Nets Networks);

    internal static IEnumerable<(string Header, Func<UIElement> Create)> Tabs(TreeNode node)
    {
        switch (node.Tag)
        {
            case Step7Overview(var content, var issues, var networks):
                yield return ("Properties", () => Table(Pairs(ProjectRows(content))));
                yield return ($"S7 programs ({content.Programs.Count})", () => Table(ProgramRows(content)));
                if (networks.All is { } all && Step7Diagram.Draw(all) is { } netView)
                    yield return ("Network view", () => Picture(netView));
                if (networks.Subnets.Count > 0)
                    yield return ($"Subnets ({networks.Subnets.Count})", () => Table(SubnetRows(networks)));
                if (networks.Connections.Count > 0)
                    yield return ($"Connections ({networks.Connections.Count})", () => Table(ConnectionRows(networks.Connections)));
                if (networks.Hardware is { } hw && TopologyRows(hw) is { Count: > 0 } topology)
                    yield return ($"Topology ({topology.Count})", () => Table(topology));
                if (networks.Uses is { Count: > 0 } uses)
                    yield return ($"Connections in the programs ({uses.Count})", () => Table(UseRows(uses)));
                if (issues.Count > 0)
                    yield return ($"Not readable ({issues.Count})", () => Table(
                        [.. issues.Select(i => new Dictionary<string, string?> { ["Object"] = i.Key, ["Message"] = i.Message })]));
                break;
            case Step7Program program when node.Kind == NodeKind.Step7Program:
                yield return ("Properties", () => Table(Pairs(
                [
                    ("Name", program.Name), ("Created", Time(program.Created)), ("Modified", Time(program.Modified)),
                    ("Blocks", Number(program.Blocks.Count)), ("Sources", Number(program.Sources.Count)), ("Symbols", Number(program.Symbols.Count)),
                ])));
                break;
            case Step7Program program when node.Kind == NodeKind.Step7Blocks:
                yield return ($"Blocks ({program.Blocks.Count})", () => Opening(Table(BlockRows(program)), "Block", node));
                break;
            case Step7Program program when node.Kind == NodeKind.Step7Sources:
                yield return ($"Sources ({program.Sources.Count})", () => Opening(Table([.. program.Sources.Select(s => new Dictionary<string, string?>
                {
                    ["Name"] = s.Name, ["Language"] = s.Language,
                    ["Lines"] = Number(s.Text.Length == 0 ? 0 : s.Text.TrimEnd('\r', '\n').Split('\n').Length),
                })]), "Name", node));
                break;
            case Step7Program program when node.Kind == NodeKind.Step7Symbols:
                yield return ($"Symbols ({program.Symbols.Count})", () =>
                {
                    var grid = (DataGrid)Table(SymbolRows(program));
                    var rows = (System.Data.DataView)grid.ItemsSource;
                    ObjectLinks.WithRows(grid, (item, _) => item is System.Data.DataRowView row ? new ObjectLink("\"" + program.Symbols[rows.Table!.Rows.IndexOf(row.Row)].Name + "\"") : null);
                    return ObjectLinks.WithPlaces(grid, at => ObjectLinks.ShowRow(grid, rows.Cast<System.Data.DataRowView>().FirstOrDefault(r => program.Symbols[rows.Table!.Rows.IndexOf(r.Row)].Name == at.Item)));
                });
                break;
            case Step7Source source:
                yield return ("Source", () => Code(source.Text, new CodeLanguage(Statements: source.Language == "STL", Step7: true)));
                break;
            case Step7StationView(var station, _):
                foreach (var rack in station.Racks)
                    yield return ($"({rack.Number}) {rack.Name}", () => Table(RackRows(rack)));
                foreach (var system in station.Subsystems)
                    yield return (system.Name, () => Table(SubsystemRows(system)));
                yield return ("Properties", () => Table(Pairs(StationProperties(station))));
                break;
            case Step7ModuleView(var station, var module, var networks):
                yield return ("Properties", () => Table(Pairs(ModuleProperties(module))));
                if (InterfaceRows(module) is { Count: > 0 } interfaces)
                    yield return ($"Interfaces ({interfaces.Count})", () => Table(interfaces));
                if (networks.Connections.Where(c => c.Station == station.Name && c.Module == module.Name).ToList() is { Count: > 0 } connections)
                    yield return ($"Connections ({connections.Count})", () => Table(ConnectionRows(connections)));
                break;
            case Step7Subnet subnet:
                yield return ($"Nodes ({subnet.Nodes.Count})", () => Table(NodeRows(subnet)));
                yield return ("Properties", () => Table(Pairs(
                [
                    ("Name", subnet.Name), ("Kind", subnet.Kind),
                    ("Highest address", subnet.HighestAddress is { } h ? Number(h) : ""),
                ])));
                break;
            case Step7Block block:
                if (block.Sequence is { } sequence)
                    yield return ($"Sequencer ({sequence.Steps.Count})", () => WithDeclaration(block, Sequencer(sequence)));
                if (block.Source.Length > 0)
                    yield return ("SCL", () => WithDeclaration(block, Code(block.Source, new CodeLanguage(Step7: true))));
                if (block.Networks.Count > 0)
                    yield return ($"Networks ({block.Networks.Count})", () => WithDeclaration(block, Networks(block)));
                if (block.Values.Count > 0)
                    yield return ($"Values ({block.Values.Count})", () =>
                    {
                        var grid = (DataGrid)Table(ValueRows(block));
                        var rows = (System.Data.DataView)grid.ItemsSource;
                        string Name(System.Data.DataRowView row) => block.Values[rows.Table!.Rows.IndexOf(row.Row)].Name;
                        ObjectLinks.WithRows(grid, (item, _) => item is System.Data.DataRowView row ? new ObjectLink("#" + Name(row)) : null);
                        return ObjectLinks.WithPlaces(grid, at => at.Item is { } wanted && ObjectLinks.ShowRow(grid, rows.Cast<System.Data.DataRowView>().FirstOrDefault(r => Name(r) == wanted || Name(r).StartsWith(wanted + ".", StringComparison.OrdinalIgnoreCase))));
                    });
                if (block.Networks.Count == 0 && block.Source.Length == 0 && block.Interface.Any(s => s.Variables.Count > 0))
                    yield return ("Interface", () => StructureTable.View(StructureTable.Sections(Sections(block))));
                yield return ("Properties", () => Table(Pairs(BlockProperties(block))));
                if (block.Declaration.Trim().Length > 0)
                    yield return ("Declaration", () => Code(block.Declaration.Trim('\r', '\n'), new CodeLanguage(Step7: true)));
                break;
        }
    }

    // ---------- rows (also read by the checks) ----------

    /// <summary>The configuration table of a rack, as HW Config shows it: a module and below it its interfaces.</summary>
    internal static List<Dictionary<string, string?>> RackRows(Step7Rack rack) =>
        [.. rack.Modules.SelectMany(m => m.Submodules.Prepend(m)).Select(m => ModuleRow(m))];

    /// <summary>The devices of a DP master system or PROFINET IO system, each followed by its modules.</summary>
    internal static List<Dictionary<string, string?>> SubsystemRows(Step7Subsystem system)
    {
        var rows = new List<Dictionary<string, string?>>();
        foreach (var device in system.Devices)
        {
            rows.Add(new()
            {
                ["Address"] = device.Address is { } a ? Number(a) : "", ["Slot"] = "", ["Module"] = device.Name,
                ["Order number"] = Order(device.OrderNumber, device.GsdFile, device.TypeId), ["Firmware"] = device.Firmware,
                ["Diagnostic address"] = device.DiagnosticAddress is { } d ? Number(d) : "",
                ["I address"] = "", ["Q address"] = "", ["Subnet address"] = "", ["Comment"] = "",
            });
            foreach (var module in device.Modules.SelectMany(m => m.Submodules.Prepend(m)))
            {
                var row = ModuleRow(module);
                rows.Add(new Dictionary<string, string?> { ["Address"] = "" }.Concat(row).ToDictionary());
            }
        }
        return rows;
    }

    private static Dictionary<string, string?> ModuleRow(Step7Module m) => new()
    {
        ["Slot"] = m.Position,
        ["Module"] = m.Name,
        // an interface or port has no order number of its own
        ["Order number"] = m.SubSlot > 0 && m.OrderNumber.Length == 0 ? "" : Order(m.OrderNumber, m.GsdFile, m.TypeId),
        ["Firmware"] = m.Firmware,
        ["Diagnostic address"] = m.DiagnosticAddress is { } d ? Number(d) : "",
        ["I address"] = string.Join(", ", m.Inputs),
        ["Q address"] = string.Join(", ", m.Outputs),
        ["Subnet address"] = string.Join(", ", m.Interfaces.Select(Address)),
        ["Comment"] = m.Comment,
    };

    /// <summary>The order number; for a module from a GSD file the file; for a type the project does not describe its
    /// number.</summary>
    private static string Order(string orderNumber, string gsdFile, int typeId) =>
        orderNumber.Length > 0 ? orderNumber : gsdFile.Length > 0 ? gsdFile : typeId != 0 ? "type " + Number(typeId) : "";

    private static string Address(Step7Interface i) =>
        i.Address is { } a ? Number(a) : i.IpAddress.Length > 0 ? i.IpAddress : i.MacAddress;

    internal static List<(string, string)> StationProperties(Step7Station s) =>
    [
        ("Name", s.Name), ("Type", s.Type), ("Racks", Number(s.Racks.Count)),
        ("Modules", Number(s.AllModules().Count())), ("Comment", s.Comment),
    ];

    internal static List<(string, string)> ModuleProperties(Step7Module m) =>
    [
        ("Name", m.Name), ("Slot", m.Position), ("Order number", Order(m.OrderNumber, m.GsdFile, m.TypeId)),
        ("Firmware", m.Firmware), ("Fail-safe", m.FailSafe ? "yes" : ""),
        ("Partner port", string.Join("; ", m.PartnerPorts)),
        ("Diagnostic address", m.DiagnosticAddress is { } d ? Number(d) : ""),
        ("S7 program", m.Program), ("Comment", m.Comment),
    ];

    /// <summary>The interfaces of a module and its submodules, as the properties of the interface show them.</summary>
    internal static List<Dictionary<string, string?>> InterfaceRows(Step7Module module) =>
        [.. module.Submodules.Prepend(module).SelectMany(m => m.Interfaces.Select(i => new Dictionary<string, string?>
        {
            ["Slot"] = m.Position, ["Interface"] = m.Name, ["Kind"] = i.Kind,
            ["Address"] = i.Address is { } a ? Number(a) : i.IpAddress,
            ["Subnet mask"] = i.SubnetMask, ["Router"] = i.Router, ["MAC address"] = i.MacAddress,
            ["Subnet"] = i.Subnet.Length > 0 ? i.Subnet : "not networked",
        }))];

    internal static List<Dictionary<string, string?>> SubnetRows(Step7Nets networks) =>
        [.. networks.Subnets.Select(s => new Dictionary<string, string?>
        {
            ["Subnet"] = s.Name, ["Kind"] = s.Kind, ["Nodes"] = Number(s.Nodes.Count),
            ["Highest address"] = s.HighestAddress is { } h ? Number(h) : "",
        })];

    internal static List<Dictionary<string, string?>> NodeRows(Step7Subnet subnet) =>
        [.. subnet.Nodes.Select(n => new Dictionary<string, string?>
        {
            ["Address"] = n.Address, ["Station"] = n.Station, ["Module"] = n.Module,
            ["Subnet mask"] = n.Interface.SubnetMask, ["MAC address"] = n.Interface.MacAddress,
        })];

    /// <summary>The port interconnections of all stations, as the Topology tab of each port sets them.</summary>
    internal static List<Dictionary<string, string?>> TopologyRows(Step7Hardware hardware) =>
        [.. hardware.Stations.SelectMany(st => st.AllModules().SelectMany(m => m.PartnerPorts.Select(p => new Dictionary<string, string?>
        {
            ["Station"] = st.Name, ["Port"] = m.Name, ["Position"] = m.Position, ["Partner port"] = p,
        })))];

    /// <summary>The calls of the communication blocks with the connection each one uses.</summary>
    internal static List<Dictionary<string, string?>> UseRows(IEnumerable<Step7ConnectionUse> uses) =>
        [.. uses.Select(u => new Dictionary<string, string?>
        {
            ["S7 program"] = u.Program, ["Block"] = u.Block, ["Network"] = Number(u.Network), ["Call"] = u.Call,
            ["ID"] = u.Id, ["LADDR"] = u.Address,
            ["Connection"] = u.Connection is { } c ? $"{c.Station} / {c.Module}  {c.LocalIdText}  {c.Type}" : "",
            ["Partner"] = u.Connection is { } p ? p.PartnerStation.Length > 0 ? $"{p.PartnerStation} / {p.PartnerModule}" : "unspecified" : "",
        })];

    /// <summary>The connection table of NetPro.</summary>
    internal static List<Dictionary<string, string?>> ConnectionRows(IEnumerable<Step7Connection> connections) =>
        [.. connections.Select(c => new Dictionary<string, string?>
        {
            ["Local ID"] = c.LocalIdText,
            ["Partner"] = c.PartnerStation.Length > 0 ? $"{c.PartnerStation} / {c.PartnerModule}" : "unspecified",
            ["Type"] = c.Type,
            ["Station"] = c.Station, ["Module"] = c.Module,
            ["Partner ID"] = c.PartnerId is { } id ? id.ToString("X", CultureInfo.InvariantCulture) : "",
            ["Partner address"] = c.PartnerAddress is { } a ? Number(a) : "",
            ["Active connection establishment"] = c.Active ? "yes" : "",
            ["Name"] = c.Name, ["Comment"] = c.Comment,
        })];

    internal static List<(string, string)> ProjectRows(Step7ProjectContent content) =>
    [
        ("Name", content.Info.Name),
        ("Kind", content.Info.Kind == Step7ProjectKind.Library ? "STEP 7 library" : "STEP 7 project"),
        ("Created", Time(content.Info.Created)),
        ("Modified", Time(content.Info.Modified)),
        ("Folder", content.Info.Folder),
    ];

    internal static List<Dictionary<string, string?>> ProgramRows(Step7ProjectContent content) =>
        [.. content.Programs.Select(p => new Dictionary<string, string?>
        {
            ["Name"] = p.Name, ["Blocks"] = Number(p.Blocks.Count), ["Sources"] = Number(p.Sources.Count),
            ["Symbols"] = Number(p.Symbols.Count), ["Modified"] = Time(p.Modified),
        })];

    internal static List<Dictionary<string, string?>> BlockRows(Step7Program program)
    {
        var symbols = SymbolNames(program);
        return [.. Ordered(program.Blocks).Select(b => new Dictionary<string, string?>
        {
            ["Block"] = b.Name,
            ["Symbolic name"] = symbols.GetValueOrDefault(b.Type + " " + b.Number, ""),
            ["Language"] = b.Language,
            ["Title"] = b.Title,
            ["Size"] = b.CodeLength > 0 ? Number(b.CodeLength) : "",
            ["Author"] = b.Author,
            ["Version"] = b.Version,
            ["Modified"] = Time(b.Modified),
            ["Protected"] = b.IsKnowHowProtected ? "yes" : "",
        })];
    }

    internal static List<Dictionary<string, string?>> SymbolRows(Step7Program program) =>
        [.. program.Symbols.Select(s => new Dictionary<string, string?>
        {
            ["Symbol"] = s.Name, ["Address"] = s.Address, ["Data type"] = s.DataType, ["Comment"] = s.Comment,
        })];

    internal static List<Dictionary<string, string?>> ValueRows(Step7Block block) =>
        [.. block.Values.Select(v => new Dictionary<string, string?>
        {
            ["Address"] = v.Address, ["Name"] = v.Name, ["Data type"] = v.DataType, ["Initial value"] = v.InitialValue,
            ["Actual value"] = v.ActualValue, ["Comment"] = v.Comment,
        })];

    /// <summary>The declaration in the form the interface table reads; sections without variables are left out.</summary>
    internal static JsonArray Sections(Step7Block block)
    {
        static JsonArray Members(IEnumerable<Step7Variable> variables) => new([.. variables.Select(v =>
        {
            var member = new JsonObject { ["name"] = v.Name, ["dataType"] = v.DataType, ["startValue"] = v.InitialValue, ["comment"] = v.Comment };
            if (v.Members.Count > 0) member["members"] = Members(v.Members);
            return (JsonNode)member;
        })]);
        return new([.. block.Interface.Where(s => s.Variables.Count > 0)
            .Select(s => (JsonNode)new JsonObject { ["section"] = s.Name, ["members"] = Members(s.Variables) })]);
    }

    /// <summary>The program of a block with its declaration on top, as in the block editor.</summary>
    private static UIElement WithDeclaration(Step7Block block, UIElement program) =>
        Sections(block) is { Count: > 0 } sections ? BlockView.WithInterface(sections, program, block.Type, null, step7: true) : program;

    internal static List<(string, string)> BlockProperties(Step7Block b) =>
    [
        ("Block", b.Name), ("Language", b.Language), ("Source", b.SourceName), ("Title", b.Title), ("Comment", b.Comment), ("Name (header)", b.HeaderName),
        ("Family", b.Family), ("Author", b.Author), ("Version", b.Version), ("Code modified", Time(b.Modified)),
        ("Interface modified", Time(b.InterfaceModified)), ("Size", b.CodeLength > 0 ? Number(b.CodeLength) + " bytes" : ""),
        ("Know-how protection", b.IsKnowHowProtected ? "yes" : ""),
    ];

    private static Dictionary<string, string> SymbolNames(Step7Program program)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in program.Symbols)
            names.TryAdd(s.Address, s.Name);
        return names;
    }

    private static string Time(DateTime? t) => t?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "";

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static List<Dictionary<string, string?>> Pairs(List<(string Label, string Value)> rows) =>
        [.. rows.Where(r => r.Value.Length > 0).Select(r => new Dictionary<string, string?> { ["Property"] = r.Label, ["Value"] = r.Value })];

    // ---------- views ----------

    private static UIElement Table(List<Dictionary<string, string?>> rows) => DetailViews.Grid(DetailViews.ToTable(rows), false);

    /// <summary>The node below the folder that a row of its list stands for.</summary>
    internal static TreeNode? Target(TreeNode folder, string name) => folder.Children.FirstOrDefault(c => c.Name == name);

    /// <summary>A list of the objects of a folder: a double click on a row or its context menu opens the object.</summary>
    private static UIElement Opening(UIElement table, string column, TreeNode folder)
    {
        if (table is not DataGrid { ItemsSource: System.Data.DataView { Table: { } rows } } grid) return table;
        var named = rows.Columns.Cast<System.Data.DataColumn>().FirstOrDefault(c => c.Caption == column || c.ColumnName == column);
        return DetailViews.OpenOnDoubleClick(grid, row => named is null ? null : Target(folder, row[named] as string ?? ""));
    }

    private static TextBox Code(string text, CodeLanguage language)
    {
        var box = CodeBox(text);
        ObjectLinks.WithCode(box, language);
        return ObjectLinks.WithPlaces(box, at =>
        {
            if (at.Network == 0) return ObjectLinks.ShowLine(box, at.Line);
            // the line of a network: behind its head, which ends with an empty line
            var lines = text.Split('\n');
            var head = Array.FindIndex(lines, l => l.StartsWith("Network " + Number(at.Network), StringComparison.Ordinal) && !char.IsAsciiDigit(l.ElementAtOrDefault(8 + Number(at.Network).Length)));
            if (head < 0) return false;
            while (head < lines.Length - 1 && lines[head].TrimEnd('\r').Length > 0) head++;
            return ObjectLinks.ShowLine(box, head + 1 + Math.Max(1, at.Line));
        });
    }

    /// <summary>The language of the statements shown.</summary>
    private static CodeLanguage Statements => new(Statements: true, Step7: true, German: Mnemonics == Mc7Mnemonics.German);

    private static TextBox CodeBox(string text) => new()
    {
        Text = text,
        IsReadOnly = true,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(8),
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 12.5,
        TextWrapping = TextWrapping.NoWrap,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        AcceptsReturn = true,
    };

    /// <summary>The view of the networks a block opens with: the language it was written in when its networks are
    /// logic, else the statement list.</summary>
    internal static string DefaultView(Step7Block block) =>
        block.Language is "LAD" or "FBD" && block.Networks.Any(n => n.Rungs.Count > 0) ? block.Language : "STL";

    /// <summary>The networks of a block as statement list, ladder diagram or function block diagram, with the choice
    /// of the view and of the mnemonics above them.</summary>
    internal static UIElement Networks(Step7Block block)
    {
        var content = new ContentControl();
        var view = new ComboBox { Width = 70, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        foreach (var v in new[] { "STL", "LAD", "FBD" })
            view.Items.Add(v);
        view.SelectedItem = DefaultView(block);
        var mnemonics = new ComboBox { Width = 130, VerticalAlignment = VerticalAlignment.Center };
        mnemonics.Items.Add("International");
        mnemonics.Items.Add("German");
        mnemonics.SelectedIndex = Mnemonics == Mc7Mnemonics.German ? 1 : 0;
        void Show()
        {
            Mnemonics = mnemonics.SelectedIndex == 1 ? Mc7Mnemonics.German : Mc7Mnemonics.International;
            content.Content = view.SelectedItem as string switch
            {
                "LAD" => Diagrams(block, Step7DiagramKind.Ladder),
                "FBD" => Diagrams(block, Step7DiagramKind.FunctionBlock),
                _ => Code(block.ToText(Mnemonics), Statements),
            };
        }
        view.SelectionChanged += (_, _) => Show();
        mnemonics.SelectionChanged += (_, _) => Show();
        var muted = (Brush)Application.Current.FindResource("Muted");
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 10, 6) };
        bar.Children.Add(new TextBlock { Text = "View", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Foreground = muted });
        bar.Children.Add(view);
        bar.Children.Add(new TextBlock { Text = "Mnemonics", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Foreground = muted });
        bar.Children.Add(mnemonics);
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(content);
        Show();
        return panel;
    }

    /// <summary>The sequencer of a block written in S7-GRAPH as a chart.</summary>
    internal static UIElement Sequencer(Step7Sequence sequence, CodeLanguage? language = null) => Picture(Step7Diagram.Draw(sequence), language ?? new CodeLanguage(Step7: true));

    /// <summary>A drawing at its size, scrollable.</summary>
    private static UIElement Picture(OpenPEData.Graphics.SceneDrawing drawing, CodeLanguage? code = null)
    {
        var picture = ScenePainter.Element(drawing, code);
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        picture.VerticalAlignment = VerticalAlignment.Top;
        picture.Margin = new Thickness(12);
        return new ScrollViewer { Content = picture, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>One network below the other: title, comment, then the diagram, or the statements when the network is
    /// no logic (as the STEP 7 editor shows such a network).</summary>
    private static UIElement Diagrams(Step7Block block, Step7DiagramKind kind) => new ScrollViewer
    {
        Content = DiagramList(block, kind, null), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    /// <summary>The networks of a block drawn in LAD or FBD, or as statements without a <paramref name="kind"/>, with the program status when it is given (the values after
    /// the statement at each MC7 address); statements then have the columns of the program status beside them.</summary>
    internal static StackPanel DiagramList(Step7Block block, Step7DiagramKind? kind, IReadOnlyDictionary<int, S7CommStatusLine>? after, StatusColumns? columns = null)
    {
        columns ??= StatusColumns.Step7;
        var lists = block.Networks.ToDictionary(n => n, n =>
        {
            var lines = new List<string>();
            var statements = new List<(int Line, Mc7Statement Statement)>();
            foreach (var s in n.Lines)
            {
                if (s.Operation.Length > 0 && s.Length > 0) statements.Add((lines.Count, s));
                lines.Add(Step7Block.Line(s, Mnemonics));
                lines.AddRange(s.Parameters.Select(p => "            " + p));
            }
            return (lines, statements);
        });
        double automatic = StatementGrid.Automatic(lists.Values.SelectMany(l => l.lines));
        var status = after?.ToDictionary(a => a.Key, a => a.Value.StatusWord);
        var list = new StackPanel { Margin = new Thickness(12, 4, 12, 12) };
        var muted = Application.Current?.TryFindResource("Muted") as Brush ?? LadDiagram.Fill("#5F6B7A");
        foreach (var network in block.Networks)
        {
            list.Children.Add(new TextBlock
            {
                Tag = network.Number, Text = network.Title.Length > 0 ? $"Network {network.Number}: {network.Title}" : $"Network {network.Number}",
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2),
            });
            if (network.Comment.Length > 0)
                list.Children.Add(new TextBlock { Text = network.Comment, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
            if (kind is { } drawn && (status is null ? Step7Diagram.Draw(network, drawn) : Step7Diagram.Draw(network, drawn, status)) is { } drawing)
            {
                var picture = ScenePainter.Element(drawing, new CodeLanguage(Step7: true));
                picture.HorizontalAlignment = HorizontalAlignment.Left;
                list.Children.Add(picture);
                continue;
            }
            var (lines, statements) = lists[network];
            var view = new StatementGrid(lines, columns: true, Statements);
            if (after != null)
            {
                var cells = new Dictionary<int, Dictionary<string, StatusCell>>();
                foreach (var (line, s) in statements)
                {
                    // a line can stand for several statements (a block call, the access to a data block): the state after the last one that ran
                    var last = Enumerable.Range(s.Offset, s.Length).Reverse().Select(after.GetValueOrDefault).FirstOrDefault(l => l is not null);
                    if (last is not null) cells[line] = columns.Cells(last);
                }
                view.AddColumns(columns, automatic, cells);
            }
            list.Children.Add(view);
        }
        return ObjectLinks.WithPlaces(list, at =>
        {
            if (list.Children.OfType<FrameworkElement>().FirstOrDefault(c => c.Tag is int number && number == at.Network) is not { } head) return false;
            (list.Parent as ScrollViewer)?.ScrollToEnd();
            list.UpdateLayout();
            head.BringIntoView();
            return true;
        });
    }
}
