using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>Whether the program status of a block can be shown.</summary>
internal enum PositionVerdict
{
    /// <summary>Not shown: no debug information, not a code block, or the CPU is refused.</summary>
    Refused,
    /// <summary>GRAPH sequence: one measuring point at the start of the block.</summary>
    Graph,
    /// <summary>The measuring points and operands come from the debug information the CPU holds for the block.</summary>
    DebugInfo,
}

/// <summary>The assessment of one block, made without any watch job.</summary>
internal sealed record BlockAssessment(BlockInfo Block, PositionVerdict Verdict, string Reason, int Networks)
{
    /// <summary>The CPU serves debug information for this block.</summary>
    public bool HasDebugInfo { get; init; }
    /// <summary>Know-how protected: observed from the debug information only, without source.</summary>
    public bool KnowHowProtected { get; init; }
}

/// <summary>The monitoring state of a connected CPU, derived from <see cref="MonitorSafety"/>.</summary>
internal sealed record CpuSafety(string? OrderNumber, string? Firmware, bool FamilyVerified, bool FirmwareVerified,
    bool Simulator, string? Refusal, string? Evidence)
{
    /// <summary>True when the CPU passed <see cref="MonitorSafety.CheckCpu"/>.</summary>
    public bool MonitoringAllowed => Refusal is null;
}

