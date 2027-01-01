using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenPEData.Internal.SimaticMl;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>
/// Writes a GRAPH function block as SimaticML (Openness XML of TIA Portal V21), the only text format TIA has for GRAPH.
/// The CPU serves the block as networks: GRAPH_ADDINFOS (alarm settings), GRAPH_SEQUENCE (steps, transitions, branches,
/// connections), GRAPH_ACTIONS per step, and a LAD/FBD network for every supervision, interlock, transition and permanent
/// operation. Content without a known SimaticML form throws <see cref="NotSupportedException"/> instead of being left out.
/// </summary>
internal sealed class SimaticMlWriter
{
    private static readonly SimaticMlDialect Dialect = SimaticMlDialect.V21;
    private static readonly XNamespace Itf = Dialect.InterfaceNs;
    private static readonly XNamespace Graph = Dialect.GraphNs;

    private readonly BlockModel _b;
    private readonly Dictionary<string, XElement> _idents = new();
    private int _id;

    private SimaticMlWriter(BlockModel b)
    {
        _b = b;
        foreach (var i in b.IntRefRoot?.Elements().Where(e => e.Name.LocalName == "Ident") ?? Enumerable.Empty<XElement>())
            if ((string?)i.Attribute("RefId") is { } rid) _idents.TryAdd(rid, i);
    }

    public static string Write(BlockModel b)
    {
        if (b.Type != "FB" || !b.IsGraph) throw new NotSupportedException("only a GRAPH function block is written as SimaticML");
        var w = new SimaticMlWriter(b);
        var s = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        using (var x = System.Xml.XmlWriter.Create(s, new() { OmitXmlDeclaration = true, Indent = true, NewLineChars = "\r\n", NewLineHandling = System.Xml.NewLineHandling.Entitize }))
            w.Document().Save(x);
        return s.ToString();
    }

