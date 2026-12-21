using System.Globalization;
using System.Text.Json;
using OpenPEData.Online.S7Comm;

namespace OpenPEData.Cli;

/// <summary>OpenPEData online &lt;host&gt; &lt;command&gt; --protocol=s7comm: S7-300/400 and other CPUs with S7comm.</summary>
static class OnlineS7Comm
{
    public const string Usage = """
        Usage: OpenPEData online <host> <command> --protocol=s7comm [switches]   (S7-300/400, ET 200 CPU, WinAC)
          status                    operating state, mode selector, protection, identification, LEDs, cycle, memory
          status --follow           the operating state and each change of it until Ctrl+C (--interval=<ms>, default 1000)
          szl <id> [<index>]        a system status list as hex records, e.g. szl 0011 0 (hex numbers)
          blocks                    blocks in the CPU with language (--all: also SFC and SFB)
          info <type> <number>      head data of a block: name, family, author, version, lengths, time stamps
          block <type> <number>     networks of a block as statement list (--raw=<file> writes the block as
                                    uploaded; --project=<STEP 7 V5 project> adds names, titles and comments)
          upload [<folder>]         all blocks as .mc7 files, .awl for code blocks and index.json;
                                    default folder upload_<host>
          read <address>...         values, e.g. read MW10 DB1.DBD4:REAL IW2:INT T5 "DB2.DBB0:STRING[20]"
          dbvalues <n> [<project>]  current data of DB n; with a STEP 7 V5 project laid out along its declaration
                                    with start values (--program=<name> when the project has several S7 programs)
          sequence <fb> <db> <project>  state of an S7-GRAPH sequencer from its instance DB in the CPU: mode,
                                    active steps with their time, errors, valid transitions
          watch <address>...        values and each change of them until Ctrl+C (--interval=<ms>, default 1000)
          monitor <type> <number>   program status of an OB, FB or FC: each statement with RLO, STA and ACCU 1/2,
                                    again on each change until Ctrl+C (--interval=<ms>, default 200); only the runs in a
                                   call environment with --call-path=<caller>,... (direct caller first) or --db=<n>/--di=<n>;
                                   --check only tells whether the status is possible (job tried once, nothing changed)
          diag                      diagnostic buffer, newest first
          alarms                    messages of type ALARM_S (SFC 17/18/107/108): number, state, acknowledgement,
                                    time stamps and associated values
          modules                   modules the CPU lists with configured and actual type (SZL 16#0091)
          station                   everything the CPU tells about its station, without a project: racks with
                                    modules and addresses, DP master and PROFINET IO systems, interfaces,
                                    properties and system data blocks, each with its source; --svg=<folder>
                                    also writes hardware.svg and network.svg
          compare <project|folder>  online/offline comparison with the blocks of a STEP 7 V5 project or of a
                                    folder of .mc7 files (an earlier upload); --program=<name> when the project
                                    has several S7 programs; --diff=<block>, e.g. FC1: the statements line by line

        Writing (each call needs its permission switch; every action is recorded in the audit file):
          write <address>=<value>...  writes values and reads them back, e.g. write MW10:INT=-5 "DB1.DBD4:REAL=1.5"
                                    M1.0=TRUE; needs --allow-write, inputs and PE/PA also --allow-io
          stop                      STOP; needs --allow-state-change
          start [warm|cold]         warm restart (default) or cold restart; needs --allow-state-change
          clock <time>|now          sets the clock of the CPU, e.g. clock 2026-12-20T18:30:00; needs --allow-state-change
          download <file.mc7>...    downloads blocks (load memory format, e.g. from upload) in the order FC, FB, DB, OB;
                                    the blocks they replace are saved first (--backup=<folder>, default
                                    backup_<host>_<time>); needs --allow-download and STOP, or --in-run
          delete <type> <number>    deletes OB, FB, FC or DB after saving it; needs --allow-download and STOP, or --in-run
          compress                  compresses the memory of the CPU; needs --allow-download
          ram-to-rom                copies RAM to ROM; needs --allow-download
          --audit=<file>            audit file (default %LOCALAPPDATA%\OpenPEData\s7comm-audit.jsonl); --no-audit: none

          --rack=<n> --slot=<n>     rack and slot of the CPU (default rack 0, slot 2 then 3)
          --type=pg|op|basic        connection type (default pg)
          --protocol=auto           S7comm for S7-300/400 and other S7comm CPUs, S7CommPlus for S7-1200/1500
          --password=<text> | --password-file=<file>   password of the protection level
          --port=<n>                TCP port (default 102)
          --timeout=<seconds>       time limit per request (default 10)
          --json                    JSON output

        """;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly string[] Switches = ["protocol", "rack", "slot", "type", "password", "password-file", "port", "timeout", "raw", "interval", "program", "diff", "project", "call-path", "db", "di", "audit", "backup", "svg"];
    static readonly string[] Flags = ["--json", "--all", "--follow", "--check", "--allow-write", "--allow-io", "--allow-state-change",
        "--allow-download", "--no-audit", "--in-run"];

