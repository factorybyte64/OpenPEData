using System.Xml.Linq;
using OpenPEData.Online;
using OpenPEData.Online.Blocks;
using OpenPEData.Online.Monitoring;

namespace OpenPEData.Cli;

/// <summary>
/// dimonitor &lt;OB|FC|FB&gt; &lt;nr&gt; [--samples n] [--timeout s] [--trace] ...
/// Program status from the compiler debug information the CPU holds for a block: triggers and operands come from that
/// information, no code points are determined. Prints every debug value with its code point, location, executed mark,
/// status and raw value. A real CPU needs --real-readonly.
/// </summary>
static class OnlineDebugInfoMonitor
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("usage: dimonitor <OB|FC|FB> <nr> [--samples n] [--timeout s] [--trace] [--elements] [--structs [--idb n]] [--db n | --path FB8@32,OB1@658 | --instance DB.member | --calls | --call n] [--save-debuginfo file]   (PLCSIM only)");
            return 2;
        }
        string host = args[1], type = args[2].ToUpperInvariant();
        int number = int.Parse(args[3]), samples = 1;
        double timeoutS = 5;
        bool v2DiTriggers = false;
        bool trace = false, real = false, modelGate = false, planOnly = false, elements = false, structs = false;
        int? idb = null, condDb = null;
        string? callPath = null, instancePath = null;
        bool listCalls = false;
        int? callIndex = null;
        for (int i = 4; i < args.Length; i++)
            switch (args[i])
            {
                case "--samples": samples = int.Parse(args[++i]); break;
                case "--timeout": timeoutS = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--trace": trace = true; break;
                case "--real-readonly": real = true; break;
                case "--model-gate": modelGate = true; break;
                // firmware V2.x without the code point model gate: only the trigger points of the debug information
                // itself, never an operand address. A real CPU only with the release of its owner for this mode.
                case "--v2-di-triggers": v2DiTriggers = true; break;
                case "--plan-only": planOnly = true; break;   // build and print the jobs, send nothing
                case "--elements": elements = true; break;    // print the value of every editor element (calculators included)
                case "--structs": structs = true; break;      // expand structs into members, like TIA's "Monitor value" tab
                case "--idb": idb = int.Parse(args[++i]); break;   // instance DB for structs reached through the instance pointer
                // call environment: only record with this instance DB, or along this call path
                // "FB8@32,OB1@658" (direct caller first; the return code points are the callers' DebugInfo
                // CallPathTrigger sacs)
                case "--db": condDb = int.Parse(args[++i]); break;
                case "--path": callPath = args[++i]; break;
                // instance path like TIA's call environment: "FL_FbSt_DB" (instance DB) or "FL_FbStOuter_DB.inner"
                // (call path resolved from the callers' DebugInfo and IntRefData, no probing)
                case "--instance": instancePath = args[++i]; break;
                // TIA's call environment for a block with several call sites (an FC called twice, an FB type with several
                // instances): --calls lists every call path from an OB, --call n monitors only the n-th
                case "--calls": listCalls = true; break;
                case "--call": callIndex = int.Parse(args[++i]); break;
                case "--save-debuginfo": i++; break;   // write the decoded debug information of the block to this file
                case "--pw-file": i++; break;
            }
        bool sim = MonitorSafety.IsSimulatorHost(host);
        if (!sim && !real)
        {
            Console.Error.WriteLine("REFUSED: dimonitor runs on the PLCSIM adapter range (169.254.0.0/16); a real CPU needs " +
                                    "--real-readonly, given only with the release of the owner of that CPU.");
            return 5;
        }
        if (!sim && MonitorSafety.AllowUnverifiedFirmware)
        {
            Console.Error.WriteLine("REFUSED: unverified firmware is allowed; that is for simulators only.");
            return 5;
        }

        var decomp = OnlineTools.Dictionaries;
        using var client = new S7CommPlusClient();
        await client.ConnectAsync(host);
        if (sim) await client.CreateSessionAsPgAsync();   // the simulator accepts watch jobs only from a PG session
        else await client.CreateSessionAsync();
        await client.SessionSetupAsync();
        // --pw-file f: legitimate with the password in the first line of f (never printed), for a CPU whose protection
        // level hides the program from anonymous clients (HMI access: no debug information without the password)
        int pwi = Array.IndexOf(args, "--pw-file");
        if (pwi >= 0 && pwi + 1 < args.Length)
            Console.WriteLine($"Legitimation ({await client.LegitimateAutoAsync(File.ReadAllLines(args[pwi + 1])[0])}) OK");
        var cpu = await client.ReadCpuStatusAsync();
        // S7-1200 1211C V4.7: the family is not verified, but the watch jobs of this CPU type are known. Only this
        // order number and firmware, only read-only on request.
        bool s71200 = cpu.OrderNumber is { } on && on.Replace(" ", "").StartsWith("6ES7211-1AE40", StringComparison.Ordinal) &&
                      MonitorSafety.FirmwareKey(cpu.Firmware) == "4.7";
        var simEvidence = await SimulatorEvidence.ForCheckAsync(client, host, cpu);
        try { if (!(real && s71200)) MonitorSafety.CheckCpu(cpu.OrderNumber, cpu.Firmware, simEvidence); }
        catch (MonitorSafetyException e) when (planOnly) { Console.WriteLine("(plan only, no job is sent) " + e.Message); }
        catch (MonitorSafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return 5; }
        Console.WriteLine($"CPU {cpu.OrderNumber} firmware {cpu.Firmware}, state {cpu.OperatingState}{(sim ? " (simulator)" : " (REAL CPU, read-only watch jobs)")}");
        if (!sim && !string.Equals(cpu.OperatingState?.ToString(), "RUN", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("REFUSED: the real CPU is not in RUN; nothing is sent.");
            return 5;
        }
        MonitorSafety.AllowCapturedForms = true;
        var all = await client.ListBlocksAsync();
        var blk = all.FirstOrDefault(b => b.Type == type && b.Number == number);
        if (blk is null) { Console.Error.WriteLine($"{type}{number} not found in the CPU"); return 1; }
        var src = await BlockSourceReader.ReadAsync(client, blk, all, decomp);
        // The CPU serves the debug information of a know-how protected block in clear (its code stays encrypted). It is
        // monitored and the output says so. Nothing is decrypted.
        if (src.IsKnowHowProtected)
            Console.WriteLine($"NOTE: {type}{number} is know-how protected: values from the CPU's debug information, no source.");
        if (src.DebugInfoXml is not { } xml) { Console.Error.WriteLine($"{type}{number}: the CPU serves no debug information"); return 1; }
        var watchRef = new WatchBlockRef(WatchBlockRef.TypeCode(type), number,
            await OpenPEData.Online.Monitoring.BlockSource.ReadTimestampAsync(client, blk)) { OmitTimestamp = s71200 };
        if (listCalls || callIndex is not null)
        {
            var envs = CallEnvironments.FromCpu(client, decomp, all);
            var list = await envs.ListAsync(blk);
            if (listCalls || callIndex < 1 || callIndex > list.Count)
            {
                Console.WriteLine($"{type}{number} \"{blk.Name}\": {list.Count} call environment(s){(envs.Truncated ? $" (cut at {CallEnvironments.MaxPaths})" : "")}");
                for (int k = 0; k < list.Count; k++)
                    Console.WriteLine($"  {k + 1,3}  {list[k].Label}    --path {list[k].Spec}{(list[k].InstancePath is { } ipath ? $"  (instance {ipath})" : "")}");
                if (listCalls) return 0;
                Console.Error.WriteLine($"--call {callIndex}: choose 1..{list.Count}"); return 2;
            }
            var env = list[callIndex!.Value - 1];
            Console.WriteLine($"Call environment {callIndex}: {env.Label} (--path {env.Spec})");
            watchRef = watchRef with { Condition = CallCondition.CallPath(env.Frames) };
        }
        else if (instancePath is not null)
        {
            var ip = instancePath.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (ip.Length == 1)
            {
                var ib = all.FirstOrDefault(b => b.Type == "DB" && (b.Name == ip[0].Trim('"') || $"DB{b.Number}" == ip[0].ToUpperInvariant()));
                if (ib is null) { Console.Error.WriteLine($"instance DB '{ip[0]}' not found"); return 1; }
                condDb = ib.Number;
            }
            else
            {
                try
                {
                    var frames = await new DebugInfoPathResolver(client, decomp, all).ResolveAsync(blk, instancePath);
                    Console.WriteLine($"Call path {instancePath}: " + string.Join(" <- ", frames.Select(f =>
                        $"{(f.Caller.BlockType == WatchBlockRef.Ob ? "OB" : f.Caller.BlockType == WatchBlockRef.Fc ? "FC" : "FB")}{f.Caller.Number}@{f.ReturnCodePoint}")));
                    watchRef = watchRef with { Condition = CallCondition.CallPath(frames) };
                }
                catch (Exception e) when (e is ArgumentException or NotSupportedException)
                {
                    Console.Error.WriteLine($"--instance {instancePath}: {e.Message}"); return 1;
                }
            }
        }
        if (watchRef.Condition is not null) { }
        else if (condDb is { } cdb)
        {
            var dbBlk = all.FirstOrDefault(b => b.Type == "DB" && b.Number == cdb);
            if (dbBlk is null) { Console.Error.WriteLine($"DB{cdb} not found"); return 1; }
            watchRef = watchRef with { Condition = CallCondition.InstanceDb(cdb, await OpenPEData.Online.Monitoring.BlockSource.ReadTimestampAsync(client, dbBlk)) };
        }
        else if (callPath is not null)
        {
            var frames = new List<CallFrame>();
            foreach (var f in callPath.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var m = System.Text.RegularExpressions.Regex.Match(f.Trim(), "^(OB|FC|FB)(\\d+)@(0x[0-9A-Fa-f]+|\\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!m.Success) { Console.Error.WriteLine($"--path: bad frame '{f}' (expected FB8@32)"); return 2; }
                string ct = m.Groups[1].Value.ToUpperInvariant(); int cn = int.Parse(m.Groups[2].Value);
                var cb = all.FirstOrDefault(b => b.Type == ct && b.Number == cn);
                if (cb is null) { Console.Error.WriteLine($"{ct}{cn} not found"); return 1; }
                string v = m.Groups[3].Value;
                uint cp = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt32(v[2..], 16) : uint.Parse(v);
                frames.Add(new CallFrame(new WatchBlockRef(WatchBlockRef.TypeCode(ct), cn,
                    await OpenPEData.Online.Monitoring.BlockSource.ReadTimestampAsync(client, cb)), cp));
            }
            watchRef = watchRef with { Condition = CallCondition.CallPath(frames) };
        }

        int dd = Array.IndexOf(args, "--save-debuginfo");
        if (dd >= 0 && dd + 1 < args.Length) { File.WriteAllText(args[dd + 1], xml); foreach (var a in src.Attributes.Where(a => a.Xml is not null && a.Id != 2589)) File.WriteAllText($"{args[dd + 1]}.{a.Id}{a.Suffix}.xml", a.Xml); Console.WriteLine($"DebugInfo saved: {args[dd + 1]}"); }
        var diw = DebugInfoWatch.Parse(xml);
        if (structs) await ExpandStructsAsync(client, diw, all, idb, type == "FB" ? src.Xml("2544") : null);
        var plan = diw.Plan;
        var skipped = diw.Skipped;
        // Firmware V2.x (known STOPs at before-FC-call and SCL call points): every trigger
        // must also be a code point cached for this exact block version whose kind the model allows (no probing).
        BlockMonitor? gate = null;
        if (v2DiTriggers && !modelGate)
            Console.WriteLine("V2.x gate off (--v2-di-triggers): only the debug information's trigger points are used.");
        else if ((!sim && MonitorSafety.HasBeforeCallStop(cpu.Firmware)) || modelGate)
        {
            MonitorSafety.RefuseParameterlessFcCalls = MonitorSafety.HasBeforeCallStop(cpu.Firmware);
            MonitorSafety.RefuseProbing = true;
            var msrc = await OpenPEData.Online.Monitoring.BlockSource.LoadAsync(client, blk, decomp);
            gate = await BlockMonitor.PrepareAsync(client, msrc, OnlineTools.Cache(host), new Progress<string>(Console.WriteLine));
            if (!gate.MappingExact) { Console.Error.WriteLine("REFUSED: the code point model of this block is not exact (" + gate.MappingInfo + ")."); return 5; }
            var known = gate.CodePoints.ToHashSet();
            var dropped = plan.Where(p => !known.Contains(p.Sac) || !gate.CodePointKinds.TryGetValue(p.Sac, out var k) ||
                                          !MonitorSafety.AllowedTriggerKinds.Contains(k)).ToList();
            foreach (var d in dropped)
                Console.WriteLine($"Model gate: trigger 0x{d.Sac:X} dropped (" +
                                  (known.Contains(d.Sac) ? "kind " + (gate.CodePointKinds.TryGetValue(d.Sac, out var k2) ? k2 : "unknown") : "not a cached code point") +
                                  $"), {d.Values.Count} value(s) not shown");
            plan = plan.Except(dropped).ToList();
        }
        Console.WriteLine($"{type}{number} \"{blk.Name}\": {plan.Sum(p => p.Values.Count)} encodable debug values at {plan.Count} code points, " +
                          $"{skipped.Count} not encodable ({string.Join(", ", skipped.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}"))})");

        // TIA splits large blocks into several jobs; at most 50 triggers and 64 operands per job here
        var jobs = diw.BuildJobs(plan);
        foreach (var l in jobs)
        {
            if (gate is not null) MonitorSafety.CheckLayout(gate, l);
            foreach (var o in l.Operands)
                if (!MonitorSafety.IsKnownOperandForm(o.Address.Bytes) && !MonitorSafety.IsCapturedTiaForm(o.Address.Bytes))
                    throw new MonitorSafetyException($"operand {Convert.ToHexString(o.Address.Bytes)} is not a captured TIA form");
        }

        if (planOnly)
        {
            foreach (var layout in jobs) Console.WriteLine("job: " + Convert.ToHexString(layout.Definition));
            Console.WriteLine("ref: " + Convert.ToHexString(watchRef.Encode(1, 0)));
            return 0;
        }
        int valid = 0, total = 0, executed = 0;
        for (int s = 0; s < samples; s++)
        {
            Console.WriteLine($"---- Sample {s + 1} ({DateTime.Now:HH:mm:ss.fff}, {jobs.Count} job(s))");
            var got = new List<(WatchJobLayout, WatchSample)>();
            foreach (var layout in jobs)
            {
                if (trace) Console.WriteLine("job: " + Convert.ToHexString(layout.Definition));
                var (session, smp) = await WatchSession.StartAndReadAsync(client, watchRef, layout, TimeSpan.FromSeconds(timeoutS));
                await using var _s = session;
                if (!sim && !string.Equals((await client.ReadCpuStatusAsync()).OperatingState?.ToString(), "RUN", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("ABORT: the real CPU left RUN.");
                    return 6;
                }
                if (smp is null) { Console.Error.WriteLine($"No sample within {timeoutS:0.#} s (block not executed?)"); return 4; }
                got.Add((layout, smp));
                foreach (var t in layout.Triggers)
                {
                    var st = smp.Triggers[t.Index];
                    if (st.Executed) executed++;
                    Console.WriteLine($"  0x{t.CodePoint:X4} {(st.Executed ? (st.Rlo ? "RLO=1" : "RLO=0") : "not reached")}");
                    foreach (var ov in smp.Operands.Where(o => o.Slot.TriggerIndex == t.Index))
                    {
                        var v = (DebugWatchValue)ov.Slot.Tag!;
                        total++;
                        if (ov.IsValid) valid++;
                        Console.WriteLine($"      {v.Address.Text,-40} {Convert.ToHexString(v.Address.Bytes),-12} " +
                                          $"status {ov.Status:X2} {(ov.IsValid ? Convert.ToHexString(ov.Raw) : "")}");
                    }
                }
            }
            if (elements)
            {
                // box / operand / wire from the LAD/FBD network source: the same value sits on an operand and its wire
                var kinds = EditorElements.Read(src.Attributes.Where(a => a.Id == 2533 && a.Xml is not null).Select(a => a.Xml!));
                foreach (var ev in diw.Evaluate(got).OrderBy(e => e.Network).ThenBy(e => int.TryParse(e.ElementId, out int u) ? u : 0))
                {
                    string kind = kinds.TryGetValue((ev.Network, ev.ElementId), out var k) ? $"{k.Kind} {k.Detail}".Trim() : "";
                    Console.WriteLine($"  NW cu{ev.Network,-3} uid {ev.ElementId,-5} {kind,-22} {ev.Key,-16} {ev.TypeName,-8} {ev.Text,-14} ({ev.Source})");
                }
            }
        }
        Console.WriteLine($"Summary: {valid} of {total} operand values valid, {executed} executed code points; CPU state now: " +
                          (await client.ReadCpuStatusAsync()).OperatingState);
        return 0;
    }

    /// <summary>
    /// dicoverage &lt;dir&gt;: offline, for every block folder below dir with a DebugInfo.xml (or 2589_*.xml), how many
    /// editor elements can be shown (encodable locations, stamp RLO, constants, modelled calculators).
    /// </summary>
    /// <summary>
    /// Every struct (IsComplex location) becomes one operand per scalar member, as TIA's Diagnostics › "Monitor value"
    /// tab does for a selected pin. Member offsets come from the DB's type info in the
    /// CPU: a DataBlock location names its DB; an instance-pointer location (P4 NativeBlock) needs --idb.
    /// </summary>
    static async Task ExpandStructsAsync(S7CommPlusClient client, DebugInfoWatch diw, IReadOnlyList<BlockInfo> all, int? idb,
                                         string? fbInterfaceXml)
    {
        var browsed = new Dictionary<int, List<DbVariable>>();
        // The FB's own type info (interface attribute BlockRID): member offsets relative to the instance, valid for every
        // instance, global or multi-instance. --idb n overrides it with an instance DB.
        List<DbVariable>? fbVars = null;
        if (idb is null && fbInterfaceXml is not null &&
            System.Text.RegularExpressions.Regex.Match(fbInterfaceXml, "BlockRID=\"0x([0-9A-Fa-f]{8})\"") is { Success: true } m)
        {
            uint ti = Convert.ToUInt32(m.Groups[1].Value, 16);
            try { fbVars = (await DbReader.BrowseTypeAsync(client, ti, $"type info 0x{ti:X8}")).vars; }
            catch (Exception e) { Console.WriteLine($"FB type info 0x{ti:X8} not readable ({e.Message}): instance structs not expanded"); }
        }
        foreach (var sv in diw.Structs)
        {
            string form = sv.Location.Name.LocalName;
            string Att(string n) => (string?)sv.Location.Attributes().FirstOrDefault(a => a.Name.LocalName == n) ?? "";
            int? dbNr = form == "DataBlock" && int.TryParse(Att("blockNumber"), out int n) ? n
                      : form == "Indirect" && Att("pointerScope") == "NativeBlock" && Att("pointerNumber") == "4" ? idb : null;
            char area = form == "Indirect" ? 'V' : Att("blockArea") switch { "DB_volatile" => 'V', "DB_retain" => 'R', _ => 'C' };
            bool ownInstance = form == "Indirect" && Att("pointerScope") == "NativeBlock" && Att("pointerNumber") == "4";
            List<DbVariable> vars;
            string where;
            if (ownInstance && idb is null && fbVars is not null) { vars = fbVars; where = "instance"; }
            else if (dbNr is not { } nr || all.FirstOrDefault(b => b.Type == "DB" && b.Number == nr) is not { } db)
            {
                Console.WriteLine($"Struct {sv.Id} @0x{sv.Sac:X} ({form}, {sv.BitSize} bits): no type info for its members, not expanded");
                continue;
            }
            else
            {
                if (!browsed.TryGetValue(nr, out vars!)) browsed[nr] = vars = (await DbReader.BrowseAsync(client, db)).vars;
                where = $"DB{nr}";
            }
            int from = int.TryParse(Att("bitOffset"), out int bo) ? bo : 0;
            var members = vars.Where(v => v.Area == area)
                .Select(v => new DebugInfoWatch.StructMember(v.Name, v.Offset * 8 + v.Bit,
                                                             v.TypeName == "Bool" ? 1 : DbReader.SizeOf(v.Softdatatype) * 8, v.TypeName))
                .Where(m => m.BitSize > 0 && m.BitOffset >= from && m.BitOffset + m.BitSize <= from + sv.BitSize).ToList();
            int added = diw.ExpandStruct(sv.Id, members);
            Console.WriteLine($"Struct {sv.Id} @0x{sv.Sac:X} ({sv.TypeName}, {where} {area}+{from / 8}, {sv.BitSize} bits): {added} member(s) " +
                              string.Join(", ", members.Select(m => $"{m.Name}@{m.BitOffset / 8}")));
        }
    }

    public static int Coverage(string[] args)
    {
        var files = Directory.EnumerateFiles(args[1], "*.xml", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) == "DebugInfo.xml" || Path.GetFileName(f).StartsWith("2589_", StringComparison.Ordinal)).ToList();
        int blocks = 0, full = 0, fullTia = 0, noElems = 0, elems = 0, obs = 0, complex = 0;
        var why = new Dictionary<string, int>();
        var whyBlocks = new Dictionary<string, int>();
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            if (!text.Contains("<DebugInfo")) continue;
            var c = DebugInfoWatch.Parse(text).Coverage();
            blocks++;
            elems += c.Elements; obs += c.Observable;
            if (c.Elements == 0) noElems++;
            else if (c.Observable == c.Elements) full++;
            // structs and arrays (IsComplex, except DTL) are not in the program status (TIA: only on request, Monitor value tab)
            if (c.Elements > 0 && c.Missing.All(m => m.EndsWith(" IsComplex", StringComparison.Ordinal))) fullTia++;
            complex += c.Missing.Count(m => m.EndsWith(" IsComplex", StringComparison.Ordinal));
            foreach (var w in c.Missing) why[w] = why.GetValueOrDefault(w) + 1;
            foreach (var w in c.Missing.Distinct()) whyBlocks[w] = whyBlocks.GetValueOrDefault(w) + 1;
            if (args.Contains("--list")) Console.WriteLine($"{Path.GetFileName(Path.GetDirectoryName(f))}	{c.Elements}	{c.Observable}");
        }
        Console.WriteLine($"blocks {blocks}: every element observable {full}, partly {blocks - full - noElems}, without elements {noElems}");
        Console.WriteLine($"elements {elems}, observable {obs} ({(elems == 0 ? 0 : 100.0 * obs / elems):0.0} %); structs/arrays {complex}");
        Console.WriteLine($"blocks where only structs/arrays stay without a value: {fullTia}; other gaps: {elems - obs - complex} elements");
        foreach (var (k, v) in why.OrderByDescending(kv => kv.Value).Where(kv => !kv.Key.EndsWith(" IsComplex", StringComparison.Ordinal)).Take(15))
            Console.WriteLine($"  {v,6} elements in {whyBlocks[k],4} blocks: {k}");
        return 0;
    }
}
