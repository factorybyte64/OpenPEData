using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Viewer;

/// <summary>Networks and sequencers of the blocks of a project in the form the diagrams draw.</summary>
internal static class ProjectNetworks
{
    /// <summary>The networks of a block with the text of its SCL and STL networks by their number.</summary>
    internal sealed record Block(OnlineBlockNetworks Networks, IReadOnlyDictionary<int, string> Code);

    /// <summary>The networks of a block; of a GRAPH block the logic of its steps and transitions.</summary>
    public static Block Read(JsonNode block)
    {
        var operands = new Dictionary<string, NetworkOperand>();
        var networks = new List<OnlineNetwork>();
        var code = new Dictionary<int, string>();
        foreach (var n in TreeBuilder.Arr(block["networks"]))
        {
            var language = TreeBuilder.Str(n["language"]) ?? "";
            if (language.StartsWith("GRAPH", StringComparison.Ordinal)) continue;
            var number = (int?)n["index"] ?? networks.Count + 1;
            // the interlock of a step without a condition is only its coil: nothing to show
            if (n["graphRole"] != null && !TreeBuilder.Arr(n["parts"]).Any(p => TreeBuilder.Str(p["kind"]) is not "part" || !IsStepCoil(TreeBuilder.Str(p["name"])))) continue;
            networks.Add(new OnlineNetwork(number, language, Xml(n, language, number, operands).ToString(SaveOptions.DisableFormatting))
            {
                Title = Title(n),
                Comment = Text(n["comment"]) is { Length: > 0 } comment ? comment : null,
            });
            if ((TreeBuilder.Str(n["scl"]) ?? TreeBuilder.Str(n["stl"])) is { Length: > 0 } text) code[number] = text;
        }
        var type = TreeBuilder.Str(block["type"]) ?? "";
        return new Block(new OnlineBlockNetworks(new OnlineBlock(type, (int?)block["number"] ?? 0, TreeBuilder.Str(block["name"]) ?? "", null), networks, operands), code);
    }

    private static bool IsStepCoil(string? gate) => gate is "TrCoil" or "SvCoil" or "IlCoil";

    /// <summary>A text of the project in the language of the screen preview, else in the first language that has it.</summary>
    internal static string Text(JsonNode? texts) => texts is not JsonObject o ? ""
        : ScreenRenderer.Language is { } language && TreeBuilder.Str(o[language]) is { Length: > 0 } text ? text
        : o.Select(t => TreeBuilder.Str(t.Value)).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "";

    private static string? Title(JsonNode n)
    {
        var title = Text(n["title"]);
        if (TreeBuilder.Str(n["graphRole"]) is not { } role) return title.Length > 0 ? title : null;
        role = role switch { "PreOperation" => "Permanent pre-instruction", "PostOperation" => "Permanent post-instruction", _ => role };
        return string.Join(" ", new[] { role, TreeBuilder.Str(n["graphElement"]), title }.Where(s => !string.IsNullOrEmpty(s)));
    }

    /// <summary>Name as the block editor writes it: #local, "global", %address, constants as they are.</summary>
    internal static string Name(JsonNode o)
    {
        var name = TreeBuilder.Str(o["name"]) ?? "?";
        if (name.Length == 0 || name[0] is '#' or '"' or '%') return name;
        if (TreeBuilder.Str(o["scope"]) == "Local") return "#" + name;
        if (TreeBuilder.Str(o["scope"]) == "Constant") return name;
        if (TreeBuilder.Str(o["address"]) == name) return "%" + name;
        var dot = name.IndexOf('.');
        return dot > 0 ? $"\"{name[..dot]}\"{name[dot..]}" : $"\"{name}\"";
    }

    private static NetworkOperand Operand(JsonNode o)
    {
        var kind = TreeBuilder.Str(o["identKind"]);
        var name = Name(o);
        var constant = kind is "LiteralConstant" ? TreeBuilder.Str(o["constant"]?["text"]) ?? name : null;
        var address = TreeBuilder.Str(o["address"]);
        return new NetworkOperand(name, address == name ? null : address, 0, TreeBuilder.Str(o["type"]) == "Bool", constant);
    }

