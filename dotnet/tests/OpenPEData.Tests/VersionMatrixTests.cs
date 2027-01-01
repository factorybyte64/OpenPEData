using System.Text.Json.Nodes;
using OpenPEData.Projects.Tia;
using OpenPEData.Projects.Tia.Rendering;

namespace OpenPEData.Tests;

/// <summary>The same test for every TIA Portal version: samples built by the sample factory in that version, each next to
/// its truth (what TIA Portal itself reports through Openness). Layout: samples\versions\Vnn\vnn_&lt;name&gt;.zapNN (or .zalNN)
/// and vnn_&lt;name&gt;_truth\; V21.1: samples\versions\V21.1\v21_1_&lt;name&gt;.zap21_1. Another folder with the same layout can be given with OPENPEDATA_VERSION_SAMPLES. A version
/// without samples is reported, not failed, until its samples are released.</summary>
public static class VersionMatrixTests
{
    static string Folder => Path.GetFullPath(Environment.GetEnvironmentVariable("OPENPEDATA_VERSION_SAMPLES") ?? Path.Combine(Program.Root, "samples", "versions"));

    /// <summary>(version folder, archive, truth folder) of every sample with a truth.</summary>
    static IEnumerable<(string Version, string Archive, string Truth)> Samples()
    {
        if (!Directory.Exists(Folder))
            yield break;
        foreach (var version in Directory.GetDirectories(Folder, "V*").Where(d => VersionFolder.IsMatch(Path.GetFileName(d))).Order(StringComparer.Ordinal))
        {
            var number = Path.GetFileName(version)[1..].Replace('.', '_');
            foreach (var truth in Directory.GetDirectories(version, $"v{number}_*_truth").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(truth)[..^"_truth".Length];
                var archive = new[] { ".zap", ".zal" }.Select(x => Path.Combine(version, name + x + number)).FirstOrDefault(File.Exists);
                if (archive is not null && (Program.Samples is null || archive.Contains(Program.Samples, StringComparison.OrdinalIgnoreCase)))
                    yield return (Path.GetFileName(version), archive, truth);
            }
        }
    }

    /// <summary>Controls of WinCC Comfort screens that Openness does not export.</summary>
    static readonly HashSet<string?> NotExported = ["AlarmView", "TrendView", "HTMLBrowser", "StatusForce", "SmartClientView", "RecipeView", "SysDiagControl",
        "MediaPlayer", "PLCCodeViewer", "CriteriaAnalysisView", "CameraControl", "PDFView", "S7GraphOverview", "ProDiagOverview"];

    static readonly System.Text.RegularExpressions.Regex VersionFolder = new(@"\AV[0-9]{2}(\.[0-9]+)?\z");

    /// <summary>No version is left out unnoticed: every folder with samples is a supported version whose samples the tests
    /// here find, and every supported version has samples in a folder of its own (V21: in the samples folder itself).</summary>
    [Test]
    public static void EveryVersionHasSamples()
    {
        var c = new Check("versions with samples");
        if (Program.Samples is null && Directory.Exists(Folder))
        {
            var found = Samples().Select(s => (s.Version, s.Truth)).ToList();
            foreach (var folder in Directory.GetDirectories(Folder))
            {
                var version = Path.GetFileName(folder);
                c.True(TiaVersion.Supported.Any(v => v.ToString() == version), version + " is a supported version");
                c.Eq(Directory.GetDirectories(folder, "*_truth").Length, found.Count(s => s.Version == version), version + " samples found");
            }
            foreach (var v in TiaVersion.Supported.Where(v => v != TiaVersion.V21))
                c.True(found.Any(s => s.Version == v.ToString()), v + " has samples");
        }
        c.Done();
    }

    /// <summary>The name of the sample without its version: 061_fc_stl of v20_061_fc_stl and v21_1_061_fc_stl.</summary>
    static string SampleName(string version, string archive) => Path.GetFileNameWithoutExtension(archive)[(version.Length + 1)..];

    static TiaProject Open(string archive) => TiaProject.Open(archive);

