using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.Protocol;

namespace OpenPEData.Online.Monitoring;

/// <summary>A block prepared for TIA-exact monitoring from the CPU's own debug information (attribute 2589).</summary>
internal sealed class DebugInfoPrepared
{
    public required BlockSource Source { get; init; }
    public required DebugInfoWatch Watch { get; init; }
    public required IReadOnlyList<WatchJobLayout> Jobs { get; init; }
    public required WatchBlockRef WatchRef { get; init; }
    /// <summary>A real CPU (read-only release): its operating state is checked before and after every job.</summary>
    public required bool RealCpu { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    /// <summary>Know-how protected block: values from the debug information, no source (no networks to draw).</summary>
    public bool KnowHowProtected { get; init; }
}

/// <summary>
/// Program status from the compiler debug information the CPU serves (attribute 2589): triggers and operands come
/// from it, every location encoded with the address forms TIA Portal uses. No code point probing, no position model,
/// no project.
/// <list type="bullet">
/// <item>PLCSIM adapter range: allowed.</item>
/// <item>A real CPU only with the caller's explicit release (<c>realReleased</c>), in RUN, CPU type and firmware on the
/// allowlist; on firmware V2.x every trigger must also be a cached code
/// point of an allowed kind, the rest is dropped.</item>
/// <item>Every operand must be a known TIA address form; nothing else is sent.</item>
/// </list>
/// </summary>
internal static class DebugInfoPipeline
{
    /// <summary>The DebugInfo XML of a block as the CPU serves it (attribute 2589); null when it has none.</summary>
    public static async Task<string?> ReadDebugInfoAsync(S7CommPlusClient client, BlockInfo block, BlobDecompressor decomp, CancellationToken ct = default)
    {
        var (_, objs) = await client.ExploreAsync(block.RelationId, new uint[] { 2589 }, false, ct).ConfigureAwait(false);
        if (objs.Count == 0 || !objs[0].Attributes.TryGetValue(2589, out var v) || v.Scalar is not byte[] data ||
            data.Length < 8 || BlobDecompressor.DictId(data) is null) return null;
        try
        {
            string xml = Encoding.UTF8.GetString(decomp.Decompress(data));
            return xml.Contains("<DebugInfo", StringComparison.Ordinal) ? xml : null;
        }
        catch { return null; }
    }

    /// <summary>S7-1200 1211C V4.7: the watch jobs of this CPU type are known (block reference without timestamp).</summary>
    public static bool IsCaptured1200(CpuStatus cpu) =>
        cpu.OrderNumber is { } on && on.Replace(" ", "").StartsWith("6ES7211-1AE40", StringComparison.Ordinal) &&
        MonitorSafety.FirmwareKey(cpu.Firmware) == "4.7";

