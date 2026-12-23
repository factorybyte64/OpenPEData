using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>
/// Serialises a LAD/FBD network (FlgNet graph from the CPU: Parts + Wires, operands via IntRefData) as SIMATIC SD
/// rungs. LAD: every power-rail sink starts a <c>RUNG wire#powerrail</c>; elements follow the power flow (contacts,
/// boxes through EN/ENO or their first Bool pin, coils); an OR join (gate O) becomes a <c>wire#wN</c> mark on the first
/// branch that reaches it and <c>END_RUNG wire#wN</c> on the others; a fan-out becomes a mark plus
/// <c>RUNG wire#wN</c> rungs. FBD: one rung per terminal element (assignment or box whose output is not consumed),
/// starting with the first input of the chain head (<c>RUNG #a</c>, or plain <c>RUNG</c>).
/// Rules are taken from TIA V21's own SD export of the same blocks; unknown shapes are written as
/// <c>// OpenPEData: …</c> comments instead of guessed code.
/// </summary>
internal sealed class SdFlgNet
{
    private readonly XNamespace _ns;
    private readonly BlockModel _b;
    private readonly bool _fbd;
    private readonly Dictionary<string, XElement> _parts = new();
    private readonly List<XElement> _order = new();
    private readonly List<List<XElement>> _wires = new();
    private readonly List<string> _out = new();
    private readonly Dictionary<string, string> _joinLabel = new();     // O gate uid -> label
    private readonly Dictionary<int, string> _wireLabel = new();        // wire index -> label
    private readonly Queue<(string label, string uid, string pin)> _pending = new();
    private int _labels;