    /// <summary>Default audit file of the write commands.</summary>
    public static string DefaultAuditFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPEData", "s7comm-audit.jsonl");

    static string? Switch(string[] argv, string name) =>
        argv.FirstOrDefault(a => a.StartsWith("--" + name + "=", StringComparison.Ordinal))?[(name.Length + 3)..];

    static bool Int(string? text, out int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    static bool Hex(string? text, out int value) => int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);

    /// <summary>--protocol=auto: true when the address answers over S7comm and the CPU is not an S7-1200 or S7-1500
    /// (those are read over S7CommPlus).</summary>
    public static bool Detect(string[] argv)
    {
        var host = argv.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (host is null) return false;
        int port = 102, timeout = 10, rack = 0, slot = 0;
        var type = S7CommConnectionType.ProgrammingDevice;
        if ((Switch(argv, "port") is { } ps && !(Int(ps, out port) && port is > 0 and < 65536)) ||
            (Switch(argv, "timeout") is { } ts && !(Int(ts, out timeout) && timeout > 0)) ||
            (Switch(argv, "rack") is { } rs && !(Int(rs, out rack) && rack < 8)) ||
            (Switch(argv, "slot") is { } ss && !(Int(ss, out slot) && slot < 32)) ||
            (Switch(argv, "type") is { } tt && !TryType(tt, out type)))
            return false;
        var options = new S7CommOptions
        {
            Port = port,
            Rack = rack,
            Slot = Switch(argv, "slot") is null ? null : slot,
            ConnectionType = type,
            Timeout = TimeSpan.FromSeconds(timeout),
        };
        var family = S7CommConnection.DetectFamilyAsync(host, options).GetAwaiter().GetResult();
        return family is not null and not S7CommFamily.S7_1200 and not S7CommFamily.S7_1500;
    }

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
        int port = 102, timeout = 10, rack = 0, slot = 0;
        var type = S7CommConnectionType.ProgrammingDevice;
        if ((Switch(argv, "port") is { } ps && !(Int(ps, out port) && port is > 0 and < 65536)) ||
            (Switch(argv, "timeout") is { } ts && !(Int(ts, out timeout) && timeout > 0)) ||
            (Switch(argv, "rack") is { } rs && !(Int(rs, out rack) && rack < 8)) ||
            (Switch(argv, "slot") is { } ss && !(Int(ss, out slot) && slot < 32)) ||
            (Switch(argv, "type") is { } tt && !TryType(tt, out type)))
        {
            print(stderr, Usage);
            return 2;
        }
        var argumentsOk = command switch
        {
            "status" => rest.Count == 0,
            "szl" => rest.Count is 1 or 2 && Hex(rest[0], out _) && (rest.Count == 1 || Hex(rest[1], out _)),
            "blocks" => rest.Count == 0,
            "monitor" => rest.Count == 2 && Int(rest[1], out _) && rest[0].ToUpperInvariant() is "OB" or "FB" or "FC",
            "info" or "block" => rest.Count == 2 && Int(rest[1], out _) && rest[0].ToUpperInvariant() is "OB" or "FB" or "FC" or "DB" or "SDB" or "SFC" or "SFB",
            "upload" => rest.Count <= 1,
            "read" or "watch" => rest.Count > 0,
            "diag" or "modules" or "alarms" or "station" => rest.Count == 0,
            "compare" => rest.Count == 1,
            "dbvalues" => rest.Count is 1 or 2 && Int(rest[0], out _),
            "sequence" => rest.Count == 3 && Int(rest[0], out _) && Int(rest[1], out _),
            "write" => rest.Count > 0 && rest.All(r => r.IndexOf('=') > 0),
            "stop" or "compress" or "ram-to-rom" => rest.Count == 0,
            "download" => rest.Count > 0,
            "delete" => rest.Count == 2 && Int(rest[1], out _) && rest[0].ToUpperInvariant() is "OB" or "FB" or "FC" or "DB",
            "start" => rest.Count == 0 || rest.Count == 1 && rest[0].ToLowerInvariant() is "warm" or "cold",
            "clock" => rest.Count == 1 && (rest[0].Equals("now", StringComparison.OrdinalIgnoreCase) ||
                                           DateTime.TryParse(rest[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out _)),
            _ => false,
        };
        if (!argumentsOk)
        {
            print(stderr, Usage);
            return 2;
        }
        var password = Switch(argv, "password");
        if (Switch(argv, "password-file") is { } pf)
            password = File.ReadAllText(pf, System.Text.Encoding.UTF8).Trim('\r', '\n');
        var options = new S7CommOptions
        {
            Port = port,
            Rack = rack,
            Slot = Switch(argv, "slot") is null ? null : slot,
            ConnectionType = type,
            Password = password,
            Timeout = TimeSpan.FromSeconds(timeout),
            AllowWrite = argv.Contains("--allow-write"),
            AllowInputAndPeripheryWrite = argv.Contains("--allow-io"),
            AllowStateChange = argv.Contains("--allow-state-change"),
            AllowDownload = argv.Contains("--allow-download"),
            Audit = argv.Contains("--no-audit") ? null : S7CommAuditLog.File(Switch(argv, "audit") is { Length: > 0 } af ? af : DefaultAuditFile),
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
            await using var plc = await S7CommConnection.ConnectAsync(host, options, cancel.Token);
            switch (command)
            {
                case "status" when argv.Contains("--follow"):
                {
                    var interval = Switch(argv, "interval") is { } iv && Int(iv, out var ms) && ms > 0 ? ms : 1000;
                    try
                    {
                        await foreach (var change in plc.WatchOperatingStateAsync(TimeSpan.FromMilliseconds(interval), cancel.Token))
                            Out(change, () => [$"{change.Time:yyyy-MM-dd HH:mm:ss}  {change.OperatingState}" +
                                               (change.ModeSelector is { } m ? $"  (mode selector {m})" : "") +
                                               (change.Previous is { } p ? $"  before: {p}" : "")]);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                    }
                    return 0;
                }
                case "status":
                {
                    var s = await plc.GetStatusAsync(cancel.Token);
                    Out(s, () => StatusLines(plc, s));
                    return 0;
                }
                case "blocks":
                {
                    var blocks = await plc.GetBlocksAsync(argv.Contains("--all"), cancel.Token);
                    Out(blocks, () => blocks.Select(b => $"{b.Type}{b.Number}\t{b.Language}"));
                    return 0;
                }
                case "info":
                {
                    var i = await plc.GetBlockInfoAsync(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture), cancel.Token);
                    Out(i, () => InfoLines(i));
                    return 0;
                }
                case "block":
                {
                    var b = await plc.ReadBlockAsync(rest[0].ToUpperInvariant(), int.Parse(rest[1], CultureInfo.InvariantCulture), cancel.Token);
                    if (Switch(argv, "raw") is { Length: > 0 } raw)
                        await File.WriteAllBytesAsync(raw, b.Bytes, cancel.Token);
                    var statements = b.Decode();
                    var text = OpenPEData.Projects.Step7.Step7Block.FromMc7(b).ToText();
                    if (Switch(argv, "project") is { } projectPath)
                    {
                        using var project = OpenPEData.Projects.Step7.Step7Project.Open(projectPath, cancel.Token);
                        if (Program(project) is not { } program) return 2;
                        if (program.Blocks.FirstOrDefault(x => x.Type == b.Type && x.Number == b.Number) is { } offline)
                            text = offline.WithOnlineCode(b).ToText();
                        else
                            print(stderr, $"{b} is not in the S7 program {program.Name}; shown without names");
                    }
                    Out(new { Block = b.ToString(), b.Language, b.IsKnowHowProtected, Statements = statements.Select(s => s.ToString()).ToList(), Text = text },
                        () => statements.Count > 0 ? [text.TrimEnd()]
                            : [b.IsKnowHowProtected ? "know-how protected" : $"{b} ({b.Language}): no statements"]);
                    return 0;
                }
                case "upload":
                {
                    var folder = rest.Count == 1 ? rest[0] : "upload_" + string.Concat(host.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
                    var r = await plc.UploadProgramAsync(folder, new Progress<string>(n => { if (!json) print(stderr, n); }), cancel.Token);
                    Out(r, () => [$"{r.Blocks.Count} blocks written to {r.Folder}", .. r.Problems.Select(p => "not read: " + p)]);
                    return r.Problems.Count == 0 ? 0 : 1;
                }
                case "read":
                {
                    var values = await plc.ReadValuesAsync(rest, cancel.Token);
                    Out(values.Select(v => new { v.Address, v.Value, Bytes = Convert.ToHexString(v.Bytes), v.Error }),
                        () => values.Select(v => v.Error is null ? $"{v.Address} = {v.Value}" : $"{v.Address}: error: {v.Error}"));
                    return values.Any(v => v.Error is not null) ? 1 : 0;
                }
                case "watch":
                {
                    var interval = Switch(argv, "interval") is { } iv && Int(iv, out var ms) && ms > 0 ? ms : 1000;
                    try
                    {
                        await foreach (var values in plc.WatchValuesAsync(rest, TimeSpan.FromMilliseconds(interval), cancel.Token))
                            Out(values.Select(v => new { v.Address, v.Value, v.Error }), () =>
                                [DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " +
                                 string.Join("  ", values.Select(v => v.Error is null ? $"{v.Address}={v.Value}" : $"{v.Address}: {v.Error}"))]);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                    }
                    return 0;
                }
                case "monitor":
                {
                    var type = rest[0].ToUpperInvariant();
                    int number = int.Parse(rest[1], CultureInfo.InvariantCulture);
                    if (argv.Contains("--check"))
                    {
                        var assessment = await plc.AssessBlockMonitoringAsync(type, number, cancellationToken: cancel.Token);
                        Out(assessment, () => [assessment.ToString()]);
                        return assessment.Possible ? 0 : 1;
                    }
                    var statements = (await plc.ReadBlockAsync(type, number, cancel.Token)).Decode();
                    var interval = Switch(argv, "interval") is { } iv && Int(iv, out var ms) && ms >= 0 ? ms : 200;
                    S7CommCallEnvironment? environment = null;
                    if (Switch(argv, "call-path") is { } cp)
                        environment = new S7CommCallEnvironment { CallPath = cp.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) };
                    if (Switch(argv, "db") is not null || Switch(argv, "di") is not null)
                    {
                        if ((Switch(argv, "db") is { } d && !Int(d, out _)) || (Switch(argv, "di") is { } i && !Int(i, out _)) || environment is not null)
                        {
                            print(stderr, Usage);
                            return 2;
                        }
                        environment = new S7CommCallEnvironment
                        {
                            DataBlock = Switch(argv, "db") is { } db ? int.Parse(db, CultureInfo.InvariantCulture) : null,
                            InstanceDataBlock = Switch(argv, "di") is { } di ? int.Parse(di, CultureInfo.InvariantCulture) : null,
                        };
                    }
                    string? last = null;
                    try
                    {
                        await foreach (var s in plc.MonitorBlockAsync(type, number, interval: TimeSpan.FromMilliseconds(interval), environment: environment, cancellationToken: cancel.Token))
                        {
                            var byAddress = s.Lines.GroupBy(l => l.Address).ToDictionary(g => g.Key, g => g.Last());
                            var rows = statements.Select(st => byAddress.TryGetValue(st.Offset, out var l)
                                ? $"{st.Offset:X4}  {st,-30} {(l.Rlo ? 1 : 0)}  {(l.Sta ? 1 : 0)}  16#{l.Accumulator1:X8}  16#{l.Accumulator2:X8}"
                                : $"{st.Offset:X4}  {st}").ToList();
                            var text = string.Join("\n", rows);
                            if (text == last) continue;
                            last = text;
                            Out(new { Block = $"{type}{number}", s.Before, s.Lines }, () =>
                                [DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  addr  statement                      RLO STA ACCU1        ACCU2", .. rows]);
                        }
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                    }
                    return 0;
                }
                case "diag":
                {
                    var entries = await plc.GetDiagnosticsAsync(cancel.Token);
                    Out(entries, () => entries.Select(e =>
                        $"{e.Index,3}  {e.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "",-23}  16#{e.EventId:X4}  " +
                        (e.IsIncoming is { } inc ? (inc ? "incoming  " : "outgoing  ") : "") + e.Text));
                    return 0;
                }
                case "alarms":
                {
                    var alarms = await plc.GetAlarmsAsync(cancel.Token);
                    Out(alarms, () => alarms.Count == 0 ? ["no messages"] : alarms.Select(a => a.ToString()));
                    return 0;
                }
                case "station":
                {
                    var station = await plc.GetStationAsync(cancel.Token);
                    if (Switch(argv, "svg") is { } svg)
                    {
                        Directory.CreateDirectory(svg);
                        File.WriteAllText(Path.Combine(svg, "hardware.svg"), S7CommDiagram.DrawHardware(station).ToSvg());
                        if (S7CommDiagram.DrawNetwork(station) is { } network)
                            File.WriteAllText(Path.Combine(svg, "network.svg"), network.ToSvg());
                    }
                    if (json)
                        print(stdout, station.ToJson().ToJsonString(Json));
                    else
                        print(stdout, station.ToText().TrimEnd());
                    return 0;
                }
                case "modules":
                {
                    var modules = await plc.GetModuleStatesAsync(cancel.Token);
                    Out(modules, () => modules.Count == 0 ? ["no modules listed"] : modules.Select(m =>
                        $"{m.Address}  address {m.LogicalAddress}  configured 16#{m.ConfiguredType:X4}  actual 16#{m.ActualType:X4}  state 16#{m.State:X4}"));
                    return 0;
                }
                case "write":
                {
                    var values = new Dictionary<string, string>();
                    foreach (var r in rest)
                        values[r[..r.IndexOf('=')]] = r[(r.IndexOf('=') + 1)..];
                    var results = await plc.WriteValuesAsync(values, cancel.Token);
                    Out(results, () => results.Select(r => r.Error is null ? $"{r.Address} = {r.Value} (before: {r.Before})"
                        : $"{r.Address}: error: {r.Error}"));
                    return results.Any(r => r.Error is not null) ? 1 : 0;
                }
                case "stop" or "start":
                {
                    var request = command == "stop" ? S7CommStateRequest.Stop : (rest.Count == 0 ? "warm" : rest[0].ToLowerInvariant()) switch
                    {
                        "cold" => S7CommStateRequest.ColdRestart,
                        _ => S7CommStateRequest.WarmRestart,
                    };
                    var state = await plc.SetOperatingStateAsync(request, null, cancel.Token);
                    Out(new { Request = request.ToString(), OperatingState = state }, () => ["operating state: " + state]);
                    return state == (request == S7CommStateRequest.Stop ? "STOP" : "RUN") ? 0 : 1;
                }
                case "clock":
                {
                    var time = rest[0].Equals("now", StringComparison.OrdinalIgnoreCase)
                        ? DateTime.Now
                        : DateTime.Parse(rest[0], CultureInfo.InvariantCulture, DateTimeStyles.None);
                    var clock = await plc.SetClockAsync(time, cancel.Token);
                    Out(new { Clock = clock }, () => ["clock of the CPU: " + clock?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)]);
                    return 0;
                }
                case "download":
                {
                    var blocks = rest.Select(File.ReadAllBytes).ToList();
                    IReadOnlyList<S7CommDownloadResult> results = blocks.Count == 1
                        ? [await plc.DownloadBlockAsync(blocks[0], argv.Contains("--in-run"), cancel.Token)]
                        : await plc.DownloadBlocksAsync(blocks, argv.Contains("--in-run"), cancel.Token);
                    var folder = Backup();
                    foreach (var r in results.Where(r => r.Backup is not null))
                        await File.WriteAllBytesAsync(Path.Combine(folder, r.Block.Type + r.Block.Number + ".mc7"), r.Backup!, cancel.Token);
                    Out(results.Select(r => new { Block = r.Block.Type + r.Block.Number, r.Block.CodeTimestamp, r.Block.Mc7Length,
                            Replaced = r.Backup is not null }),
                        () => [.. results.Select(r => $"{r.Block.Type}{r.Block.Number} downloaded ({r.Block.Mc7Length} bytes MC7)" +
                                                      (r.Backup is null ? ", new" : ", the block before is saved")),
                               .. results.Any(r => r.Backup is not null) ? new[] { "backup: " + folder } : []]);
                    return 0;
                }
                case "delete":
                {
                    var type = rest[0].ToUpperInvariant();
                    var number = int.Parse(rest[1], CultureInfo.InvariantCulture);
                    var backup = await plc.DeleteBlockAsync(type, number, argv.Contains("--in-run"), cancel.Token);
                    var file = Path.Combine(Backup(), type + number + ".mc7");
                    await File.WriteAllBytesAsync(file, backup, cancel.Token);
                    Out(new { Block = type + number, Backup = file }, () => [$"{type}{number} deleted, saved as {file}"]);
                    return 0;
                }
                case "compress":
                    await plc.CompressMemoryAsync(cancel.Token);
                    Out(new { Compressed = true }, () => ["memory compressed"]);
                    return 0;
                case "ram-to-rom":
                    await plc.CopyRamToRomAsync(cancel.Token);
                    Out(new { Copied = true }, () => ["RAM copied to ROM"]);
                    return 0;
                case "compare":
                    return await Compare(plc, rest[0]);
                case "sequence":
                    return await Sequence(plc, int.Parse(rest[0], CultureInfo.InvariantCulture), int.Parse(rest[1], CultureInfo.InvariantCulture), rest[2]);
                case "dbvalues":
                    return await DbValues(plc, int.Parse(rest[0], CultureInfo.InvariantCulture), rest.Count == 2 ? rest[1] : null);
                default:
                {
                    Hex(rest[0], out var id);
                    var index = 0;
                    if (rest.Count == 2) Hex(rest[1], out index);
                    var szl = await plc.ReadSzlAsync(id, index, cancel.Token);
                    Out(new { szl.Id, szl.Index, szl.RecordLength, Records = szl.Records.Select(Convert.ToHexString).ToList() },
                        () => [$"SZL 16#{szl.Id:X4} index 16#{szl.Index:X4}: {szl.Records.Count} records of {szl.RecordLength} bytes",
                               .. szl.Records.Select(r => "  " + Convert.ToHexString(r))]);
                    return 0;
                }
            }
        }
        string Backup()
        {
            var folder = Switch(argv, "backup") is { Length: > 0 } b ? b
                : $"backup_{string.Concat(host.Select(c => char.IsLetterOrDigit(c) ? c : '_'))}_{DateTime.Now:yyyyMMdd_HHmmss}";
            Directory.CreateDirectory(folder);
            return folder;
        }

        async Task<int> Compare(S7CommConnection plc, string path)
        {
            IReadOnlyList<OpenPEData.Blocks.Mc7.Mc7BlockStamp> offline;
            Func<string, int, IReadOnlyList<OpenPEData.Blocks.Mc7.Mc7Statement>?> statements;
            OpenPEData.Projects.Step7.Step7Project? project = null;
            try
            {
                if (Directory.Exists(path) && !OpenPEData.Projects.Step7.Step7Project.Probe(path))
                {
                    var files = Directory.GetFiles(path, "*.mc7").Select(f => OpenPEData.Blocks.Mc7.Mc7Block.Parse(File.ReadAllBytes(f))).ToList();
                    offline = [.. files.Select(b => OpenPEData.Blocks.Mc7.Mc7BlockStamp.Of(b))];
                    statements = (type, number) => files.FirstOrDefault(b => b.Type == type && b.Number == number)?.Decode();
                }
                else
                {
                    project = OpenPEData.Projects.Step7.Step7Project.Open(path, cancel.Token);
                    if (Program(project) is not { } program) return 2;
                    offline = [.. program.Blocks.Where(b => b.Type is "OB" or "FB" or "FC" or "DB" or "SDB").Select(b => b.ToStamp())];
                    statements = (type, number) => program.Blocks.FirstOrDefault(b => b.Type == type && b.Number == number) is { } b
                        ? OpenPEData.Blocks.Mc7.Mc7Decoder.Decode(b.Code.ToArray()) : null;
                }
                if (Switch(argv, "diff") is { } which)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(which.ToUpperInvariant(), "^(OB|FB|FC|DB|SDB)\\s*(\\d+)$");
                    if (!m.Success)
                    {
                        print(stderr, "--diff=<block>, e.g. --diff=FC1");
                        return 2;
                    }
                    var type = m.Groups[1].Value;
                    var number = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    var online = await plc.ReadBlockAsync(type, number, cancel.Token);
                    var diff = OpenPEData.Blocks.Mc7.Mc7Compare.DiffLines([.. online.Decode().Select(s => s.ToString())],
                        [.. (statements(type, number) ?? []).Select(s => s.ToString())]);
                    Out(diff, () => [$"{type}{number}: '-' online only, '+' offline only", .. diff.Select(d => $"{d.Kind} {d.Text}")]);
                    return diff.Any(d => d.Kind != ' ') ? 1 : 0;
                }
                return Report(OpenPEData.Blocks.Mc7.Mc7Compare.Compare(await plc.GetBlockStampsAsync(cancel.Token), offline));
            }
            finally
            {
                project?.Dispose();
            }
        }
        // the S7 program of a project: the only one, or the one --program names
        OpenPEData.Projects.Step7.Step7Program? Program(OpenPEData.Projects.Step7.Step7Project project)
        {
            var programs = project.GetContent(cancel.Token).Programs;
            var name = Switch(argv, "program");
            var program = name is null ? (programs.Count == 1 ? programs[0] : null)
                : programs.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (program is null)
                print(stderr, (name is null ? "the project has several S7 programs" : $"no S7 program \"{name}\"") +
                              "; --program=<name> with one of: " + string.Join(", ", programs.Select(p => p.Name)));
            return program;
        }

