using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenPEData.Online;

namespace OpenPEData.Cli;

/// <summary>OpenPEData online &lt;host&gt; &lt;command&gt;: reads from a CPU; writes only with the explicit switches.</summary>
static class OnlineCommand
{
    public const string Usage = """
        Usage: OpenPEData online <host> <command> [arguments] [switches]
          status                    operating state, identification, cycle times
          blocks                    blocks in the CPU (--all: also system objects)
          block <type> <number>     source text of one block, e.g. block FB 1 (needs --dict)
          dbvalues <number>         current values of a data block
          tags                      PLC tags with current values (--novalues: names and addresses only)
          diag                      diagnostic buffer
          watch <variable>...       value changes until Ctrl+C (--cycle=<ms>, --count=<n> ends after n changes)
          write <variable>=<value>... writes values; refused without --allow-write (exit code 2)
          setstate run|stop         changes the operating state; refused without --allow-state-change (exit code 2)
          monitor <type> <number>   program status of a code block until Ctrl+C (needs --dict; --count=<n> ends after
                                    n samples, --instance=<DB18 | instance path>); refused (exit code 2) unless CPU,
                                    firmware and block are verified for it

          --password=<text> | --password-file=<file>   access password of the CPU
          --user=<name>             user name (CPUs with user management)
          --port=<n>                TCP port (default 102)
          --timeout=<seconds>       time limit per request (default 30)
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

    static readonly string[] Switches = ["password", "password-file", "user", "port", "timeout", "dict", "cycle", "count", "instance"];
    static readonly string[] Flags = ["--json", "--all", "--novalues", "--allow-write", "--allow-state-change"];

    /// <param name="argv">Arguments after "online".</param>
    public static int Run(string[] argv, Stream stdout, Stream stderr, Action<Stream, string> print)
    {
        var args = argv.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var unknown = argv.Where(a => a.StartsWith("--", StringComparison.Ordinal) && !Flags.Contains(a) &&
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
        var timeout = 30;
        var cycle = 0;
        var count = 0;
        if ((Switch(argv, "port") is { } ps && !(Int(ps, out port) && port is > 0 and < 65536)) ||
            (Switch(argv, "timeout") is { } ts && !(Int(ts, out timeout) && timeout > 0)) ||
            (Switch(argv, "cycle") is { } cs && !(Int(cs, out cycle) && cycle > 0)) ||
            (Switch(argv, "count") is { } ns && !(Int(ns, out count) && count > 0)))
        {
            print(stderr, Usage);
            return 2;
        }
        var argumentsOk = command switch
        {
            "status" or "blocks" or "tags" or "diag" => rest.Count == 0,
            "block" or "monitor" => rest.Count == 2 && Int(rest[1], out _),
            "dbvalues" => rest.Count == 1 && Int(rest[0], out _),
            "watch" => rest.Count > 0,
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
        var password = Switch(argv, "password");
        if (Switch(argv, "password-file") is { } pf)
            password = File.ReadAllText(pf, Encoding.UTF8).Trim('\r', '\n');
        var options = new OnlineOptions
        {
            Port = port,
            Password = password,
            UserName = Switch(argv, "user"),
            Timeout = TimeSpan.FromSeconds(timeout),
            DictionaryPath = Switch(argv, "dict"),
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
            await using var plc = await PlcConnection.ConnectAsync(host, options, cancel.Token);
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
                    foreach (var p in db.Problems)
                        print(stderr, "note: " + p);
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
                        Instance = Switch(argv, "instance"),
                        SampleTimeout = TimeSpan.FromSeconds(timeout),
                        Progress = new Reporter(line => print(stderr, line)),
                    };
                    await foreach (var sample in plc.MonitorBlockAsync(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture),
                                       monitorOptions, cancel.Token))
                    {
                        samples++;
                        if (json)
                            print(stdout, JsonSerializer.Serialize(sample, new JsonSerializerOptions { Encoder = Json.Encoder }));
                        else
                            print(stdout, $"---- sample {sample.Number} ({sample.Timestamp:HH:mm:ss.fff})\n{sample.Text.TrimEnd()}");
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