    private SdFlgNet(XElement flg, bool fbd, BlockModel b)
    {
        _ns = flg.Name.Namespace;
        _b = b;
        _fbd = fbd;
        foreach (var p in flg.Element(_ns + "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
            if ((string?)p.Attribute("UId") is { } uid) { _parts[uid] = p; _order.Add(p); }
        foreach (var w in flg.Element(_ns + "Wires")?.Elements(_ns + "Wire") ?? Enumerable.Empty<XElement>())
            _wires.Add(w.Elements().ToList());
    }

    public static IEnumerable<string> Render(XElement flg, bool fbd, BlockModel b)
    {
        var r = new SdFlgNet(flg, fbd, b);
        if (fbd) r.Fbd(); else r.Lad();
        return r._out;
    }

    // ------------------------------------------------------------------ graph helpers

    private static string Uid(XElement c) => (string?)c.Attribute("UId") ?? "";
    private static string Pin(XElement c) => (string?)c.Attribute("PinName") ?? "";
    private string Kind(XElement p) => p.Name.LocalName == "Part" ? (string?)p.Attribute("Gate") ?? "?" : p.Name.LocalName;

    private int WireAt(string uid, string pin) =>
        _wires.FindIndex(w => w.Any(c => c.Name.LocalName == "PCon" && Uid(c) == uid && Pin(c) == pin));

    private IEnumerable<string> Pins(string uid) =>
        _wires.SelectMany(w => w).Where(c => c.Name.LocalName == "PCon" && Uid(c) == uid).Select(Pin).Distinct();

    private bool Negated(XElement p, string pin) => p.Elements(_ns + "Negated").Any(n => (string?)n.Attribute("PinName") == pin);

    private string RefName(string? refId) =>
        refId is not null && _b.RefNames.TryGetValue(refId, out var n) ? n : $"/*?Ref {refId}*/";

    /// <summary>Parameters of a call or instruction (IntRefData BlockInterfaceInfo / Instruction), in declaration order.</summary>
    private List<(string name, string section, string type)> Params(string? refId)
    {
        var l = new List<(string, string, string)>();
        var id = _b.IntRefRoot?.Elements().FirstOrDefault(e => e.Name.LocalName == "Ident" && (string?)e.Attribute("RefId") == refId);
        foreach (var p in id?.Descendants().Where(e => e.Name.LocalName == "Parameter") ?? Enumerable.Empty<XElement>())
            l.Add(((string?)p.Attribute("Name") ?? "", (string?)p.Attribute("Section") ?? "Input", (string?)p.Attribute("Type") ?? ""));
        return l;
    }

    private (string? inPin, string? outPin) FlowPins(XElement p)
    {
        string uid = Uid(p);
        var pins = Pins(uid).ToList();
        string k = Kind(p);
        if (k is "O" or "A" or "X") return ("in1", "out");
        if (k == "Sr") return ("s", "q");   // set/reset flip-flops: the dominant input carries the power flow
        if (k == "Rs") return ("r", "q");
        if (k == "LRef" && (string?)p.Attribute("EN") == "false")
        {
            var ps = Params((string?)p.Attribute("RefId"));
            string? i = ps.FirstOrDefault(x => x.section == "Input" && x.type == "Bool").name;
            string? o = ps.FirstOrDefault(x => x.section == "Output" && x.type == "Bool").name;
            return (i, o);
        }
        if (pins.Contains("en") || k is "CRef" or "LRef" || p.Attribute("DisableENO") is not null) return ("en", "eno");
        if (pins.Contains("pre")) return ("pre", "out");
        return ("in", "out");
    }

    /// <summary>Flow sinks on a wire, excluding the driver itself.</summary>
    private List<(string uid, string pin)> Sinks(int wire, string fromUid)
    {
        if (wire < 0) return new();
        return _wires[wire].Where(c => c.Name.LocalName == "PCon" && Uid(c) != fromUid).Select(c => (Uid(c), Pin(c))).ToList();
    }

    private string Label(int wire)
    {
        if (!_wireLabel.TryGetValue(wire, out var l)) _wireLabel[wire] = l = "w" + (++_labels);
        return l;
    }

    // ------------------------------------------------------------------ LAD

    private void Lad()
    {
        int rail = _wires.FindIndex(w => w.Any(c => c.Name.LocalName == "Powerrail"));
        if (rail < 0) { _out.Add("// OpenPEData: LAD network without power rail"); return; }
        foreach (var (uid, pin) in Sinks(rail, ""))
        {
            _out.Add("RUNG wire#powerrail");
            Walk(uid, pin);
            while (_pending.Count > 0)
            {
                var (label, u, p) = _pending.Dequeue();
                _out.Add("RUNG wire#" + label);
                Walk(u, p);
            }
        }
    }

    private void Walk(string uid, string pin)
    {
        var seen = new HashSet<string>();
        while (true)
        {
            if (!_parts.TryGetValue(uid, out var p) || !seen.Add(uid)) { _out.Add("END_RUNG"); return; }
            string k = Kind(p);
            string? outPin;
            string? joinLabel = null;
            if (k == "O")
            {
                if (_joinLabel.TryGetValue(uid, out var jl)) { _out.Add("END_RUNG wire#" + jl); return; }
                _joinLabel[uid] = jl = "w" + (++_labels);
                Element("    wire#" + jl);
                joinLabel = jl;
                outPin = "out";
            }
            else
            {
                Emit(p, skipFirstInput: false);
                outPin = FlowPins(p).outPin;
            }
            int w = outPin is null ? -1 : WireAt(uid, outPin);
            var sinks = Sinks(w, uid);
            if (sinks.Count == 0) { _out.Add("END_RUNG"); return; }
            if (sinks.Count > 1)
            {
                // a join that also fans out keeps its own label (TIA: "wire#w2" once, then "RUNG wire#w2")
                string l;
                if (joinLabel is not null) _wireLabel[w] = l = joinLabel;
                else { l = Label(w); Element("    wire#" + l); }
                foreach (var s in sinks.Skip(1)) _pending.Enqueue((l, s.uid, s.pin));
            }
            (uid, pin) = sinks[0];
        }
    }

    private void Element(string line) => _out.Add(line);

    // ------------------------------------------------------------------ FBD

    private void Fbd()
    {
        // terminal elements: flow output not consumed by another part
        var terminals = _order.Where(p => p.Name.LocalName is "Part" or "CRef" or "LRef")
            .Where(p =>
            {
                var (_, o) = FlowPins(p);
                return o is null || Sinks(WireAt(Uid(p), o), Uid(p)).Count == 0;
            }).ToList();
        foreach (var t in terminals)
        {
            var chain = new List<XElement> { t };
            while (true)
            {
                var head = chain[0];
                var (i, _) = FlowPins(head);
                int w = i is null ? -1 : WireAt(Uid(head), i);
                var src = w < 0 ? null : _wires[w].FirstOrDefault(c => c.Name.LocalName == "PCon" && Uid(c) != Uid(head));
                if (src is null || !_parts.TryGetValue(Uid(src), out var prev) || chain.Contains(prev)) break;
                chain.Insert(0, prev);
            }
            var first = chain[0];
            var (fin, _) = FlowPins(first);
            string start = fin is null ? "" : Value(first, fin) ?? "";
            start = start.Trim();
            _out.Add(start.Length > 0 ? "RUNG " + SdName.Unreserve(start) : "RUNG");
            foreach (var p in chain) Emit(p, skipFirstInput: true);
            _out.Add("END_RUNG");
        }
    }

    // ------------------------------------------------------------------ elements

    /// <summary>Value at an input pin as SD text (operand, NOT operand), or null when not connected.</summary>
    private string? Value(XElement p, string pin)
    {
        int w = WireAt(Uid(p), pin);
        if (w < 0) return null;
        var src = _wires[w].FirstOrDefault(c => !(c.Name.LocalName == "PCon" && Uid(c) == Uid(p) && Pin(c) == pin));
        if (src is null) return null;
        // an open pin (box EN left free, call parameter not assigned) is wired to an ORef without RefId;
        // TIA writes it as "name :=  " (OpenPin), a free flow input is left out by the callers
        if (src.Name.LocalName == "OCon" && _parts.TryGetValue(Uid(src), out var oref) && oref.Attribute("RefId") is null) return OpenPin;
        string v = src.Name.LocalName switch
        {
            "OCon" or "IdentCon" => Operand(Uid(src)),
            "Powerrail" => "TRUE",
            _ => $"/*OpenPEData: wired from {Uid(src)}.{Pin(src)}*/",
        };
        return Negated(p, pin) ? "NOT " + v : v;
    }

    private string Operand(string orefUid) =>
        _parts.TryGetValue(orefUid, out var o) ? SdName.Operand(RefName((string?)o.Attribute("RefId"))) : "/*?*/";

    private string? Target(XElement p, string pin)
    {
        int w = WireAt(Uid(p), pin);
        if (w < 0) return null;
        var c = _wires[w].FirstOrDefault(x => x.Name.LocalName is "OCon" or "IdentCon");
        if (c is not null && c.Name.LocalName == "OCon" && _parts.TryGetValue(Uid(c), out var oref) && oref.Attribute("RefId") is null)
            return OpenPin;
        return c is null ? null : Operand(Uid(c));
    }

    /// <summary>Value of an open pin: TIA writes "q1 =>  ," (operator, two blanks).</summary>
    private const string OpenPin = " ";

    private static readonly Dictionary<string, string> CompareNames = new()
    {
        ["Eq"] = "EQ", ["Ne"] = "NE", ["Gt"] = "GT", ["Ge"] = "GE", ["Lt"] = "LT", ["Le"] = "LE",
    };

    private void Emit(XElement p, bool skipFirstInput)
    {
        string uid = Uid(p);
        string k = Kind(p);
        var (fin, fout) = FlowPins(p);
        const string I = "    ";
        switch (k)
        {
            case "Contact":
                _out.Add(I + (Negated(p, "operand") ? "I_Contact" : "Contact") + "( " + Value(p, "operand")?.Replace("NOT ", "") + " )");
                return;
            case "Coil" or "SCoil" or "RCoil":
                string coil = k switch { "SCoil" => "S_Coil", "RCoil" => "R_Coil", _ => "Coil" };
                _out.Add(I + coil + "( " + Target(p, "operand") + " )");
                return;
        }
        string name;
        var args = new List<(string pin, string op, string val)>();
        var templates = new List<string>();
        if (k == "CRef")
        {
            var inst = p.Element(_ns + "Instance");
            name = inst is not null
                ? SdName.Unreserve(SdName.Operand(RefName((string?)inst.Attribute("RefId"))))
                : SdName.Operand(RefName((string?)p.Element(_ns + "CodeBlock")?.Attribute("RefId")));
            if (!name.StartsWith('"') && !name.StartsWith('#')) name = "\"" + name + "\"";
            // every parameter of a call, open ones included, in TIA's order: inputs, in/outs, return value, outputs
            var ps = Params((string?)p.Attribute("RefId"));
            foreach (var (pn, sec, _) in ps.OrderBy(x => x.section switch { "Input" => 0, "InOut" => 1, "Return" => 2, _ => 3 }))
            {
                bool isOut = sec is "Output" or "Return";
                string? v = isOut ? Target(p, pn) : Value(p, pn);
                args.Add((pn, isOut ? "=>" : ":=", v ?? OpenPin));
            }
        }
        else if (k == "LRef")
        {
            var inst = p.Element(_ns + "Instance");
            string instr = RefName((string?)p.Attribute("RefId"));
            name = inst is not null ? SdName.Operand(RefName((string?)inst.Attribute("RefId"))) + "." + instr : instr;
            foreach (var (pn, sec, _) in Params((string?)p.Attribute("RefId")))
                if (pn != fin && pn != fout) AddArg(p, pn, sec is "Output", args, pn.ToLowerInvariant());
            templates.AddRange(InstructionTemplates((string?)p.Attribute("RefId"), uid));
        }
        else
        {
            name = k switch
            {
                "PContact" => "P_Contact",
                "NContact" => "N_Contact",
                "PBox" => "P_Trig",
                "NBox" => "N_Trig",
                "Calc" => "Calculate",
                "Rl" => "Rol",
                "Rr" => "Ror",
                "Sr" => "S_SR",
                "Rs" => "S_RS",
                _ when CompareNames.TryGetValue(k, out var cn) => cn + "_Contact",   // LAD and FBD alike (TIA V21)
                _ => k,
            };
            templates.AddRange(p.Elements(_ns + "TemplateValue").Where(t => (string?)t.Attribute("Type") == "Type")
                .Select(t => $"{(string?)t.Attribute("Name")} := {t.Value}"));
            foreach (var pin in Pins(uid))
            {
                if (pin == fin || pin == fout || pin is "en" or "eno" or "pre") continue;
                bool isOut = pin.StartsWith("out", StringComparison.Ordinal) || pin is "Ret_Val";
                AddArg(p, pin, isOut, args, pin);
            }
        }
        if (skipFirstInput && fin is not null) args.RemoveAll(a => a.pin == fin);
        Attributes(p, templates);
        if (args.Count == 0) _out.Add(I + name + "()");
        else if (k is "PBox" or "NBox" && args.Count == 1) _out.Add(I + $"{name}( {args[0].val} )");   // edge memory without pin name
        else if (args.Count == 1) _out.Add(I + $"{name}( {args[0].pin.Split('|')[0]} {args[0].op} {args[0].val} )");
        else
        {
            _out.Add(I + name + "(");
            for (int i = 0; i < args.Count; i++)
                _out.Add(I + I + $"{args[i].pin} {args[i].op} {args[i].val}" + (i < args.Count - 1 ? "," : ""));
            _out.Add(I + ")");
        }
    }

    /// <summary>Attributes in front of an instruction, in TIA's layout: LAD and FBD differ in order and line breaks.</summary>
    private void Attributes(XElement p, List<string> templates)
    {
        const string I = "    ";
        string? types = templates.Count == 0 ? null
            : $"S7_Templates := \"{(templates.Count == 1 ? templates[0] : "[" + string.Join(", ", templates) + "]")}\"";
        string? eno = EnoSwitch.IsOn(p, RefName((string?)p.Attribute("RefId")).Trim('"')) ? "S7_GenerateENO := \"TRUE\"" : null;
        string? expression = p.Element(_ns + "Equation") is { } eq ? $"S7_Expression := \"{eq.Value.Trim()}\"" : null;
        var l = (_fbd ? new[] { types, eno, expression } : new[] { expression, eno, types }).OfType<string>().ToList();
        if (l.Count == 0) return;
        if (l.Count == 1) { _out.Add(I + $"{{ {l[0]} }}"); return; }
        _out.Add(I + "{");
        if (_fbd || types is null)
        {
            for (int i = 0; i < l.Count; i++) _out.Add(I + I + l[i] + (i < l.Count - 1 ? "; " : ""));
            _out.Add(I + "}");
            return;
        }
        for (int i = 0; i < l.Count - 2; i++) _out.Add(I + I + l[i] + "; ");
        _out.Add(I + I + l[^2] + ";  " + l[^1] + " }");
    }

    private void AddArg(XElement p, string pin, bool isOut, List<(string, string, string)> args, string shown)
    {
        if (isOut) { if (Target(p, pin) is { } t) args.Add((shown, "=>", t)); }
        else if (Value(p, pin) is { } v) args.Add((shown, ":=", v));
    }

    /// <summary>Template values of a library instruction usage (IntRefData InstructionUsage at this part).</summary>
    private IEnumerable<string> InstructionTemplates(string? refId, string uid)
    {
        var id = _b.IntRefRoot?.Elements().FirstOrDefault(e => e.Name.LocalName == "Ident" && (string?)e.Attribute("RefId") == refId);
        var usage = id?.Descendants().Where(e => e.Name.LocalName == "InstructionUsage")
            .FirstOrDefault(u => u.Descendants().Any(l => l.Name.LocalName == "Location" && (string?)l.Attribute("UId") == uid))
            ?? id?.Descendants().FirstOrDefault(e => e.Name.LocalName == "InstructionUsage");
        return usage?.Elements().Where(e => e.Name.LocalName == "TemplateValue" && (string?)e.Attribute("TemplateType") == "type")
                   .Select(t => $"{(string?)t.Attribute("Name")} := {(string?)t.Attribute("Value")}") ?? Enumerable.Empty<string>();
    }
}