        async Task<int> DbValues(S7CommConnection plc, int number, string? path)
        {
            var data = await plc.ReadDataBlockAsync(number, cancel.Token);
            if (path is null)
            {
                Out(new { Block = $"DB{number}", Data = Convert.ToHexString(data) }, () =>
                    [$"DB{number}: {data.Length} bytes", .. data.Chunk(16).Select((c, i) => $"  {i * 16,5}  {Convert.ToHexString(c)}")]);
                return 0;
            }
            using var project = OpenPEData.Projects.Step7.Step7Project.Open(path, cancel.Token);
            if (Program(project) is not { } program) return 2;
            if (program.Blocks.FirstOrDefault(b => b.Type == "DB" && b.Number == number) is not { } offline)
            {
                print(stderr, $"DB{number} is not in the S7 program {program.Name}");
                return 2;
            }
            var values = offline.ValuesOf(data);
            Out(values.Select(v => new { v.Name, v.DataType, v.Address, StartValue = v.InitialValue, OnlineValue = v.ActualValue }), () =>
                [offline.Name == $"DB{number}" ? offline.Name : $"DB{number}  {offline.Name}", .. values.Select(v => $"  {v.Address,-8} {v.Name,-32} {v.DataType,-14} {v.ActualValue}" +
                    (v.InitialValue.Length > 0 && !SameValue(v.InitialValue, v.ActualValue) ? $"   (start value {v.InitialValue})" : ""))]);
            return 0;
        }

