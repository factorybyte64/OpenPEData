using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Viewer;

/// <summary>A place inside an object, to show it there.</summary>
/// <param name="Network">The network; 0: none.</param>
/// <param name="Line">The line of the text of the network or block, counted from 1; 0: none.</param>
/// <param name="Item">A row of the object: a tag, an element of a data block or data type, a screen item.</param>
internal sealed record Location(int Network = 0, int Line = 0, string? Item = null);

/// <summary>An object with the element chosen in it.</summary>
/// <param name="Node">The object in the tree; null when the project does not have it (an address without a tag, a system block).</param>
/// <param name="Element">A tag of a table, a variable of a block (#name), an element of a data block, an address; null: the object itself.</param>
internal sealed record ReferenceTarget(TreeNode? Node, string? Element, string Display)
{
    public bool IsLocal => Element?.StartsWith('#') == true;
}

/// <summary>One use of an object.</summary>
/// <param name="User">The object that uses it.</param>
/// <param name="Text">As the program writes it.</param>
internal sealed record Usage(TreeNode User, string Place, Location At, string Text, string? Access, ReferenceTarget Used);

/// <summary>A row of the cross-references.</summary>
/// <param name="Opens">What a double click opens.</param>
internal sealed record CrossReferenceRow(TreeNode? Opens, Location At, string Object, string? Address, string Reference, string Place, string? Access, string? As, string Path);

/// <summary>Where the objects of a project are used, with place and access. It is read from the program, the declarations and the
/// screens themselves.</summary>
internal sealed partial class CrossReferences
{
    /// <summary>The objects of a PLC, an HMI device, an S7 program or a connected CPU, which programs address by name.</summary>
    internal sealed class Scope
    {
        private readonly Dictionary<string, TreeNode> _objects = new(StringComparer.OrdinalIgnoreCase), _numbers = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (TreeNode Table, string Name)> _tags = new(StringComparer.OrdinalIgnoreCase), _addresses = new(StringComparer.OrdinalIgnoreCase);

        private readonly OnlineProgram? _program;

        public TreeNode Node { get; }
        public CodeLanguage Language { get; }

        /// <summary>What a block declares: from the project or, when it has been read, from the CPU.</summary>
        public JsonObject? Declaration(TreeNode? node) => node is null ? null : node.Data as JsonObject ?? _program?.Blocks.GetValueOrDefault(node)?.Declaration;

        public Step7Block? Step7(TreeNode? node) => node is null ? null : node.Tag as Step7Block ?? _program?.Step7.GetValueOrDefault(node);

        /// <param name="online">The program of a connected CPU, when it has been read.</param>
        public Scope(TreeNode node, OnlineProgram? online = null)
        {
            Node = node;
            _program = online;
            Language = new CodeLanguage(Step7: node.Kind == NodeKind.Step7Program || Below(node).Any(n => n.Tag is Online.S7Comm.S7CommBlock));
            foreach (var n in Below(node))
                switch (n.Kind)
                {
                    case NodeKind.Block or NodeKind.PlcType or NodeKind.Screen:
                        _objects.TryAdd(n.Name, n);
                        if (TreeBuilder.Str(n.Data?["namespace"]) is { Length: > 0 } space) _objects.TryAdd(space + "." + n.Name, n);
                        if (n.Kind == NodeKind.Block && n.Suffix is { } number) _numbers.TryAdd(number, n);
                        break;
                    case NodeKind.OnlineBlock or NodeKind.Step7Block or NodeKind.BlockFile:
                        _objects.TryAdd(n.Name, n);
                        _numbers.TryAdd(n.Tag is Step7Block or Online.S7Comm.S7CommBlock ? n.Name : n.Suffix ?? n.Name, n);
                        break;
                    case NodeKind.TagTable:
                        foreach (var tag in TreeBuilder.Arr(n.Data?["tags"]).Concat(TreeBuilder.Arr(n.Data?["userConstants"])))
                            if (TreeBuilder.Str(tag["name"]) is { } name)
                            {
                                _tags.TryAdd(name, (n, name));
                                if (node.Kind == NodeKind.Plc && TreeBuilder.Str(tag["address"]) is { Length: > 1 } address) _addresses.TryAdd(address.TrimStart('%'), (n, name));
                            }
                        break;
                    case NodeKind.Step7Symbols when n.Tag is Step7Program program:
                        foreach (var s in program.Symbols)
                        {
                            var address = s.Address.Replace(" ", "");
                            _tags.TryAdd(s.Name, (n, s.Name));
                            _addresses.TryAdd(address, (n, s.Name));
                        }
                        foreach (var s in program.Symbols)
                            if (_numbers.TryGetValue(s.Address.Replace(" ", ""), out var block)) _objects.TryAdd(s.Name, block);
                        break;
                }
            foreach (var tag in online?.Tags ?? [])
            {
                var table = TagTable(node, tag);
                if (table is null) break;
                _tags.TryAdd(tag.Name, (table, tag.Name));
                if (tag.Address is { Length: > 1 } address) _addresses.TryAdd(address.TrimStart('%'), (table, tag.Name));
            }
        }