    /// <summary>
    /// Prepare TIA-exact monitoring. Returns null when this path does not apply (real CPU without release, block without
    /// debug information, GRAPH): the caller then uses the code point model path. Throws
    /// <see cref="MonitorSafetyException"/> for everything the gates refuse.
    /// </summary>
    public static async Task<DebugInfoPrepared?> PrepareAsync(S7CommPlusClient client, string host, BlockInfo block,
        BlobDecompressor decomp, string cacheDir, bool realReleased, IProgress<string>? log = null, CancellationToken ct = default,
        string? instance = null, bool v2DiTriggers = false)
    {
        bool sim = MonitorSafety.IsSimulatorHost(host);
        if (!sim && !realReleased) return null;
        if (!sim && MonitorSafety.AllowUnverifiedFirmware)
            throw new MonitorSafetyException("AllowUnverifiedFirmware is set; it is for simulators only.");
        var cpu = await client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
        bool s71200 = !sim && IsCaptured1200(cpu);
        if (!s71200) MonitorSafety.CheckCpu(cpu.OrderNumber, cpu.Firmware,
            await SimulatorEvidence.ForCheckAsync(client, host, cpu, ct).ConfigureAwait(false));
        if (!sim && !IsRun(cpu)) throw new MonitorSafetyException("The real CPU is not in RUN; nothing is sent.");

        var all = await client.ListBlocksAsync(ct).ConfigureAwait(false);
        var blk = all.FirstOrDefault(b => b.Type == block.Type && b.Number == block.Number)
                  ?? throw new InvalidOperationException($"{block.Type}{block.Number} not found in the CPU");
        // know-how protected: the CPU serves the debug information in clear, the code stays encrypted; observed with a
        // note
        bool khp = await IsKnowHowProtectedAsync(client, blk, ct).ConfigureAwait(false);
        BlockSource src;
        try { src = await BlockSource.LoadAsync(client, blk, decomp, ct).ConfigureAwait(false); }
        catch (Exception) when (khp)
        {
            src = new BlockSource { Info = blk, CodeTimestamp = 0, CodeSize = 0, Networks = new(), Operands = new(), IntRefData = null };
        }
        if (GraphMonitor.IsGraph(src)) return null;
        if (await ReadDebugInfoAsync(client, blk, decomp, ct).ConfigureAwait(false) is not { } xml) return null;

        var watchRef = new WatchBlockRef(WatchBlockRef.TypeCode(blk.Type), blk.Number,
            await BlockSource.ReadTimestampAsync(client, blk, ct).ConfigureAwait(false)) { OmitTimestamp = s71200 };
        // call environment like TIA: an instance DB, a call path ("FC5@40,OB1@0x1B2", see CallEnvironments) or an
        // instance path ("FB_Top_DB.o2.ia"), resolved from the
        // callers' DebugInfo (CallPathTrigger) and IntRefData, without probing
        instance = string.IsNullOrWhiteSpace(instance) ? null : instance.Trim();
        if (instance is not null)
        {
            if (System.Text.RegularExpressions.Regex.Match(instance, @"^DB(\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m)
            {
                int n = int.Parse(m.Groups[1].Value);
                var db = all.FirstOrDefault(b => b.Type == "DB" && b.Number == n) ?? throw new ArgumentException($"DB{n} not found in the CPU");
                watchRef = watchRef with { Condition = CallCondition.InstanceDb(n, await BlockSource.ReadTimestampAsync(client, db, ct).ConfigureAwait(false)) };
            }
            else if (CallEnvironments.IsPathSpec(instance))
            {
                // one call environment of CallEnvironments ("FC5@40,OB1@0x1B2", direct caller first), e.g. one of several
                // calls of an FC: only that call is recorded
                var frames = (await CallEnvironments.ParsePathAsync(client, all, instance, ct).ConfigureAwait(false))!;
                watchRef = watchRef with { Condition = CallCondition.CallPath(frames) };
            }
            else
            {
                var frames = await new DebugInfoPathResolver(client, decomp, all).ResolveAsync(blk, instance, ct).ConfigureAwait(false);
                watchRef = watchRef with { Condition = CallCondition.CallPath(frames) };
            }
        }
        var diw = DebugInfoWatch.Parse(xml);
        var plan = diw.Plan;
        var notes = new List<string>();
        if (khp) notes.Add("Know-how protected: the values come from the CPU's debug information; the source is not available.");
        if (diw.Skipped.Count > 0)
            notes.Add($"{diw.Skipped.Count} location(s) not watched: " + string.Join(", ", diw.Skipped.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}")));

        // Firmware V2.x on a real CPU (known STOPs at before-FC-call and SCL call points): only triggers that are cached
        // code points of an allowed kind (no probing); the rest is dropped.
        BlockMonitor? gate = null;
        if (!sim && MonitorSafety.HasBeforeCallStop(cpu.Firmware) && v2DiTriggers)
            // released by the caller for this CPU: only the debug information's own trigger points (never an operand
            // address)
            notes.Add("Firmware V2.x: debug information trigger points only (released by the caller for this CPU).");
        else if (!sim && MonitorSafety.HasBeforeCallStop(cpu.Firmware))
        {
            gate = await MonitorPipeline.PrepareModelGateAsync(src, cacheDir, cpu.Firmware, ct).ConfigureAwait(false);
            if (!gate.MappingExact) throw new MonitorSafetyException("The code point model of this block is not exact (" + gate.MappingInfo + "), required on firmware V2.x.");
            var known = gate.CodePoints.ToHashSet();
            var dropped = plan.Where(p => !known.Contains(p.Sac) || !gate.CodePointKinds.TryGetValue(p.Sac, out var k) ||
                                          !MonitorSafety.AllowedTriggerKinds.Contains(k)).ToList();
            if (dropped.Count > 0) notes.Add($"Firmware V2.x model gate: {dropped.Count} trigger(s) dropped, {dropped.Sum(d => d.Values.Count)} value(s) not shown");
            plan = plan.Except(dropped).ToList();
        }

        MonitorSafety.AllowCapturedForms = true;
        var jobs = diw.BuildJobs(plan);
        foreach (var l in jobs)
        {
            if (gate is not null) MonitorSafety.CheckLayout(gate, l);
            foreach (var o in l.Operands)
                if (!MonitorSafety.IsKnownOperandForm(o.Address.Bytes) && !MonitorSafety.IsCapturedTiaForm(o.Address.Bytes))
                    throw new MonitorSafetyException($"Operand {Convert.ToHexString(o.Address.Bytes)} is not a captured TIA form. Refused.");
        }
        log?.Report($"DebugInfo: {plan.Sum(p => p.Values.Count)} values at {plan.Count} code points, {jobs.Count} job(s)");
        return new DebugInfoPrepared { Source = src, Watch = diw, Jobs = jobs, WatchRef = watchRef, RealCpu = !sim, Notes = notes, KnowHowProtected = khp };
    }

    /// <summary>Attribute 2524 KnowhowProtected: any non-zero member = protected (see BlockSourceReader).</summary>
    public static async Task<bool> IsKnowHowProtectedAsync(S7CommPlusClient client, BlockInfo block, CancellationToken ct = default)
    {
        var (_, objs) = await client.ExploreAsync(block.RelationId, new uint[] { 2524 }, false, ct).ConfigureAwait(false);
        if (objs.Count == 0 || !objs[0].Attributes.TryGetValue(2524, out var v) || v.Members is not { } m) return false;
        return m.Values.Any(x => x.Scalar switch
        {
            byte[] b => b.Any(y => y != 0),
            null => x.Items?.Any(i => i is not null && Convert.ToInt64(i) != 0) == true,
            var s => Convert.ToInt64(s) != 0,
        });
    }

    internal static bool IsRun(CpuStatus s) => string.Equals(s.OperatingState?.ToString(), "RUN", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A running DebugInfo monitor on its own connection: one sample = every job started, read once and deleted.
/// On a real CPU the operating state is checked after every job; the run stops when it left RUN.
/// </summary>
internal sealed class DebugInfoRun(S7CommPlusClient client, DebugInfoPrepared prepared, TimeSpan timeout, bool keepWaiting = false) : IAsyncDisposable
{
    private int _count;
    private WatchSample?[]? _parts;
    private int _turn;

    /// <summary>True after a sample did not arrive in time (block not executed): the connection is closed.</summary>
    public bool TimedOut { get; private set; }
    /// <summary>True when the real CPU left RUN: the run stopped.</summary>
    public bool LeftRun { get; private set; }

    /// <summary>The value of every editor element in the next sample; null on timeout or when the CPU left RUN.</summary>
    public async Task<(int Number, List<ElementValue> Values)?> NextAsync()
    {
        if (TimedOut || LeftRun) return null;
        // The CPU runs one job of a block at a time, so the jobs take turns. Every job that has recorded gives a sample
        // with the newest values of the other jobs; the first sample waits for every job.
        _parts ??= new WatchSample?[prepared.Jobs.Count];
        bool recorded = false;
        do
        {
            var layout = prepared.Jobs[_turn];
            var (session, smp) = await WatchSession.StartAndReadAsync(client, prepared.WatchRef, layout, timeout,
                restartAfter: MonitorRun.RestartAfter, singleResult: true).ConfigureAwait(false);
            await using var _s = session;
            if (smp is null && !keepWaiting) { TimedOut = true; return null; }
            if (prepared.RealCpu && !DebugInfoPipeline.IsRun(await client.ReadCpuStatusAsync().ConfigureAwait(false)))
            {
                LeftRun = true;
                return null;
            }
            if (smp is null) continue;   // not executed at the moment: the same job again
            _parts[_turn] = smp;
            _turn = (_turn + 1) % _parts.Length;
            recorded = true;
        }
        while (!recorded || _parts.Any(p => p is null));
        return (++_count, prepared.Watch.Evaluate([.. prepared.Jobs.Select((layout, i) => (layout, _parts[i]!))]));
    }

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}
