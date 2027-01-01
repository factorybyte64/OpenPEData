using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online;

namespace OpenPEData.Cli;

/// <summary>OpenPEData online &lt;host&gt; &lt;command&gt;: reads from a CPU; writes only with the explicit switches.</summary>
static class OnlineCommand
{
    public const string Usage = """
        Usage: OpenPEData online <host> <command> [arguments] [switches]
          status                    operating state, identification, cycle times
          blocks                    blocks in the CPU (--all: also system objects)
          block <type> <number>     source text of one block, e.g. block FB 1 (--out=<folder> writes
                                    every attribute of the block as a file, the XML parts and the source text)
          dbvalues <number>         current values of a data block (--csv=<file> also writes them as CSV)
          upload [<folder>]         the whole program as files: external sources, documents for TIA V21, readable
                                    text, data block values and PLC tags as CSV, an index (--xml: also the XML
                                    parts of every block); default folder upload_<host>
          hardware                  hardware configuration: modules, bus systems with their devices, addresses, parameters,
                                    subnets, topology, connections, routes (--noparameters: structure only;
                                    --gsd=<folder>: device descriptions for the parameters of third-party devices)
          tags                      PLC tags with current values (--novalues: names and addresses only)
          diag                      diagnostic buffer
          diag overview             state, LEDs, cycle, memory, faulty modules, pending alarms, PROFINET, last events
          diag buffer [<n>|all]     diagnostic buffer with the texts of the CPU and the source module (--raw, --help)
          diag hw                   hardware tree with module states and identification
          diag alarms               pending alarms with the texts of the CPU
          diag pn                   PROFINET interface and ports
          diag json [<n>|all]       all of it as JSON
          diag follow               new buffer entries, alarms, state and LEDs until Ctrl+C (--seconds=<n>,
                                    --interval=<ms>)
          diag texts [<lcid> [<list> [<filter>]]]   text lists of the CPU (hex numbers, e.g. texts 409)
          diag probe ...            objects and attributes the diagnostics read, raw
                                    (diag commands: --de for German texts)
          read <variable>...        current values of variables ("DbName.Member", PLC tag or "%M10.0"); an array is one value
          poll <variable>...        reads the variables again and again until Ctrl+C and connects again after an
                                    interruption (--interval=<ms>, default 1000, 0 = without a pause; --changes prints only
                                    readings with a change; --count=<n> ends after n lines; --json: one object per line;
                                    --csv=<file> also appends to a CSV file)
          watch <variable>...       value changes until Ctrl+C (--cycle=<ms>, --count=<n> ends after n changes)
          write <variable>=<value>... writes values; refused without --allow-write (exit code 2)
          setstate run|stop         changes the operating state; refused without --allow-state-change (exit code 2)
          monitor <type> <number>   program status of a code block until Ctrl+C (--count=<n> ends after
                                    n samples, --instance=<DB18 | instance path>, --path=<call path> as listed by
                                    callers, --nw=<from>[-<to>] shows these networks only); S7-1500 with firmware
                                    V2.5 or later; refused (exit code 2) for a block without debug information
          callers <type> <number>   call environments of a function or function block
          assess [<type> <number>]  whether the program status of the code blocks can be shown, and the rules for
                                    this CPU; sets no measuring point

        Connection tests and raw access (reading only):
          cotp | tls | session      connection without session, with TLS, with a session
          legacyprobe | legacysession   the same for a CPU without TLS (legacysession: login with --password)
          limits | probe            system limits; state attributes of the CPU
          explore <object> [<attribute>...]   attributes of one object (relation id in hex; --rec with children)
          attrscan <object> <from> <to>       reads the attributes <from> to <to> of one object one by one

        Tools for the object model and the program status (they open the sessions they need themselves):
          objmap [<folder>]         map of the objects, classes and attributes of the CPU (--phases=tree,sweep,meta,
                                    areas,attrs,defined,hidden; reading only, stops when the CPU leaves RUN)
          secprobe [<file>]         which protected attributes the CPU serves with and without login
          dicover                   which blocks can be monitored from their debug information (no measuring point;
                                    --tsv=<file>; a real CPU needs --real-readonly)
          dimonitor <type> <number> program status from the debug information with every value raw (--samples=<n>,
                                    --elements, --structs, --calls, --call=<n>, --path, --instance, --plan-only;
                                    a real CPU needs --real-readonly)
          OpenPEData online dicoverage <folder>   offline check of block folders

          --protocol=s7comm|auto    S7comm for S7-300/400 (commands: OpenPEData online --protocol=s7comm);
                                    auto chooses by the identification of the CPU
          --password=<text> | --password-file=<file>   access password of the CPU
          --user=<name>             user name (CPUs with user management)
          --port=<n>                TCP port (default 102)
          --timeout=<seconds>       time limit per request (default 10)
          --dict=<folder>           folder with the dictionary files (<id>.bin) needed for block sources
          --json                    JSON output

        """;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static string? Switch(string[] argv, string name) =>
        argv.FirstOrDefault(a => a.StartsWith("--" + name + "=", StringComparison.Ordinal))?[(name.Length + 3)..];