        private static IEnumerable<TreeNode> Below(TreeNode node) => node.Children.SelectMany(c => Below(c).Prepend(c));

        /// <summary>The table of a tag of a connected CPU; the node of all tags when the CPU does not tell the table.</summary>
        internal static TreeNode? TagTable(TreeNode online, Online.S7CommPlus.OnlineVariable tag) =>
            Below(online).FirstOrDefault(n => n.Tag is Online.S7CommPlus.Blocks.CpuTagTable table && tag.Key is { } key && table.Tags.Contains(key))
            ?? online.Children.FirstOrDefault(n => n.Kind == NodeKind.OnlineTags);

        public bool HasTag(string name) => _tags.ContainsKey(name);

        public TreeNode? Object(string name) => _objects.GetValueOrDefault(name);

        /// <summary>The object a text stands for in the program of <paramref name="at"/>; null when the text names nothing.</summary>
        public ReferenceTarget? Resolve(TreeNode? at, string? text, bool german = false)
        {
            if (ObjectName.Parse(text, Language with { German = german }) is not { } name) return null;
            if (name.IsLocal)
                return at is null ? null : IsData(at) ? new(at, name.Path, $"{at.Name}.{name.Path}") : new(at, "#" + name.Path, "#" + name.Path);
            if (name.IsAddress)
            {
                // a block or an element of a data block without its name
                if (_numbers.TryGetValue(name.Root, out var block))
                {
                    if (name.Path == name.Root) return new(block, null, block.Name);
                    var data = Data(name.Path, name.Root);
                    return new(block, Step7(block)?.Values.FirstOrDefault(v => v.Address == Offset(data))?.Name ?? data, name.Path);
                }
                return _addresses.TryGetValue(name.Path, out var at1) ? new(at1.Table, at1.Name, at1.Name) : new(null, "%" + name.Path, name.Path);
            }
            if (_tags.TryGetValue(name.Path, out var tag) && !_objects.ContainsKey(name.Path)) return new(tag.Table, tag.Name, tag.Name);
            if (_objects.TryGetValue(name.Path, out var whole)) return new(whole, null, whole.Name);
            if (_objects.TryGetValue(name.Root, out var node))
                return new(node, name.Path[name.Root.Length..].TrimStart('.') is { Length: > 0 } path ? path : null, name.Path);
            // an element of a tag of a data type
            if (_tags.TryGetValue(name.Root, out var structured)) return new(structured.Table, name.Path, name.Path);
            return new(null, name.Path, name.Path);
        }