    private string NextId() => (_id++).ToString("X", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ block

    private XElement Document()
    {
        var b = _b;
        string Setting(string key, string fallback) => b.GraphSettings.GetValueOrDefault(key, fallback);
        string version = Setting("GraphVersion", "V6.0").TrimStart('V', 'v');
        if (version != "6.0") throw new NotSupportedException($"GRAPH version {version}");
        var block = new XElement("SW.Blocks.FB", new XAttribute("ID", NextId()),
            new XElement("AttributeList",
                new XElement("AcknowledgeErrorsRequired", Setting("AcknowledgeErrors", "true")),
                new XElement("AutoNumber", b.AutoNumber ? "true" : "false"),
                new XElement("GraphVersion", version),
                new XElement("HeaderName", b.HeaderName),
                new XElement("HeaderVersion", b.Version),
                new XElement("InitialValuesAcquisition", Setting("InitialValuesAcquisition", "false")),
                Interface(),
                new XElement("LanguageInNetworks", Language(Setting("OpennessLanguage", Setting("Language", "LAD_CLASSIC")))),
                new XElement("LockOperatingMode", Setting("LockOperatingModeSelection", "false")),
                new XElement("Name", b.Name),
                new XElement("Namespace"),
                new XElement("Number", b.Number),
                new XElement("PermanentILProcessingInMANMode", Setting("PermILProcessingMANMode", "false")),
                new XElement("ProgrammingLanguage", "GRAPH"),
                new XElement("SetENOAutomatically", Setting("SetEnoOkFlagAutomatically", "false")),
                new XElement("SkipSteps", Setting("StepSkipping", "false")),
                new XElement("WithAlarmHandling", Setting("WithAlarmHandling", "true"))));
        var sequence = _b.Networks.FirstOrDefault(n => Lang(n) == "GRAPH_SEQUENCE") ?? throw new NotSupportedException("GRAPH block without sequence");
        string net = (string?)sequence.Attribute("RefID") ?? "";
        var objects = new XElement("ObjectList", Text("Comment", b.Comment));
        objects.Add(new XElement("SW.Blocks.CompileUnit", new XAttribute("ID", NextId()), new XAttribute("CompositionName", "CompileUnits"),
            new XElement("AttributeList", new XElement("NetworkSource", Sequence(sequence, net)), new XElement("ProgrammingLanguage", "GRAPH"))));
        objects.Add(Text("Title", b.Title));
        block.Add(objects);
        return Dialect.Document(block);
    }

    private XElement? Text(string composition, Dictionary<string, string> texts) => texts.Count == 0 ? null
        : new XElement("MultilingualText", new XAttribute("ID", NextId()), new XAttribute("CompositionName", composition),
            new XElement("ObjectList", texts.Select(t => new XElement("MultilingualTextItem", new XAttribute("ID", NextId()),
                new XAttribute("CompositionName", "Items"),
                new XElement("AttributeList", new XElement("Culture", t.Key), new XElement("Text", t.Value))))));

    private static string Lang(XElement net) => (string?)net.Attribute("Lang") ?? "";
    private static string Context(XElement net) => (string?)net.Attribute("ProgrammingContext") ?? "";
    private static string Language(string lang) => lang.Split('_')[0];

    // ------------------------------------------------------------------ interface

    private XElement Interface()
    {
        var sections = new XElement(Itf + "Sections");
        foreach (string kind in new[] { "Input", "Output", "InOut", "Static", "Temp", "Constant" })
            sections.Add(new XElement(Itf + "Section", new XAttribute("Name", kind),
                _b.Sections.Where(s => s.Kind == kind).SelectMany(s => s.Members).Where(m => !m.Internal).Select(m => Member(m, kind))));
        return new XElement("Interface", sections);
    }

    private XElement Member(ExportMember m, string? section)
    {
        var e = new XElement(Itf + "Member", new XAttribute("Name", m.Name), new XAttribute("Datatype", m.Type));
        if (m.LibVersion is not null) e.Add(new XAttribute("Version", m.LibVersion));
        if (section == "Static" && m.Retain) e.Add(new XAttribute("Remanence", "Retain"));
        if (section is not ("Temp" or "Constant") && m.Attributes.ToList() is { Count: > 0 } attributes)
            e.Add(new XElement(Itf + "AttributeList", attributes.Select(a =>
                new XElement(Itf + "BooleanAttribute", new XAttribute("Name", a.name), new XAttribute("SystemDefined", "true"), a.value ? "true" : "false"))));
        if (m.Comments.Count > 0 && !m.Predefined)
            e.Add(new XElement(Itf + "Comment", m.Comments.Select(c =>
                new XElement(Itf + "MultiLanguageText", new XAttribute("Lang", c.Key), c.Value))));
        if (m.StartValue is not null && !m.Predefined) e.Add(new XElement(Itf + "StartValue", m.StartValue));
        if (m.ArrayValues is { } values)
        {
            var paths = Indices(m.Type).Take(values.Count).ToList();
            e.Add(values.Zip(paths, (v, p) => new XElement(Itf + "Subelement", new XAttribute("Path", p), new XElement(Itf + "StartValue", v))));
        }
        e.Add(m.Children.Select(c => Member(c, null)));
        return e;
    }

    /// <summary>Element indices of an array in storage order: "0", "1" or "0,0", "0,1".</summary>
    private static IEnumerable<string> Indices(string type)
    {
        IEnumerable<string> all = [""];
        foreach (string dim in Regex.Match(type, @"^Array\[([^\]]+)\]", RegexOptions.IgnoreCase).Groups[1].Value.Split(','))
        {
            var bounds = dim.Split("..");
            long low = long.Parse(bounds[0], CultureInfo.InvariantCulture), high = long.Parse(bounds[1], CultureInfo.InvariantCulture);
            var before = all;
            all = before.SelectMany(p => Range(low, high).Select(i => (p.Length > 0 ? p + "," : "") + i.ToString(CultureInfo.InvariantCulture)));
        }
        return all;

        static IEnumerable<long> Range(long low, long high) { for (long i = low; i <= high; i++) yield return i; }
    }

    // ------------------------------------------------------------------ sequence

    private static XElement G(string name, params object?[] content) => new(Graph + name, content);
    private static IEnumerable<XElement> Kids(XElement? e, string name) => e?.Elements().Where(x => x.Name.LocalName == name) ?? [];
    private static XElement? Kid(XElement? e, string name) => Kids(e, name).FirstOrDefault();
    private static string At(XElement? e, string name) => (string?)e?.Attribute(name) ?? "";

    private string MemberName(string refId) =>
        (string?)Path(Ident(refId)).LastOrDefault()?.Attribute("Name") ?? throw new NotSupportedException($"GRAPH element without name (reference {refId})");

    private XElement Sequence(XElement network, string netId)
    {
        var seq = Kid(Kid(network, "GraphStructure"), "Sequence") ?? throw new NotSupportedException("GRAPH block without sequence");
        var steps = G("Steps");
        foreach (var s in Kids(Kid(seq, "Steps"), "Step"))
        {
            string rid = At(s, "RefId"), name = MemberName(rid);
            var step = G("Step", new XAttribute("Number", Number(s, 100000)), new XAttribute("Init", At(s, "Init") == "true" ? "true" : "false"), new XAttribute("Name", name));
            if (_b.StepTimes.TryGetValue(name, out var times))
            {
                if (times.max is { } max) step.Add(new XAttribute("MaximumStepTime", max));
                if (times.warn is { } warn) step.Add(new XAttribute("WarningTime", warn));
            }
            step.Add(G("Actions", Actions(rid)), G("Supervisions", SubNetwork("Supervision", rid)), G("Interlocks", SubNetwork("Interlock", rid)));
            steps.Add(step);
        }
        var transitions = G("Transitions");
        foreach (var t in Kids(Kid(seq, "Transitions"), "Transition"))
        {
            var net = SubNetwork("Transition", At(t, "RefId"));
            transitions.Add(G("Transition", new XAttribute("IsMissing", "false"), new XAttribute("Name", MemberName(At(t, "RefId"))),
                new XAttribute("Number", Number(t, 200000)), net.Attribute("ProgrammingLanguage"), net.Elements()));
        }
        var connections = G("Connections", Kids(Kid(seq, "Structure"), "Connection").Select(c =>
        {
            var ends = c.Elements().ToList();
            if (ends.Count != 2) throw new NotSupportedException("GRAPH connection without two ends");
            return G("Connection", G("NodeFrom", Node(ends[0])), G("NodeTo", Node(ends[1])),
                G("LinkType", (string?)ends[1].Attribute("LinkType") ?? "Direct"));
        }));
        return G("Graph", G("PreOperations", Permanent("PreOperation")),
            G("Sequence", Texts("Title", _b.NetworkTitles.GetValueOrDefault(netId)), Texts("Comment", _b.NetworkComments.GetValueOrDefault(netId)),
                steps, transitions,
                G("Branches", Kids(Kid(seq, "Branches"), "Branch").Select(b => G("Branch", new XAttribute("Number", At(b, "No")),
                    new XAttribute("Type", At(b, "Type")), new XAttribute("Cardinality", At(b, "Cardinality"))))),
                connections),
            G("PostOperations", Permanent("PostOperation")), Alarms());
    }

    private static XElement Texts(string tag, Dictionary<string, string>? texts) =>
        G(tag, texts?.Select(t => G("MultiLanguageText", new XAttribute("Lang", t.Key), t.Value)));

    private static long Number(XElement e, long origin) => long.Parse(At(e, "UId"), CultureInfo.InvariantCulture) - origin;

    private static XElement Node(XElement end)
    {
        var node = G(end.Name.LocalName, new XAttribute("Number", At(end, "No")));
        if (end.Name.LocalName == "BranchRef") node.Add(end.Attributes().Where(a => a.Name.LocalName is "In" or "Out").Select(a => new XAttribute(a)));
        else if (end.Name.LocalName is not ("StepRef" or "TransitionRef" or "EndConnection")) throw new NotSupportedException($"GRAPH connection to {end.Name.LocalName}");
        return node;
    }

    private IEnumerable<XElement> Actions(string step)
    {
        var actions = _b.Networks.Where(n => Lang(n) == "GRAPH_ACTIONS").Select(n => Kid(n, "Actions")).FirstOrDefault(a => At(a, "RefId") == step);
        foreach (var a in Kids(actions, "Action"))
        {
            var e = G("Action");
            if (At(a, "Event") is { Length: > 0 } ev) e.Add(new XAttribute("Event", ev));
            if (At(a, "Interlock") == "true") e.Add(new XAttribute("Interlock", "true"));
            foreach (var o in a.Elements())
            {
                switch (o.Name.LocalName)
                {
                    case "Operator":
                        if (At(o, "Operation") is { Length: > 0 } q) e.Add(new XAttribute("Qualifier", q));
                        break;
                    case "OpdAccess":
                        e.Add(Token(_b.RefNames.GetValueOrDefault(At(o, "RefId")) ?? throw new NotSupportedException("GRAPH action with unknown operand")));
                        break;
                    case "Token" when o.Attribute("Text") is { } text:
                        e.Add(Token(text.Value));
                        break;
                    case "Blank":
                        break;   // editor layout
                    default:
                        throw new NotSupportedException($"GRAPH action with {o.Name.LocalName}");
                }
            }
            yield return e;
        }

        static XElement Token(string text) => G("Token", new XAttribute("Text", text));
    }

    /// <summary>Supervision, interlock or condition of a step or transition: the LAD/FBD network whose FlgNet refers to it.</summary>
    private XElement SubNetwork(string context, string refId)
    {
        var net = _b.Networks.FirstOrDefault(n => Context(n) == context && At(Kid(n, "FlgNet"), "RefId") == refId);
        return G(context, new XAttribute("ProgrammingLanguage", net is null ? "LAD" : Language(Lang(net))), net is null ? null : FlgNet(net));
    }

    private IEnumerable<XElement> Permanent(string context) =>
        _b.Networks.Where(n => Context(n) == context && n.HasElements)
            .Select(n => G("PermanentOperation", new XAttribute("ProgrammingLanguage", Language(Lang(n))), FlgNet(n)));

    private XElement Alarms()
    {
        var alarming = _b.Networks.Where(n => Lang(n) == "GRAPH_ADDINFOS").Select(n => Kid(Kid(n, "AddInfos"), "Alarming")).FirstOrDefault();
        var alarms = G("AlarmsSettings");
        if (alarming is null) return alarms;
        alarms.Add(G("AlarmSupervisionCategories", Kids(Kid(alarming, "CategoryProperties"), "Category").Select(c =>
            G("AlarmSupervisionCategory", new XAttribute("Id", At(c, "Index")), new XAttribute("DisplayClass", Kid(c, "DisplayClass")?.Value ?? "0")))));
        foreach (var (tag, source) in new[] { ("AlarmInterlockCategory", "InterlockCategory"), ("AlarmSubcategory1Interlock", "InterlockSubcategory1"),
            ("AlarmSubcategory2Interlock", "InterlockSubcategory2"), ("AlarmCategorySupervision", "SupervisionCategory"),
            ("AlarmSubcategory1Supervision", "SupervisionSubcategory1"), ("AlarmSubcategory2Supervision", "SupervisionSubcategory2"),
            ("AlarmWarningCategory", "WarningCategory"), ("AlarmSubcategory1Warning", "WarningSubcategory1"), ("AlarmSubcategory2Warning", "WarningSubcategory2") })
            alarms.Add(G(tag, new XAttribute("Id", At(Kid(alarming, source), "Index") is { Length: > 0 } i ? i : "0")));
        return alarms;
    }

    // ------------------------------------------------------------------ LAD/FBD networks

    /// <summary>FlgNet of the CPU as SimaticML. UIds are numbered as TIA does: operands, parts (each followed by its
    /// instance), open connections, wires, from 21.</summary>
    private XElement FlgNet(XElement network)
    {
        var flg = Kid(network, "FlgNet") ?? throw new NotSupportedException("GRAPH network without LAD/FBD content");
        if (Kid(flg, "Labels") is { HasElements: true }) throw new NotSupportedException("jump label in a GRAPH network");
        string netId = At(network, "RefID");
        int next = 21;
        var uids = new Dictionary<string, int>();
        var open = new HashSet<string>();
        var parts = G("Parts");
        var source = Kid(flg, "Parts")?.Elements().ToList() ?? new();
        foreach (var o in source.Where(p => p.Name.LocalName == "ORef"))
        {
            if (o.Attribute("RefId") is null) { open.Add(At(o, "UId")); continue; }
            uids[At(o, "UId")] = next;
            parts.Add(Access(Ident(At(o, "RefId")), next++));
        }
        foreach (var p in source.Where(p => p.Name.LocalName != "ORef"))
        {
            uids[At(p, "UId")] = next;
            int uid = next++;
            XElement? instance = null;
            if (Kid(p, "Instance") is { } i)
            {
                uids[At(i, "UId")] = next;
                var id = Ident(At(i, "RefId"));
                instance = G("Instance", new XAttribute("Scope", Scope(id)), new XAttribute("UId", next++), Components(id));
            }
            parts.Add(p.Name.LocalName switch
            {
                "Part" => Box(p, uid),
                "LRef" => Instruction(p, uid, instance, netId),
                "CRef" => Call(p, uid, instance),
                var x => throw new NotSupportedException($"network element {x}"),
            });
        }
        foreach (string o in open) uids[o] = next++;
        var wires = G("Wires", Kids(Kid(flg, "Wires"), "Wire").Select(w => G("Wire", new XAttribute("UId", next++), w.Elements().Select(c => c.Name.LocalName switch
        {
            "Powerrail" => G("Powerrail"),
            "OCon" => G(open.Contains(At(c, "UId")) ? "OpenCon" : "IdentCon", new XAttribute("UId", uids[At(c, "UId")])),
            "PCon" => G("NameCon", new XAttribute("UId", uids[At(c, "UId")]), new XAttribute("Name", At(c, "PinName"))),
            var x => throw new NotSupportedException($"wire end {x}"),
        }).ToList())).ToList());
        return G("FlgNet", parts, wires);
    }

    private static readonly string[] TemplateOrder = ["Cardinality", "Operation", "Type"];

    private static IEnumerable<XElement> Templates(IEnumerable<(string name, string type, string value)> values) =>
        values.OrderBy(t => Array.IndexOf(TemplateOrder, t.type)).Select(t => G("TemplateValue", new XAttribute("Name", t.name),
            new XAttribute("Type", t.type), t.type == "Operation" ? t.value.ToUpperInvariant() : t.value));

    private static XElement Box(XElement p, int uid)
    {
        var e = G("Part", new XAttribute("Name", At(p, "Gate")), new XAttribute("UId", uid));
        var equation = Kid(p, "Equation");
        if (((string?)p.Attribute("DisableENO") ?? (equation is not null ? "false" : null)) is { } eno) e.Add(new XAttribute("DisabledENO", eno));
        if (equation is not null) e.Add(G("Equation", equation.Value.Trim()));
        e.Add(Templates(Kids(p, "TemplateValue").Select(t => (At(t, "Name"), At(t, "Type"), t.Value))));
        e.Add(Kids(p, "AutomaticTyped").Select(t => G("AutomaticTyped", new XAttribute("Name", At(t, "Name")))));
        e.Add(Kids(p, "Negated").Select(n => G("Negated", new XAttribute("Name", At(n, "PinName")))));
        return e;
    }

    private XElement Instruction(XElement p, int uid, XElement? instance, string netId)
    {
        var id = Ident(At(p, "RefId"));
        string name = Name(id);
        var e = G("Part", new XAttribute("Name", name == "Scale" ? "Scale_X" : name), new XAttribute("UId", uid));
        if ((string?)p.Attribute("DisableENO") is { } eno) e.Add(new XAttribute("DisabledENO", eno));
        e.Add(instance);
        var usage = id.Descendants().Where(u => u.Name.LocalName == "InstructionUsage")
            .FirstOrDefault(u => Kids(u, "Location").Any(l => At(l, "NetId") == netId && At(l, "UId") == At(p, "UId")));
        e.Add(Templates(Kids(usage, "TemplateValue").Select(t => (At(t, "Name"), At(t, "TemplateType") switch
        {
            "type" => "Type",
            "cardinality" => "Cardinality",
            "operation" => "Operation",
            var x => throw new NotSupportedException($"template {x}"),
        }, At(t, "Value")))));
        return e;
    }

    private XElement Call(XElement p, int uid, XElement? instance)
    {
        var info = Ident(At(p, "RefId")).Descendants().FirstOrDefault(e => e.Name.LocalName == "BlockInterfaceInfo")
            ?? throw new NotSupportedException("call without interface of the called block");
        return G("Call", new XAttribute("UId", uid), G("CallInfo",
            new XAttribute("Name", Name(Ident(At(Kid(p, "CodeBlock"), "RefId")))), new XAttribute("BlockType", At(info, "BlockType")), instance,
            // TD is "kind:id:type name"
            Kids(info, "Parameter").Select(x => G("Parameter", new XAttribute("Name", At(x, "Name")), new XAttribute("Section", At(x, "Section")),
                new XAttribute("Type", At(x, "TD").Split(':', 3) is [_, _, { Length: > 0 } type] ? type : At(x, "Type"))))));
    }

    // ------------------------------------------------------------------ operands

    private XElement Ident(string refId) =>
        _idents.GetValueOrDefault(refId) ?? throw new NotSupportedException($"unknown reference {refId}");

    private static string Name(XElement ident) => System.Xml.XmlConvert.DecodeName(At(ident, "Name")) ?? "";

    private static XElement Target(XElement ident) =>
        Kid(ident, "Access")?.Elements().FirstOrDefault() ?? throw new NotSupportedException($"operand {Name(ident)} without description");

    private static List<XElement> Path(XElement ident) => Kids(Target(ident), "AccessObject").ToList();

    private static string Scope(XElement ident) => Target(ident).Name.LocalName switch
    {
        "InterfaceAccess" or "MultiInstanceAccess" => "LocalVariable",
        "GlobalAccess" or "AufDBBlock" or "DepDBBlock" => "GlobalVariable",
        "SimpleAccess" => Name(ident).StartsWith('%') ? "Address" : "GlobalVariable",
        "Constant" => At(ident, "Scope") switch
        {
            "Local" => "LocalConstant",
            "Global" => "GlobalConstant",
            _ => Name(ident).Contains('#') ? "TypedConstant" : "LiteralConstant",
        },
        var x => throw new NotSupportedException($"operand {Name(ident)} ({x})"),
    };

    private static XElement Access(XElement ident, int? uid)
    {
        string scope = Scope(ident);
        var target = Target(ident);
        var a = G("Access", new XAttribute("Scope", scope), uid is null ? null : new XAttribute("UId", uid));
        a.Add(scope switch
        {
            "LiteralConstant" => G("Constant", G("ConstantType", At(target, "TypeName")), G("ConstantValue", Name(ident))),
            "TypedConstant" => G("Constant", G("ConstantValue", Name(ident))),
            "LocalConstant" or "GlobalConstant" => G("Constant", new XAttribute("Name", Name(ident).TrimStart('#').Trim('"'))),
            "Address" => G("Address", new XAttribute("Area", At(target, "Range")), new XAttribute("Type", At(target, "Type")), new XAttribute("BitOffset", At(target, "AbsOffset"))),
            _ => G("Symbol", Components(ident)),
        });
        return a;
    }

    private static List<XElement> Components(XElement ident)
    {
        var target = Target(ident);
        var path = Path(ident);
        if (At(target, "AccessModifier") is not ("" or "undef") and var slice) throw new NotSupportedException($"operand {Name(ident)} (slice {slice})");
        if (path.Count == 0) return [G("Component", new XAttribute("Name", Name(ident).Trim('"')))];
        return path.Select(o =>
        {
            var c = G("Component", new XAttribute("Name", At(o, "Name")));
            var index = Kids(o, "Ident").ToList();
            if (index.Count > 0) c.Add(new XAttribute("AccessModifier", "Array"), index.Select(i => Access(i, null)));
            return c;
        }).ToList();
    }
}
