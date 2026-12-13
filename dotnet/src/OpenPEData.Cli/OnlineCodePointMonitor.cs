using OpenPEData.Online;
using OpenPEData.Online.Monitoring;

namespace OpenPEData.Cli;

/// <summary>
/// monitor &lt;host&gt; &lt;OB|FC|FB&gt; &lt;nr&gt; [--samples n] [--nw from-to] [--cps] [--reprobe]
/// Program status of a block like "Monitoring on" in TIA Portal: power flow of every contact/branch
/// (LAD/FBD) and the values per statement (SCL).
/// </summary>
static class OnlineCodePointMonitor
{
    /// <summary>Ctrl+C: stop waiting for samples; the watch job is then deleted and the session closed regularly.</summary>
    private static readonly CancellationTokenSource Abort = new();

    public static async Task<int> RunAsync(string[] args)
    {
        Console.CancelKeyPress += (_, e) => { if (!Abort.IsCancellationRequested) { e.Cancel = true; Abort.Cancel(); } };
        try { return await RunCoreAsync(args); }
        catch (MonitorSafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 5; }
    }

    private static async Task<int> RunCoreAsync(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: monitor <OB|FC|FB> <nr> [--samples n] [--nw from-to] [--cps] [--reprobe] [--trace] [--map] [--no-callers] [--timeout s] [--instance FB_Top_DB.o2.ia] [--idb <db>] [--path OB1@1B2,FB8@52] [--unverified-positions] [--no-probe] [--seed-cps <file> (simulator only)]");
            return 2;
        }
        string host = args[1], type = args[2].ToUpperInvariant();
        int number = int.Parse(args[3]);
        int samples = 3, from = 1, to = int.MaxValue;
        bool showCps = false, reprobe = false, trace = false, callers = true, map = false, unverifiedPositions = false, noProbe = false;
        byte[]? cond = null;
        string? pathArg = null, instArg = null; int idb = 0; double timeoutS = 5;
        for (int i = 4; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--samples": samples = int.Parse(args[++i]); break;
                case "--nw":
                    var p = args[++i].Split('-');
                    from = int.Parse(p[0]);
                    to = p.Length > 1 && p[1].Length > 0 ? int.Parse(p[1]) : from;
                    break;
                case "--cps": showCps = true; break;
                case "--reprobe": reprobe = true; break;
                case "--trace": trace = true; break;
                case "--map": map = true; break;
                case "--cond-hex": cond = Convert.FromHexString(args[++i]); break;
                case "--path": pathArg = args[++i]; break;
                case "--idb": idb = int.Parse(args[++i]); break;
                case "--timeout": timeoutS = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--instance": instArg = args[++i]; break;
                case "--no-callers": callers = false; break;
                case "--unverified-positions": unverifiedPositions = true; break;
                case "--no-probe": noProbe = true; break;   // only narrows: cached code points or refused
            }
        }

        var decomp = OnlineTools.Dictionaries;
        using var client = new S7CommPlusClient();
        await client.ConnectAsync(host);
        // the simulator accepts watch jobs only from a session registered as programming device
        bool simPg = MonitorSafety.IsSimulatorHost(host);
        if (simPg) await client.CreateSessionAsPgAsync(); else await client.CreateSessionAsync();
        await client.SessionSetupAsync();
        var allBlocks = await client.ListBlocksAsync();
        // Top priority: never stop the CPU. Only what is verified as safe is used (MonitorSafety allowlist):
        // verified firmware, allowed trigger kinds, exact code point model. Code points are probed without
        // starting jobs unless fast probing is allowed on verified firmware V3 or later.
        var cpu = await client.ReadCpuStatusAsync();
        var fw = cpu.Firmware ?? "";
        var simEvidence = await SimulatorEvidence.ForCheckAsync(client, host, cpu);
        try { MonitorSafety.CheckCpu(cpu.OrderNumber, fw, simEvidence); }
        catch (MonitorSafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 5; }
        MonitorSafety.RefuseParameterlessFcCalls = MonitorSafety.HasBeforeCallStop(fw);
        // --no-probe: never request a code point that is not already known for this exact block version (real CPUs)
        MonitorSafety.RefuseProbing = MonitorSafety.HasBeforeCallStop(fw) || noProbe;
        CodePointProber.AllowStartedProbeJobs = MonitorSafety.FastProbeAllowed(fw);
        if (!MonitorSafety.FastProbeAllowed(fw))
        {
            Console.WriteLine($"Firmware {fw}: code points are probed without starting jobs (one connection per valid point)");
            CodePointProber.SafeConnectionFactory = async () =>
            {
                var pc = new S7CommPlusClient();
                await pc.ConnectAsync(host);
                if (simPg) await pc.CreateSessionAsPgAsync(); else await pc.CreateSessionAsync();
                await pc.SessionSetupAsync();
                return pc;
            };
        }
        var blk = allBlocks.FirstOrDefault(b => b.Type == type && b.Number == number);
        if (blk is null) { Console.Error.WriteLine($"{type}{number} not found in the CPU"); return 1; }

        var src = await BlockSource.LoadAsync(client, blk, decomp);
        if (idb > 0)
        {
            var db = allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Number == idb)
                     ?? throw new ArgumentException($"DB{idb} not found");
            cond = CallCondition.InstanceDb(idb, await BlockSource.ReadTimestampAsync(client, db));
        }
        if (pathArg is not null)
        {
            // outermost first on the command line (as TIA shows it), the condition wants the direct caller first
            var frames = new List<CallFrame>();
            foreach (var part in pathArg.Split(',', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                var m = System.Text.RegularExpressions.Regex.Match(part.Trim(), @"^(OB|FB|FC)(\d+)@([0-9A-Fa-f]+)$");
                if (!m.Success) throw new ArgumentException($"bad path element '{part}' (expected e.g. FB8@52)");
                var cb = allBlocks.FirstOrDefault(b => b.Type == m.Groups[1].Value && b.Number == int.Parse(m.Groups[2].Value))
                         ?? throw new ArgumentException($"{part}: block not found");
                ulong cts = await BlockSource.ReadTimestampAsync(client, cb);
                frames.Add(new CallFrame(new WatchBlockRef(WatchBlockRef.TypeCode(cb.Type), cb.Number, cts), Convert.ToUInt32(m.Groups[3].Value, 16)));
            }
            cond = CallCondition.CallPath(frames);
        }
        if (instArg is not null)
        {
            var resolver = new InstancePathResolver(client, decomp, allBlocks, OnlineTools.Cache(host), new Progress<string>(Console.WriteLine));
            var frames = await resolver.ResolveAsync(blk, instArg);
            Console.WriteLine("Call path: " + string.Join(" -> ", frames.AsEnumerable().Reverse().Select(f =>
                $"{(f.Caller.BlockType == 1 ? "OB" : f.Caller.BlockType == 2 ? "FC" : "FB")}{f.Caller.Number}@{f.ReturnCodePoint:X}")) + $" -> {type}{number}");
            cond = CallCondition.CallPath(frames);
        }
        if (GraphMonitor.IsGraph(src))
        {
            // GRAPH: like TIA, one job at code point 0 with the instance's step/transition members
            (int, ulong)? hdb = null;
            var gdb = idb > 0 ? allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Number == idb)
                : instArg is not null && !instArg.Contains('.') ? allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Name == instArg)
                : instArg is null ? allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Name == blk.Name + "_DB") : null;
            if (gdb is not null)
            {
                ulong dts = await BlockSource.ReadTimestampAsync(client, gdb);
                hdb = (gdb.Number, dts);
                cond ??= CallCondition.InstanceDb(gdb.Number, dts);
                Console.WriteLine($"Instance: DB{gdb.Number} {gdb.Name}");
            }
            var gm = new GraphMonitor(src);
            var gl = gm.BuildJob(hdb);
            try { MonitorSafety.CheckGraphLayout(gl); }
            catch (MonitorSafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 5; }
            if (trace)
            {
                Console.WriteLine("job: " + Convert.ToHexString(gl.Definition));
                Console.WriteLine("ref: " + Convert.ToHexString((gm.WatchRef with { Condition = cond }).Encode(1, 0)));
            }
            Console.WriteLine($"{type}{number} \"{blk.Name}\": GRAPH sequence, watch job: {gl.Operands.Count} operands at code point 0");
            var (gs, gfirst) = await WatchSession.StartAndReadAsync(client, gm.WatchRef with { Condition = cond }, gl, TimeSpan.FromSeconds(timeoutS), abort: Abort.Token);
            await using var _gs = gs;
            for (int i = 0; i < samples; i++)
            {
                var smp = i == 0 ? gfirst : await gs.ReadSampleAsync(TimeSpan.FromSeconds(timeoutS), Abort.Token);
                if (smp is null) return NoSample(timeoutS);
                Console.WriteLine($"---- Sample {i + 1} ({DateTime.Now:HH:mm:ss.fff})");
                Console.Write(GraphMonitor.Render(gm.Evaluate(smp), gm.PositionNotes()));
            }
            return 0;
        }
        if (cond is not null) Console.WriteLine("Call condition: " + Convert.ToHexString(cond));
        if (type == "FC" && callers)
        {
            var res = await CallSiteResolver.ResolveAsync(client, decomp, allBlocks, src);
            CallSiteResolver.Apply(src, res);
            foreach (var r in res) Console.WriteLine($"Parameter #{r.Parameter} = {r.ActualName} (call sites: {r.CallSites})");
        }
        // per CPU: never reuse code points probed on another CPU (the code differs per CPU type/firmware)
        string cache = OnlineTools.Cache(host);
        if (reprobe && MonitorSafety.RefuseProbing)
            throw new MonitorSafetyException("--reprobe is refused on this firmware: probing is not allowed.");
        if (reprobe)
            foreach (var f in Directory.Exists(cache) ? Directory.GetFiles(cache, $"{type}{number}_*.cps") : Array.Empty<string>())
                File.Delete(f);
        // --seed-cps <file>: code points measured elsewhere for exactly this block version (a sweep in the
        // simulator). Simulator only: a real CPU's cache is never seeded from a file.
        int si = Array.IndexOf(args, "--seed-cps");
        if (si >= 0 && si + 1 < args.Length)
        {
            if (!MonitorSafety.IsSimulatorHost(host))
            {
                Console.Error.WriteLine("REFUSED: --seed-cps is accepted only for the PLCSIM adapter range, never for a real CPU.");
                return 5;
            }
            Directory.CreateDirectory(cache);
            File.Copy(args[si + 1], Path.Combine(cache, $"{type}{number}_{src.Timestamp2529:X16}_{src.CodeSize:X}.cps"), true);
        }
        var mon = await BlockMonitor.PrepareAsync(client, src, cache, new Progress<string>(Console.WriteLine));
        Console.WriteLine($"{type}{number} \"{blk.Name}\": {src.Networks.Count} networks, {mon.MappingInfo}");
        if (showCps) Console.WriteLine("Code points: " + string.Join(" ", mon.CodePoints.Select(c => c.ToString("X"))));
        // Which statement or rung a code point belongs to is verified against TIA only
        // for the block versions in VerifiedBlocks and for blocks built only from the verified construct
        // vocabulary (PositionCoverage) whose code point count the model predicts exactly. Every other block is
        // refused: the model is unverified there. The override --unverified-positions only works on the simulator.
        var positions = MonitorSafety.CheckPositions(src, mon, fw);
        if (!positions.Verified)
        {
            string why = "the positions of the measuring points are NOT verified for this block version (" + positions.Reason +
                         "). Values and 'executed' marks may be shown on the wrong statement or rung.";
            if (!unverifiedPositions)
            {
                Console.Error.WriteLine($"REFUSED: {type}{number}: {why} Use --unverified-positions to see it anyway (simulator only).");
                return 5;
            }
            if (!MonitorSafety.IsSimulatorHost(host))
            {
                Console.Error.WriteLine($"REFUSED: {type}{number}: {why} --unverified-positions is accepted only for the PLCSIM adapter range, never for a real CPU.");
                return 5;
            }
            Console.WriteLine($"WARNING: {type}{number}: {why}");
        }
        else Console.WriteLine($"Positions: {positions.Reason}");

        if (map)
        {
            // code point assignment only (network starts, SCL statement points), no watch job
            Console.WriteLine($"Parameterless FC calls (dangerous slots on V2.x): {mon.DangerousSlots.Count}; FB calls without parameters (refused on V2.x): {mon.ParameterlessFbCalls}");
            Console.Write(mon.DescribeMapping());
            return 0;
        }
        if (trace)
        {
            // every code point as a trigger, no operands: shows which points execute (and their RLO bit);
            // more than 50 points (CPU limit per job) are sampled in several jobs one after another
            if (!mon.MappingExact) { Console.Error.WriteLine("REFUSED: the code point model of this block is not exact."); return 5; }
            var points = mon.CodePoints.Where(cp => mon.CodePointKinds.TryGetValue(cp, out var k) && MonitorSafety.AllowedTriggerKinds.Contains(k)).ToList();
            var layouts = points.Chunk(BlockMonitor.MaxTriggersPerJob).Select(ch =>
            {
                var tb = new WatchJobBuilder();
                foreach (var cp in ch) tb.AddTrigger(cp);
                return tb.Build();
            }).ToList();
            try { foreach (var l in layouts) MonitorSafety.CheckLayout(mon, l); }
            catch (MonitorSafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 5; }
            for (int i = 0; i < samples; i++)
            {
                var line = new List<string>();
                foreach (var tl in layouts)
                {
                    var (ts, smp) = await WatchSession.StartAndReadAsync(client, src.WatchRef with { Condition = cond }, tl, TimeSpan.FromSeconds(timeoutS), abort: Abort.Token);
                    await using var _ts = ts;
                    if (smp is null) return NoSample(timeoutS);
                    line.AddRange(tl.Triggers.Select(t =>
                        $"{t.CodePoint:X}:{(smp.Triggers[t.Index].Executed ? (smp.Triggers[t.Index].Rlo ? "1" : "0") + "/" + smp.Triggers[t.Index].Counter : "-")}"));
                }
                Console.WriteLine(string.Join(" ", line));
            }
            return 0;
        }
        var jobs = mon.BuildJobs(from, to);
        try { foreach (var j in jobs) MonitorSafety.CheckLayout(mon, j); }
        catch (MonitorSafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 5; }
        Console.WriteLine($"Watch job{(jobs.Count > 1 ? $"s: {jobs.Count} (sampled one after another, the CPU runs one job per block)" : "")}: " +
                          $"{jobs.Sum(j => j.Triggers.Count)} code points, {jobs.Sum(j => j.Operands.Count)} operands");
        if (jobs.Count == 1)
        {
            var (session, first) = await WatchSession.StartAndReadAsync(client, src.WatchRef with { Condition = cond }, jobs[0], TimeSpan.FromSeconds(timeoutS), abort: Abort.Token);
            await using var _session = session;
            for (int i = 0; i < samples; i++)
            {
                var sample = i == 0 ? first : await session.ReadSampleAsync(TimeSpan.FromSeconds(timeoutS), Abort.Token);
                if (sample is null) return NoSample(timeoutS);
                Console.WriteLine($"---- Sample {i + 1} ({DateTime.Now:HH:mm:ss.fff})");
                Console.Write(BlockMonitor.Render(mon.Evaluate(sample, from, to)));
            }
        }
        else
        {
            for (int i = 0; i < samples; i++)
            {
                var parts = new List<WatchSample>();
                foreach (var job in jobs)
                {
                    var (session, part) = await WatchSession.StartAndReadAsync(client, src.WatchRef with { Condition = cond }, job, TimeSpan.FromSeconds(timeoutS), abort: Abort.Token);
                    await using var _session = session;
                    if (part is null) return NoSample(timeoutS);
                    parts.Add(part);
                }
                Console.WriteLine($"---- Sample {i + 1} ({DateTime.Now:HH:mm:ss.fff}, {jobs.Count} jobs)");
                Console.Write(BlockMonitor.Render(mon.Evaluate(parts, from, to)));
            }
        }
        return 0;
    }

    /// <summary>
    /// No sample in time (the block or the selected instance is not executed) or Ctrl+C. On return the watch job
    /// and its subscription are deleted (WatchSession.DisposeAsync) and the session is closed in the regular way
    /// (S7CommPlusClient.Dispose) before the connection is dropped.
    /// </summary>
    private static int NoSample(double timeoutS)
    {
        if (Abort.IsCancellationRequested)
        {
            Console.Error.WriteLine("Stopped (Ctrl+C): watch job deleted, session closed.");
            return 130;
        }
        Console.Error.WriteLine($"No sample within {timeoutS:0.#} s: the block (or the selected instance) is not executed. " +
                                "Watch job deleted, session closed.");
        return 4;
    }
}