    /// <summary>The label the wires of the parser result use for an operand.</summary>
    private static string Label(JsonNode o) => TreeBuilder.Str(o["identKind"]) switch
    {
        "LiteralConstant" when o["constant"] != null => "const:" + TreeBuilder.Str(o["constant"]?["text"]),
        "LocalConstant" or "GlobalConstant" => "const:" + TreeBuilder.Str(o["name"]),
        "Label" => "label:" + TreeBuilder.Str(o["name"]),
        _ => TreeBuilder.Str(o["name"]) ?? "refId " + o["refId"],
    };

    private static XElement Xml(JsonNode network, string language, int number, Dictionary<string, NetworkOperand> operands)
    {
        var parts = new XElement("Parts");
        var wires = new XElement("Wires");
        var labels = new Dictionary<string, string>();
        string Reference(JsonNode operand, string id)
        {
            operands[id] = Operand(operand);
            return id;
        }
        foreach (var p in TreeBuilder.Arr(network["parts"]))
        {
            var uid = p["uid"]?.ToString() ?? "";
            var kind = TreeBuilder.Str(p["kind"]);
            if (kind == "operand")
            {
                if (labels.TryAdd(Label(p), "o" + uid))
                    parts.Add(new XElement("ORef", new XAttribute("UId", "o" + uid), new XAttribute("RefId", Reference(p, $"{number}.{uid}"))));
                continue;
            }
            if (kind is not ("part" or "instruction" or "call")) continue;
            var name = TreeBuilder.Str(p["name"]) ?? "?";
            var x = new XElement(kind switch { "part" => "Part", "instruction" => "LRef", _ => "CRef" }, new XAttribute("UId", uid));
            if (kind == "part") x.Add(new XAttribute("Gate", name));
            else
            {
                var id = $"{number}.{uid}.name";
                operands[id] = new NetworkOperand(name, null, 0, false, null);
                x.Add(new XElement("CodeBlock", new XAttribute("RefId", id)));
            }
            if (p["disableEno"] is JsonValue off && off.TryGetValue<bool>(out var disabled) && disabled) x.Add(new XAttribute("DisableENO", "true"));
            foreach (var t in p["templateValues"] as JsonObject ?? [])
                x.Add(new XElement("TemplateValue", new XAttribute("Name", t.Key),
                    new XAttribute("Type", t.Key.EndsWith("type", StringComparison.OrdinalIgnoreCase) ? "Type" : "Cardinality"), TreeBuilder.Str(t.Value)));
            foreach (var pin in p["negated"] as JsonArray ?? [])
                x.Add(new XElement("Negated", new XAttribute("PinName", TreeBuilder.Str(pin) ?? "")));
            if (p["instance"] is JsonObject instance)
                x.Add(new XElement("Instance", new XAttribute("RefId", Reference(instance, $"{number}.{uid}.instance"))));
            parts.Add(x);
        }
        foreach (var w in TreeBuilder.Arr(network["wires"]))
        {
            var wire = new XElement("Wire");
            foreach (var e in TreeBuilder.Arr(w["ends"]))
                if (e["part"] is { } part) wire.Add(new XElement("PCon", new XAttribute("UId", part.ToString()), new XAttribute("PinName", TreeBuilder.Str(e["pin"]) ?? "")));
                else if (e["powerrail"] != null) wire.Add(new XElement("Powerrail"));
                else if (TreeBuilder.Str(e["operand"]) is { } label && labels.TryGetValue(label, out var o)) wire.Add(new XElement("OCon", new XAttribute("UId", o)));
                else wire.Add(new XElement("OpenCon"));
            wires.Add(wire);
        }
        var body = new XElement("Network", new XAttribute("Lang", language));
        if (parts.HasElements) body.Add(new XElement("FlgNet", parts, wires));
        return body;
    }

    // ---------- GRAPH ----------

