using System.Text.Json.Nodes;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Tests;

/// <summary>S7-300/400 in TIA projects against what TIA Portal Openness reports (&lt;sample&gt;_truth/openness_hardware.json):
/// device items with position and order number, their addresses (I/O type, start, length in bits) and the network nodes.</summary>
public static class TiaClassicTests
{
    /// <summary>The samples that have an Openness truth of their hardware (V19, V20 and V21 archives).</summary>
    static IEnumerable<string> Samples() =>
        Directory.EnumerateDirectories(Path.Combine(Program.Root, "samples"), "*_truth")
            .Where(d => File.Exists(Path.Combine(d, "openness_hardware.json")))
            .Select(d => Path.GetFileName(d)[..^"_truth".Length]).Order(StringComparer.Ordinal);

    static readonly Dictionary<long, string> NodeTypes = new() { [1] = "Profibus", [2] = "Mpi", [3] = "Ethernet" };

    [Test]
    public static void HardwareAsOpenness()
    {
        var c = new Check("S7-300/400 in TIA: device items, addresses and nodes as Openness reports them");
        var samples = Samples().ToList();
        c.Eq(true, samples.Count >= 10, $"{samples.Count} samples with an Openness truth");
        foreach (var sample in samples)
        {
            var truth = JsonNode.Parse(File.ReadAllText(Path.Combine(Program.Root, "samples", sample + "_truth", "openness_hardware.json")))!;
            var (items, addresses, nodes) = (new List<string>(), new List<string>(), new List<string>());
            foreach (var dev in truth["devices"]!.AsArray())
            {
                foreach (var i in dev!["items"]!.AsArray())
                {
                    if (i!["orderNumber"] is { } on)
                        items.Add($"{i["name"]} {i["position"]} {on}");
                    foreach (var a in i["addresses"]?.AsArray() ?? [])
                        addresses.Add($"{i["name"]} {a!["ioType"]} {a["startAddress"]} {a["length"]}");
                }
                foreach (var n in dev["nodes"]!.AsArray())
                    nodes.Add($"{n!["type"]} {n["address"]} {n["subnet"]}");
            }

            var (oi, oa, on2) = (new List<string>(), new List<string>(), new List<string>());
            void Walk(JsonNode? n)
            {
                switch (n)
                {
                    case JsonObject o:
                        // device items; Openness does not list the IO controller and IO device objects (position -1)
                        if (o["positionNumber"] is { } pos && (long)pos >= 0)
                        {
                            if (o["orderNumber"] is { } order)
                                oi.Add($"{o["name"]} {pos} {order}");
                            foreach (var a in (o["addresses"] as JsonArray ?? []).OfType<JsonObject>().Where(a => a["ioType"] is not null))
                                oa.Add($"{o["name"]} {a["ioType"]} {a["startAddress"]} {a["lengthBits"]}");
                            foreach (var nd in (o["nodes"] as JsonArray ?? []).OfType<JsonObject>())
                            {
                                var type = NodeTypes.GetValueOrDefault((long)nd["nodeType"]!, nd["nodeType"]!.ToString());
                                var address = (string?)nd["ipAddress"] ?? nd["profibusAddress"]?.ToString();
                                on2.Add($"{type} {address} {nd["subnet"]}");
                            }
                        }
                        foreach (var (_, v) in o)
                            Walk(v);
                        break;
                    case JsonArray arr:
                        foreach (var v in arr)
                            Walk(v);
                        break;
                }
            }
            using (var p = TiaProject.Open(Program.SampleArchive(sample) ?? throw new TestFailure("no archive of sample " + sample)))
                Walk(p.GetStructure());

            static string S(List<string> l) => string.Join(" | ", l.Order(StringComparer.Ordinal));
            c.Eq(S(items), S(oi), sample + ": device items");
            c.Eq(S(addresses), S(oa), sample + ": addresses");
            c.Eq(S(nodes), S(on2), sample + ": nodes");
        }
        c.Done();
    }
}
