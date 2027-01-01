using System.Text;
using OpenPEData.Projects.Tia;
using OpenPEData.Online;

namespace OpenPEData.Cli;

/// <summary>OpenPEData command line.</summary>
public static class Program
{
    const string Usage = """
        OpenPEData - reads a TIA Portal project (V16 to V21.1) without TIA Portal and a STEP 7 V5 project without STEP 7.

        Usage: OpenPEData <project folder | .ap21 | .amc21 | .als21 | .zap21> [--json] [--keys] [--verify] [--xref] [--proginfo] [--simaticml] [--sources=<folder> [--target=Vnn]] [--screens=<folder>] [--comm] [--state]
               OpenPEData online <host> <command> ...   connects to a CPU; "OpenPEData online" lists the commands
          --json     JSON output (default: indented text tree)
          --keys     include record keys (typeLo:typeHi:oid) in the JSON output
          --verify   integrity check only (header, record hashes, hash chain and RSA signatures of the commits); exit code 1 if anything fails
          --xref     cross references from XRef/XRef.db with object names (always JSON; null without XRef.db)
          --proginfo program information per PLC: resources, call structure, dependency structure, assignment list (always JSON)
          --simaticml LAD/FBD networks of every code block as SimaticML <FlgNet> of the Openness export (always JSON:
                     block name -> one XML text per network, null for networks in other languages)
          --sources=<folder> write every block and PLC data type as a source file into the folder, as TIA "Generate source
                     from blocks": .scl, .awl, .db, .udt, .nvt; LAD/FBD/GRAPH as SimaticML .xml. Prints one line per file.
                     --target=Vnn writes them for another TIA Portal version, V16 to V21.1 (default: the project's version)
          --screens=<folder> write every HMI screen and faceplate type as an SVG image into the folder
                     (<HMI>/<screen>.svg, faceplates/<type>.svg). Prints one line per file.
                     --lang=<culture> text language (for example en-US), --runtime-visibility leaves out hidden items
          --comm     communication data of every PLC: network interfaces, access settings, OPC UA server and
                     interfaces, symbols (PLC tags, data block members) (always JSON)
          --hw       the compiled hardware configuration of every S7-1200/S7-1500 CPU as it is loaded into the CPU: modules,
                     IO systems, addresses, parameters, subnets, topology, connections, routes, technology objects.
                     --plc=<name> only this CPU, --noparameters without the parameters, --gsd=<folder> further device
                     descriptions
          --state    also one line "state: {...}" on stderr: time of the save that was read, save id, whether XRef.db
                     belongs to it, records and bytes of a save in progress that were left out

        Usage: OpenPEData <STEP 7 project folder | .s7p | .s7l | .zip> [--json] [--german] [--hw] [--net] [--sources=<folder>] [--diagrams=<folder>]
          --json     JSON output (default: indented text tree with the networks and statements of every block)
          --hw       the hardware configuration: stations, racks, modules with order number, firmware and addresses,
                     DP master systems and PROFINET IO systems with their devices
          --net      the networks: subnets with their nodes, the connections, and the calls in the programs that use them
          --german   German mnemonics in the text tree (U E 0.0 instead of A I 0.0)
          --sources=<folder> write the sources of the project into the folder (<S7 program>/<source>.awl, .scl, .gr7).
                     Prints one line per file
          --diagrams=<folder> write every network of a LAD or FBD block and every S7-GRAPH sequencer as an SVG image
                     into the folder (<S7 program>/<block> network <n>.svg, <block>.svg). Prints one line per file

        """;

    /// <summary>print() of Python on Windows: UTF-8, "\n" written as "\r\n".</summary>
    static void Print(Stream s, string text)
    {
        var b = new UTF8Encoding(false).GetBytes((text + "\n").Replace("\n", Environment.NewLine));
        s.Write(b);
        s.Flush();
    }

    /// <summary>Errors end with exit code 1 and one line on stderr, never as an unhandled exception.</summary>
    public static int Main(string[] argv)
    {
        try
        {
            return Run(argv);
        }
        catch (OpenPEData.Online.PlcOperationNotAllowedException e)
        {
            WriteError("error: " + e.Message);
            return 2;
        }
        catch (ProjectLockedException e)
        {
            WriteError("error: " + e.Message + " Close the project in TIA Portal or try again.");
            return 1;
        }
        catch (Exception e) when (e is OpenPEDataException or IOException or UnauthorizedAccessException)
        {
            WriteError("error: " + e.Message);
            return 1;
        }
    }

