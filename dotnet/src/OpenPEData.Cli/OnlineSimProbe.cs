using OpenPEData.Online;
using OpenPEData.Online.Monitoring;

namespace OpenPEData.Cli;

/// <summary>
/// simprobe &lt;OB|FC|FB&gt; &lt;nr&gt; [--fire &lt;cp-hex&gt;] [--seq &lt;steps&gt; [--log file]] [--no-pg] [--timeout s]
///
/// A test tool for simulations only: it maps where monitoring stops a simulated CPU. It registers the session as a
/// programming device, which the simulator requires before it accepts a watch job. Without <c>--fire</c> it determines
/// the code points of the block and prints them with the ones the model marks dangerous (before a parameterless FC
/// call). With <c>--fire &lt;cp&gt;</c> it creates and starts a watch job with one trigger at that code point and reports
/// whether the CPU left RUN. Refused (exit code 5) for every host that is not a literal address on the virtual adapter
/// of the simulator (169.254.0.0/16): it never reaches a real CPU.
/// </summary>
static class OnlineSimProbe
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: simprobe <OB|FC|FB> <nr> [--fire <cp-hex>] [--seq c240,c23F-233,f241,w1000,s [--log file]] [--no-pg] [--timeout s]");
            return 2;
        }
        string host = args[1], type = args[2].ToUpperInvariant();
        int number = int.Parse(args[3]);
        uint? fireCp = null; bool pg = true; double timeoutS = 5;
        string? seq = null, logFile = null;
        for (int i = 4; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--fire": fireCp = Convert.ToUInt32(args[++i], 16); break;
                case "--no-pg": pg = false; break;
                case "--seq": seq = args[++i]; break;
                case "--log": logFile = args[++i]; break;
                case "--timeout": timeoutS = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
            }
        }
        if (!MonitorSafety.IsSimulatorHost(host))
        {
            Console.Error.WriteLine($"error: simprobe only runs against a simulation (literal address in 169.254.0.0/16), not against '{host}'. " +
                                    "It creates watch jobs that can stop a real CPU.");
            return 5;
        }

        var decomp = OnlineTools.Dictionaries;

        async Task<S7CommPlusClient> OpenAsync()
        {
            var c = new S7CommPlusClient();
            await c.ConnectAsync(host);
            if (pg) await c.CreateSessionAsPgAsync(); else await c.CreateSessionAsync();
            await c.SessionSetupAsync();
            return c;
        }

        using var client = await OpenAsync();
        var fw = (await client.ReadCpuStatusAsync()).Firmware ?? "?";
        Console.WriteLine($"{host}: firmware {fw}, session {(pg ? "registered as programming device" : "plain")}");

        var allBlocks = await client.ListBlocksAsync();
        var blk = allBlocks.FirstOrDefault(b => b.Type == type && b.Number == number);
        if (blk is null) { Console.Error.WriteLine($"{type}{number} not found in the CPU"); return 1; }
        var src = await BlockSource.LoadAsync(client, blk, decomp);

        async Task<string> StateAsync()
        {
            try { using var c = await OpenAsync(); return (await c.ReadCpuStatusAsync()).OperatingState; }
            catch (Exception ex) { return "unreachable (" + ex.GetType().Name + ")"; }
        }

        if (seq is not null) return await RunSequenceAsync(seq, logFile, host, type, number, fw, src.WatchRef, OpenAsync, StateAsync);

        if (fireCp is uint cp)
        {
            // Deliberately create and start a single-trigger watch job at one code point and watch the CPU state.
            Console.WriteLine($"Before: CPU is {await StateAsync()}");
            var b = new WatchJobBuilder();
            b.AddTrigger(cp);
            var layout = b.Build();
            Console.WriteLine($"Firing a watch job with one trigger at code point 0x{cp:X} on {type}{number} \"{blk.Name}\" …");
            try
            {
                var (session, sample) = await WatchSession.StartAndReadAsync(client, src.WatchRef, layout, TimeSpan.FromSeconds(timeoutS));
                await using var _s = session;
                Console.WriteLine(sample is null
                    ? $"  job started, no sample within {timeoutS:0.#}s"
                    : $"  job started, sample received (trigger executed: {sample.Triggers[0].Executed})");
            }
            catch (Exception ex) { Console.WriteLine($"  job failed: {ex.GetType().Name}: {ex.Message}"); }
            await Task.Delay(500);
            string after = await StateAsync();
            Console.WriteLine($"After:  CPU is {after}");
            Console.WriteLine(after.StartsWith("RUN") ? "RESULT: no STOP (CPU stayed in RUN)" : "RESULT: *** CPU LEFT RUN *** -> " + after);
            return 0;
        }

        // Map: probe every code point (PG session so the simulator accepts the probe jobs) and list the ones
        // the store-based model marks dangerous (before a parameterless FC call).
        // simulator only (host checked above): lift the fail-closed defaults that protect real CPUs
        MonitorSafety.RefuseProbing = false;
        MonitorSafety.RefuseParameterlessFcCalls = false;
        CodePointProber.SafeConnectionFactory = OpenAsync;
        CodePointProber.TreatSimCodeInvalid = true;   // simulator returns 0x…8081 for an invalid code point
        string cache = Path.Combine(Path.GetTempPath(), "OpenPEData", "simprobe", string.Join("_", host.Split(Path.GetInvalidFileNameChars())));
        var mon = await BlockMonitor.PrepareAsync(client, src, cache, new Progress<string>(Console.WriteLine));
        Console.WriteLine($"{type}{number} \"{blk.Name}\": {src.Networks.Count} networks, {mon.MappingInfo}");
        Console.WriteLine("Code points: " + string.Join(" ", mon.CodePoints.Select(c => c.ToString("X"))));
        Console.WriteLine("Dangerous (before parameterless FC call): " +
            (mon.DangerousCodePoints.Count == 0 ? "none" : string.Join(" ", mon.DangerousCodePoints.Select(c => "0x" + c.ToString("X")))));
        Console.WriteLine($"CPU is {(await client.ReadCpuStatusAsync()).OperatingState} after probing.");
        return 0;
    }

    /// <summary>
    /// <c>--seq</c>: a scripted series of single watch job requests. Steps, comma separated, addresses
    /// in hex, a range <c>240-233</c> runs downwards (or upwards) one address at a time:
    /// <list type="bullet">
    /// <item><c>c&lt;cp&gt;</c> create only, as the safe determination of code points does: an unstarted job on the probe
    /// connection; after a valid point the connection is closed and a new one opened.</item>
    /// <item><c>k&lt;cp&gt;</c> create only and keep the connection (the job stays).</item>
    /// <item><c>d&lt;cp&gt;</c> create, then DeleteObject of the unstarted job, same connection.</item>
    /// <item><c>f&lt;cp&gt;</c> full lifecycle on one connection: create, subscribe, start, delete subscription, delete job.</item>
    /// <item><c>w&lt;ms&gt;</c> wait (decimal milliseconds).</item>
    /// <item><c>s</c> read the operating state (on a connection of its own).</item>
    /// </list>
    /// Every request is logged with a timestamp BEFORE it is sent, then its result. The operating state is read at
    /// the end, 6 s after the last step (a crash shows a few seconds after the request).
    /// </summary>
    private static async Task<int> RunSequenceAsync(string seq, string? logFile, string host, string type, int number, string fw,
        WatchBlockRef block, Func<Task<S7CommPlusClient>> open, Func<Task<string>> state)
    {
        void Log(string line)
        {
            line = $"{DateTime.Now:HH:mm:ss.fff} {line}";
            Console.WriteLine(line);
            if (logFile is not null) File.AppendAllText(logFile, line + Environment.NewLine);
        }
        Log($"# simprobe {host} {type} {number} --seq {seq}   (firmware {fw}, {DateTime.Now:yyyy-MM-dd})");
        Log($"state before: {await state()}");
        S7CommPlusClient? pc = null;
        string? firstFailure = null;
        int jobNo = Random.Shared.Next(200);
        try
        {
            foreach (string raw in seq.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                char op = raw[0];
                string arg = raw[1..];
                if (op == 'w') { Log($"wait {arg} ms"); await Task.Delay(int.Parse(arg)); continue; }
                if (op == 's') { Log($"state: {await state()}"); continue; }
                if (op is not ('c' or 'k' or 'd' or 'f')) throw new ArgumentException($"unknown step '{raw}'");
                var addrs = new List<uint>();
                if (arg.Contains('-'))
                {
                    uint a = Convert.ToUInt32(arg.Split('-')[0], 16), b = Convert.ToUInt32(arg.Split('-')[1], 16);
                    for (long x = a; a >= b ? x >= b : x <= b; x += a >= b ? -1 : 1) addrs.Add((uint)x);
                }
                else addrs.Add(Convert.ToUInt32(arg, 16));
                foreach (uint cp in addrs)
                {
                    var wb = new WatchJobBuilder();
                    wb.AddTrigger(cp);
                    var layout = wb.Build();
                    byte[] bref = block.Encode((byte)(++jobNo % 250 + 1), (uint)Random.Shared.Next() | 0x01000000u);
                    try
                    {
                        pc ??= await open();
                        Log($"{op} 0x{cp:X}: create");
                        uint job;
                        try { job = await pc.CreateWatchJobAsync("TisWatchJob_Probe", layout.Definition, bref); }
                        catch (S7ReturnCodeException e) { Log($"  rejected 0x{e.ReturnValue & 0xFFFF:X4}"); continue; }
                        Log($"  valid (job 0x{job:X})");
                        switch (op)
                        {
                            case 'c': pc.Dispose(); pc = null; Log("  connection closed"); break;
                            case 'k': break;
                            case 'd': Log($"  delete job: 0x{await pc.DeleteObjectAsync(job):X}"); break;
                            case 'f':
                                var (sub, rf) = await pc.SubscribeWatchJobAsync(job, "WatchJob_Probe");
                                Log("  subscribed");
                                Log($"  started: 0x{await pc.StartWatchJobAsync(job, rf):X}");
                                Log($"  delete subscription: 0x{await pc.DeleteObjectAsync(sub):X}");
                                Log($"  delete job: 0x{await pc.DeleteObjectAsync(job):X}");
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"  FAILED at 0x{cp:X}: {ex.GetType().Name}: {ex.Message}");
                        firstFailure = $"0x{cp:X}";
                        try { pc?.Dispose(); } catch { }
                        pc = null;
                        break;
                    }
                }
                if (firstFailure is not null) break;
            }
        }
        finally { try { pc?.Dispose(); } catch { } }
        // A crash shows a few seconds after the request, and a self-healing simulator host is back in RUN some
        // seconds later: watch the state for 12 s and report every change.
        Log("watching the operating state for 12 s");
        string last = "RUN", after = "RUN"; bool leftRun = false;
        for (int n = 0; n < 40; n++)
        {
            await Task.Delay(300);
            after = await state();
            if (!after.StartsWith("RUN")) leftRun = true;
            if (after != last) { Log($"state {last} -> {after}"); last = after; }
        }
        Log($"state after: {after}");
        Log(!leftRun && firstFailure is null
            ? "RESULT: no crash (CPU stayed in RUN)"
            : "RESULT: *** CRASH / CPU LEFT RUN ***" + (firstFailure is null ? "" : $", connection lost at {firstFailure}"));
        return 0;
    }
}
