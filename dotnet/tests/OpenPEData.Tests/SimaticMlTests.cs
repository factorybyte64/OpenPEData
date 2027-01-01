using System.Xml.Linq;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Tests;

/// <summary>LAD/FBD networks as SimaticML (TiaProject.GetLadFbdSimaticMl) against the Openness exports in the truth folders.</summary>
public static class SimaticMlTests
{
    /// <summary>Every &lt;FlgNet&gt; of every block export in samples\*_truth equals the generated one element by element
    /// (names, attribute order and values, text); whitespace is ignored. OPENPEDATA_SIMATICML_DIFF=&lt;file&gt; writes the
    /// differing pairs.</summary>
    [Test]
    public static void LadFbdAgainstExport()
    {
        var c = new Check("LAD/FBD/GRAPH SimaticML = Openness export");
        var diffFile = Environment.GetEnvironmentVariable("OPENPEDATA_SIMATICML_DIFF");
        using var diff = diffFile is null ? null : new StreamWriter(diffFile);
        var samples = Path.Combine(Program.Root, "samples");
        foreach (var truth in Directory.GetDirectories(samples, "*_truth").OrderBy(x => x, StringComparer.Ordinal))
        {
            var sample = Path.GetFileName(truth)[..^"_truth".Length];
            var zap = Program.SampleArchive(sample);
            if (zap is null || (Program.Samples is { } f && !sample.Contains(f, StringComparison.Ordinal)))
                continue;
            Compare(c, sample, zap, truth, diff);
        }
        c.Done();
    }

    /// <summary>The interface of the GRAPH FBs in the generated SimaticML marks the same comments and start values Informative
    /// as the Openness export; the import refuses fixed texts without the mark.</summary>
    [Test]
    public static void GraphInterfaceAgainstExport()
    {
        var c = new Check("GRAPH interface: informative texts = Openness export");
        foreach (var truth in Directory.GetDirectories(Path.Combine(Program.Root, "samples"), "*_truth").OrderBy(x => x, StringComparer.Ordinal))
        {
            var sample = Path.GetFileName(truth)[..^"_truth".Length];
            var zap = Program.SampleArchive(sample);
            if (zap is not null && (Program.Samples is not { } f || sample.Contains(f, StringComparison.Ordinal)))
                CompareGraphInterface(c, sample, zap, truth);
        }
        c.Done();
    }

    internal static void CompareGraphInterface(Check c, string sample, string zap, string truth)
    {
        var exports = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(truth, "*.xml", SearchOption.AllDirectories).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "blocks"))
        {
            var text = File.ReadAllText(file);
            if (text.Contains("<ProgrammingLanguage>GRAPH</ProgrammingLanguage>", StringComparison.Ordinal) && XDocument.Parse(text).Root is { } root
                && root.Element("SW.Blocks.FB") is { } fb)
                exports.TryAdd(fb.Element("AttributeList")!.Element("Name")!.Value, fb);
        }
        if (exports.Count == 0)
            return;
        using var p = TiaProject.Open(zap);
        var set = p.GetSources();
        foreach (var (name, want) in exports)
        {
            if (set.Files.FirstOrDefault(s => s.Name == name && s.Extension == ".xml") is not { } src)
            {
                c.Fail($"{sample} {name}: no SimaticML generated");
                continue;
            }
            var truthTexts = InterfaceTexts(want);
            foreach (var (path, informative) in InterfaceTexts(XDocument.Parse(src.Content).Root!.Element("SW.Blocks.FB")!))
                if (truthTexts.TryGetValue(path, out var w))
                    c.Eq(w, informative, $"{sample} {name} {path} informative");
        }
    }

    /// <summary>"Static/Step1/Comment" -> marked Informative, for the comments and start values of the interface members.</summary>
    static Dictionary<string, bool> InterfaceTexts(XElement block)
    {
        var texts = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var e in block.Element("AttributeList")!.Element("Interface")!.Descendants().Where(e => e.Name.LocalName is "Comment" or "StartValue"))
            texts.TryAdd(string.Join("/", e.Ancestors().Where(a => a.Name.LocalName is "Member" or "Section" or "Subelement").Reverse()
                .Select(a => (string?)a.Attribute("Name") ?? (string?)a.Attribute("Path"))) + "/" + e.Name.LocalName, (string?)e.Attribute("Informative") == "true");
        return texts;
    }

    /// <summary>Every &lt;FlgNet&gt; and &lt;Graph&gt; of the block exports in the truth folder against the networks the reader
    /// generates for the archive.</summary>
    internal static void Compare(Check c, string sample, string zap, string truth, StreamWriter? diff)
    {
        var exports = new Dictionary<string, List<XElement?>>();
        foreach (var x in Directory.GetFiles(truth, "*.xml", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            XDocument doc;
            try
            {
                doc = XDocument.Load(x);
            }
            catch (System.Xml.XmlException)
            {
                continue;
            }
            var blk = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
            var name = blk?.Element("AttributeList")?.Element("Name")?.Value;
            if (blk is null || name is null || exports.ContainsKey(name))
                continue;
            var nets = blk.Descendants("SW.Blocks.CompileUnit")
                .Select(cu => cu.Descendants().FirstOrDefault(e => e.Name.LocalName is "Graph")
                    ?? cu.Descendants().FirstOrDefault(e => e.Name.LocalName == "FlgNet")).ToList();
            if (nets.Any(n => n is not null))
                exports[name] = nets;
        }
        if (exports.Count == 0)
            return;
        using var p = TiaProject.Open(zap);
        var got = p.SimaticMlNetworks(default);
        foreach (var (name, want) in exports)
        {
            if (!got.TryGetValue(name, out var mine))
            {
                c.Fail($"{sample} {name}: no LAD/FBD networks generated");
                continue;
            }
            for (var i = 0; i < want.Count; i++)
            {
                if (want[i] is null)
                    continue;
                var g = i < mine.Count ? mine[i] : null;
                var ok = g is not null && XNode.DeepEquals(Normalize(want[i]!), Normalize(g));
                c.True(ok, $"{sample} {name}/{i + 1} {want[i]!.Name.LocalName}");
                if (!ok && diff is not null)
                    diff.WriteLine($"=== {sample} {name}/{i + 1}\n--- want\n{Normalize(want[i]!)}\n--- got\n{(g is null ? "(none)" : Normalize(g))}\n");
            }
        }
    }

    /// <summary>Copy without whitespace-only text and with trimmed text.</summary>
    internal static XElement Normalize(XElement e) =>
        new(e.Name, e.Attributes().Where(a => !a.IsNamespaceDeclaration),
            e.Nodes().Select(n => n switch
            {
                XElement x => (object)Normalize(x),
                XText t when !string.IsNullOrWhiteSpace(t.Value) => new XText(t.Value.Trim()),
                _ => null,
            }).Where(x => x is not null));
}
