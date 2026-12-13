using System.Globalization;
using System.Text.RegularExpressions;
using OpenPEData.Online.Monitoring;

namespace OpenPEData.Online;

/// <summary>A code block read from a folder with its XML parts.</summary>
/// <param name="Folder">The folder of the block.</param>
/// <param name="Networks">The block with its networks and operands.</param>
/// <param name="Assessment">Whether the program status of the block can be shown, as far as the files tell.</param>
public sealed record BlockFile(string Folder, OnlineBlockNetworks Networks, BlockMonitorAssessment Assessment);

/// <summary>
/// Reads code blocks from files in place of a CPU: folders with the XML parts of a block
/// (<c>2533_n_BodyDescription.xml</c>, <c>2544_InterfaceDescription.xml</c>, <c>2583_n_IntRefData.xml</c>), as an
/// upload with XML parts writes them.
/// </summary>
public static class BlockFiles
{
    /// <summary>
    /// Reads every block folder in <paramref name="folder"/>: the folder itself or folders below it. A block folder is
    /// named after the block ("FC2", "FC2_Name") or holds a <c>block.txt</c> ("FC2 Name") or <c>meta.txt</c>. With a
    /// <c>codepoints.txt</c> the positions of the measuring points are assessed as for a CPU.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public static IReadOnlyList<BlockFile> Read(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var result = new List<BlockFile>();
        foreach (string dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).Prepend(folder)
                     .Where(d => Directory.EnumerateFiles(d, "2533_*.xml").Any()).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            if (Identify(dir) is not var (type, number, name)) continue;
            try
            {
                var source = BlockSource.FromDirectory(dir, type, number, name);
                var texts = NetworkTexts.FromDirectory(dir);
                result.Add(new BlockFile(dir, PlcConnection.ToNetworks(source, texts), Assess(dir, source)));
            }
            catch (Exception e) when (e is System.Xml.XmlException or FormatException or InvalidOperationException or IOException)
            {
                // not a readable block folder
            }
        }
        return result;
    }

    /// <summary>Type, number and name of the block in a folder; null when the folder does not tell.</summary>
    private static (string Type, int Number, string Name)? Identify(string dir)
    {
        string tag = Path.GetFileName(dir.TrimEnd('\\', '/')), name = "";
        string blockFile = Path.Combine(dir, "block.txt"), metaFile = Path.Combine(dir, "meta.txt");
        if (File.Exists(blockFile) && File.ReadAllText(blockFile).Trim().Split(' ', 2) is [var t, var n])
        {
            tag = t;
            name = n;
        }
        else if (File.Exists(metaFile) && File.ReadLines(metaFile).FirstOrDefault()?.Split(' ', 5) is ["block", var mt, var mn, _, var mname])
        {
            tag = mt + mn;
            name = mname;
        }
        var m = Regex.Match(tag, @"^(OB|FB|FC)(\d+)(?:_(.*?))?(?:_xml)?$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        if (name.Length == 0) name = m.Groups[3].Value;
        return (m.Groups[1].Value.ToUpperInvariant(), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), name);
    }

    private static BlockMonitorAssessment Assess(string dir, BlockSource source)
    {
        var block = new OnlineBlock(source.Info.Type, source.Info.Number, source.Info.Name, null);
        BlockMonitorAssessment Result(BlockMonitorVerdict verdict, string reason, string? mapping = null) =>
            new(block, verdict, reason, source.Networks.Count, mapping, File.Exists(Path.Combine(dir, "DebugInfo.xml")), false);
        if (GraphMonitor.IsGraph(source)) return Result(BlockMonitorVerdict.Graph, "GRAPH sequence");
        string file = Path.Combine(dir, "codepoints.txt");
        if (!File.Exists(file)) return Result(BlockMonitorVerdict.Refused, "no codepoints.txt: structure only");
        try
        {
            var points = File.ReadAllText(file).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => Convert.ToUInt32(c, 16)).ToList();
            var monitor = BlockMonitor.Create(source, points);
            var positions = MonitorSafety.CheckPositions(source, monitor);
            return Result(positions.Verified ? BlockMonitorVerdict.Verified : BlockMonitorVerdict.Unverified, positions.Reason,
                monitor.DescribeMapping());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Result(BlockMonitorVerdict.Refused, "model error: " + e.Message);
        }
    }
}