    /// <summary>Every archive is recognized with the version of its folder and passes the integrity check.</summary>
    [Test]
    public static void ArchivesAreIntact()
    {
        var c = new Check("version samples intact");
        foreach (var (version, archive, _) in Samples())
        {
            var info = TiaProject.Probe(archive);
            c.Eq(version, info?.Version?.ToString(), Path.GetFileName(archive) + " version");
            using var p = Open(archive);
            c.True(p.IsIntact(), Path.GetFileName(archive) + " intact");
            c.True(p.Version.IsSupported, Path.GetFileName(archive) + " supported");
            c.Eq("", string.Join(" | ", p.Warnings), Path.GetFileName(archive) + " warnings");
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples in {Folder}");
        c.Done();
    }

    /// <summary>LAD, FBD and GRAPH networks as SimaticML against the Openness export of the version (namespaces included).
    /// OPENPEDATA_SIMATICML_DIFF=&lt;file&gt; writes the differing pairs.</summary>
    [Test]
    public static void SimaticMlMatchesTheTruth()
    {
        var c = new Check("version samples: LAD/FBD/GRAPH SimaticML");
        var diffFile = Environment.GetEnvironmentVariable("OPENPEDATA_SIMATICML_DIFF");
        using var diff = diffFile is null ? null : new StreamWriter(diffFile);
        foreach (var (_, archive, truth) in Samples())
        {
                SimaticMlTests.Compare(c, Path.GetFileNameWithoutExtension(archive), archive, truth, diff);
            SimaticMlTests.CompareGraphInterface(c, Path.GetFileNameWithoutExtension(archive), archive, truth);
        }
        c.Done();
    }

    /// <summary>Library types with their versions, states, default version and instances per PLC, and the master copies,
    /// as TIA Portal reports them (truth library.json of the sample factory).</summary>
    [Test]
    public static void LibrariesMatchTheTruth()
    {
        var c = new Check("version samples: libraries");
        foreach (var (_, archive, truth) in Samples())
        {
            var file = Path.Combine(truth, "library.json");
            if (!File.Exists(file))
                continue;
            var want = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            using var p = Open(archive);
            var library = p.GetStructure()["library"]!.AsObject();
            var types = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            var copies = new List<string>();
            Collect(library, types, copies);
            var name = Path.GetFileName(archive);
            var withDefault = want["types"]!.AsArray().Any(t => t!["versions"]!.AsArray().Any(v => v!["isDefault"] is not null));
            c.Eq(Types(want["types"]!.AsArray(), withDefault), Got(types, withDefault), name + " types, versions, states");
            if (want["types"]!.AsArray().Any(t => t!["versions"]!.AsArray().Any(v => v!["instances"] is not null)))
                c.Eq(Instances(want["types"]!.AsArray()), GotInstances(types), name + " instances");
            c.Eq(string.Join(", ", want["masterCopies"]!.AsArray().Select(m => (string)m!["name"]!).Order(StringComparer.Ordinal)),
                string.Join(", ", copies.Order(StringComparer.Ordinal)), name + " master copies");
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with a library truth in {Folder}");
        c.Done();
    }

    /// <summary>Every program block TIA Portal lists for a PLC (truth &lt;device&gt;\blocks.json) is read with the same group,
    /// type, number and language. Names differ in two places only: GRAPH is GRAPH_PLUS in the project data, a DB of a
    /// PLC data type is an InstanceDB for Openness and a TypedDB for the reader. The reader lists more than the program
    /// blocks folder (technology object DBs, blocks of software units); those are not part of this truth.</summary>
    [Test]
    public static void BlocksMatchTheTruth()
    {
        var c = new Check("version samples: blocks");
        foreach (var (_, archive, truth) in Samples())
        {
            var files = Directory.GetFiles(truth, "blocks.json", SearchOption.AllDirectories).Where(f => Path.GetDirectoryName(Path.GetDirectoryName(f)) == truth).ToList();
            if (files.Count == 0)
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            var name = Path.GetFileName(archive);
            foreach (var f in files)
            {
                var device = Path.GetFileName(Path.GetDirectoryName(f))!;
                var blocks = devices.TryGetValue(device, out var d) ? d["plcs"]?.AsArray().FirstOrDefault()?["blocks"]?.AsArray() : null;
                if (blocks is null)
                {
                    c.Fail($"{name}: no PLC {device}");
                    continue;
                }
                var got = blocks.Select(b => b!).Where(b => !((string?)b["group"] ?? "").StartsWith("System", StringComparison.Ordinal))
                    .GroupBy(b => (string)b["name"]!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                foreach (var b in JsonNode.Parse(File.ReadAllText(f))!["blocks"]!.AsArray())
                {
                    var block = (string)b!["name"]!;
                    var want = $"{b["group"]}|{b["type"]}|{b["number"]}|{b["language"]}";
                    c.Eq(want, got.TryGetValue(block, out var g) ? $"{g["group"]}|{Openness((string)g["type"]!)}|{g["number"]}|{Openness((string)g["language"]!)}" : "missing",
                        $"{name} {device}/{block}");
                }
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with block lists in {Folder}");
        c.Done();
    }

    /// <summary>Every member of a block interface in the SimaticML export (&lt;device&gt;\blocks\*.xml), nested ones included:
    /// name, data type and start values.</summary>
    [Test]
    public static void InterfacesMatchTheTruth()
    {
        var c = new Check("version samples: interfaces");
        foreach (var (version, archive, truth) in Samples())
        {
            if (!Directory.GetDirectories(truth).Any(d => Directory.Exists(Path.Combine(d, "blocks"))))
                continue;
            using var p = Open(archive);
            ProjectTests.Interfaces(c, p, Path.GetFileName(archive), truth, version is "V16" or "V17" or "V18" or "V19");
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with block exports in {Folder}");
        c.Done();
    }

    /// <summary>Every device and device item TIA Portal lists (truth.json) is read, with the order number and firmware
    /// of its type identifier ("OrderNumber:6ES7 513-1AL02-0AB0/V2.9").</summary>
    [Test]
    public static void DevicesMatchTheTruth()
    {
        var c = new Check("version samples: devices");
        foreach (var (_, archive, truth) in Samples())
        {
            var file = Path.Combine(truth, "truth.json");
            if (!File.Exists(file))
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            var name = Path.GetFileName(archive);
            foreach (var d in JsonNode.Parse(File.ReadAllText(file))!["devices"]!.AsArray())
            {
                var device = (string)d!["name"]!;
                if (!devices.TryGetValue(device, out var got))
                {
                    c.Fail($"{name}: no device {device}");
                    continue;
                }
                var items = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                Items(got["hardware"]?["items"], items);
                foreach (var i in d["items"]!.AsArray())
                {
                    var item = (string)i!["name"]!;
                    if (!items.TryGetValue(item, out var g))
                    {
                        c.Fail($"{name}: no item {device}/{item}");
                        continue;
                    }
                    if ((string?)i["typeIdentifier"] is { } id && id.StartsWith("OrderNumber:", StringComparison.Ordinal))
                        c.Eq(id["OrderNumber:".Length..].Split('/')[0], (string?)g["orderNumber"], $"{name} {device}/{item} order number");
                    if ((string?)i["firmware"] is { Length: > 0 } firmware)
                        c.Eq(firmware, (string?)g["firmware"], $"{name} {device}/{item} firmware");
                }
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with devices in {Folder}");
        c.Done();
    }

    /// <summary>Every device item parameter the reader names with its Openness attribute (opennessNames) has the value TIA
    /// Portal reports for that attribute (truth hardware.json, attributes per device item).</summary>
    [Test]
    public static void HardwareParametersMatchTheTruth()
    {
        var c = new Check("version samples: hardware parameters");
        foreach (var (_, archive, truth) in Samples())
        {
            var file = Path.Combine(truth, "hardware.json");
            if (!File.Exists(file))
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            var name = Path.GetFileName(archive);
            foreach (var d in JsonNode.Parse(File.ReadAllText(file))!["devices"]!.AsArray())
            {
                var device = (string)d!["name"]!;
                if (!devices.TryGetValue(device, out var got))
                    continue;
                foreach (var (item, i, g) in SameItems(d["items"]?.AsArray(), got["hardware"]?["items"]?.AsArray(), ""))
                {
                    if (i["attributes"] is JsonObject want)
                        foreach (var (param, on) in g["opennessNames"]?.AsObject() ?? [])
                        {
                            var attr = (string)on!;
                            if (want[attr] is not JsonNode w)
                                continue;
                            // a flag stored as 0/1 (S7-300/400 CPU) is a Boolean attribute for Openness
                            var have = Plain(g["parameters"]?[param]);
                            if (w is JsonValue wb && wb.TryGetValue<bool>(out _) && have is "0" or "1")
                                have = have == "1" ? "true" : "false";
                            c.Eq(Plain(w), have, $"{name} {device}/{item} {attr} ({param})");
                        }
                }
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with hardware attributes in {Folder}");
        c.Done();
    }

    /// <summary>The device items of the truth and of the reader with the same path of names, on every level. A part that
    /// TIA Portal does not report as a device item (the execution unit of a CPU) belongs to the item above it.</summary>
    static IEnumerable<(string Path, JsonNode Truth, JsonNode Read)> SameItems(JsonArray? truth, JsonArray? read, string path)
    {
        foreach (var t in truth ?? [])
            foreach (var r in (read ?? []).Where(r => (string?)r!["name"] == (string?)t!["name"]))
            {
                var name = path + (string?)t!["name"];
                yield return (name, t, r!);
                var below = t["items"]?.AsArray();
                foreach (var part in (r!["items"]?.AsArray() ?? []).Where(p => below?.Any(x => (string?)x!["name"] == (string?)p!["name"]) != true))
                    yield return (name, t, part!);
                foreach (var x in SameItems(below, r["items"]?.AsArray(), name + "/"))
                    yield return x;
            }
    }

    /// <summary>Every network node TIA Portal reports for a device item (truth hardware.json, nodes) is read on the same
    /// item with its subnet and, by node type, IP address, subnet mask, router, PROFINET device name or PROFIBUS address.</summary>
    [Test]
    public static void NetworkMatchesTheTruth()
    {
        var c = new Check("version samples: network nodes");
        foreach (var (_, archive, truth) in Samples())
        {
            var file = Path.Combine(truth, "hardware.json");
            if (!File.Exists(file))
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            var name = Path.GetFileName(archive);
            foreach (var d in JsonNode.Parse(File.ReadAllText(file))!["devices"]!.AsArray())
            {
                var device = (string)d!["name"]!;
                if (!devices.TryGetValue(device, out var got))
                    continue;
                var items = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
                AllItems(got["hardware"]?["items"], items);
                foreach (var (item, node) in TruthNodes(d["items"]))
                {
                    var nodeName = (string)node["name"]!;
                    var w = $"{name} {device}/{item}/{nodeName}";
                    var n = (items.TryGetValue(item, out var l) ? l : []).SelectMany(i => i["nodes"]?.AsArray() ?? [])
                        .FirstOrDefault(x => (string?)x!["name"] == nodeName);
                    if (n is null)
                    {
                        c.Fail(w + ": missing");
                        continue;
                    }
                    var a = node["attributes"]?.AsObject() ?? [];
                    string? A(string k) => a[k] is JsonNode v ? Plain(v) : null;
                    c.Eq((string?)node["subnet"], (string?)n["subnet"], w + " subnet");
                    if (A("NodeType") == "Profibus")
                    {
                        c.Eq(A("Address"), Plain(n["profibusAddress"]), w + " PROFIBUS address");
                        continue;
                    }
                    if (A("NodeType") != "Ethernet")
                        continue;
                    c.Eq(A("Address"), (string?)n["ipAddress"], w + " IP address");
                    c.Eq(A("SubnetMask"), (string?)n["subnetMask"], w + " subnet mask");
                    c.Eq(A("UseRouter") == "true" ? A("RouterAddress") : null, (string?)n["router"], w + " router");
                    if (A("PnDeviceName") is { } pn)
                        c.Eq(pn, (string?)n["profinetDeviceName"], w + " PROFINET device name");
                }
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with network nodes in {Folder}");
        c.Done();
    }

    static IEnumerable<(string Item, JsonObject Node)> TruthNodes(JsonNode? list)
    {
        foreach (var i in list?.AsArray() ?? [])
        {
            foreach (var n in i!["nodes"]?.AsArray() ?? [])
                yield return ((string)i["name"]!, n!.AsObject());
            foreach (var x in TruthNodes(i["items"]))
                yield return x;
        }
    }

    /// <summary>Hardware identifiers as TIA Portal reports them (truth hardware.json, hwIdentifiers of a device and of each
    /// device item): the station has the first identifier of the device, an item of the same name carries one of the
    /// identifiers of the Openness item, and every identifier Openness lists is one of the station's identifiers in the
    /// reader.</summary>
    [Test]
    public static void HardwareIdentifiersMatchTheTruth()
    {
        var c = new Check("version samples: hardware identifiers");
        foreach (var (_, archive, truth) in Samples())
        {
            var file = Path.Combine(truth, "hardware.json");
            if (!File.Exists(file) || !File.ReadAllText(file).Contains("\"hwIdentifiers\"", StringComparison.Ordinal))
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            var name = Path.GetFileName(archive);
            foreach (var d in JsonNode.Parse(File.ReadAllText(file))!["devices"]!.AsArray())
            {
                var device = (string)d!["name"]!;
                if (!devices.TryGetValue(device, out var got))
                    continue;
                var items = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
                AllItems(got["hardware"]?["items"], items);
                var all = items.Values.SelectMany(l => l).Select(i => Id(i["hwIdentifier"])).Append(Id(got["hardware"]?["hwIdentifier"]))
                    .OfType<long>().ToHashSet();
                if (d["hwIdentifiers"]?.AsArray() is { Count: > 0 } sid)
                    c.Eq(sid[0]!.GetValue<long>(), Id(got["hardware"]?["hwIdentifier"]), $"{name} {device} station");
                foreach (var (item, ids) in TruthIds(d["items"]))
                {
                    // an item of that name carries one of the identifiers (several items can share a name, and Openness
                    // shows a module with the identifiers of its hidden submodules)
                    var named = items.TryGetValue(item, out var l) ? l.Select(i => Id(i["hwIdentifier"])).OfType<long>().ToList() : [];
                    if (named.Count > 0)
                        c.True(named.Any(ids.Contains), $"{name} {device}/{item} [{string.Join(",", ids)}] in [{string.Join(",", named)}]");
                    foreach (var id in ids)
                        c.True(all.Contains(id), $"{name} {device}/{item} identifier {id}");
                }
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with hardware identifiers in {Folder}");
        c.Done();
    }

    static long? Id(JsonNode? hw) => hw?["value"] is JsonValue v && v.TryGetValue<long>(out var x) ? x : null;

    static IEnumerable<(string Item, List<long> Ids)> TruthIds(JsonNode? list)
    {
        foreach (var i in list?.AsArray() ?? [])
        {
            if (i!["hwIdentifiers"]?.AsArray() is { Count: > 0 } ids)
                yield return ((string)i["name"]!, ids.Select(x => x!.GetValue<long>()).ToList());
            foreach (var x in TruthIds(i["items"]))
                yield return x;
        }
    }

    static string Plain(JsonNode? v) => v switch
    {
        null => "null",
        JsonValue x when x.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue x => x.ToString(),
        _ => v.ToJsonString(),
    };

    /// <summary>Device items by name (several items can have one name: the CPU and its CpuCommon submodule).</summary>
    static void AllItems(JsonNode? list, Dictionary<string, List<JsonObject>> items)
    {
        foreach (var i in list?.AsArray() ?? [])
        {
            if ((string?)i!["name"] is { } n)
                (items.TryGetValue(n, out var l) ? l : items[n] = []).Add(i.AsObject());
            AllItems(i["items"], items);
        }
    }

    static void Items(JsonNode? list, Dictionary<string, JsonObject> items)
    {
        foreach (var i in list?.AsArray() ?? [])
        {
            if ((string?)i!["name"] is { } n)
                items.TryAdd(n, i.AsObject());
            Items(i["items"], items);
        }
    }

    /// <summary>Every source TIA Portal generated for a sample ("Generate source from blocks": &lt;PLC&gt;\blocks\*.scl, .awl,
    /// .db and &lt;PLC&gt;\types\*.udt) equals the source OpenPEData writes, byte for byte (UTF-8 with BOM, CRLF).</summary>
    [Test]
    public static void SourcesMatchTheTruth()
    {
        var c = new Check("version samples: sources");
        var enc = new System.Text.UTF8Encoding(true);
        foreach (var (_, archive, truth) in Samples())
        {
            var files = Directory.GetDirectories(truth).SelectMany(plc => new[] { "blocks", "types" }
                    .Select(sub => Path.Combine(plc, sub)).Where(Directory.Exists).SelectMany(Directory.GetFiles))
                .Where(f => Path.GetExtension(f) is ".scl" or ".awl" or ".db" or ".udt" or ".nvt").OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (files.Count == 0)
                continue;
            using var p = Open(archive);
            var set = p.GetSources();
            var name = Path.GetFileName(archive);
            foreach (var f in files)
            {
                var plc = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f)))!;
                var src = set.Files.FirstOrDefault(s => s.Plc == plc && s.Name == Path.GetFileNameWithoutExtension(f) && s.Extension == Path.GetExtension(f));
                if (src is null)
                {
                    c.Fail($"{name}: no source for {plc}/{Path.GetFileName(f)}");
                    continue;
                }
                var got = enc.GetPreamble().Concat(enc.GetBytes(src.Content)).ToArray();
                c.True(File.ReadAllBytes(f).AsSpan().SequenceEqual(got), $"{name}: {plc}/{Path.GetFileName(f)}");
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with sources in {Folder}");
        c.Done();
    }

    /// <summary>Sources with a target version: the V21 original of a sample (samples\&lt;name&gt;.zap21) written for the version
    /// of the version sample equals what TIA Portal of that version generated for it, byte for byte. Sources that differ
    /// in content between the two projects (a block TIA Portal of the version names or writes differently, or one only the
    /// version sample has) are counted, not failed; every one of them also differs from the V21 truth.</summary>
    [Test]
    public static void SourcesForATargetVersion()
    {
        var c = new Check("version samples: sources of the V21 original for the target version");
        var enc = new System.Text.UTF8Encoding(true);
        var other = 0;
        foreach (var (version, archive, truth) in Samples())
        {
            var sample = SampleName(version, archive);
            var original = Program.SampleArchive(sample);
            var v21Truth = Path.Combine(Program.Root, "samples", sample + "_truth");
            if (original is null || !original.EndsWith(".zap21", StringComparison.Ordinal))
                continue;
            var files = Directory.GetDirectories(truth).SelectMany(plc => new[] { "blocks", "types" }
                    .Select(sub => Path.Combine(plc, sub)).Where(Directory.Exists).SelectMany(Directory.GetFiles))
                .Where(f => Path.GetExtension(f) is ".scl" or ".awl" or ".db" or ".udt" or ".nvt").OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (files.Count == 0)
                continue;
            var target = TiaProject.SourceTargetVersions.Single(v => v.ToString() == version);
            using var p = TiaProject.Open(original);
            var set = p.GetSources(target);
            var own = p.GetSources();
            foreach (var f in files)
            {
                var plc = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f)))!;
                var rel = $"{plc}/{Path.GetFileName(f)}";
                var src = set.Files.FirstOrDefault(s => s.Plc == plc && s.Name == Path.GetFileNameWithoutExtension(f) && s.Extension == Path.GetExtension(f));
                var want = File.ReadAllBytes(f);
                if (src is not null && want.AsSpan().SequenceEqual(enc.GetPreamble().Concat(enc.GetBytes(src.Content)).ToArray()))
                {
                    c.True(true, rel);
                    continue;
                }
                // a block that is not the same in both projects: TIA Portal V21 also generates a source that differs
                var v21 = Directory.GetFiles(v21Truth, Path.GetFileName(f), SearchOption.AllDirectories)
                    .FirstOrDefault(x => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(x))) == plc);
                var mine = own.Files.FirstOrDefault(s => s.Plc == plc && s.Name == Path.GetFileNameWithoutExtension(f) && s.Extension == Path.GetExtension(f));
                if (src is null && v21 is null && mine is null)
                    other++; // a block only the version sample has
                else if (src is null || v21 is null || mine is null || !File.ReadAllBytes(v21).AsSpan().SequenceEqual(enc.GetPreamble().Concat(enc.GetBytes(mine.Content)).ToArray())
                    || NormalizedSource(File.ReadAllText(v21)) == NormalizedSource(File.ReadAllText(f)))
                    c.Fail($"{sample} for {version}: {rel}");
                else
                    other++;
            }
        }
        Console.WriteLine($"    {other} sources of blocks that differ between the V21 original and the version sample");
        c.Done();
    }

    /// <summary>Reimport into TIA Portal (results of "SampleFactory.Vnn reimport" next to the version samples): the sources
    /// OpenPEData writes for a sample (&lt;sample&gt;_reimport) behave in TIA Portal as the sources TIA Portal itself generated
    /// (&lt;sample&gt;_reimport_tia, imported the same way): every source TIA Portal took is taken, the compile ends with no more
    /// errors, and the sources TIA Portal generates for the imported blocks are the same. Samples without both results are
    /// left out.</summary>
    [Test]
    public static void ReimportBehavesAsTiaSources()
    {
        var c = new Check("version samples: reimport of the sources into TIA Portal");
        if (Directory.Exists(Folder))
            foreach (var version in Directory.GetDirectories(Folder, "V*").Where(d => VersionFolder.IsMatch(Path.GetFileName(d))).Order(StringComparer.Ordinal))
                foreach (var tia in Directory.GetDirectories(version, "v*_reimport_tia").Order(StringComparer.Ordinal))
                {
                    var ours = tia[..^"_tia".Length];
                    var sample = Path.GetFileName(ours)[..^"_reimport".Length];
                    if (!File.Exists(Path.Combine(ours, "reimport.json")) || Program.Samples is { } f && !sample.Contains(f, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var want = JsonNode.Parse(File.ReadAllText(Path.Combine(tia, "reimport.json")))!["plcs"]!.AsArray();
                    var got = JsonNode.Parse(File.ReadAllText(Path.Combine(ours, "reimport.json")))!["plcs"]!.AsArray();
                    foreach (var w in want)
                    {
                        var plc = (string)w!["plc"]!;
                        var g = got.FirstOrDefault(x => (string?)x!["plc"] == plc);
                        if (g is null)
                        {
                            c.Fail($"{sample} {plc}: not imported");
                            continue;
                        }
                        foreach (var (file, state) in w["sources"]!.AsObject().Where(kv => (string?)kv.Value == "imported"))
                        {
                            // block groups: the sources TIA Portal generates are not in groups
                            var stem = Path.GetFileNameWithoutExtension(file);
                            var mine = g["sources"]!.AsObject().FirstOrDefault(kv => Path.GetFileNameWithoutExtension(kv.Key) == stem);
                            c.Eq("imported", (string?)mine.Value, $"{sample} {plc}: {file}");
                        }
                        c.True(((int?)g["errors"] ?? int.MaxValue) <= ((int?)w["errors"] ?? 0),
                            $"{sample} {plc}: compile errors {(int?)g["errors"]} (TIA Portal sources: {(int?)w["errors"]})");
                        foreach (var file in Directory.Exists(Path.Combine(tia, plc)) ? Directory.GetFiles(Path.Combine(tia, plc), "*", SearchOption.AllDirectories) : [])
                        {
                            var rel = Path.GetRelativePath(tia, file);
                            var other = Path.Combine(ours, rel);
                            c.True(File.Exists(other) && File.ReadAllBytes(other).AsSpan().SequenceEqual(File.ReadAllBytes(file)), $"{sample}: generated again {rel}");
                        }
                    }
                }
        if (c.Count == 0)
            Console.WriteLine($"    no reimport results in {Folder}");
        c.Done();
    }

    /// <summary>A source without the spacing TIA Portal versions write differently (" ;//" and ";//" in STL).</summary>
    static string NormalizedSource(string s) => s.Replace(" ;//", ";//", StringComparison.Ordinal);

    /// <summary>The WinCC (classic) software of every HMI device in the truth (Openness XML exports in &lt;device&gt;\screens,
    /// \templates, \slideins, \globalelements, \tagtables, \connections) is read with the same screens (name, group, size),
    /// templates, slide-ins, global screen, screen items (name, type, position, size; a group by name), tag tables with their tags (name,
    /// data type, connection) and connections. A string tag has its length in the reader's data type ("WString[254]"),
    /// Openness names the type only.</summary>
    [Test]
    public static void HmiMatchesTheTruth()
    {
        var c = new Check("version samples: hmi");
        foreach (var (_, archive, truth) in Samples())
        {
            var dirs = Directory.GetDirectories(truth).Where(d => new[] { "screens", "tagtables", "connections" }
                .Any(s => Directory.Exists(Path.Combine(d, s)) && Directory.EnumerateFiles(Path.Combine(d, s), "*.xml", SearchOption.AllDirectories).Any(IsHmiExport)))
                .Order(StringComparer.Ordinal).ToList();
            if (dirs.Count == 0)
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            var name = Path.GetFileName(archive);
            foreach (var dir in dirs)
            {
                var device = Path.GetFileName(dir);
                if ((devices.TryGetValue(device, out var d) ? d["hmi"]?.AsArray().FirstOrDefault() : null) is not JsonObject h)
                {
                    c.Fail($"{name}: no HMI {device}");
                    continue;
                }
                var s = $"{name} {device}";
                var screens = h["screens"]!.AsArray().Select(x => x!.AsObject()).ToList();
                List<JsonObject> Kind(string kind) => screens.Where(x => (string?)x["kind"] == kind).ToList();
                string Names(IEnumerable<JsonObject> list) => string.Join(", ", list.Select(x => $"{x["group"]}/{x["name"]}").Order(StringComparer.Ordinal));

                var want = Exports(dir, "screens", "Hmi.Screen.Screen");
                c.Eq(string.Join(", ", want.Select(x => x.Group + "/" + x.Name).Order(StringComparer.Ordinal)), Names(Kind("ScreenView")), s + " screens");
                var templates = Exports(dir, "templates", "Hmi.Screen.ScreenTemplate");
                if (Directory.Exists(Path.Combine(dir, "templates")))
                    c.Eq(string.Join(", ", templates.Select(x => x.Group + "/" + x.Name).Order(StringComparer.Ordinal)), Names(Kind("Template")), s + " templates");
                var slideins = Exports(dir, "slideins", "Hmi.Screen.ScreenSlidein").Select(x => Attributes(x.Root).GetValueOrDefault("SlideinType") ?? "").ToList();
                if (Directory.Exists(Path.Combine(dir, "slideins")))
                    c.Eq(string.Join(", ", slideins.Order(StringComparer.Ordinal)),
                        string.Join(", ", Kind("SlideinScreen").Select(x => ((string)x["name"]!).Split('_')[^1]).Order(StringComparer.Ordinal)), s + " slide-ins");
                if (Directory.Exists(Path.Combine(dir, "globalelements")))
                    c.Eq(Exports(dir, "globalelements", "Hmi.Screen.ScreenGlobalElements").Count, Kind("GlobalElementsView").Count, s + " global screen");
                foreach (var (_, screen, root) in want.Concat(templates))
                {
                    var got = screens.FirstOrDefault(x => (string?)x["name"] == screen && (string?)x["kind"] is "ScreenView" or "Template");
                    if (got is null)
                        continue;
                    var a = Attributes(root);
                    if (a.ContainsKey("Width"))
                        c.Eq($"{a["Width"]}x{a.GetValueOrDefault("Height")}", $"{got["width"]}x{got["height"]}", $"{s}/{screen} size");
                    var items = root.Descendants().Where(e => (string?)e.Attribute("CompositionName") == "ScreenItems")
                        .Select(e => (A: Attributes(e), Type: e.Name.LocalName["Hmi.Screen.".Length..]))
                        .Select(x => x.Type == "Group" ? $"{x.A.GetValueOrDefault("ObjectName")} Group"
                            : $"{x.A.GetValueOrDefault("ObjectName")} {x.Type} {x.A.GetValueOrDefault("Left")},{x.A.GetValueOrDefault("Top")} {x.A.GetValueOrDefault("Width")}x{x.A.GetValueOrDefault("Height")}");
                    // a group has no position and size of its own in the export; the reader gives the box around its items
                    var read = got["items"]!.AsArray().Select(i => i!.AsObject()).ToList();
                    // a layer exported without items holds controls Openness does not export: the reader has them in addition
                    if (root.Descendants("Hmi.Screen.ScreenLayer").Any(l => !l.Elements("ObjectList").SelectMany(o => o.Elements()).Any(e => (string?)e.Attribute("CompositionName") == "ScreenItems")))
                        c.True(read.RemoveAll(i => NotExported.Contains((string?)i["type"])) > 0, $"{s}/{screen} controls without export");
                    var have = read.Select(i => (string?)i["type"] == "Group" ? $"{i["name"]} Group"
                        : $"{i["name"]} {i["type"]} {i["left"]},{i["top"]} {i["width"]}x{i["height"]}");
                    c.Eq(string.Join("; ", items.Order(StringComparer.Ordinal)), string.Join("; ", have.Order(StringComparer.Ordinal)), $"{s}/{screen} items");
                }
                var tables = Exports(dir, "tagtables", "Hmi.Tag.TagTable");
                var gotTables = h["tagTables"]!.AsArray().Select(x => x!.AsObject()).ToList();
                if (Directory.Exists(Path.Combine(dir, "tagtables")))
                    c.Eq(string.Join(", ", tables.Select(x => x.Group + "/" + x.Name).Order(StringComparer.Ordinal)), Names(gotTables), s + " tag tables");
                foreach (var (_, table, root) in tables)
                {
                    var got = gotTables.FirstOrDefault(x => (string?)x["name"] == table);
                    if (got is null)
                        continue;
                    var tags = root.Descendants().Where(e => e.Name.LocalName == "Hmi.Tag.Tag")
                        .Select(e => $"{Attributes(e).GetValueOrDefault("Name")} {Link(e, "DataType")} {Link(e, "Connection")}");
                    var have = got["tags"]!.AsArray().Select(x => $"{x!["name"]} {((string?)x["dataType"] ?? "").Split('[')[0]} {x["connection"]}");
                    c.Eq(string.Join("; ", tags.Order(StringComparer.Ordinal)), string.Join("; ", have.Order(StringComparer.Ordinal)), $"{s} tag table {table}");
                }
                var connections = Exports(dir, "connections", "Hmi.Communication.Connection");
                if (connections.Count > 0)
                    c.Eq(string.Join(", ", connections.Select(x => x.Name).Order(StringComparer.Ordinal)),
                        string.Join(", ", h["connections"]!.AsArray().Select(x => (string)x!["name"]!).Order(StringComparer.Ordinal)), s + " connections");
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with HMI exports in {Folder}");
        c.Done();
    }

    /// <summary>The software of every WinCC Unified device in the truth (&lt;device&gt;\unified.json, the Openness properties)
    /// is read with the same connections, tag tables and tags, screens (name, group, size), screen items (name, type,
    /// position, size, the values the project stores), texts, dynamizations with their mapping tables, events with their
    /// script code, alarm classes, alarms, logs, text lists, script modules and parameter sets.</summary>
    [Test]
    public static void UnifiedMatchesTheTruth()
    {
        var c = new Check("version samples: unified");
        foreach (var (_, archive, truth) in Samples())
        {
            var files = Directory.GetDirectories(truth).Select(d => Path.Combine(d, "unified.json")).Where(File.Exists).Order(StringComparer.Ordinal).ToList();
            if (files.Count == 0)
                continue;
            using var p = Open(archive);
            var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            Devices(p.GetStructure()["project"], devices);
            c.Eq("", string.Join("; ", p.Warnings), Path.GetFileName(archive) + " warnings");
            foreach (var file in files)
            {
                var device = Path.GetFileName(Path.GetDirectoryName(file))!;
                var s = $"{Path.GetFileNameWithoutExtension(archive)} {device}";
                if ((devices.TryGetValue(device, out var d) ? d["hmi"]?.AsArray().FirstOrDefault() : null) is not JsonObject h)
                {
                    c.Fail($"{s}: no HMI");
                    continue;
                }
                Unified(c, s, JsonNode.Parse(File.ReadAllText(file))!.AsObject(), h);
                UnifiedLists(c, s, Path.Combine(Path.GetDirectoryName(file)!, "lists"), h);
            }
        }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with WinCC Unified in {Folder}");
        c.Done();
    }

    /// <summary>Responsive containers of WinCC Unified screens, which Openness does not know: the truth
    /// (&lt;device&gt;\containers.json) holds the values of the property window of TIA Portal and the places of the objects in
    /// its screen editor in whole pixels.</summary>
    [Test]
    public static void ContainersMatchTheTruth()
    {
        var c = new Check("version samples: containers");
        foreach (var (_, archive, truth) in Samples())
            foreach (var file in Directory.GetFiles(truth, "containers.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                using var p = Open(archive);
                var devices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                Devices(p.GetStructure()["project"], devices);
                var device = Path.GetFileName(Path.GetDirectoryName(file))!;
                var h = devices[device]["hmi"]!.AsArray()[0]!.AsObject();
                var renderer = new HmiRenderer(p);
                foreach (var (name, want) in JsonNode.Parse(File.ReadAllText(file))!["screens"]!.AsObject())
                {
                    var items = Of(Of(h, "screens").Single(x => (string?)x["name"] == name), "items").ToList();
                    foreach (var (key, part) in new[] { ("containers", "container"), ("layouts", "layout") })
                    {
                        var read = items.Where(i => i[part] is not null).ToDictionary(i => (string)i["name"]!, i => i[part]!.ToJsonString());
                        var values = want![key]!.AsObject();
                        c.Eq(Lines(values.Select(x => x.Key)), Lines(read.Keys), $"{device}/{name} {key}");
                        foreach (var (item, value) in values)
                            c.Eq(value!.ToJsonString(), read.GetValueOrDefault(item), $"{device}/{name}/{item} {part}");
                    }
                    var screen = renderer.LoadScreen((string)h["name"]!, name);
                    c.Eq(0, screen.NotRendered.Count, $"{device}/{name} every item drawn");
                    foreach (var (item, place) in want!["places"]!.AsObject())
                    {
                        var e = screen.Descendants().Single(i => i.Name == item);
                        var m = e.Visual!.Transform!.Value;
                        var area = e.Visual.Area!.Value;
                        c.Eq($"{place!["left"]},{place["top"]} {place["width"]}x{place["height"]}", $"{Math.Round(m.OffsetX)},{Math.Round(m.OffsetY)} {Math.Round(area.Width)}x{Math.Round(area.Height)}", $"{device}/{name}/{item} place");
                    }
                }
            }
        if (c.Count == 0)
            Console.WriteLine($"    no version samples with containers in {Folder}");
        c.Done();
    }

    static readonly string[] States = ["Raised", "Acknowledged", "Cleared", "AcknowledgedCleared"];

    /// <summary>Colours and flashing of a state of an alarm class, from the truth or from the reader.</summary>
    static string Look(JsonNode? x) => x?["values"] is not null
        ? $"{Text(x, "BackColor")}/{Text(x, "TextColor")}/{Text(x, "Flashing")}".ToLowerInvariant()
        : $"{x?["backColor"]}/{x?["textColor"]}/{x?["flashing"]}".ToLowerInvariant();

    /// <summary>Parameter set types with their groups, elements and parameter sets.</summary>
    static void ParameterSets(Check c, string s, JsonObject t, JsonObject h)
    {
        var types = Grouped(t, "HmiParameterSetTypes", "HmiParameterSetTypeGroups", "").ToList();
        var read = Of(h, "parameterSetTypes").ToList();
        c.Eq(Lines(types.Select(x => $"{x.Group}/{Text(x.Node, "Name")} {Text(x.Node, "ID")} {Text(x.Node, "TagType")} {Text(x.Node, "StoragePath")} {Text(x.Node, "DefaultTag")} {Text(x.Node, "EditTag")} {Texts(x.Node, "DisplayName")}")),
            Lines(read.Select(x => $"{x["group"]}/{x["name"]} {x["id"]} {(x["dataType"] is null ? "" : $"{x["dataType"]} V {x["dataTypeVersion"]}")} {x["storagePath"]} {x["tag"]} {x["editTag"]} {Texts(x["displayName"])}")),
            s + " parameter set types");
        foreach (var (_, type) in types)
        {
            var got = read.FirstOrDefault(x => (string?)x["name"] == Text(type, "Name"));
            if (got is null)
                continue;
            var at = $"{s} parameter set type {got["name"]}";
            var leaves = new List<string>(); // data types of the elements with a value, in the order of the parameters of a set
            List<string> Theirs(JsonObject node, string indent) => [.. Nodes(node, "Members").SelectMany(x => new[]
            {
                $"{indent}{Text(x, "Name")} {Text(x, "DataType")} [{Text(x, "InitialValue")}] {Text(x, "MinValue")}{Text(x, "MinValueTag")}..{Text(x, "MaxValue")}{Text(x, "MaxValueTag")} "
                    + $"{Text(x, "Unit")} {(Nodes(x, "Members").Any() ? "0" : Text(x, "DecimalPlaces"))} {Text(x, "ResourceList")} {Texts(x, "DisplayName")}",
            }.Concat(Theirs(x, indent + " ")))];
            List<string> Ours(JsonObject node, string indent) => [.. Of(node, "elements").SelectMany(x =>
            {
                var kind = ElementType((string?)x["dataType"] ?? "");
                var structured = x["elements"] is not null;
                if (!structured)
                    leaves.Add(kind);
                return new[]
                {
                    $"{indent}{x["name"]} {kind} [{(structured ? "" : StartValue(x["startValue"], kind))}] {x["min"]}{x["minTag"]}..{x["max"]}{x["maxTag"]} "
                        + $"{x["unit"]} {x["decimalPlaces"]} {x["resourceList"]} {Texts(x["displayName"])}",
                }.Concat(Ours(x, indent + " "));
            })];
            c.Eq(string.Join("\n", Theirs(type, "")), string.Join("\n", Ours(got, "")), at + " elements");
            c.Eq(string.Join("\n", Nodes(type, "ParameterSets").Select(x => $"{Text(x, "Name")} {Text(x, "InstanceID")} {Texts(x, "DisplayName")}: "
                    + string.Join(", ", Nodes(x, "Parameters").Select(v => $"{Text(v, "Name")}={Text(v, "Value")}")))),
                string.Join("\n", Of(got, "parameterSets").Select(x => $"{x["name"]} {x["id"]} {Texts(x["displayName"])}: "
                    + string.Join(", ", x["values"]!.AsObject().Select((v, i) => $"{v.Key.Split('.')[^1]}={StartValue(v.Value, leaves[i])}")))), at + " sets");
        }
    }

    /// <summary>Data type of a member of a PLC data type as Openness names it for the element of a parameter set type.</summary>
    static string ElementType(string type) => type.StartsWith("Array[", StringComparison.Ordinal) ? ElementType(type[(type.IndexOf("] of ", StringComparison.Ordinal) + 5)..]) + "Array"
        : type.StartsWith('"') ? "Struct" : type.StartsWith("String", StringComparison.Ordinal) ? "WString" : type == "DTL" ? "DateTime" : type;

    /// <summary>A value of a parameter; without one TIA Portal shows the default value of the data type.</summary>
    static string StartValue(JsonNode? value, string type) => (string?)value ?? type switch { "WString" => "", "DateTime" => "1/1/1990 12:00:00 AM", _ => "0" };

    static void Unified(Check c, string s, JsonObject t, JsonObject h)
    {
        ParameterSets(c, s, t, h);
        c.Eq(Lines(Nodes(t, "Connections").Select(x => Text(x, "Name"))), Lines(Of(h, "connections").Select(x => (string?)x["name"])), s + " connections");
        c.Eq(Lines(Nodes(t, "AlarmClasses").Select(x => $"{Text(x, "Name")} {Text(x, "Id")}")), Lines(Of(h, "alarmClasses").Select(x => $"{x["name"]} {x["id"]}")), s + " alarm classes");
        c.Eq(Lines(Nodes(t, "AlarmClasses").Select(x => $"{Text(x, "Name")} {Text(x, "Priority")} {Text(x, "StateMachine")} " + string.Join(" ", States.Select(st => Look(Part(x, st + "State")))))),
            Lines(Of(h, "alarmClasses").Select(x => $"{x["name"]} {x["priority"]} {x["stateMachine"]} " + string.Join(" ", States.Select(st => Look(x["states"]?[char.ToLowerInvariant(st[0]) + st[1..]]))))),
            s + " alarm class settings");
        // the display name and the look of the normal state are new in Openness V21.1
        foreach (var x in Nodes(t, "AlarmClasses").Where(x => Part(x, "NormalState") is not null))
        {
            var read = Of(h, "alarmClasses").FirstOrDefault(y => (string?)y["name"] == Text(x, "Name"));
            c.Eq($"{Look(Part(x, "NormalState"))} {Texts(x, "DisplayName")}", $"{Look(read?["states"]?["normal"])} {Texts(read?["displayName"])}", $"{s} alarm class {Text(x, "Name")}");
        }
        foreach (var (list, key) in new[] { ("DiscreteAlarms", "discreteAlarms"), ("AnalogAlarms", "analogAlarms") })
            c.Eq(Lines(Nodes(t, list).Select(x => $"{Text(x, "Name")} {Text(x, "Id")} {Text(x, "AlarmClass")} {Text(x, "RaisedStateTag")} {Texts(x, "EventText")}")),
                Lines(Of(h, key).Select(x => $"{x["name"]} {x["id"]} {x["alarmClass"]} {x["triggerTag"]} {Texts(x["text"])}")), $"{s} {key}");
        foreach (var (list, key) in new[] { ("DataLogs", "dataLogs"), ("AlarmLogs", "alarmLogs"), ("AuditTrails", "auditTrails") })
            c.Eq(Lines(Nodes(t, list).Select(x => $"{Text(x, "Name")} {Text(Part(x, "Settings"), "LogMaxSize")} {Text(Part(x, "Segment"), "SegmentMaxSize")} {Text(Part(x, "Settings"), "StorageDevice")}")),
                Lines(Of(h, key).Select(x => $"{x["name"]} {x["logMaxSize"]} {x["segmentMaxSize"]} {x["storageDevice"]}")), $"{s} {key}");
        c.Eq(Lines(Nodes(t, "Scripts").Select(x => Text(x, "Name"))), Lines(Of(h, "scriptModules").Select(x => (string?)x["name"])), s + " script modules");

        // tag tables in groups as well
        var tables = Grouped(t, "TagTables", "TagTableGroups", "").ToList();
        c.Eq(Lines(tables.Select(x => x.Group + "/" + Text(x.Node, "Name"))), Lines(Of(h, "tagTables").Select(x => $"{x["group"]}/{x["name"]}")), s + " tag tables");
        c.Eq(Lines(tables.SelectMany(x => Nodes(x.Node, "Tags").Select(g => Tag(Text(x.Node, "Name"), Text(g, "Name"), Text(g, "HmiDataType"), Text(g, "Connection"), Text(g, "AcquisitionCycle"),
                Nodes(g, "LoggingTags").Select(l => $"{Text(l, "Name")}>{Text(l, "DataLog")}"))))),
            Lines(Of(h, "tagTables").SelectMany(x => Of(x, "tags").Select(g => Tag((string?)x["name"], (string?)g["name"], (string?)(g["hmiDataType"] ?? g["dataType"]), (string?)g["connection"], (string?)g["acquisitionCycle"],
                Of(g, "loggingTags").Select(l => $"{l["name"]}>{l["dataLog"]}"))))), s + " tags");

        var screens = Grouped(t, "Screens", "ScreenGroups", "").ToList();
        c.Eq(Lines(screens.Select(x => $"{x.Group}/{Text(x.Node, "Name")} {Text(x.Node, "Width")}x{Text(x.Node, "Height")}")),
            Lines(Of(h, "screens").Select(x => $"{x["group"]}/{x["name"]} {x["width"]}x{x["height"]}")), s + " screens");
        foreach (var (_, screen) in screens)
        {
            var name = Text(screen, "Name");
            if (Of(h, "screens").FirstOrDefault(x => (string?)x["name"] == name) is not { } got)
                continue;
            var want = Nodes(screen, "ScreenItems").ToList();
            c.Eq(Lines(want.Select(x => $"{Text(x, "Name")} {((string)x["type"]!).Split('.')[^1]}")), Lines(Of(got, "items")
                .Where(x => x["container"] is null) // not in Openness
                .Select(x => $"{x["name"]} {x["type"]}")), $"{s}/{name} items");
            foreach (var item in want)
                if (Of(got, "items").FirstOrDefault(x => (string?)x["name"] == Text(item, "Name")) is { } i)
                {
                    Item(c, $"{s}/{name}/{Text(item, "Name")}", item, i);
                    c.Eq(Pressed(item), PressedRead(i), $"{s}/{name}/{Text(item, "Name")} pressed state tags");
                }
            Events(c, $"{s}/{name}", screen, got);
            if (Text(screen, "AutomaticResize") is { Length: > 0 } resize) // new in Openness V21.1, as the function keys
                c.Eq(resize, Scalar(got["automaticResize"] ?? false), $"{s}/{name} automatic resize");
            c.Eq(Lines(Nodes(screen, "FunctionKeys").Select(x => $"F{int.Parse(Text(x, "FunctionKey"), System.Globalization.CultureInfo.InvariantCulture) - 111} {Text(x, "KeyColor")} {Texts(x, "KeyDescription")} {Pressed(x)}")),
                Lines(Of(got, "functionKeys").Select(x => $"{x["name"]} {x["keyColor"]} {Texts(x["text"])} {PressedRead(x)}")), $"{s}/{name} function keys");
        }

        static string Pressed(JsonObject x) => string.Join(",", Nodes(x, "PressedStateTags").Select(g => $"{Text(g, "Tag")}.{Text(g, "BitNumber")}"));
        static string PressedRead(JsonObject x) => string.Join(",", Of(x, "pressedStateTags").Select(g => $"{g["tag"]}.{g["bit"]}"));
    }

    /// <summary>Script modules, text lists and graphic lists against the files Openness exports.</summary>
    static void UnifiedLists(Check c, string s, string folder, JsonObject h)
    {
        var scripts = Path.Combine(folder, "Scripts");
        foreach (var file in Directory.Exists(scripts) ? Directory.GetFiles(scripts, "*.hmi.js") : [])
        {
            var name = Path.GetFileName(file)[..^".hmi.js".Length];
            c.Eq(Code(File.ReadAllText(file)), Code((string?)Of(h, "scriptModules").FirstOrDefault(x => (string?)x["name"] == name)?["code"]), $"{s} script module {name}");
        }

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (library, l) in Yaml(Path.Combine(folder, "HmiTextLists", "HmiTextLists.TextLibrary.hmi.yml"))["TextLibraries"]?.AsObject() ?? [])
        {
            var languages = l!["Languages"]!.AsArray();
            foreach (var (id, e) in l["Entries"]?.AsObject() ?? [])
                texts[$"{library}.{id}"] = Lines(e!["Text"]!.AsArray().Select((x, i) => $"{languages[i]}={x}"));
        }
        var textLists = Entries(Path.Combine(folder, "HmiTextLists", "HmiTextLists.hmi.yml"), e => texts.GetValueOrDefault((string?)e["Text"] ?? "", ""));
        if (textLists.Count > 0)
            c.Eq(Lines(textLists), Lines(Of(h, "textLists").Where(x => (bool?)x["system"] != true).SelectMany(x => Of(x, "entries").Select(e =>
                $"{x["name"]} {e["from"]}..{e["to"]} {Lines((e["text"] as JsonObject ?? []).Select(t => $"{t.Key}={t.Value}"))}"))), s + " text lists");
        var graphicLists = Entries(Path.Combine(folder, "HmiGraphicLists", "HmiGraphicLists.hmi.yml"), e => ((string?)e["Graphic"] ?? "").Split('.', 2)[^1]);
        if (graphicLists.Count > 0)
            c.Eq(Lines(graphicLists), Lines(Of(h, "graphicLists").SelectMany(x => Of(x, "entries").Select(e => $"{x["name"]} {e["from"]}..{e["to"]} {e["graphic"]}"))), s + " graphic lists");
    }

    /// <summary>The entries of an exported list file: "list from..to content". A value of 0 is not written.</summary>
    static List<string> Entries(string file, Func<JsonObject, string> content) =>
        Yaml(file).SelectMany(x => x.Value as JsonObject ?? []).SelectMany(x => x.Value?["ResourceLists"] as JsonObject ?? [])
            .SelectMany(l => (l.Value?["Entries"] as JsonObject ?? []).Select(e => $"{l.Key} {e.Value!["FromValue"] ?? "0"}..{e.Value["ToValue"] ?? "0"} {content(e.Value.AsObject())}")).ToList();

    /// <summary>The part of YAML the exports use: nested keys, values and lists of values.</summary>
    static JsonObject Yaml(string file)
    {
        var root = new JsonObject();
        if (!File.Exists(file))
            return root;
        var open = new Stack<(int Indent, JsonObject Node)>([(-1, root)]);
        (JsonObject Node, string Key)? last = null;
        foreach (var line in File.ReadLines(file).Where(l => l.Trim().Length > 0 && !l.StartsWith('#')))
        {
            var text = line.Trim();
            if (text.StartsWith("- ", StringComparison.Ordinal) && last is { } list)
            {
                if (list.Node[list.Key] is not JsonArray items)
                    list.Node[list.Key] = items = [];
                items.Add(Unquoted(text[2..]));
                continue;
            }
            var indent = line.Length - line.TrimStart().Length;
            while (open.Peek().Indent >= indent)
                open.Pop();
            var at = text.IndexOf(':', StringComparison.Ordinal);
            var (key, value) = (Unquoted(text[..at]), text[(at + 1)..].Trim());
            var parent = open.Peek().Node;
            last = (parent, key);
            if (value.Length > 0)
                parent[key] = Unquoted(value);
            else
            {
                var child = new JsonObject();
                parent[key] = child;
                open.Push((indent, child));
            }
        }
        return root;
    }

    static string Unquoted(string s) => s.Length > 1 && s[0] == s[^1] && s[0] is '"' or '\'' ? s[1..^1] : s;

    static void Item(Check c, string s, JsonObject want, JsonObject got)
    {
        var values = want["values"]!.AsObject();
        foreach (var key in new[] { "Left", "Top", "Width", "Height" })
            if (values.ContainsKey(key) && got[key.ToLowerInvariant()] is { } g)
                c.Eq(Text(want, key), g.ToString(), $"{s} {key}");
        // every value the project stores for the item, where Openness has the property
        foreach (var (key, v) in got["properties"]?.AsObject() ?? [])
            if (values.ContainsKey(key) && v is JsonValue)
                c.Eq(Text(want, key), Scalar(v), $"{s} {key}");
        if (want["parts"]?["Text"] is not null)
            c.Eq(Texts(want, "Text"), Texts(got["text"]), s + " text");
        // the entries of a list box, option group or check box group in their order
        if (Nodes(want, "SelectionItems").ToList() is { Count: > 0 } entries)
            c.Eq(string.Join(" | ", entries.Select(x => Texts(x, "Text"))),
                string.Join(" | ", Of(got["properties"]!.AsObject(), "SelectionItems").Select(x => Texts(x["Text"]))), s + " selection items");
        c.Eq(Lines(Nodes(want, "Dynamizations").Select(x => $"{Text(x, "PropertyName")} {Text(x, "DynamizationType")} {Text(x, "Tag")} {Code(Text(x, "ScriptCode"))} " +
                string.Join(",", Nodes(Part(Part(x, "ValueConverter"), "MappingTable"), "Entries").Select(e => $"{Text(e, "From")}..{Text(e, "To")}")))),
            Lines(Of(got, "dynamizations").Select(x => $"{x["property"]} {x["type"]} {x["tag"]} {Code((string?)x["code"])} " +
                string.Join(",", Of(x["mapping"] as JsonObject ?? [], "entries").Select(e => $"{Scalar(e["from"])}..{Scalar(e["to"])}")))), s + " dynamizations");
        Events(c, s, want, got);
    }

    static void Events(Check c, string s, JsonObject want, JsonObject got) =>
        c.Eq(Lines(Nodes(want, "EventHandlers").Select(x => $"{(Text(x, "FunctionKeyEventName") is { Length: > 0 } key ? key.Replace("_", "", StringComparison.Ordinal) : Text(x, "EventType"))} {Code(Text(Part(x, "Script"), "ScriptCode"))}")
                .Concat(Nodes(want, "PropertyEventHandlers").Select(x =>
                    $"{Text(x, "PropertyName")}{(Text(x, "EventType") == "Change" ? "PropertyChanged" : Text(x, "EventType"))} {Code(Text(Part(x, "Script"), "ScriptCode"))}"))),
            Lines(Of(got, "events").Where(x => !((string?)x["name"] ?? "").Contains('.')).Select(x => $"{((string?)x["name"] ?? "").Replace("On", "", StringComparison.Ordinal)} {Code((string?)x["code"])}")), s + " events");

    static string Tag(string? table, string? name, string? type, string? connection, string? cycle, IEnumerable<string> logging) =>
        $"{table}/{name} {type} {(connection == "<Internal tag>" ? "" : connection)} {cycle} [{string.Join(",", logging.Order(StringComparer.Ordinal))}]";

    static string Lines(IEnumerable<string?> list) => string.Join("; ", list.Order(StringComparer.Ordinal));

    static string Code(string? code) => (code ?? "").ReplaceLineEndings("\n").Trim();

    /// <summary>A stored value as Openness writes it.</summary>
    static string Scalar(JsonNode? v) => v is null ? "" : v.GetValueKind() switch
    {
        System.Text.Json.JsonValueKind.True => "true",
        System.Text.Json.JsonValueKind.False => "false",
        _ => v.ToString(),
    };

    static string Text(JsonNode? node, string name) => Scalar(node?["values"]?[name]);

    static JsonObject? Part(JsonNode? node, string name) => node?["parts"]?[name] as JsonObject;

    static IEnumerable<JsonObject> Nodes(JsonNode? node, string list) => (node?["lists"]?[list] as JsonArray ?? []).Select(x => x!.AsObject());

    static IEnumerable<JsonObject> Of(JsonObject node, string list) => (node[list] as JsonArray ?? []).Select(x => x!.AsObject());

    /// <summary>The objects of a list and of the same list in all groups below, each with its group path.</summary>
    static IEnumerable<(string Group, JsonObject Node)> Grouped(JsonObject node, string list, string groups, string path) =>
        Nodes(node, list).Select(x => (path, x)).Concat(new[] { groups, "Groups" }.SelectMany(g => Nodes(node, g))
            .SelectMany(g => Grouped(g, list, groups, path.Length == 0 ? Text(g, "Name") : path + "/" + Text(g, "Name"))));

    /// <summary>A multilingual text of the truth (HTML body per language) as "language=text", empty texts left out.</summary>
    static string Texts(JsonObject node, string part) => string.Join("|", Nodes(Part(node, part), "Items")
        .Select(x => (Language: Text(x, "Language"), Text: Plain(Text(x, "Text")))).Where(x => x.Text.Length > 0)
        .Select(x => $"{x.Language}={x.Text}").Order(StringComparer.Ordinal));

    static string Plain(string html) => System.Net.WebUtility.HtmlDecode(
        System.Text.RegularExpressions.Regex.Replace(html.Replace("</p><p>", "\n", StringComparison.Ordinal), "<[^>]+>", ""));

    static string Texts(JsonNode? text) => text is not JsonObject o ? "" : string.Join("|", o
        .Where(x => ((string?)x.Value ?? "").Length > 0).Select(x => $"{x.Key}={x.Value}").Order(StringComparer.Ordinal));

    static bool IsHmiExport(string file) => File.ReadLines(file).Take(60).Any(l => l.Contains("<Hmi.", StringComparison.Ordinal));

    /// <summary>(group, name, element) of every export of one kind below &lt;device&gt;\&lt;sub&gt;; the group is the folder path.</summary>
    static List<(string Group, string Name, System.Xml.Linq.XElement Root)> Exports(string dir, string sub, string element)
    {
        var list = new List<(string, string, System.Xml.Linq.XElement)>();
        var top = Path.Combine(dir, sub);
        if (!Directory.Exists(top))
            return list;
        foreach (var f in Directory.EnumerateFiles(top, "*.xml", SearchOption.AllDirectories))
        {
            var root = System.Xml.Linq.XDocument.Load(f).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == element);
            if (root is null)
                continue;
            var group = Path.GetRelativePath(top, Path.GetDirectoryName(f)!).Replace('\\', '/');
            list.Add((group == "." ? "" : group, Attributes(root).GetValueOrDefault("Name") ?? Path.GetFileNameWithoutExtension(f), root));
        }
        return list;
    }

    static Dictionary<string, string> Attributes(System.Xml.Linq.XElement e) =>
        e.Element("AttributeList")?.Elements().GroupBy(x => x.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal) ?? [];

    static string Link(System.Xml.Linq.XElement e, string link) =>
        e.Element("LinkList")?.Elements(link).FirstOrDefault()?.Element("Name")?.Value ?? "";

    /// <summary>The name Openness uses for a block type or language of the project data.</summary>
    static string Openness(string name) => name switch { "GRAPH_PLUS" => "GRAPH", "TypedDB" => "InstanceDB", _ => name };

    /// <summary>Devices by name, also those in device groups.</summary>
    static void Devices(JsonNode? node, Dictionary<string, JsonObject> devices)
    {
        if (node is not JsonObject o)
            return;
        foreach (var d in o["devices"]?.AsArray() ?? [])
            devices.TryAdd((string)d!["name"]!, d.AsObject());
        foreach (var key in new[] { "deviceGroups", "groups" })
            foreach (var g in o[key]?.AsArray() ?? [])
                Devices(g, devices);
    }

    static string Types(JsonArray types, bool withDefault) => string.Join("; ", types
        .Select(t => (string)t!["name"]! + " " + string.Join(",", t["versions"]!.AsArray().Select(v => Version(v!, withDefault))))
        .Order(StringComparer.Ordinal));

    static string Got(Dictionary<string, JsonObject> types, bool withDefault) => string.Join("; ", types
        .Select(t => t.Key + " " + string.Join(",", t.Value["versions"]!.AsArray().Select(v => Version(v!, withDefault))))
        .Order(StringComparer.Ordinal));

    static string Version(JsonNode v, bool withDefault) =>
        $"{v["version"]}/{v["state"]}" + (withDefault && v["isDefault"] is JsonValue d && d.GetValue<bool>() ? "/default" : "");

    static string Instances(JsonArray types) => string.Join("; ", types
        .SelectMany(t => t!["versions"]!.AsArray().SelectMany(v => (v!["instances"]?.AsArray() ?? []).Select(i => $"{t["name"]} {v["version"]} {i!["plc"]}/{i["name"]}")))
        .Order(StringComparer.Ordinal));

    /// <summary>Instances in PLCs: the truth lists those only (FindInstances of a PLC software), not the faceplate
    /// instances on HMI screens.</summary>
    static string GotInstances(Dictionary<string, JsonObject> types) => string.Join("; ", types
        .Where(t => (string?)t.Value["opennessKind"] is "PlcTypeLibraryType" or "CodeBlockLibraryType")
        .SelectMany(t => t.Value["versions"]!.AsArray().SelectMany(v => (v!["instances"]?.AsArray() ?? []).Select(i => $"{t.Key} {v["version"]} {i!["device"]}/{i["name"]}")))
        .Order(StringComparer.Ordinal));

    /// <summary>The library types (objects with versions and a latest version) and the names of the master copies.</summary>
    static void Collect(JsonNode? node, Dictionary<string, JsonObject> types, List<string> copies)
    {
        switch (node)
        {
            case JsonObject o:
                // system types (instructions TIA Portal keeps in the project library, category "system") are not in the
                // type folder Openness lists
                // nor are the system styles of WinCC (folder SystemStyles, V19 and later)
                if (o["versions"] is JsonArray && o.ContainsKey("latestVersion") && o["name"] is JsonValue n
                    && (string?)o["category"] != "system"
                    && !((string?)o["opennessKind"] == "StyleLibraryType" && (string?)o["folderPath"] == "SystemStyles"))
                    types[n.GetValue<string>()] = o;
                if (o["subtype"] is JsonValue s && s.GetValue<string>() == "LibraryMasterCopySystemFolder")
                    Copies(o, copies);
                foreach (var (_, v) in o)
                    Collect(v, types, copies);
                break;
            case JsonArray a:
                foreach (var v in a)
                    Collect(v, types, copies);
                break;
        }
    }

    static void Copies(JsonObject folder, List<string> copies)
    {
        foreach (var e in folder["elements"]?.AsArray() ?? [])
            copies.Add((string)e!["name"]!);
        foreach (var f in folder["folders"]?.AsArray() ?? [])
            Copies(f!.AsObject(), copies);
    }
}
