using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenPEData.Online;
using OpenPEData.Online.S7Comm;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Viewer;

/// <summary>The program of a connected CPU, read once for the cross-references.</summary>
internal sealed partial class OnlineProgram
{
    /// <summary>A part of the program of a block.</summary>
    /// <param name="Place">Where it stands, for the reader; empty for a block written in SCL.</param>
    /// <param name="Network">The network; 0: none.</param>
    /// <param name="HasLines">The editor shows the same lines; not for diagrams, whose text only tells what they do.</param>
    internal sealed record Part(string Place, int Network, string Text, bool HasLines, bool Statements, bool Actions = false);

    /// <summary>A block of an S7-1200 or S7-1500 CPU, taken from its source text.</summary>
    /// <param name="Declaration">Interface or elements, and the function block of an instance, named as in the data of a project.</param>
    internal sealed record Block(JsonObject Declaration, IReadOnlyList<Part> Parts);

    public Dictionary<TreeNode, Block> Blocks { get; } = [];
    /// <summary>The blocks of an S7-300 or S7-400 CPU.</summary>
    public Dictionary<TreeNode, Step7Block> Step7 { get; } = [];
    public IReadOnlyList<OnlineVariable> Tags { get; init; } = [];
    /// <summary>The blocks without a readable program.</summary>
    public List<TreeNode> Unread { get; } = [];

    private static IEnumerable<TreeNode> Below(TreeNode node) => node.Children.SelectMany(c => Below(c).Prepend(c));

    public static async Task<OnlineProgram> ReadAsync(S7CommPlusConnection plc, TreeNode online, Action<int, int> progress, CancellationToken cancel)
    {
        var program = new OnlineProgram { Tags = await plc.ReadTagsAsync(false, cancel) };
        await program.ReadBlocksAsync(online, n => n.Tag is OnlineBlock, async node =>
        {
            var block = (OnlineBlock)node.Tag!;
            var read = await plc.ReadBlockSourceAsync(block.Type, block.Number, cancel);
            if (read.Source is not { } source) return false;
            program.Blocks[node] = Parse(source);
            return !read.IsKnowHowProtected;
        }, progress, cancel);
        return program;
    }

    /// <param name="offline">The block of the open STEP 7 project, which knows the names of the interface.</param>
    public static async Task<OnlineProgram> ReadAsync(S7CommConnection plc, TreeNode online, Func<S7CommBlock, Step7Block?> offline, Action<int, int> progress, CancellationToken cancel)
    {
        var program = new OnlineProgram();
        // a data block of these CPUs names nothing
        await program.ReadBlocksAsync(online, n => n.Tag is S7CommBlock { Type: "OB" or "FB" or "FC" }, async node =>
        {
            var block = (S7CommBlock)node.Tag!;
            var code = await plc.ReadBlockAsync(block.Type, block.Number, cancel);
            if (code.IsKnowHowProtected) return false;
            program.Step7[node] = offline(block)?.WithOnlineCode(code) ?? Step7Block.FromMc7(code);
            return true;
        }, progress, cancel);
        return program;
    }