    static readonly string[] Switches = ["password", "password-file", "user", "port", "timeout", "dict", "cycle", "interval", "count", "instance", "path", "nw", "out", "csv", "gsd"];
    static readonly string[] ConnectionSwitches = ["password", "password-file", "user", "port", "timeout", "dict"];
    static readonly string[] OwnConnection = ["objmap", "secprobe", "dimonitor", "dicover"];
    static readonly string[] Flags = ["--json", "--all", "--novalues", "--allow-write", "--allow-state-change", "--xml", "--changes", "--noparameters"];

    /// <param name="argv">Arguments after "online".</param>
    public static int Run(string[] argv, Stream stdout, Stream stderr, Action<Stream, string> print)
    {
        switch (Switch(argv, "protocol")?.ToLowerInvariant())
        {
            case "s7comm":
                return OnlineS7Comm.Run(argv, stdout, stderr, print);
            case "auto" when OnlineS7Comm.Detect(argv):
                return OnlineS7Comm.Run(argv, stdout, stderr, print);
            case null or "auto" or "s7commplus":
                argv = [.. argv.Where(a => !a.StartsWith("--protocol=", StringComparison.Ordinal))];
                break;
            default:
                print(stderr, Usage);
                return 2;
        }
        var args = argv.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        // offline: no CPU
        if (args.Count >= 1 && args[0].ToLowerInvariant() is "dicoverage")
        {
            string[] offline = [.. argv.Skip(1).SelectMany(a => a.StartsWith("--", StringComparison.Ordinal) && a.IndexOf('=') is > 0 and var eq ? new[] { a[..eq], a[(eq + 1)..] } : [a])];
            if (offline.Length == 0 || !Directory.Exists(offline[0]))
            {
                print(stderr, Usage);
                return 2;
            }
            return OnlineDebugInfoMonitor.Coverage(["dicoverage", .. offline]);
        }
        // commands with switches of their own
        bool tool = args.Count >= 2 && (args[1].ToLowerInvariant() == "diag" && args.Count > 2 ||
                                        OnlineTools.RawCommands.Contains(args[1].ToLowerInvariant()) ||
                                        OnlineTools.SessionCommands.Contains(args[1].ToLowerInvariant()) ||
                                        OwnConnection.Contains(args[1].ToLowerInvariant()));
        var unknown = tool ? [] : argv.Where(a => a.StartsWith("--", StringComparison.Ordinal) && !Flags.Contains(a) &&
                                      !Switches.Any(s => a.StartsWith("--" + s + "=", StringComparison.Ordinal))).ToList();
        if (args.Count < 2 || unknown.Count > 0)
        {
            foreach (var u in unknown)
                print(stderr, "unknown switch: " + u);
            print(stderr, Usage);
            return 2;
        }
        var host = args[0];
        var command = args[1].ToLowerInvariant();
        var rest = args.Skip(2).ToList();
        var json = argv.Contains("--json");
        bool Int(string? text, out int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

        var port = 102;
        var timeout = 10;
        var cycle = 0;
        var interval = 1000;
        var count = 0;
        if ((Switch(argv, "port") is { } ps && !(Int(ps, out port) && port is > 0 and < 65536)) ||
            (Switch(argv, "timeout") is { } ts && !(Int(ts, out timeout) && timeout > 0)) ||
            (Switch(argv, "cycle") is { } cs && !(Int(cs, out cycle) && cycle > 0)) ||
            (Switch(argv, "interval") is { } ivs && !(Int(ivs, out interval) && interval <= 86_400_000)) ||
            (Switch(argv, "count") is { } ns && !(Int(ns, out count) && count > 0)))
        {
            print(stderr, Usage);
            return 2;
        }
        int nwFrom = 1, nwTo = int.MaxValue;
        if (Switch(argv, "nw") is { } nw)
        {
            var parts = nw.Split('-');
            if (parts.Length > 2 || !Int(parts[0], out nwFrom) || (parts.Length == 2 && !Int(parts[1], out nwTo)))
            {
                print(stderr, Usage);
                return 2;
            }
            if (parts.Length == 1) nwTo = nwFrom;
        }
        var argumentsOk = command switch
        {
            _ when tool => true,
            "status" or "blocks" or "hardware" or "tags" or "diag" => rest.Count == 0,
            "block" or "monitor" or "callers" => rest.Count == 2 && Int(rest[1], out _),
            "assess" => rest.Count == 0 || rest.Count == 2 && Int(rest[1], out _),
            "dbvalues" => rest.Count == 1 && Int(rest[0], out _),
            "upload" => rest.Count <= 1,
            "watch" or "read" or "poll" => rest.Count > 0 && rest.All(a => !string.IsNullOrWhiteSpace(a)),
            "write" => rest.Count > 0 && rest.All(a => a.IndexOf('=') > 0),
            "setstate" => rest.Count == 1 && rest[0].ToLowerInvariant() is "run" or "stop",
            _ => false,
        };
        if (!argumentsOk)
        {
            print(stderr, Usage);
            return 2;
        }
        // refused before a connection is opened
        if (command == "write" && !argv.Contains("--allow-write"))
        {
            print(stderr, "error: writing values needs --allow-write.");
            return 2;
        }
        if (command == "setstate" && !argv.Contains("--allow-state-change"))
        {
            print(stderr, "error: changing the operating state needs --allow-state-change.");
            return 2;
        }
        if (Switch(argv, "gsd") is { } gsd && !Directory.Exists(gsd) && !File.Exists(gsd))
        {
            print(stderr, "error: not found: " + gsd);
            return 2;
        }
        var password = Switch(argv, "password");
        if (Switch(argv, "password-file") is { } pf)
            password = File.ReadAllText(pf, Encoding.UTF8).Trim('\r', '\n');
        var options = new S7CommPlusOptions
        {
            Port = port,
            Password = password,
            UserName = Switch(argv, "user"),
            Timeout = TimeSpan.FromSeconds(timeout),
            DictionaryPath = Switch(argv, "dict"),
            DeviceDescriptionPath = Switch(argv, "gsd"),
            AllowWrite = command == "write",
            AllowStateChange = command == "setstate",
        };
        void Out(object value, Func<IEnumerable<string>> text)
        {
            if (json)
                print(stdout, JsonSerializer.Serialize(value, Json));
            else
                foreach (var line in text())
                    print(stdout, line);
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        return RunAsync().GetAwaiter().GetResult();

        async Task<int> RunAsync()
        {
            // the tools print through the console: UTF-8 as the other output, also when redirected
            Console.OutputEncoding = new UTF8Encoding(false);
            if (OnlineTools.RawCommands.Contains(command))
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(timeout));
                return await OnlineTools.RawAsync(command, host, port, password, line => print(stdout, line), limit.Token);
            }
            if (tool && OwnConnection.Contains(command))
            {
                // these tools open the sessions they need themselves
                OnlineTools.DictionaryFolder = options.DictionaryPath ?? Online.S7CommPlus.Protocol.BlobDecompressor.DefaultFolder;
                OnlineTools.Dictionaries = Online.S7CommPlus.Protocol.BlobDecompressor.LoadFrom(OnlineTools.DictionaryFolder);
                var own = argv.Where(a => a.StartsWith("--", StringComparison.Ordinal) && !ConnectionSwitches.Any(s => a.StartsWith("--" + s + "=", StringComparison.Ordinal)))
                    .SelectMany(a => a.IndexOf('=') is > 0 and var eq ? new[] { a[..eq] == "--count" ? "--samples" : a[..eq], a[(eq + 1)..] } : [a]).ToList();
                if (command == "secprobe" && password is not null) own.AddRange(["--pw", password, "--user", options.UserName ?? ""]);
                if (command == "dimonitor" && Switch(argv, "password-file") is { } file) own.AddRange(["--pw-file", file]);
                string[] toolArgs = [command, host, .. rest, .. own];
                try
                {
                    return command switch
                    {
                        "objmap" => await OnlineObjectMap.RunAsync(toolArgs),
                        "secprobe" => await OnlineSecurityProbe.RunAsync(toolArgs),
                        "dimonitor" => await OnlineDebugInfoMonitor.RunAsync(toolArgs),
                        _ => await OnlineDebugInfoCoverage.RunAsync(toolArgs),
                    };
                }
                catch (Online.S7CommPlus.Monitoring.MonitorSafetyException e)
                {
                    print(stderr, "REFUSED: " + e.Message);
                    return 5;
                }
            }
            if (command == "poll")
            {
                // opens its connection itself, again after an interruption
                return await OnlineValues.PollAsync(host, rest, options,
                    new PollOptions { Interval = TimeSpan.FromMilliseconds(interval), OnlyChanges = argv.Contains("--changes") },
                    count, json, Switch(argv, "csv"), line => print(stdout, line), line => print(stderr, line), cancel.Token);
            }
            await using var plc = await S7CommPlusConnection.ConnectAsync(host, options, cancel.Token);
            if (tool)
            {
                // "--name=value" as "--name value" for the tools
                var own = argv.Where(a => a.StartsWith("--", StringComparison.Ordinal) && !ConnectionSwitches.Any(s => a.StartsWith("--" + s + "=", StringComparison.Ordinal)))
                    .SelectMany(a => a.IndexOf('=') is > 0 and var eq ? new[] { a[..eq], a[(eq + 1)..] } : [a]);
                string[] toolArgs = [.. rest.Skip(command == "diag" ? 1 : 0), .. own];
                try
                {
                    return command switch
                    {
                        "limits" or "probe" or "explore" or "attrscan" =>
                            await OnlineTools.SessionAsync(command, plc, toolArgs, line => print(stdout, line), cancel.Token),
                        _ => await OnlineDiagnostics.RunAsync(plc.Client, host, rest[0].ToLowerInvariant(), toolArgs, cancel.Token),
                    };
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    return 0;
                }
            }
            switch (command)
            {
                case "status":
                {
                    var s = await plc.GetStatusAsync(cancel.Token);
                    Out(s, () =>
                    [
                        "state: " + s.OperatingState,
                        "order number: " + s.OrderNumber,
                        "serial number: " + s.SerialNumber,
                        "firmware: " + s.Firmware,
                        "hardware version: " + s.HardwareVersion,
                        "protection level: " + s.ProtectionLevel,
                        $"cycle: last {s.LastCycle}, shortest {s.ShortestCycle}, longest {s.LongestCycle}",
                        "encrypted: " + (plc.IsEncrypted ? "yes" : "no"),
                    ]);
                    return 0;
                }
                case "blocks":
                {
                    var blocks = await plc.GetBlocksAsync(argv.Contains("--all"), cancel.Token);
                    Out(blocks, () => blocks.Select(b => $"{b.Type}{b.Number}\t{b.Name}{(b.Comment is { Length: > 0 } c ? "\t" + c : "")}"));
                    return 0;
                }
                case "block":
                {
                    if (Switch(argv, "out") is { } folder)
                        return await OnlineTools.DumpBlockAsync(plc, rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture), folder,
                            line => print(stdout, line), line => print(stderr, line), cancel.Token);
                    var src = await plc.ReadBlockSourceAsync(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture), cancel.Token);
                    if (src.Source is null)
                    {
                        print(stderr, "error: " + (src.Error ?? "no source"));
                        return 1;
                    }
                    Out(src, () => [src.Source]);
                    return 0;
                }
                case "dbvalues":
                {
                    var db = await plc.ReadDbValuesAsync(int.Parse(rest[0], CultureInfo.InvariantCulture), cancel.Token);
                    Out(db, () => db.Variables.Select(v => $"{v.Name}\t{v.DataType}\t{v.Value}"));
                    if (Switch(argv, "csv") is { } csv)
                        File.WriteAllLines(csv, new[] { "Name;Type;Value" }.Concat(db.Variables.Select(v => $"{db.Block.Name}.{v.Name};{v.DataType};{v.Value}")),
                            new UTF8Encoding(false));
                    foreach (var p in db.Problems)
                        print(stderr, "note: " + p);
                    return 0;
                }
                case "upload":
                {
                    string folder = rest.Count == 1 ? rest[0] : "upload_" + string.Join("_", host.Split(Path.GetInvalidFileNameChars().Append('.').ToArray()));
                    var result = await plc.UploadProgramAsync(folder, argv.Contains("--xml"), new Reporter(line => print(stderr, line)), cancel.Token);
                    Out(result, () => [$"{result.Blocks} blocks -> {result.Folder} ({result.Failed} failed)"]);
                    foreach (var p in result.Problems)
                        print(stderr, "note: " + p);
                    return result.Failed == 0 ? 0 : 1;
                }
                case "hardware":
                {
                    var hardware = await plc.ReadHardwareConfigurationAsync(cancel.Token);
                    print(stdout, (json ? hardware.ToJson().ToJsonString(Json) : hardware.ToText(!argv.Contains("--noparameters"))).TrimEnd());
                    foreach (var n in hardware.NotDelivered)
                        print(stderr, "note: " + n);
                    return 0;
                }
                case "tags":
                {
                    var tags = await plc.ReadTagsAsync(!argv.Contains("--novalues"), cancel.Token);
                    Out(tags, () => tags.Select(v => $"{v.Name}\t{v.DataType}\t{v.Address}{(v.Value is null ? "" : "\t" + v.Value)}"));
                    return 0;
                }
                case "diag":
                {
                    var entries = await plc.GetDiagnosticsAsync(cancel.Token);
                    Out(entries, () => entries.Select(e =>
                        $"{e.Index}\t{e.TimestampUtc:yyyy-MM-dd HH:mm:ss.fff}Z\t16#{e.EventId:X4}\t{(e.IsIncoming ? "incoming" : "outgoing")}\t{e.Category}\t{OneLine(e.Text)}"));
                    return 0;
                }
                case "read":
                    return await OnlineValues.ReadAsync(plc, rest, json, line => print(stdout, line), cancel.Token);
                case "watch":
                {
                    var seen = 0;
                    try
                    {
                        await foreach (var change in plc.WatchAsync(rest, cycle > 0 ? TimeSpan.FromMilliseconds(cycle) : null, cancel.Token))
                        {
                            if (json)
                                print(stdout, JsonSerializer.Serialize(change, new JsonSerializerOptions { Encoder = Json.Encoder }));
                            else
                                print(stdout, $"{change.TimestampUtc:HH:mm:ss.fff}\t{change.Name}\t{change.Value ?? "error: " + change.Error}");
                            if (count > 0 && ++seen >= count)
                                break;
                        }
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                    }
                    return 0;
                }
                case "monitor":
                {
                    var samples = 0;
                    var monitorOptions = new BlockMonitorOptions
                    {
                        Instance = Switch(argv, "path") ?? Switch(argv, "instance"),
                        SampleTimeout = TimeSpan.FromSeconds(timeout),
                        Progress = new Reporter(line => print(stderr, line)),
                    };
                    await foreach (var sample in plc.MonitorBlockAsync(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture),
                                       monitorOptions, cancel.Token))
                    {
                        samples++;
                        var shown = nwFrom == 1 && nwTo == int.MaxValue ? sample : sample with
                        {
                            Text = OnlineTools.Networks(sample.Text, nwFrom, nwTo),
                            Networks = [.. sample.Networks.Where(n => n.Number >= nwFrom && n.Number <= nwTo)],
                        };
                        if (json)
                            print(stdout, JsonSerializer.Serialize(shown, new JsonSerializerOptions { Encoder = Json.Encoder }));
                        else
                            print(stdout, $"---- sample {shown.Number} ({shown.Timestamp:HH:mm:ss.fff})\n{shown.Text.TrimEnd()}");
                        if (count > 0 && samples >= count)
                            break;
                    }
                    if (samples == 0 && !cancel.IsCancellationRequested)
                    {
                        print(stderr, $"error: no sample within {timeout} s: the block (or the instance) is not executed.");
                        return 1;
                    }
                    return 0;
                }
                case "callers":
                {
                    var list = await plc.ReadCallEnvironmentsAsync(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture), cancel.Token);
                    Out(list, () => list.Select(e => $"{e.Path}\t{e.Label}{(e.InstancePath is { } ip ? "\t" + ip : "")}"));
                    return 0;
                }
                case "assess":
                {
                    var rules = await plc.ReadMonitorSafetyAsync(cancel.Token);
                    var blocks = rest.Count == 2
                        ? [new OnlineBlock(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture), "", null)]
                        : (await plc.GetBlocksAsync(false, cancel.Token)).Where(b => b.Type is "OB" or "FB" or "FC").ToList();
                    var list = new List<BlockMonitorAssessment>();
                    foreach (var b in blocks)
                        list.Add(await plc.AssessBlockMonitoringAsync(b.Type, b.Number, cancel.Token));
                    Out(new { rules, blocks = list }, () => rules.Rules.Select(r => $"{r.Name}: {r.State}")
                        .Concat(list.Select(a => $"{a.Block.Type}{a.Block.Number}\t{a.Block.Name}\t{a.Verdict}\t{a.Reason}")));
                    return 0;
                }
                case "write":
                {
                    var values = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var a in rest)
                        values[a[..a.IndexOf('=')]] = a[(a.IndexOf('=') + 1)..];
                    var results = await plc.WriteValuesAsync(values, cancel.Token);
                    Out(results, () => results.Select(r => r.Succeeded ? $"{r.Name}\twritten" : $"{r.Name}\terror: {r.Error}"));
                    return results.All(r => r.Succeeded) ? 0 : 1;
                }
                default:
                {
                    var state = rest[0].ToLowerInvariant() == "run" ? PlcOperatingState.Run : PlcOperatingState.Stop;
                    await plc.SetOperatingStateAsync(state, cancel.Token);
                    var s = await plc.GetStatusAsync(cancel.Token);
                    // the CPU passes through STARTUP: wait for the requested state, at most 10 s
                    for (int i = 0; i < 20 && !string.Equals(s.OperatingState, rest[0], StringComparison.OrdinalIgnoreCase); i++)
                    {
                        await Task.Delay(500, cancel.Token);
                        s = await plc.GetStatusAsync(cancel.Token);
                    }
                    Out(new JsonObject { ["state"] = s.OperatingState }, () => ["state: " + s.OperatingState]);
                    return 0;
                }
            }
        }
    }

    /// <summary>Progress without a synchronization context: reports in the calling thread, in order.</summary>
    sealed class Reporter(Action<string> action) : IProgress<string>
    {
        public void Report(string value) => action(value);
    }

    static string OneLine(string? text) => string.Join(" ", (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
