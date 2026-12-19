using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>What a LAD/FBD editor element is, from the block's own network source (attribute 2533, FlgNet).</summary>
/// <param name="Kind">box (Part: instruction, contact, coil), call (CRef: FC/FB call), operand (ORef/Access/Constant) or wire.</param>
/// <param name="Detail">the instruction for a box, the pin an operand is wired to, the pin a wire leads to (or from).</param>
internal sealed record EditorElement(string Kind, string Detail);

/// <summary>
/// The compiler debug information lists a LAD/FBD pin's value more than once: on the operand (where TIA draws the
/// value box) and again on the wire that connects it, with the same debugValueRef; the box itself carries its EN power
/// flow. This map tells them apart, so a viewer draws the value
/// at the operand and colours the wire by its power flow.
/// </summary>
internal static class EditorElements
{
    static string A(XElement e, string n) => (string?)e.Attributes().FirstOrDefault(a => a.Name.LocalName == n) ?? "";

    /// <summary>(network RefID = DebugInfo cuId, UId) → element; SCL networks (no FlgNet) add nothing.</summary>
    public static Dictionary<(int Cu, string Uid), EditorElement> Read(IEnumerable<string> networkXmls)
    {
        var res = new Dictionary<(int, string), EditorElement>();
        foreach (var text in networkXmls)
        {
            XElement net;
            try { net = XElement.Parse(text.Trim().TrimStart('﻿').TrimEnd('\0')); }
            catch (System.Xml.XmlException) { continue; }
            if (net.Name.LocalName != "Network" || !int.TryParse(A(net, "RefID"), out int cu)) continue;
            var flg = net.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
            if (flg is null) continue;
            var parts = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts")?.Elements() ?? Enumerable.Empty<XElement>();
            var wires = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Wires")?.Elements() ?? Enumerable.Empty<XElement>();
            // operand UId -> the box pins it is wired to
            var pinOf = new Dictionary<string, List<string>>();
            foreach (var w in wires)
            {
                var ends = w.Elements().ToList();
                var pins = ends.Where(e => e.Name.LocalName == "PCon").Select(e => A(e, "PinName")).ToList();
                foreach (var o in ends.Where(e => e.Name.LocalName is "OCon" or "IdentCon"))
                    (pinOf.TryGetValue(A(o, "UId"), out var l) ? l : pinOf[A(o, "UId")] = new()).AddRange(pins);
                string detail = ends.Any(e => e.Name.LocalName == "Powerrail") ? "powerrail→" + string.Join(",", pins)
                              : string.Join("→", ends.Select(e => e.Name.LocalName == "PCon" ? A(e, "PinName") : "operand"));
                res[(cu, A(w, "UId"))] = new EditorElement("wire", detail);
            }
            foreach (var p in parts)
            {
                string uid = A(p, "UId");
                res[(cu, uid)] = p.Name.LocalName switch
                {
                    "Part" => new EditorElement("box", A(p, "Name") is { Length: > 0 } n ? n : A(p, "Gate")),
                    "CRef" or "Call" => new EditorElement("call", ""),
                    _ => new EditorElement("operand", pinOf.TryGetValue(uid, out var l) ? string.Join(",", l.Distinct()) : ""),
                };
                // a call's CodeBlock child has its own UId
                foreach (var cb in p.Elements().Where(e => e.Name.LocalName == "CodeBlock" && A(e, "UId").Length > 0))
                    res[(cu, A(cb, "UId"))] = new EditorElement("call", "code block");
            }
        }
        return res;
    }
}