        /// <summary>The place of DBX4.1 or DBW2 as the declaration writes it: 4.1, 2.0.</summary>
        private static string Offset(string data) => data.TrimStart('D', 'B', 'X', 'W') is var number && number.Contains('.') ? number : number + ".0";

        private static string Data(string path, string root) => path[root.Length..].TrimStart('.');

        internal static bool IsData(TreeNode node) => node.Suffix?.StartsWith("DB", StringComparison.Ordinal) == true || (node.Tag as Step7Block)?.Type == "DB" || node.Name.StartsWith("DB", StringComparison.Ordinal) && node.Tag is Online.S7Comm.S7CommBlock;
    }

    [GeneratedRegex(@"""((?:[^""\\\r\n]|\\.)*)""|'((?:[^'\\\r\n]|\\.)*)'|`([^`$\\]*)`")]
    private static partial Regex Literal();

    private readonly List<Scope> _scopes = [];
    private readonly List<Usage> _usages = [];
    private ILookup<TreeNode, Usage>? _byUser, _byUsed;
    private ILookup<string, Usage>? _byAddress;

    private readonly OnlineProgram? _program;

    /// <param name="top">The trees of the project, or that of a connected CPU.</param>
    /// <param name="program">The program of the CPU.</param>
    public CrossReferences(IEnumerable<TreeNode> top, OnlineProgram? program = null)
    {
        _program = program;
        static IEnumerable<TreeNode> Roots(TreeNode n) => IsScope(n) ? [n] : n.Children.SelectMany(Roots);
        _scopes.AddRange(top.SelectMany(Roots).Select(n => new Scope(n, program)));
    }

    /// <summary>Reads the programs, the first time a question needs them.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_byUser), nameof(_byUsed), nameof(_byAddress))]
    private void Read()
    {
        if (_byUser is not null && _byUsed is not null && _byAddress is not null) return;
        foreach (var scope in _scopes)
            if (scope.Node.Kind == NodeKind.Plc) ReadPlc(scope);
            else if (scope.Node.Kind == NodeKind.Hmi) ReadHmi(scope);
            else if (scope.Node.Kind == NodeKind.Step7Program) ReadStep7(scope);
            else if (scope.Node.Kind == NodeKind.Online && _program is not null)
            {
                ReadOnline(scope, _program);
                ReadStep7(scope);
            }
        _byUser = _usages.ToLookup(u => u.User);
        _byUsed = _usages.Where(u => u.Used.Node is not null).ToLookup(u => u.Used.Node!);
        _byAddress = _usages.Where(u => u.Used.Node is null).ToLookup(u => u.Used.Element ?? "", StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsScope(TreeNode node) => node.Kind is NodeKind.Plc or NodeKind.Hmi or NodeKind.Step7Program or NodeKind.Online or NodeKind.BlockFiles;

    public Scope? ScopeNamed(string? name) => _scopes.Find(s => TreeBuilder.Str(s.Node.Data?["name"]) == name);

    /// <summary>The scope a node is in; one of a connected CPU or a folder of blocks is made anew, because its blocks can change.</summary>
    public Scope? ScopeOf(TreeNode? node)
    {
        for (; node is not null; node = node.Parent)
            if (IsScope(node)) return _scopes.Find(s => s.Node == node) ?? new Scope(node);
        return null;
    }

    public IReadOnlyList<Usage> Usages
    {
        get
        {
            Read();
            return _usages;
        }
    }

    /// <summary>Whether anything is known about what the object uses; not for a block without a readable program.</summary>
    public bool Knows(TreeNode user)
    {
        Read();
        return _byUser.Contains(user);
    }

    /// <summary>What stands behind a row of an object: the PLC tag of an HMI tag, the data type of an element.</summary>
    public ReferenceTarget? Behind(ReferenceTarget target)
    {
        Read();
        return target is { Node: { } node, Element: { } element } ? _byUser[node].FirstOrDefault(u => u.At.Item == element.TrimStart('#') && u.At.Network == 0 && u.At.Line == 0)?.Used : null;
    }

    // ---------- reading ----------

    private void Add(Scope scope, TreeNode user, string place, Location at, string text, string? access, Scope? of = null)
    {
        if ((of ?? scope).Resolve(user, text) is { } used && !(used.Node == user && used.Element is null)) _usages.Add(new Usage(user, place, at, text, access, used));
    }

    private void ReadPlc(Scope scope)
    {
        foreach (var node in Below(scope.Node))
            switch (node.Kind)
            {
                case NodeKind.Block when node.Data is JsonObject block: ReadBlock(scope, node, block); break;
                case NodeKind.PlcType when node.Data is JsonObject type: ReadTypes(scope, node, type["members"], ""); break;
                case NodeKind.TagTable:
                    foreach (var tag in TreeBuilder.Arr(node.Data?["tags"]))
                        ReadType(scope, node, TreeBuilder.Str(tag["dataType"]), TreeBuilder.Str(tag["name"]) ?? "");
                    break;
                case NodeKind.WatchTable:
                    foreach (var entry in TreeBuilder.Arr(node.Data?["entries"]))
                        if ((TreeBuilder.Str(entry["name"]) is { Length: > 0 } name ? name : TreeBuilder.Str(entry["address"])) is { Length: > 0 } text)
                            Add(scope, node, "", new(Item: text), text, null);
                    break;
            }
    }

    private static IEnumerable<TreeNode> Below(TreeNode node) => node.Children.SelectMany(c => Below(c).Prepend(c));

    /// <summary>The data types of tags, variables and elements that the project defines itself.</summary>
    private void ReadType(Scope scope, TreeNode user, string? type, string path)
    {
        if (type is null || !type.Contains('"')) return;
        foreach (var name in CodeReferences.Read(type, scope.Language)) Add(scope, user, path, new(Item: path), name.Text, Access.Type);
    }

    private void ReadTypes(Scope scope, TreeNode user, JsonNode? members, string prefix)
    {
        foreach (var m in TreeBuilder.Arr(members))
        {
            var path = prefix + TreeBuilder.Str(m["name"]);
            ReadType(scope, user, TreeBuilder.Str(m["dataType"]), path);
            // the elements of a variable of a data type belong to the type
            if (TreeBuilder.Str(m["dataType"])?.Contains('"') != true) ReadTypes(scope, user, m["members"], path + ".");
        }
    }

    private void ReadBlock(Scope scope, TreeNode node, JsonObject block)
    {
        foreach (var section in TreeBuilder.Arr(block["interface"])) ReadTypes(scope, node, section["members"], "");
        ReadTypes(scope, node, block["members"], "");
        if (TreeBuilder.Str(block["instanceOf"]) is { Length: > 0 } of) Add(scope, node, "", new(), Quote(of), Access.Instance);

        var networks = TreeBuilder.Arr(block["networks"]).ToList();
        // a block written in SCL has one network, which the editor does not show as such
        var single = networks.Count == 1 && networks[0]["scl"] is not null;
        foreach (var (network, index) in networks.Select((n, i) => (n, i)))
        {
            var number = (int?)network["index"] ?? index + 1;
            var place = single ? "" : TreeBuilder.Str(network["graphRole"]) is { } role
                ? string.Join(" ", new[] { TreeBuilder.Str(network["graphElement"]), role }.Where(s => !string.IsNullOrEmpty(s))) : $"Network {number}";
            foreach (var part in TreeBuilder.Arr(network["parts"]))
            {
                var name = TreeBuilder.Str(part["name"]) ?? "";
                switch (TreeBuilder.Str(part["kind"]))
                {
                    case "operand" when TreeBuilder.Str(part["scope"]) != "Constant" && TreeBuilder.Str(part["identKind"]) is not ("LiteralConstant" or "LocalConstant" or "Label") && name.Length > 0:
                        Add(scope, node, place, new(number), ProjectNetworks.Name(part), TreeBuilder.Str(part["access"]) switch { "RW" => Access.Both, "Write" => Access.Write, "Read" => Access.Read, _ => null });
                        break;
                    case "call":
                        Add(scope, node, place, new(number), Quote(name), Access.Call);
                        goto case "instruction";
                    case "instruction":
                        if (part["instance"] is JsonObject instance) Add(scope, node, place, new(number), ProjectNetworks.Name(instance), Access.Instance);
                        break;
                }
            }
            foreach (var action in TreeBuilder.Arr(network["actions"]))
            {
                var text = string.Join(" ", TreeBuilder.Arr(action["operands"]).Select(o => DetailViews.Scalar(o)));
                var calls = TreeBuilder.Str(action["qualifier"]) == "CALL";
                foreach (var r in CodeReferences.Read(text, scope.Language))
                    AddCode(scope, node, place, new(number), r with { Access = calls && r.Start == text.Length - text.TrimStart().Length ? Access.Call : text.Contains(":=") || r.Access == Access.Call ? r.Access : Access.Write });
            }
            if (TreeBuilder.Str(network["scl"]) is { Length: > 0 } scl) ReadCode(scope, node, place, single ? 0 : number, scl, scope.Language);
            if (TreeBuilder.Str(network["stl"]) is { Length: > 0 } stl) ReadCode(scope, node, place, number, stl, scope.Language with { Statements = true });
        }
    }

    private void ReadCode(Scope scope, TreeNode node, string place, int network, string text, CodeLanguage language)
    {
        foreach (var r in CodeReferences.Read(text, language, (callee, parameter) => Section(scope, node, callee, parameter)))
            AddCode(scope, node, (place.Length > 0 ? place + ", line " : "Line ") + r.Line, new(network, r.Line), r);
    }

    private void AddCode(Scope scope, TreeNode node, string place, Location at, CodeReference r)
    {
        Add(scope, node, place, at, r.Text, r.Access);
        // the call of an instance is also one of its function block
        if (r.Access == Access.Call && TypeOf(scope, scope.Resolve(node, r.Text)) is { } type) _usages.Add(new Usage(node, place, at, r.Text, Access.Call, new(type, null, type.Name)));
    }

    /// <summary>The function block of an instance: of an instance data block or a variable; null for other objects.</summary>
    internal static TreeNode? TypeOf(Scope scope, ReferenceTarget? target)
    {
        if (scope.Step7(target?.Node) is { } step7 && target is not null)
        {
            IEnumerable<Step7Variable> variables = step7.Interface.SelectMany(s => s.Variables);
            string? declared = null;
            foreach (var part in (target.Element ?? "").TrimStart('#').Split('.'))
            {
                if (variables.FirstOrDefault(v => v.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } variable) return null;
                (declared, variables) = (variable.DataType, variable.Members);
            }
            return scope.Resolve(null, declared) is { Node: { } fb } && scope.Step7(fb) is { Type: "FB" or "SFB" } ? fb : null;
        }
        if (target is null || scope.Declaration(target.Node) is not { } block) return null;
        if (target.Element is null) return TreeBuilder.Str(block["instanceOf"]) is { Length: > 0 } of ? scope.Object(of.Trim('"')) : null;
        var type = DataType(block, target.Element.TrimStart('#'));
        return type is null || !type.Contains('"') ? null : scope.Object(type[(type.IndexOf('"') + 1)..].Split('"')[0]);
    }

    /// <summary>The declared data type of a variable or an element.</summary>
    internal static string? DataType(JsonObject block, string path)
    {
        var level = TreeBuilder.Arr(block["interface"]).SelectMany(s => TreeBuilder.Arr(s["members"])).Concat(TreeBuilder.Arr(block["members"])).Concat(TreeBuilder.Arr(block["tags"]));
        string? type = null;
        foreach (var part in Regex.Replace(path, @"\[[^\]]*\]", "").Split('.'))
        {
            if (level.FirstOrDefault(m => string.Equals(TreeBuilder.Str(m["name"]), part, StringComparison.OrdinalIgnoreCase)) is not { } member) return null;
            type = TreeBuilder.Str(member["dataType"]);
            level = TreeBuilder.Arr(member["members"]);
        }
        return type;
    }

    private static string? Section(Scope scope, TreeNode node, string callee, string parameter)
    {
        var target = scope.Resolve(node, callee);
        var block = TypeOf(scope, target) ?? target?.Node;
        if (scope.Step7(block) is { } step7)
            return step7.Interface.FirstOrDefault(s => s.Variables.Any(v => v.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase)))?.Name;
        return TreeBuilder.Str(TreeBuilder.Arr(scope.Declaration(block)?["interface"]).FirstOrDefault(s => TreeBuilder.Arr(s["members"]).Any(m => string.Equals(TreeBuilder.Str(m["name"]), parameter, StringComparison.OrdinalIgnoreCase)))?["section"]);
    }

    private static string Quote(string name) => name.StartsWith('"') ? name : "\"" + name + "\"";

    private void ReadHmi(Scope scope)
    {
        foreach (var node in Below(scope.Node))
            switch (node.Kind)
            {
                case NodeKind.TagTable:
                    foreach (var tag in TreeBuilder.Arr(node.Data?["tags"]))
                        if (TreeBuilder.Str(tag["plcTag"]) is { Length: > 0 } used)
                        {
                            var plc = TreeBuilder.Str(tag["plcName"]);
                            var name = TreeBuilder.Str(tag["name"]) ?? "";
                            if (_scopes.Find(s => s.Node.Kind == NodeKind.Plc && TreeBuilder.Str(s.Node.Data?["name"]) == plc) is { } of) Add(scope, node, name, new(Item: name), used, null, of);
                        }
                    break;
                case NodeKind.Alarms:
                    foreach (var alarm in TreeBuilder.Arr(node.Data?["discreteAlarms"]).Concat(TreeBuilder.Arr(node.Data?["analogAlarms"])))
                        if (TreeBuilder.Str(alarm["triggerTag"]) is { Length: > 0 } trigger)
                            Add(scope, node, TreeBuilder.Str(alarm["name"]) ?? "", new(Item: TreeBuilder.Str(alarm["name"])), trigger, Access.Read);
                    break;
                case NodeKind.Screen when node.Data is JsonObject screen:
                    ReadScreen(scope, node, screen, null);
                    foreach (var item in TreeBuilder.Arr(screen["items"])) ReadScreen(scope, node, item, TreeBuilder.Str(item["name"]));
                    break;
                case NodeKind.PlcSection when TreeBuilder.Arr(node.Data?["functions"]).ToList() is { Count: > 0 } functions:
                    foreach (var f in functions) ReadScript(scope, node, TreeBuilder.Str(f["name"]) ?? "", new(), TreeBuilder.Str(f["code"]));
                    break;
            }
    }

    private void ReadScreen(Scope scope, TreeNode node, JsonNode part, string? item)
    {
        string Place(string? detail) => string.Join(", ", new[] { item, detail }.Where(s => !string.IsNullOrEmpty(s)));
        var at = new Location(Item: item);
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in TreeBuilder.Arr(part["dynamizations"]))
        {
            var place = Place(TreeBuilder.Str(d["property"]) is { } property ? DetailViews.Caption(property) : null);
            if (TreeBuilder.Str(d["tag"]) is { Length: > 0 } tag && named.Add(tag)) Add(scope, node, place, at, tag, Access.Read);
            ReadScript(scope, node, place, at, TreeBuilder.Str(d["code"]));
        }
        foreach (var tag in TreeBuilder.Arr(part["tags"]))
            if ((tag is JsonObject t ? TreeBuilder.Str(t["name"]) : TreeBuilder.Str(tag)) is { Length: > 0 } name && named.Add(name)) Add(scope, node, Place(null), at, name, Access.Read);
        foreach (var e in TreeBuilder.Arr(part["events"])) ReadScript(scope, node, Place(TreeBuilder.Str(e["name"])), at, TreeBuilder.Str(e["code"]));
        if ((part["properties"]?["Screen"] ?? part["screen"]) is JsonValue shown && TreeBuilder.Str(shown) is { Length: > 0 } window && scope.Object(window) is not null)
            Add(scope, node, Place(null), at, window, null);
    }

    /// <summary>The tags and screens a script names in its texts.</summary>
    private void ReadScript(Scope scope, TreeNode node, string place, Location at, string? code)
    {
        if (string.IsNullOrEmpty(code)) return;
        var seen = new HashSet<(string, string?)>();
        foreach (Match m in Literal().Matches(code))
        {
            var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            if (name.Length == 0) continue;
            if (!scope.HasTag(name))
            {
                if (scope.Object(name) is not null && seen.Add((name, null))) Add(scope, node, place, at, name, null);
                continue;
            }
            // Tags("x").Write(…), SetTagValue("x", …)
            var before = code[Math.Max(0, m.Index - 40)..m.Index];
            var after = code[(m.Index + m.Length)..Math.Min(code.Length, m.Index + m.Length + 12)];
            var access = Regex.IsMatch(after, @"^\s*\)\s*\.\s*Write") || Regex.IsMatch(before, @"\b(?:Set|Increase|Decrease|Reset|Toggle|Invert)\w*\(\s*$") ? Access.Write : Access.Read;
            if (seen.Add((name, access))) Add(scope, node, place, at, name, access);
        }
    }

    private static readonly Regex Edge = new(@"\b[PN]_TRIG\([^()]*,\s*$"), Action = new(@"(?:^|\n)\s*(?<qualifier>[A-Z][A-Z0-9_]*)\s+$");

    /// <summary>The program of a connected S7-1200 or S7-1500 CPU.</summary>
    private void ReadOnline(Scope scope, OnlineProgram program)
    {
        foreach (var tag in program.Tags)
            if (Scope.TagTable(scope.Node, tag) is { } table) ReadType(scope, table, tag.DataType, tag.Name);
        foreach (var (node, block) in program.Blocks)
        {
            foreach (var section in TreeBuilder.Arr(block.Declaration["interface"])) ReadTypes(scope, node, section["members"], "");
            if (TreeBuilder.Str(block.Declaration["instanceOf"]) is { Length: > 0 } of) Add(scope, node, "", new(), Quote(of), Access.Instance);
            foreach (var part in block.Parts)
            {
                if (part.HasLines)
                {
                    ReadCode(scope, node, part.Place, part.Network, part.Text, scope.Language with { Statements = part.Statements });
                    continue;
                }
                foreach (var r in CodeReferences.Read(part.Text, scope.Language, (callee, parameter) => Section(scope, node, callee, parameter)))
                {
                    var before = part.Text[..r.Start];
                    var access = Edge.IsMatch(before) ? Access.Both   // the memory of an edge
                        : part.Actions && r.Access == Access.Read && Action.Match(before) is { Success: true } a ? a.Groups["qualifier"].Value == "CALL" ? Access.Call : Access.Write
                        : r.Access;
                    AddCode(scope, node, part.Place, new(part.Network), r with { Access = access });
                }
            }
        }
    }

    private void ReadStep7(Scope scope)
    {
        foreach (var node in Below(scope.Node))
        {
            if (scope.Step7(node) is not { } block) continue;
            foreach (var section in block.Interface)
                foreach (var v in section.Variables) Types(v, v.Name);
            void Types(Step7Variable v, string path)
            {
                foreach (var r in CodeReferences.Read(v.DataType, scope.Language).Where(r => Regex.IsMatch(r.Text, "^(?:UDT|S?FB)"))) Add(scope, node, path, new(Item: path), r.Text, Access.Type);
                foreach (var m in v.Members) Types(m, path + "." + m.Name);
            }
            if (block.Source.Length > 0)
            {
                ReadCode(scope, node, "", 0, block.Source, scope.Language);
                continue;
            }
            foreach (var network in block.Networks)
                ReadCode(scope, node, $"Network {network.Number}", network.Number, string.Join("\n", network.Lines.Select(l => Step7Block.Line(l, Mc7Mnemonics.International))), scope.Language with { Statements = true });
        }
    }

    // ---------- questions ----------

    /// <summary>The uses of an object, then what it uses itself; of an element only its uses.</summary>
    /// <param name="item">Only what this item of a screen uses.</param>
    public List<CrossReferenceRow> Rows(ReferenceTarget target, string? item = null)
    {
        Read();
        CrossReferenceRow By(Usage u) => new(u.User, u.At, u.User.Name, Address(u.User), "Used by", u.Place, u.Access, Shown(u, target), Path(u.User));
        CrossReferenceRow Uses(Usage u) => new(u.Used.Node, new(Item: u.Used.Element), u.Used.Display, u.Used.Node is { } n && (u.Used.Element is null || n.Kind is NodeKind.Block or NodeKind.OnlineBlock) ? Address(n) : null, "Uses", u.Place, u.Access, null, u.Used.Node is { } o ? Path(o) : "");
        if (item is not null) return target.Node is null ? [] : [.. _byUser[target.Node].Where(u => u.At.Item == item).Select(Uses)];
        if (target.Element is { } element)
        {
            var uses = target.Node is null ? _byAddress[element] : target.IsLocal ? _byUser[target.Node].Where(u => u.Used.IsLocal) : _byUsed[target.Node];
            return [.. Order(uses.Where(u => u.Used.Element is { } used && (Within(used, element) || Within(element, used)))).Select(By)];
        }
        if (target.Node is not { } node) return [];
        if (node.Kind == NodeKind.AllTags)
            return [.. Order(node.Parent?.Children.SelectMany(Below).Concat(node.Parent.Children).Where(n => n.Kind == NodeKind.TagTable).SelectMany(n => _byUsed[n]) ?? []).Select(By)];
        if (node.Kind == NodeKind.OnlineTags && node.Tag is null) return [.. Order(Below(node).Prepend(node).SelectMany(n => _byUsed[n])).Select(By)];
        return [.. Order(_byUsed[node].Where(u => u.User != node)).Select(By), .. Order(_byUser[node].Where(u => u.Used.Node != node)).Select(Uses)];
    }

    private static IEnumerable<Usage> Order(IEnumerable<Usage> usages) =>
        usages.Distinct().OrderBy(u => u.User.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.At.Network).ThenBy(u => u.At.Line);

    /// <summary>Whether <paramref name="element"/> is <paramref name="of"/> or an element of it.</summary>
    private static bool Within(string element, string of) =>
        element.StartsWith(of, StringComparison.OrdinalIgnoreCase) && (element.Length == of.Length || element[of.Length] is '.' or '[');

    private static string? Shown(Usage u, ReferenceTarget target) => target.Element is null && u.Used.Element is null && u.Access is Access.Type or Access.Instance ? null : u.Text;

    private static string? Address(TreeNode node) => node.Kind is NodeKind.Block || node.Tag is Online.S7CommPlus.OnlineBlock ? node.Suffix : null;

    private static string Path(TreeNode node)
    {
        var parts = new List<string>();
        for (var n = node.Parent; n is not null && n.Kind is not (NodeKind.Project or NodeKind.Step7Project); n = n.Parent) parts.Add(n.Name);
        parts.Reverse();
        return string.Join(" › ", parts);
    }
}