        async Task<int> Sequence(S7CommConnection plc, int fb, int db, string path)
        {
            using var project = OpenPEData.Projects.Step7.Step7Project.Open(path, cancel.Token);
            if (Program(project) is not { } program) return 2;
            if (program.Blocks.FirstOrDefault(b => b.Type == "FB" && b.Number == fb) is not { Sequence: { } sequence })
            {
                print(stderr, $"FB{fb} is no S7-GRAPH block of the S7 program {program.Name}");
                return 2;
            }
            if (program.Blocks.FirstOrDefault(b => b.Type == "DB" && b.Number == db) is not { } instance)
            {
                print(stderr, $"DB{db} is not in the S7 program {program.Name}");
                return 2;
            }
            var state = sequence.StateOf(instance.ValuesOf(await plc.ReadDataBlockAsync(db, cancel.Token)));
            Out(state.ToJson(), () => state.ToText().TrimEnd('\n').Split('\n'));
            return 0;
        }

        // the declaration and the data write a REAL differently: 2.500000e+01 and 2.500000e+001
        static bool SameValue(string a, string b) => a == b ||
            double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
            double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y;

        int Report(IReadOnlyList<OpenPEData.Blocks.Mc7.Mc7CompareResult> results)
        {
            Out(results.Select(r => new { Block = r.ToString(), State = r.State.ToString(), r.Differences }), () => results.Select(r =>
                $"{r,-8} {r.State switch { OpenPEData.Blocks.Mc7.Mc7CompareState.Same => "same", OpenPEData.Blocks.Mc7.Mc7CompareState.Different => "different", OpenPEData.Blocks.Mc7.Mc7CompareState.OnlineOnly => "online only", _ => "offline only" }}" +
                (r.Differences.Count > 0 ? " (" + string.Join(", ", r.Differences) + ")" : "")));
            return results.All(r => r.State == OpenPEData.Blocks.Mc7.Mc7CompareState.Same) ? 0 : 1;
        }
    }
    static bool TryType(string text, out S7CommConnectionType type)
    {
        type = text.ToLowerInvariant() switch
        {
            "pg" => S7CommConnectionType.ProgrammingDevice,
            "op" => S7CommConnectionType.OperatorPanel,
            "basic" => S7CommConnectionType.Basic,
            _ => 0,
        };
        return type != 0;
    }

    static IEnumerable<string> InfoLines(S7CommBlockInfo i)
    {
        string T(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "";
        yield return $"{i.Type}{i.Number}  {i.Language}";
        yield return $"name: {i.Name}  family: {i.Family}  author: {i.Author}  version: {i.Version}";
        yield return $"load memory: {i.LoadLength} bytes  code: {i.Mc7Length} bytes  local data: {i.LocalDataLength} bytes";
        yield return $"code: {T(i.CodeTimestamp)}  interface: {T(i.InterfaceTimestamp)}";
        yield return $"checksum: 16#{i.Checksum:X4}" + (i.IsKnowHowProtected ? "  know-how protected" : "");
    }

    static IEnumerable<string> StatusLines(S7CommConnection plc, S7CommStatus s)
    {
        yield return $"connection: rack {plc.Rack}, slot {plc.Slot}, PDU {s.PduLength} bytes; offers {plc.Capabilities}";
        yield return "state: " + s.OperatingState;
        if (s.ModeSelector is { } m) yield return "mode selector: " + m;
        if (s.ProtectionLevel is { } p) yield return $"protection level: {p} (configured {s.ConfiguredProtectionLevel})";
        if (s.OrderNumber is { } o) yield return "order number: " + o;
        if (s.HardwareVersion is { } h) yield return "hardware version: " + h;
        if (s.Firmware is { } f) yield return "firmware: " + f;
        yield return "family: " + s.Family;
        if (s.StationName is { } st) yield return "station: " + st;
        if (s.ModuleName is { } mn) yield return "module name: " + mn;
        if (s.ModuleType is { } mt) yield return "module type: " + mt;
        if (s.SerialNumber is { } sn) yield return "serial number: " + sn;
        if (s.MemoryCardSerialNumber is { } mc) yield return "memory card: " + mc;
        if (s.PlantDesignation is { } pd) yield return "plant designation: " + pd;
        if (s.Location is { } l) yield return "location: " + l;
        if (s.Clock is { } c) yield return "clock: " + c.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        if (s.CycleTimeMs is { } ct) yield return $"cycle: last {ct} ms, shortest {s.MinCycleTimeMs} ms, longest {s.MaxCycleTimeMs} ms";
        if (s.Leds.Count > 0)
            yield return "LEDs: " + string.Join(", ", s.Leds.Select(x => x.Name + (x.Flashing ? " flashing" : x.On ? " on" : " off")));
        foreach (var mem in s.Memory)
            yield return $"{mem.Name}: {mem.Used} of {mem.Size} bytes used";
        foreach (var pr in s.Problems)
            yield return "not available: " + pr;
    }
}