    /// <summary>The sequencers of a GRAPH block; empty for other blocks.</summary>
    public static IReadOnlyList<Step7Sequence> Sequences(JsonNode block)
    {
        var networks = TreeBuilder.Arr(block["networks"]).ToList();
        JsonNode? Part(string role, string? element) => networks.FirstOrDefault(n => TreeBuilder.Str(n["graphRole"]) == role && TreeBuilder.Str(n["graphElement"]) == element);
        var result = new List<Step7Sequence>();
        foreach (var sequence in networks.Select(n => n["sequence"]).OfType<JsonObject>())
        {
            var links = TreeBuilder.Arr(sequence["connections"])
                .Select(c => (From: Node(TreeBuilder.Str(c["from"])), To: Node(TreeBuilder.Str(c["to"])), Jump: TreeBuilder.Str(c["linkType"]) == "Jump")).ToList();

            // the steps before or behind a transition, through the branches between them
            List<int> Steps(string node, bool forward, HashSet<string> seen)
            {
                var found = new List<int>();
                foreach (var next in links.Where(l => (forward ? l.From : l.To) == node).Select(l => forward ? l.To : l.From))
                    if (next.StartsWith('S') && int.TryParse(next[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var step)) found.Add(step);
                    else if (next.StartsWith('B') && seen.Add(next)) found.AddRange(Steps(next, forward, seen));
                return [.. found.Distinct()];
            }

            result.Add(new Step7Sequence
            {
                Steps = [.. TreeBuilder.Arr(sequence["steps"]).Select(s => new Step7SequenceStep
                {
                    Number = (int?)s["number"] ?? 0, Name = TreeBuilder.Str(s["name"]) ?? "", IsInitial = (bool?)s["init"] ?? false,
                    Actions = [.. TreeBuilder.Arr(Part("Actions", TreeBuilder.Str(s["name"]))?["actions"]).Select(Action).OfType<Step7SequenceAction>()],
                    Interlock = Condition(Part("Interlock", TreeBuilder.Str(s["name"]))),
                    Supervision = Condition(Part("Supervision", TreeBuilder.Str(s["name"]))),
                })],
                Transitions = [.. TreeBuilder.Arr(sequence["transitions"]).Select(t =>
                {
                    var number = (int?)t["number"] ?? 0;
                    var node = "T" + number.ToString(CultureInfo.InvariantCulture);
                    return new Step7SequenceTransition
                    {
                        Number = number, Name = TreeBuilder.Str(t["name"]) ?? "", Condition = Condition(Part("Transition", TreeBuilder.Str(t["name"]))),
                        From = Steps(node, false, []), To = Steps(node, true, []), IsJump = links.Any(l => l.From == node && l.Jump),
                    };
                }).Where(t => t.From.Count > 0)],
            });
        }
        return result;
    }

    /// <summary>"BranchRef No=1 In=0" = B1; steps and transitions as they are (S1, T1).</summary>
    private static string Node(string? end) => Regex.Match(end ?? "", @"^BranchRef No=(\d+)") is { Success: true } m ? "B" + m.Groups[1].Value : end ?? "";

    private static Step7SequenceAction? Action(JsonNode a)
    {
        var operands = string.Join(" ", TreeBuilder.Arr(a["operands"]).Select(o => DetailViews.Scalar(o)));
        var qualifier = TreeBuilder.Str(a["qualifier"]) ?? "";
        if (operands.Length == 0 && qualifier.Length == 0) return null;
        return new Step7SequenceAction { Event = TreeBuilder.Str(a["event"]) ?? "", Qualifier = qualifier + ((bool?)a["interlock"] == true ? "C" : ""), Operand = operands };
    }

    /// <summary>The logic in front of the coil of a step or transition; null when there is none.</summary>
    internal static Step7LogicElement? Condition(JsonNode? network)
    {
        if (network == null) return null;
        var parts = TreeBuilder.Arr(network["parts"]).Where(p => TreeBuilder.Str(p["kind"]) != "operand").ToDictionary(p => p["uid"]!.ToString());
        var names = new Dictionary<string, string>();
        foreach (var o in TreeBuilder.Arr(network["parts"]).Where(p => TreeBuilder.Str(p["kind"]) == "operand")) names.TryAdd(Label(o), Operand(o) is var x ? x.Constant ?? x.Name : "");
        var sources = new Dictionary<(string Part, string Pin), JsonNode>();
        foreach (var ends in TreeBuilder.Arr(network["wires"]).Select(w => TreeBuilder.Arr(w["ends"]).ToList()).Where(e => e.Count > 1))
            foreach (var e in ends.Skip(1).Where(e => e["part"] != null)) sources[(e["part"]!.ToString(), TreeBuilder.Str(e["pin"]) ?? "")] = ends[0];

        Step7LogicElement Logic(string text, bool negated = false) => new() { Kind = Step7LogicKind.Operand, Operand = text, IsNegated = negated };
        string Pin(string part, string pin) => sources.TryGetValue((part, pin), out var s) && TreeBuilder.Str(s["operand"]) is { } label ? names.GetValueOrDefault(label, label) : "?";
        // null: the power rail, always true
        Step7LogicElement? Source(string part, string pin, int depth)
        {
            if (depth > 200 || !sources.TryGetValue((part, pin), out var s)) return null;
            if (TreeBuilder.Str(s["operand"]) is { } label) return Logic(names.GetValueOrDefault(label, label));
            return s["part"] is { } p ? Element(p.ToString(), depth + 1) : null;
        }
        Step7LogicElement? Both(Step7LogicElement? a, Step7LogicElement b) => a == null ? b
            : new() { Kind = Step7LogicKind.And, Inputs = [.. a is { Kind: Step7LogicKind.And, IsNegated: false } ? a.Inputs : [new Step7LogicPin { Element = a }], new Step7LogicPin { Element = b }] };
        Step7LogicElement? Element(string uid, int depth)
        {
            if (!parts.TryGetValue(uid, out var part)) return null;
            var gate = TreeBuilder.Str(part["name"]) ?? "?";
            var negated = (part["negated"] as JsonArray ?? []).Select(n => TreeBuilder.Str(n)).ToHashSet();
            switch (gate)
            {
                case "Contact": return Both(Source(uid, "in", depth), Logic(Pin(uid, "operand"), negated.Contains("operand")));
                case "PContact" or "NContact": return Both(Source(uid, "in", depth), Logic($"{gate[0]}({Pin(uid, "operand")})"));
                case "Not": return Source(uid, "in", depth) is { } e ? new() { Kind = Step7LogicKind.And, Inputs = [new Step7LogicPin { Element = e }], IsNegated = true } : null;
                case "A" or "O" or "X":
                    return new()
                    {
                        Kind = gate == "A" ? Step7LogicKind.And : gate == "O" ? Step7LogicKind.Or : Step7LogicKind.ExclusiveOr,
                        Inputs = [.. sources.Keys.Where(k => k.Part == uid).OrderBy(k => k.Pin.Length).ThenBy(k => k.Pin, StringComparer.Ordinal).Select(k => new Step7LogicPin
                        {
                            Element = Source(uid, k.Pin, depth) is { } input
                                ? negated.Contains(k.Pin) ? new() { Kind = Step7LogicKind.And, Inputs = [new Step7LogicPin { Element = input }], IsNegated = true } : input
                                : Logic("TRUE"),
                        })],
                    };
                case "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le":
                    var sign = gate switch { "Eq" => "=", "Ne" => "<>", "Gt" => ">", "Ge" => ">=", "Lt" => "<", _ => "<=" };
                    return Both(Source(uid, "pre", depth), Logic($"{Pin(uid, "in1")} {sign} {Pin(uid, "in2")}"));
                default: return Logic(gate + " …");
            }
        }
        var coil = parts.FirstOrDefault(p => IsStepCoil(TreeBuilder.Str(p.Value["name"]))).Key;
        return coil == null ? null : Source(coil, "in", 0);
    }
}