    static void WriteError(string text)
    {
        using var stderr = Console.OpenStandardError();
        Print(stderr, text);
    }

    static int Run(string[] argv)
    {
        var args = argv.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        using var stdout = Console.OpenStandardOutput();
        using var stderr = Console.OpenStandardError();
        if (argv.Length > 0 && argv[0] == "online")
            return OnlineCommand.Run(argv[1..], stdout, stderr, Print);
        if (args.Count != 1)
        {
            Print(stderr, Usage);
            return 2;
        }
        if (OpenPEData.Projects.Step7.Step7Project.Probe(args[0]))
            return Step7(args[0], argv, stdout, stderr);
        var content = argv.Contains("--verify") ? TiaContent.Integrity
            : argv.Contains("--xref") ? TiaContent.CrossReferences
            : argv.Contains("--proginfo") ? TiaContent.ProgramInfo
            : argv.Contains("--keys") ? TiaContent.StructureWithKeys : TiaContent.Structure;
        // a project of another or unknown version is read as far as it goes
        using (var p = TiaProject.Open(args[0], new OpenOptions { AllowUnknownVersion = true }))
        {
            foreach (var w in p.Warnings)
                Print(stderr, "warning: " + w);
            if (argv.Contains("--state"))
                Print(stderr, "state: " + p.GetReadState().ToJson().ToJsonString());
            if (argv.Contains("--comm"))
            {
                Print(stdout, p.GetCommunication().ToJsonString());
                return 0;
            }
            if (argv.Contains("--hw"))
                return Hardware(p, argv, stdout, stderr);
            if (argv.FirstOrDefault(a => a.StartsWith("--sources=", StringComparison.Ordinal)) is { } so)
            {
                var dir = so["--sources=".Length..];
                if (dir.Length == 0)
                {
                    Print(stderr, Usage);
                    return 2;
                }
                TiaVersion? target = null;
                if (argv.FirstOrDefault(a => a.StartsWith("--target=", StringComparison.Ordinal)) is { } ta)
                {
                    var t = TiaProject.SourceTargetVersions.Where(v => string.Equals(v.ToString(), ta["--target=".Length..], StringComparison.OrdinalIgnoreCase)).ToList();
                    if (t.Count == 0)
                    {
                        Print(stderr, $"--target: one of {string.Join(", ", TiaProject.SourceTargetVersions)}");
                        return 2;
                    }
                    target = t[0];
                }
                var r = p.ExportSources(dir, target);
                for (var i = 0; i < r.Sources.Count; i++)
                {
                    Print(stdout, r.Paths[i]);
                    foreach (var n in r.Sources[i].Notes)
                        Print(stderr, $"note: {r.Sources[i].RelativePath}: {n}");
                }
                foreach (var k in r.Skipped)
                    Print(stderr, $"skipped: {k.Plc}/{k.Folder}/{k.Name}: {k.Reason}");
                Print(stderr, $"{r.Sources.Count} source files in {r.Folder}, {r.Skipped.Count} blocks skipped");
                return 0;
            }
            if (argv.FirstOrDefault(a => a.StartsWith("--screens=", StringComparison.Ordinal)) is { } sc)
            {
                var dir = sc["--screens=".Length..];
                if (dir.Length == 0)
                {
                    Print(stderr, Usage);
                    return 2;
                }
                return Screens(p, dir, argv, stdout, stderr);
            }
            if (argv.Contains("--simaticml"))
            {
                var o = new System.Text.Json.Nodes.JsonObject();
                foreach (var (block, nets) in p.GetLadFbdSimaticMl().OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    o[block] = new System.Text.Json.Nodes.JsonArray(nets.Select(n => (System.Text.Json.Nodes.JsonNode?)n).ToArray());
                Print(stdout, o.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                return 0;
            }
            Print(stdout, argv.Contains("--json") ? p.ToJson(content) : p.ToText(content));
            if (content == TiaContent.Integrity)
                return p.IsIntact() ? 0 : 1;
            if (content is TiaContent.Structure or TiaContent.StructureWithKeys)
                foreach (var e in p.GetIssues())
                    Print(stderr, $"not readable: {e.Object}: {e.Message}");
            return 0;
        }
    }

    /// <summary>--hw (TIA Portal): the compiled hardware configuration of the CPUs; exit code 1 when no CPU has one.</summary>
    static int Hardware(TiaProject p, string[] argv, Stream stdout, Stream stderr)
    {
        string? Option(string name) => argv.FirstOrDefault(a => a.StartsWith(name, StringComparison.Ordinal))?[name.Length..];
        var gsd = Option("--gsd=");
        if (gsd is not null && !Directory.Exists(gsd) && !File.Exists(gsd))
        {
            Print(stderr, "error: not found: " + gsd);
            return 2;
        }
        var cpus = p.GetHardwareLoadData().Where(d => Option("--plc=") is not { } plc || d.Cpu == plc).ToList();
        if (cpus.Count == 0)
            Print(stderr, "error: the project has no such S7-1200 or S7-1500 CPU.");
        var json = new System.Text.Json.Nodes.JsonArray();
        var done = 0;
        foreach (var cpu in cpus)
        {
            if (!cpu.IsCompiled)
            {
                Print(stderr, $"note: {cpu.Station}, {cpu.Cpu}: the hardware is not compiled in the project; compile it in TIA Portal and save the project.");
                continue;
            }
            var configuration = OpenPEData.Online.S7CommPlus.HardwareConfiguration.FromLoadData(cpu, gsd);
            if (argv.Contains("--json"))
                json.Add(new System.Text.Json.Nodes.JsonObject { ["station"] = cpu.Station, ["cpu"] = cpu.Cpu, ["compiled"] = cpu.CompiledUtc?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture), ["changedModules"] = new System.Text.Json.Nodes.JsonArray([.. cpu.ChangedModules.Select(n => (System.Text.Json.Nodes.JsonNode?)n)]), ["configuration"] = configuration.ToJson() });
            else
                Print(stdout, $"{(done > 0 ? "\n" : "")}{cpu.Cpu}, compiled {cpu.CompiledUtc:yyyy-MM-dd HH:mm:ss} UTC\n{configuration.ToText(!argv.Contains("--noparameters")).TrimEnd()}");
            if (cpu.ChangedModules.Count > 0)
                Print(stderr, $"note: {cpu.Cpu}: changed after the hardware was compiled: {string.Join(", ", cpu.ChangedModules)}");
            foreach (var n in configuration.NotDelivered)
                Print(stderr, $"note: {cpu.Cpu}: {n}");
            done++;
        }
        if (argv.Contains("--json"))
            Print(stdout, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return done > 0 ? 0 : 1;
    }

    /// <summary>A STEP 7 V5 project: text tree, JSON or the sources as files.</summary>
    static int Step7(string path, string[] argv, Stream stdout, Stream stderr)
    {
        using var p = OpenPEData.Projects.Step7.Step7Project.Open(path);
        if (argv.FirstOrDefault(a => a.StartsWith("--sources=", StringComparison.Ordinal)) is { } so)
        {
            var dir = so["--sources=".Length..];
            if (dir.Length == 0)
            {
                Print(stderr, Usage);
                return 2;
            }
            var files = p.ExportSources(dir);
            foreach (var file in files)
                Print(stdout, file);
            Print(stderr, $"{files.Count} source files in {Path.GetFullPath(dir)}");
        }
        else if (argv.FirstOrDefault(a => a.StartsWith("--diagrams=", StringComparison.Ordinal)) is { } dg)
        {
            var dir = dg["--diagrams=".Length..];
            if (dir.Length == 0)
            {
                Print(stderr, Usage);
                return 2;
            }
            var files = Step7Diagrams(p.GetContent(), dir);
            if (OpenPEData.Projects.Step7.Step7Diagram.Draw(p.GetNetworks()) is { } netView)
            {
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "networks.svg");
                File.WriteAllText(file, netView.ToSvg());
                files.Insert(0, file);
            }
            foreach (var file in files)
                Print(stdout, file);
            Print(stderr, $"{files.Count} diagrams in {Path.GetFullPath(dir)}");
        }
        else if (argv.Contains("--hw"))
        {
            var hw = p.GetHardware();
            Print(stdout, argv.Contains("--json") ? hw.ToJson().ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) : hw.ToText().TrimEnd('\n'));
            Print(stderr, $"{hw.Stations.Count} stations, {hw.Stations.Sum(st => st.AllModules().Count())} modules");
        }
        else if (argv.Contains("--net"))
        {
            var net = p.GetNetworks();
            var uses = p.GetConnectionUses();
            if (argv.Contains("--json"))
            {
                var json = net.ToJson();
                json["uses"] = new System.Text.Json.Nodes.JsonArray([.. uses.Select(u => u.ToJson())]);
                Print(stdout, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                var text = new System.Text.StringBuilder(net.ToText());
                if (uses.Count > 0)
                    text.Append("Used in the programs\n");
                foreach (var u in uses)
                    text.Append($"  {u.Program}  {u.Block} network {u.Network}  {u.Call}  ID {u.Id}" +
                        (u.Address.Length > 0 ? $"  LADDR {u.Address}" : "") +
                        (u.Connection is { } c ? $"  -> {c.Station} / {c.Module} {c.LocalIdText} {c.Type}" : "  -> no connection") + "\n");
                Print(stdout, text.ToString().TrimEnd('\n'));
            }
        }
        else if (argv.Contains("--json"))
            Print(stdout, p.ToJson());
        else
            Print(stdout, p.ToText(argv.Contains("--german") ? OpenPEData.Blocks.Mc7.Mc7Mnemonics.German : OpenPEData.Blocks.Mc7.Mc7Mnemonics.International).TrimEnd('\n'));
        foreach (var e in p.GetIssues())
            Print(stderr, $"not readable: {e.Key}: {e.Message}");
        return 0;
    }

    /// <summary>--diagrams (STEP 7): every network of a block written in LAD or FBD as an SVG file in that language
    /// (&lt;S7 program&gt;/&lt;block&gt; network &lt;n&gt;.svg), every S7-GRAPH sequencer as one file (&lt;block&gt;.svg);
    /// the caller adds the network view (networks.svg).</summary>
    static List<string> Step7Diagrams(OpenPEData.Projects.Step7.Step7ProjectContent content, string folder)
    {
        static string Safe(string name) => string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        var written = new List<string>();
        foreach (var program in content.Programs)
        {
            var dir = Path.Combine(folder, Safe(program.Name));
            foreach (var block in program.Blocks)
            {
                void Write(string name, OpenPEData.Graphics.SceneDrawing drawing)
                {
                    Directory.CreateDirectory(dir);
                    var file = Path.Combine(dir, Safe(name) + ".svg");
                    File.WriteAllText(file, drawing.ToSvg());
                    written.Add(file);
                }
                if (block.Sequence is { } sequence)
                    Write(block.Name, OpenPEData.Projects.Step7.Step7Diagram.Draw(sequence));
                var kind = block.Language switch
                {
                    "LAD" or "F-LAD" => OpenPEData.Projects.Step7.Step7DiagramKind.Ladder,
                    "FBD" or "F-FBD" => OpenPEData.Projects.Step7.Step7DiagramKind.FunctionBlock,
                    _ => (OpenPEData.Projects.Step7.Step7DiagramKind?)null,
                };
                if (kind is null)
                    continue;
                for (var i = 0; i < block.Networks.Count; i++)
                    if (OpenPEData.Projects.Step7.Step7Diagram.Draw(block.Networks[i], kind.Value) is { } drawing)
                        Write($"{block.Name} network {i + 1}", drawing);
            }
        }
        return written;
    }

    /// <summary>--screens: every screen and faceplate type as an SVG file.</summary>
    static int Screens(TiaProject p, string dir, string[] argv, Stream stdout, Stream stderr)
    {
        static string Safe(string name) => string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var options = new OpenPEData.Projects.Tia.Rendering.ImageOptions
        {
            Language = argv.FirstOrDefault(a => a.StartsWith("--lang=", StringComparison.Ordinal))?["--lang=".Length..],
            RuntimeVisibility = argv.Contains("--runtime-visibility"),
        };
        var renderer = new OpenPEData.Projects.Tia.Rendering.HmiRenderer(p);
        int done = 0, failed = 0;
        void Write(string file, Func<OpenPEData.Projects.Tia.Rendering.RenderedImage> draw)
        {
            try
            {
                var img = draw();
                img.Save(file);
                Print(stdout, file);
                foreach (var n in img.NotRendered)
                    Print(stderr, $"note: {Path.GetFileName(file)}: {n} drawn as placeholder");
                done++;
            }
            catch (InvalidOperationException e)
            {
                Print(stderr, $"skipped: {file}: {e.Message}");
                failed++;
            }
        }
        foreach (var s in renderer.Screens())
            Write(Path.Combine(dir, Safe(s.Hmi), Safe(s.Screen) + ".svg"), () => renderer.RenderScreen(s.Hmi, s.Screen, options));
        foreach (var f in renderer.Faceplates().Where(f => f.IsDefault))
            Write(Path.Combine(dir, "faceplates", Safe(f.Type) + ".svg"), () => renderer.RenderFaceplate(f.Type, f.Version, options));
        Print(stderr, $"{done} images in {Path.GetFullPath(dir)}, {failed} skipped");
        return 0;
    }
}