/// <summary>A GRAPH block prepared for monitoring: its one watch job is built and checked.</summary>
internal sealed class PreparedGraph
{
    public required BlockSource Source { get; init; }
    public required GraphMonitor Graph { get; init; }
    public required WatchJobLayout Job { get; init; }
    public required WatchBlockRef WatchRef { get; init; }
    /// <summary>A real CPU: its operating state is checked after every sample.</summary>
    public required bool RealCpu { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// The parts of the program status that do not depend on the kind of block: the connection, the state of the CPU,
/// the assessment of a block and the preparation of a GRAPH sequence. It never requests an operating state change and
/// never writes to the CPU.
/// </summary>
internal static class MonitorPipeline
{
    /// <summary>
    /// Connect and open a session. A host on the PLCSIM adapter range gets a programming device session (the
    /// simulator accepts watch jobs only from one); a real CPU gets the normal session.
    /// </summary>
    public static async Task<S7CommPlusClient> OpenAsync(string host, string? password = null, CancellationToken ct = default)
    {
        var c = new S7CommPlusClient();
        try
        {
            await c.ConnectAsync(host, ct: ct).ConfigureAwait(false);
            if (MonitorSafety.IsSimulatorHost(host)) await c.CreateSessionAsPgAsync(ct).ConfigureAwait(false);
            else await c.CreateSessionAsync(ct).ConfigureAwait(false);
            await c.SessionSetupAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(password)) await c.LegitimateAutoAsync(password, "", ct).ConfigureAwait(false);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>The monitoring state of a CPU (no side effects).</summary>
    /// <param name="sim">Simulator markers (<see cref="SimulatorEvidence.ForCheckAsync"/>), see
    /// <see cref="MonitorSafety.CheckCpu"/>.</param>
    public static CpuSafety AssessCpu(string host, CpuStatus cpu, SimulatorEvidence? sim = null)
    {
        string? refusal = null;
        // S7-1200 1211C V4.7: the watch jobs of this CPU type are known (DebugInfoPipeline.IsCaptured1200)
        bool s71200 = !MonitorSafety.IsSimulatorHost(host) && DebugInfoPipeline.IsCaptured1200(cpu);
        try { if (!s71200) MonitorSafety.CheckCpu(cpu.OrderNumber, cpu.Firmware, sim); }
        catch (MonitorSafetyException e) { refusal = e.Message; }
        var key = MonitorSafety.FirmwareKey(cpu.Firmware);
        var qualified = MonitorSafety.QualifiedEvidence(cpu.OrderNumber, cpu.Firmware);
        return new CpuSafety(cpu.OrderNumber, cpu.Firmware,
            s71200 || qualified is not null || MonitorSafety.IsVerifiedCpuFamily(cpu.OrderNumber),
            MonitorSafety.IsSupportedFirmware(cpu.Firmware), MonitorSafety.IsSimulatorHost(host), refusal,
            qualified ?? (!MonitorSafety.IsFailSafeCpu(cpu.OrderNumber) && key is not null && MonitorSafety.VerifiedFirmware.TryGetValue(key, out var ev) ? ev : null));
    }

    /// <summary>Assess a block without any watch job. Reads the block over <paramref name="client"/>.</summary>
    public static async Task<BlockAssessment> AssessAsync(S7CommPlusClient client, BlockInfo block, BlobDecompressor decomp,
        CpuSafety cpu, CancellationToken ct = default)
    {
        if (block.Type is not ("OB" or "FB" or "FC"))
            return new BlockAssessment(block, PositionVerdict.Refused, "not a code block", 0);
        if (!cpu.MonitoringAllowed)
        {
            // S7-1200 1211C V4.7: the watch jobs of this CPU type are known (DebugInfoPipeline.IsCaptured1200)
            var refused = new BlockAssessment(block, PositionVerdict.Refused, cpu.Refusal!, 0);
            bool captured1200 = !cpu.Simulator && cpu.OrderNumber is { } on && on.Replace(" ", "").StartsWith("6ES7211-1AE40", StringComparison.Ordinal) &&
                                MonitorSafety.FirmwareKey(cpu.Firmware) == "4.7";
            if (!captured1200 || await DebugInfoPipeline.ReadDebugInfoAsync(client, block, decomp, ct).ConfigureAwait(false) is null) return refused;
            return refused with { HasDebugInfo = true, Verdict = PositionVerdict.DebugInfo, Reason = "measuring points from the debug information of the block" };
        }
        bool khp = await DebugInfoPipeline.IsKnowHowProtectedAsync(client, block, ct).ConfigureAwait(false);
        int networks = 0; bool graph = false;
        try
        {
            var src = await BlockSource.LoadAsync(client, block, decomp, ct).ConfigureAwait(false);
            networks = src.Networks.Count;
            graph = GraphMonitor.IsGraph(src);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (!khp) return new BlockAssessment(block, PositionVerdict.Refused, "block could not be read: " + e.Message, 0);
        }
        bool debugInfo = await DebugInfoPipeline.ReadDebugInfoAsync(client, block, decomp, ct).ConfigureAwait(false) is not null;
        if (graph)
            return new BlockAssessment(block, PositionVerdict.Graph, "GRAPH sequence: one measuring point at its start", networks)
                { HasDebugInfo = debugInfo, KnowHowProtected = khp };
        return debugInfo
            ? new BlockAssessment(block, PositionVerdict.DebugInfo, "measuring points from the debug information of the block" +
                (khp ? "; know-how protected: values without the source" : ""), networks) { HasDebugInfo = true, KnowHowProtected = khp }
            : new BlockAssessment(block, PositionVerdict.Refused, "the CPU holds no debug information for this block", networks)
                { KnowHowProtected = khp };
    }

    /// <summary>
    /// Prepare a GRAPH block for monitoring over <paramref name="client"/> (a connection of its own). Returns null for
    /// a block that is not a GRAPH sequence. Throws <see cref="MonitorSafetyException"/> for a CPU that is refused.
    /// </summary>
    /// <param name="instance">Optional call environment: <c>DB18</c> or the name of the instance data block, a call
    /// path such as <c>FC5@40,OB1@0x1B2</c>, or an instance path such as <c>FB_Top_DB.o2.ia</c>.</param>
    public static async Task<PreparedGraph?> PrepareGraphAsync(S7CommPlusClient client, string host, BlockInfo block,
        BlobDecompressor decomp, CancellationToken ct = default, string? instance = null)
    {
        var cpu = await client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
        MonitorSafety.CheckCpu(cpu.OrderNumber, cpu.Firmware,
            await SimulatorEvidence.ForCheckAsync(client, host, cpu, ct).ConfigureAwait(false));
        bool sim = MonitorSafety.IsSimulatorHost(host);
        if (!sim && !DebugInfoPipeline.IsRun(cpu)) throw new MonitorSafetyException("The real CPU is not in RUN; nothing is sent.");
        var allBlocks = await client.ListBlocksAsync(ct).ConfigureAwait(false);
        var blk = allBlocks.FirstOrDefault(b => b.Type == block.Type && b.Number == block.Number)
                  ?? throw new InvalidOperationException($"{block.Type}{block.Number} not found in the CPU");
        BlockSource src;
        try { src = await BlockSource.LoadAsync(client, blk, decomp, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
        if (!GraphMonitor.IsGraph(src)) return null;

        byte[]? cond = null;
        BlockInfo? idb = null;
        var notes = new List<string>();
        instance = string.IsNullOrWhiteSpace(instance) ? null : instance.Trim();
        if (instance is not null && System.Text.RegularExpressions.Regex.Match(instance, @"^DB(\d+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } dm)
        {
            int n = int.Parse(dm.Groups[1].Value);
            idb = allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Number == n) ?? throw new ArgumentException($"DB{n} not found in the CPU");
            cond = CallCondition.InstanceDb(n, await BlockSource.ReadTimestampAsync(client, idb, ct).ConfigureAwait(false));
            notes.Add($"Call environment: instance DB{n} {idb.Name}");
        }
        else if (instance is not null && CallEnvironments.IsPathSpec(instance))
        {
            var frames = (await CallEnvironments.ParsePathAsync(client, allBlocks, instance, ct).ConfigureAwait(false))!;
            cond = await CallEnvironments.ConditionAsync(client, decomp, allBlocks, blk, frames, ct).ConfigureAwait(false);
            notes.Add("Call path: " + instance);
        }
        else if (instance is not null && instance.Contains('.'))
        {
            var frames = await new DebugInfoPathResolver(client, decomp, allBlocks).ResolveAsync(blk, instance, ct).ConfigureAwait(false);
            cond = await CallEnvironments.ConditionAsync(client, decomp, allBlocks, blk, frames, ct).ConfigureAwait(false);
            notes.Add("Call path: " + instance);
        }

        // the instance DB ("DBn", a DB name, or "<FB>_DB" by default) selects the instance
        (int, ulong)? hdb = null;
        var gdb = idb ?? (instance is not null && !instance.Contains('.') ? allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Name == instance.Trim('"'))
            : instance is null ? allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Name == blk.Name + "_DB") : null);
        if (gdb is not null)
        {
            ulong dts = await BlockSource.ReadTimestampAsync(client, gdb, ct).ConfigureAwait(false);
            hdb = (gdb.Number, dts);
            cond ??= CallCondition.InstanceDb(gdb.Number, dts);
            notes.Add($"Instance: DB{gdb.Number} {gdb.Name}");
        }
        var gm = new GraphMonitor(src);
        var gl = gm.BuildJob(hdb);
        MonitorSafety.CheckGraphLayout(gl);
        notes.AddRange(gm.PositionNotes());
        return new PreparedGraph { Source = src, Graph = gm, Job = gl, WatchRef = gm.WatchRef with { Condition = cond }, RealCpu = !sim, Notes = notes };
    }
}

/// <summary>
/// A running GRAPH monitor on its own connection: <see cref="NextAsync"/> returns one evaluated sample at a time.
/// Dispose deletes the job and closes the connection.
/// </summary>
internal sealed class GraphRun(S7CommPlusClient client, PreparedGraph prepared, TimeSpan timeout, bool keepWaiting = false) : IAsyncDisposable
{
    private WatchSession? _session;
    private int _count;

    /// <summary>A job that does not record although its code is executed is started anew after this time.</summary>
    internal static readonly TimeSpan RestartAfter = TimeSpan.FromSeconds(2);

    /// <summary>True after a sample did not arrive in time: the run is over.</summary>
    public bool TimedOut { get; private set; }

    /// <summary>True when a real CPU was found outside RUN: the run is over.</summary>
    public bool LeftRun { get; private set; }

    /// <summary>The next evaluated sample, or null when the run is over (<see cref="TimedOut"/>, <see cref="LeftRun"/>)
    /// or <paramref name="abort"/> fires. On abort only the wait is given up; <see cref="DisposeAsync"/> deletes the job.</summary>
    public async Task<(int Number, List<GraphStepStatus> Steps, List<GraphTransitionStatus> Transitions)?> NextAsync(CancellationToken abort = default)
    {
        if (TimedOut || LeftRun) return null;
        WatchSample? s;
        if (_session is null)
            (_session, s) = await WatchSession.StartAndReadAsync(client, prepared.WatchRef, prepared.Job, timeout, abort: abort).ConfigureAwait(false);
        else s = await _session.ReadSampleAsync(timeout, abort).ConfigureAwait(false);
        while (true)
        {
            if (abort.IsCancellationRequested) return null;
            if (s is null && !keepWaiting) { TimedOut = true; return null; }
            if (prepared.RealCpu && !DebugInfoPipeline.IsRun(await client.ReadCpuStatusAsync().ConfigureAwait(false)))
            {
                LeftRun = true;
                return null;
            }
            if (s is not null) break;
            s = await _session.ReadSampleAsync(timeout, abort).ConfigureAwait(false);   // not executed at the moment: the wait goes on
        }
        var (steps, trans) = prepared.Graph.Evaluate(s);
        return (++_count, steps, trans);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null && !TimedOut) await _session.DisposeAsync().ConfigureAwait(false);
        client.Dispose();
    }
}