    private async Task ReadBlocksAsync(TreeNode online, Func<TreeNode, bool> wanted, Func<TreeNode, Task<bool>> read, Action<int, int> progress, CancellationToken cancel)
    {
        var nodes = Below(online).Where(n => n.Kind == NodeKind.OnlineBlock && wanted(n)).ToList();
        Exception? last = null;
        int done = 0, failed = 0;
        foreach (var node in nodes)
        {
            progress(done++, nodes.Count);
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (!await read(node)) Unread.Add(node);
            }
            catch (PlcConnectionException e) when (!cancel.IsCancellationRequested)
            {
                last = e;
                Unread.Add(node);
                // one block can fail for itself; when none can be read the connection is the reason
                if (++failed == done && failed >= 3) throw;
            }
        }
        if (last is not null && failed == nodes.Count) throw last;
    }

    // ---------- source text ----------

    [GeneratedRegex(@"^// ---- (?<place>Network (?<number>\d+)|Permanent [\w-]+ \d+).*\((?<language>\w+)(?<diagram>, shown as SCL)?\)(?:: empty)?$")]
    private static partial Regex Header();

    [GeneratedRegex(@"^(?:INITIAL_STEP|(?<step>STEP)|TRANSITION) (?<name>.+?) \(\*#\d+\*\):?$")]
    private static partial Regex Element();

    [GeneratedRegex(@"^(?<name>""[^""]+""|[^\s:{]+)\s*(?:\{[^}]*\}\s*)?:\s*(?<type>(?:[^:;""/]|""[^""]*""|/(?!/))+)")]
    private static partial Regex Member();

    /// <summary>Takes the source text of a block apart.</summary>
    internal static Block Parse(string source)
    {
        var lines = source.Replace("\r", "").Split('\n');
        var begin = Array.FindIndex(lines, l => l == "BEGIN");
        if (begin < 0) begin = lines.Length;
        var end = Array.FindLastIndex(lines, l => l.StartsWith("END_", StringComparison.Ordinal));
        return new Block(Declaration(lines[..begin]), begin < end ? Parts(lines[(begin + 1)..end]) : []);
    }

    private static JsonObject Declaration(IEnumerable<string> lines)
    {
        var sections = new JsonArray();
        var declaration = new JsonObject { ["interface"] = sections };
        var open = new Stack<JsonArray>();
        foreach (var line in lines.Select(l => l.Trim()))
        {
            if (open.Count == 0)
            {
                if (line.StartsWith("VAR", StringComparison.Ordinal) || line == "STRUCT")
                {
                    var members = new JsonArray();
                    sections.Add(new JsonObject
                    {
                        ["section"] = line.Split(' ')[0] switch { "VAR_INPUT" => "Input", "VAR_OUTPUT" => "Output", "VAR_IN_OUT" => "InOut", "VAR_TEMP" => "Temp", _ => "Static" },
                        ["members"] = members,
                    });
                    open.Push(members);
                }
                else if (line.StartsWith('"') && line.EndsWith("// instance DB", StringComparison.Ordinal)) declaration["instanceOf"] = line[1..line.IndexOf('"', 1)];
                continue;
            }
            if (line.StartsWith("END_VAR", StringComparison.Ordinal) || line.StartsWith("END_STRUCT", StringComparison.Ordinal)) open.Pop();
            else if (Member().Match(line) is { Success: true } m)
            {
                var type = m.Groups["type"].Value.Trim();
                var member = new JsonObject { ["name"] = m.Groups["name"].Value.Trim('"'), ["dataType"] = type };
                open.Peek().Add(member);
                if (!type.EndsWith("Struct", StringComparison.OrdinalIgnoreCase)) continue;
                var members = new JsonArray();
                member["members"] = members;
                open.Push(members);
            }
        }
        return declaration;
    }

    private static List<Part> Parts(IReadOnlyList<string> lines)
    {
        const string indent = "    ";   // of the whole program
        var parts = new List<Part>();
        var text = new List<string>();
        Part? part = null;
        void Close()
        {
            if (part is not null && text.Any(l => l.Length > 0)) parts.Add(part with { Text = string.Join("\n", text) });
            text.Clear();
        }
        var own = lines.Select(l => l.StartsWith(indent, StringComparison.Ordinal) ? l[indent.Length..] : l.TrimStart()).ToList();
        // the first network has no heading when it is written in SCL; alone it is the program of an SCL block
        part = own.Any(l => Header().IsMatch(l)) ? new Part("Network 1", 1, "", true, false) : new Part("", 0, "", true, false);
        foreach (var line in own)
            if (Header().Match(line) is { Success: true } h)
            {
                Close();
                var number = h.Groups["number"].Success ? int.Parse(h.Groups["number"].Value) : 0;
                part = new Part(h.Groups["place"].Value, number, "", !h.Groups["diagram"].Success && number > 0, h.Groups["language"].Value == "STL");
            }
            else if (Element().Match(line) is { Success: true } e)
            {
                Close();
                part = new Part(e.Groups["name"].Value.Trim('"'), 0, "", false, false, line.Contains("STEP ", StringComparison.Ordinal));
            }
            else if (part.Actions || !line.StartsWith("    FROM ", StringComparison.Ordinal) && !line.StartsWith("    TO ", StringComparison.Ordinal)) text.Add(line);
        Close();
        return parts;
    }
}
