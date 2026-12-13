using System.Text.RegularExpressions;
using OpenPEData.Online;
using OpenPEData.Online.Blocks;
using OpenPEData.Online.Monitoring;

namespace OpenPEData.Cli;

/// <summary>
/// dicover [--real-readonly] [--model-gate] [--tsv file]
/// Read-only coverage list (no watch job is sent): for every code block of the CPU, whether its program status can be
/// shown from the debug information the CPU holds (attribute 2589), and if not, why. Reads the block list and each
/// code block's attributes with Explore, nothing else. With --model-gate (always on for a real V2.x CPU) the V2.x code
/// point gate of dimonitor is evaluated too, so the list says which triggers a V2.x CPU would not get.
/// Live checks are separate (dimonitor per block).
/// </summary>
static class OnlineDebugInfoCoverage
{
    // Attribute 2523, the block language: LAD 2, SCL 4, DB 5, STL 1, FBD 3, GRAPH 310.
    static string Lang(object? v) => v switch
    {
        null => "?",
        _ when Convert.ToInt64(v) is var n => n switch
        {
            1 => "STL", 2 => "LAD", 3 => "FBD", 4 => "SCL", 5 => "DB", 310 => "GRAPH",
            _ => "lang" + n,
        },
        _ => "?",
    };

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: dicover [--real-readonly] [--model-gate] [--tsv file]"); return 2; }
        string host = args[1];
        bool real = args.Contains("--real-readonly"), modelGate = args.Contains("--model-gate");
        int ti = Array.IndexOf(args, "--tsv");
        string? tsv = ti >= 0 && ti + 1 < args.Length ? args[ti + 1] : null;
        bool sim = MonitorSafety.IsSimulatorHost(host);
        if (!sim && !real)
        {
            Console.Error.WriteLine("REFUSED: a real CPU needs --real-readonly, given only with the release of the owner of that CPU.");
            return 5;
        }
        var decomp = OnlineTools.Dictionaries;
        using var client = new S7CommPlusClient();
        await client.ConnectAsync(host);
        await client.CreateSessionAsync();   // read-only session, no PG registration needed for Explore
        await client.SessionSetupAsync();
        // --pw-file f: legitimate with the password in the first line of f (never printed), for a CPU whose protection
        // level hides the program from anonymous clients (HMI access: no debug information without the password)
        int pwi = Array.IndexOf(args, "--pw-file");
        if (pwi >= 0 && pwi + 1 < args.Length)
            Console.WriteLine($"Legitimation ({await client.LegitimateAutoAsync(File.ReadAllLines(args[pwi + 1])[0])}) OK");
        var cpu = await client.ReadCpuStatusAsync();
        string state0 = cpu.OperatingState?.ToString() ?? "?";
        Console.WriteLine($"CPU {host} {cpu.OrderNumber} firmware {cpu.Firmware}, state {state0}{(sim ? " (simulator)" : " (REAL CPU, read only)")}");
        if (!sim && !string.Equals(state0, "RUN", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("REFUSED: the real CPU is not in RUN.");
            return 5;
        }
        bool v2 = MonitorSafety.HasBeforeCallStop(cpu.Firmware);
        bool gateOn = modelGate || (!sim && v2);
        if (gateOn) { MonitorSafety.RefuseParameterlessFcCalls = v2; MonitorSafety.RefuseProbing = true; }

        var all = await client.ListBlocksAsync();
        var rows = new List<string> { "block\tname\tlang\tknowhow\tdebuginfo\tgenerator\telements\tobservable\tstructs\tgaps\tgate\tverdict" };
        var verdicts = new Dictionary<string, int>();
        foreach (var blk in all.Where(b => b.Type is "OB" or "FB" or "FC" or "SFB" or "SFC").OrderBy(b => b.Type).ThenBy(b => b.Number))
        {
            string id = $"{blk.Type}{blk.Number}";
            OpenPEData.Online.Blocks.BlockSource src;
            try { src = await BlockSourceReader.ReadAsync(client, blk, all, decomp); }
            catch (Exception e) { rows.Add($"{id}\t{blk.Name}\t?\t?\tunreadable\t\t\t\t\t{e.Message}\t\tnot observable (block unreadable)"); continue; }
            var langAttr = src.Attributes.FirstOrDefault(a => a.Id == 2523);
            string lang = Lang(langAttr?.Value.Scalar);
            bool knowhow = src.IsKnowHowProtected;
            var di2589 = src.Attributes.FirstOrDefault(a => a.Id == 2589 && a.Suffix == "");
            string? xml = src.DebugInfoXml;
            string diState = xml is not null ? "yes"
                           : di2589 is null ? "absent"
                           : di2589.Blob is { Length: <= 8 } ? "empty blob"
                           : di2589.Error is not null ? "undecodable" : "no <DebugInfo>";
            string gen = xml is not null && Regex.Match(xml, "generatorVersion=\"([^\"]*)\"") is { Success: true } gm ? gm.Groups[1].Value
                       : xml is not null ? "(short form)" : "";
            string elems = "", obs = "", structs = "", gaps = "", gate = "", verdict;
            if (xml is null)
            {
                verdict = blk.Type is "SFB" or "SFC" ? "not observable: system/library block without debug information"
                        : knowhow ? "not observable: know-how protected, no debug information"
                        : $"not observable: no debug information ({diState})";
            }
            else
            {
                DebugInfoWatch diw;
                try { diw = DebugInfoWatch.Parse(xml); }
                catch (Exception e) { rows.Add($"{id}\t{blk.Name}\t{lang}\t{knowhow}\t{diState}\t{gen}\t\t\t\tparse: {e.Message}\t\tnot observable (debug information not parsed)"); continue; }
                var c = diw.Coverage();
                int complex = c.Missing.Count(m => m.EndsWith(" IsComplex", StringComparison.Ordinal));
                var other = c.Missing.Where(m => !m.EndsWith(" IsComplex", StringComparison.Ordinal))
                                     .GroupBy(m => m).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} x{g.Count()}").ToList();
                elems = c.Elements.ToString(); obs = c.Observable.ToString(); structs = complex.ToString();
                gaps = string.Join("; ", other);
                int dropped = 0;
                if (gateOn)
                {
                    try
                    {
                        var msrc = await OpenPEData.Online.Monitoring.BlockSource.LoadAsync(client, blk, decomp);
                        var bm = await BlockMonitor.PrepareAsync(client, msrc, OnlineTools.Cache(host), null);
                        if (!bm.MappingExact) gate = "refused: code point model not exact (" + bm.MappingInfo + ")";
                        else
                        {
                            var known = bm.CodePoints.ToHashSet();
                            var drop = diw.Plan.Where(p => !known.Contains(p.Sac) || !bm.CodePointKinds.TryGetValue(p.Sac, out var k) ||
                                                           !MonitorSafety.AllowedTriggerKinds.Contains(k)).ToList();
                            dropped = drop.Count;
                            gate = dropped == 0 ? "all triggers allowed" : $"{dropped} of {diw.Plan.Count} triggers dropped ({drop.Sum(d => d.Values.Count)} values)";
                        }
                    }
                    catch (MonitorSafetyException e) { gate = "refused: " + e.Message; }
                    catch (Exception e) { gate = "refused: " + e.GetType().Name + " " + e.Message; }
                }
                // the gate decides the verdict only where dimonitor applies it (a real V2.x CPU); on a simulator it is
                // reported in its own column as what a real CPU with this firmware would do
                bool gateApplies = !sim && v2;
                bool gateRefused = gateApplies && gate.StartsWith("refused", StringComparison.Ordinal);
                if (!gateApplies) dropped = 0;
                if (c.Elements == 0) verdict = "nothing to show (no editor elements)";
                else if (gateRefused) verdict = "not observable on this firmware: V2.x gate";
                else if (other.Count == 0 && dropped == 0) verdict = (complex == 0 ? "TIA-like" : "TIA-like (structs on request)") +
                                                                   (knowhow ? " + know-how protected (TIA itself needs the password)" : "");
                else if (other.Count == 0) verdict = "partly: V2.x gate drops triggers";
                else verdict = "partly: " + string.Join(", ", other.Select(o => o.Split(' ')[0]).Distinct());
            }
            string key = Regex.Replace(verdict, @"\(.*\)", "").Trim();
            verdicts[key] = verdicts.GetValueOrDefault(key) + 1;
            rows.Add($"{id}\t{blk.Name}\t{lang}\t{knowhow}\t{diState}\t{gen}\t{elems}\t{obs}\t{structs}\t{gaps}\t{gate}\t{verdict}");
            Console.WriteLine(rows[^1]);
        }
        var stateNow = (await client.ReadCpuStatusAsync()).OperatingState;
        Console.WriteLine($"Summary {host}: " + string.Join(", ", verdicts.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) +
                          $"; CPU state now: {stateNow}");
        if (tsv is not null) File.WriteAllLines(tsv, rows);
        return 0;
    }
}
