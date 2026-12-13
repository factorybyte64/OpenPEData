using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.Protocol;

namespace OpenPEData.Online.Monitoring;

/// <summary>How far the measuring point positions of a block can be trusted (see <see cref="MonitorSafety.CheckPositions"/>).</summary>
internal enum PositionVerdict
{
    /// <summary>Positions verified (known block version or verified construct vocabulary with an exact count).</summary>
    Verified,
    /// <summary>The block can be monitored technically, but the positions are not verified: refused by default.</summary>
    Unverified,
    /// <summary>Refused to protect the CPU (firmware, CPU type, parameterless FC call on V2.x, no cached code points, …).</summary>
    Refused,
    /// <summary>No cached code points: starting the monitor would probe the CPU first (safe mode, create-only).</summary>
    NeedsProbing,
    /// <summary>GRAPH sequence: monitored with one job at code point 0 (no position model involved).</summary>
    Graph,
    /// <summary>TIA-exact: triggers and operands from the CPU's own debug information (attribute 2589).</summary>
    DebugInfo,
}

/// <summary>The assessment of one block, made without any watch job (only cached code points are used).</summary>
internal sealed record BlockAssessment(BlockInfo Block, PositionVerdict Verdict, string Reason, int Networks, string? Mapping)
{
    /// <summary>The CPU serves debug information for this block (attribute 2589): the TIA-exact path is possible.</summary>
    public bool HasDebugInfo { get; init; }
    /// <summary>Know-how protected: observed from the debug information only, without source.</summary>
    public bool KnowHowProtected { get; init; }
}

/// <summary>The monitoring safety state of a connected CPU, derived from <see cref="MonitorSafety"/>.</summary>
internal sealed record CpuSafety(string? OrderNumber, string? Firmware, bool FamilyVerified, bool FirmwareVerified,
    bool ProbingRefused, bool ParameterlessFcCallsRefused, bool FastProbe, bool UnverifiedFirmwareOverride,
    bool Simulator, string? Refusal, string? Evidence)
{
    /// <summary>True when the CPU passed <see cref="MonitorSafety.CheckCpu"/>.</summary>
    public bool MonitoringAllowed => Refusal is null;
}

/// <summary>A block prepared for monitoring: all safety checks passed, the watch jobs are built and checked.</summary>
internal sealed class PreparedMonitor
{
    public required BlockSource Source { get; init; }
    public BlockMonitor? Monitor { get; init; }
    public GraphMonitor? Graph { get; init; }
    public required IReadOnlyList<WatchJobLayout> Jobs { get; init; }
    public required WatchBlockRef WatchRef { get; init; }
    public required PositionVerdict Verdict { get; init; }
    public required string VerdictReason { get; init; }
    /// <summary>True when the positions are unverified and the user overrode the refusal (simulator only).</summary>
    public bool UnverifiedOverride { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public string? Mapping { get; init; }
}

/// <summary>One evaluated sample of a running monitor.</summary>
internal sealed record MonitorSnapshot(DateTime Time, int Number, IReadOnlyList<NetworkStatus>? Networks,
    IReadOnlyList<GraphStepStatus>? Steps, IReadOnlyList<GraphTransitionStatus>? Transitions);

/// <summary>
/// The safe monitoring chain of the <c>monitor</c> CLI command as a library API, for front ends (test UI). Every step
/// uses the library's own gates, so model and safety improvements apply here without changes:
/// <list type="number">
/// <item><see cref="MonitorSafety.CheckCpu"/> (CPU family and firmware allowlist) and the firmware dependent flags
/// (<see cref="MonitorSafety.RefuseProbing"/>, <see cref="MonitorSafety.RefuseParameterlessFcCalls"/>, safe probing),</item>
/// <item><see cref="BlockMonitor.PrepareAsync"/> (cached code points; probing only where the firmware allows it),</item>
/// <item><see cref="MonitorSafety.CheckPositions"/> (verified positions; the override works only on the simulator),</item>
/// <item><see cref="MonitorSafety.CheckLayout"/> / <see cref="MonitorSafety.CheckGraphLayout"/> for every job before it is sent.</item>
/// </list>
/// It never requests an operating state change and never writes to the CPU. The safety flags of
/// <see cref="MonitorSafety"/> and <see cref="CodePointProber"/> are process wide, so every preparation and assessment
/// runs under one lock.
/// </summary>
internal static class MonitorPipeline
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Code point cache of one host below <paramref name="cacheRoot"/>.</summary>
    public static string CacheDir(string cacheRoot, string host) => Path.Combine(cacheRoot, host);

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

    /// <summary>The safety state of a CPU (no side effects).</summary>
    /// <param name="sim">Simulator markers (<see cref="SimulatorEvidence.ForCheckAsync"/>); a fail-safe CPU without
    /// them is refused.</param>
    public static CpuSafety AssessCpu(string host, CpuStatus cpu, SimulatorEvidence? sim = null)
    {
        string? refusal = null;
        try { MonitorSafety.CheckCpu(cpu.OrderNumber, cpu.Firmware, sim); }
        catch (MonitorSafetyException e) { refusal = e.Message; }
        var key = MonitorSafety.FirmwareKey(cpu.Firmware);
        return new CpuSafety(cpu.OrderNumber, cpu.Firmware, MonitorSafety.IsVerifiedCpuFamily(cpu.OrderNumber),
            MonitorSafety.IsSupportedFirmware(cpu.Firmware),
            MonitorSafety.HasBeforeCallStop(cpu.Firmware), MonitorSafety.HasBeforeCallStop(cpu.Firmware),
            MonitorSafety.FastProbeAllowed(cpu.Firmware), MonitorSafety.AllowUnverifiedFirmware,
            MonitorSafety.IsSimulatorHost(host), refusal,
            key is not null && MonitorSafety.VerifiedFirmware.TryGetValue(key, out var ev) ? ev : null);
    }

    /// <summary>Set the process wide flags for this CPU exactly as the <c>monitor</c> command does.</summary>
    private static void ApplyFlags(string host, string? firmware, string? password)
    {
        MonitorSafety.RefuseParameterlessFcCalls = MonitorSafety.HasBeforeCallStop(firmware);
        MonitorSafety.RefuseProbing = MonitorSafety.HasBeforeCallStop(firmware);
        CodePointProber.AllowStartedProbeJobs = MonitorSafety.FastProbeAllowed(firmware);
        CodePointProber.TreatSimCodeInvalid = false;
        CodePointProber.SafeConnectionFactory = MonitorSafety.FastProbeAllowed(firmware) ? null
            : () => OpenAsync(host, password);
    }

    /// <summary>
    /// Assess a block WITHOUT any watch job: code points come only from the cache (probing is forced off for the
    /// assessment). Reads the block's source over <paramref name="client"/> (read-only Explore).
    /// </summary>
    public static async Task<BlockAssessment> AssessAsync(S7CommPlusClient client, BlockInfo block, BlobDecompressor decomp,
        string cacheDir, CpuSafety cpu, CancellationToken ct = default)
    {
        if (block.Type is not ("OB" or "FB" or "FC"))
            return new BlockAssessment(block, PositionVerdict.Refused, "not a code block", 0, null);
        if (!cpu.MonitoringAllowed)
        {
            // S7-1200 1211C V4.7: not covered by the model, but the watch jobs of this CPU type are known; only the
            // DebugInfo path with the caller's explicit release (DebugInfoPipeline.IsCaptured1200)
            var refused = new BlockAssessment(block, PositionVerdict.Refused, cpu.Refusal!, 0, null);
            bool captured1200 = !cpu.Simulator && cpu.OrderNumber is { } on && on.Replace(" ", "").StartsWith("6ES7211-1AE40", StringComparison.Ordinal) &&
                                MonitorSafety.FirmwareKey(cpu.Firmware) == "4.7";
            if (!captured1200 || await DebugInfoPipeline.ReadDebugInfoAsync(client, block, decomp, ct).ConfigureAwait(false) is null) return refused;
            return refused with { HasDebugInfo = true, Reason = "S7-1200 1211C V4.7: only TIA-exact monitoring from the debug information, with the read-only release for this CPU" };
        }
        BlockSource src;
        bool khp = await DebugInfoPipeline.IsKnowHowProtectedAsync(client, block, ct).ConfigureAwait(false);
        BlockAssessment a;
        try
        {
            src = await BlockSource.LoadAsync(client, block, decomp, ct).ConfigureAwait(false);
            a = khp ? new BlockAssessment(block, PositionVerdict.Refused, "know-how protected: no source, no code point model", src.Networks.Count, null)
                    : await AssessSourceAsync(src, cacheDir, cpu, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            a = new BlockAssessment(block, PositionVerdict.Refused, (khp ? "know-how protected: " : "block could not be read: ") + e.Message, 0, null);
        }
        if (khp) a = a with { KnowHowProtected = true };
        // the CPU's own debug information (attribute 2589) gives TIA-exact positions without the model
        if (a.Verdict == PositionVerdict.Graph || await DebugInfoPipeline.ReadDebugInfoAsync(client, block, decomp, ct).ConfigureAwait(false) is null)
            return a;
        return cpu.Simulator
            ? a with { HasDebugInfo = true, Verdict = PositionVerdict.DebugInfo, Reason = "TIA-exact from the CPU's debug information (attribute 2589); code point model: " + a.Reason }
            // a real CPU: a block the model does not accept by itself is monitored from its debug information, which
            // needs the release for this CPU (on firmware V2.x that is the only way)
            : a.Verdict is PositionVerdict.Refused or PositionVerdict.Unverified
                ? a with { HasDebugInfo = true, Verdict = PositionVerdict.DebugInfo, Reason = "from the debug information of the block, with the release for this CPU; code point model: " + a.Reason }
                : a with { HasDebugInfo = true, Reason = a.Reason + "; the CPU serves debug information: with the release for this CPU its measuring points are used" };
    }

    /// <summary>
    /// The code point model of a block from cached code points only (never probes): the gate the DebugInfo path needs on
    /// firmware V2.x. Throws <see cref="MonitorSafetyException"/> when the block is refused or nothing is cached.
    /// </summary>
    internal static async Task<BlockMonitor> PrepareModelGateAsync(BlockSource src, string cacheDir, string? firmware, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        bool oldProbe = MonitorSafety.RefuseProbing, oldFc = MonitorSafety.RefuseParameterlessFcCalls;
        try
        {
            MonitorSafety.RefuseParameterlessFcCalls = MonitorSafety.HasBeforeCallStop(firmware);
            MonitorSafety.RefuseProbing = true;
            return await BlockMonitor.PrepareAsync(null!, src, cacheDir, null, ct).ConfigureAwait(false);
        }
        finally
        {
            MonitorSafety.RefuseProbing = oldProbe;
            MonitorSafety.RefuseParameterlessFcCalls = oldFc;
            Gate.Release();
        }
    }

    /// <summary>The offline part of <see cref="AssessAsync"/>.</summary>
    public static async Task<BlockAssessment> AssessSourceAsync(BlockSource src, string cacheDir, CpuSafety cpu, CancellationToken ct = default)
    {
        var block = src.Info;
        if (GraphMonitor.IsGraph(src))
            return new BlockAssessment(block, PositionVerdict.Graph, "GRAPH sequence: one job at code point 0", src.Networks.Count, null);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        bool oldProbe = MonitorSafety.RefuseProbing, oldFc = MonitorSafety.RefuseParameterlessFcCalls;
        try
        {
            MonitorSafety.RefuseParameterlessFcCalls = cpu.ParameterlessFcCallsRefused;
            MonitorSafety.RefuseProbing = true;   // never probe during an assessment
            BlockMonitor mon;
            try
            {
                // with probing refused and no cache, PrepareAsync throws before it uses the client
                mon = await BlockMonitor.PrepareAsync(null!, src, cacheDir, null, ct).ConfigureAwait(false);
            }
            catch (MonitorSafetyException e)
            {
                bool fcRefusal = cpu.ParameterlessFcCallsRefused && BlockMonitor.Create(src, new List<uint>()).DangerousSlots.Count > 0;
                if (!fcRefusal && !cpu.ProbingRefused)
                    return new BlockAssessment(block, PositionVerdict.NeedsProbing,
                        "no cached code points: starting the monitor probes the CPU first (safe mode, jobs are created but never started)",
                        src.Networks.Count, null);
                return new BlockAssessment(block, PositionVerdict.Refused, e.Message, src.Networks.Count, null);
            }
            var pos = MonitorSafety.CheckPositions(src, mon);
            // an inexact model leaves the kind of each code point unknown: MonitorSafety.CheckJob refuses every job,
            // also with the simulator override
            if (!pos.Verified && !mon.MappingExact)
                return new BlockAssessment(block, PositionVerdict.Refused,
                    $"the code point count differs from the model ({mon.MappingInfo}), so the kind of each code point is unknown; " +
                    "no watch job is built, also not with the simulator override. Positions: " + pos.Reason, src.Networks.Count, mon.MappingInfo);
            return new BlockAssessment(block, pos.Verified ? PositionVerdict.Verified : PositionVerdict.Unverified,
                pos.Reason, src.Networks.Count, mon.MappingInfo);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new BlockAssessment(block, PositionVerdict.Refused, "model error: " + e.Message, src.Networks.Count, null);
        }
        finally
        {
            MonitorSafety.RefuseProbing = oldProbe;
            MonitorSafety.RefuseParameterlessFcCalls = oldFc;
            Gate.Release();
        }
    }

    /// <summary>
    /// Prepare a block for monitoring over <paramref name="client"/> (a connection of its own: a sample timeout makes it
    /// unusable). Throws <see cref="MonitorSafetyException"/> for everything the safety gates refuse.
    /// </summary>
    /// <param name="allowUnverifiedPositions">Show a block with unverified positions anyway. Honoured only for a host on
    /// the PLCSIM adapter range (<see cref="MonitorSafety.IsSimulatorHost"/>), never for a real CPU.</param>
    /// <param name="instance">Optional call environment, <c>DB18</c> (instance DB) or an
    /// instance path such as <c>FB_Top_DB.o2.ia</c> (<c>--instance</c>). The path is resolved from the callers'
    /// networks and code points under the same safety flags as the block itself. A call path such as
    /// <c>FC5@40,OB1@0x1B2</c> (<see cref="CallEnvironment.Spec"/>) is used as it is.</param>
    public static async Task<PreparedMonitor> PrepareAsync(S7CommPlusClient client, string host, string? password,
        BlockInfo block, BlobDecompressor decomp, string cacheDir, bool allowUnverifiedPositions,
        IProgress<string>? log = null, CancellationToken ct = default, string? instance = null)
    {
        var cpu = await client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
        MonitorSafety.CheckCpu(cpu.OrderNumber, cpu.Firmware,
            await SimulatorEvidence.ForCheckAsync(client, host, cpu, ct).ConfigureAwait(false));
        var allBlocks = await client.ListBlocksAsync(ct).ConfigureAwait(false);
        var blk = allBlocks.FirstOrDefault(b => b.Type == block.Type && b.Number == block.Number)
                  ?? throw new InvalidOperationException($"{block.Type}{block.Number} not found in the CPU");
        var src = await BlockSource.LoadAsync(client, blk, decomp, ct).ConfigureAwait(false);

        byte[]? cond = null;
        BlockInfo? idb = null;
        var envNotes = new List<string>();
        instance = string.IsNullOrWhiteSpace(instance) ? null : instance.Trim();
        if (instance is not null && System.Text.RegularExpressions.Regex.Match(instance, @"^DB(\d+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } dm)
        {
            int n = int.Parse(dm.Groups[1].Value);
            idb = allBlocks.FirstOrDefault(b => b.Type == "DB" && b.Number == n) ?? throw new ArgumentException($"DB{n} not found in the CPU");
            cond = CallCondition.InstanceDb(n, await BlockSource.ReadTimestampAsync(client, idb, ct).ConfigureAwait(false));
            envNotes.Add($"Call environment: instance DB{n} {idb.Name}");
        }
        else if (instance is not null && CallEnvironments.IsPathSpec(instance))
        {
            // a call path chosen from CallEnvironments ("FC5@40,OB1@0x1B2"): the CPU's own return code points
            var frames = (await CallEnvironments.ParsePathAsync(client, allBlocks, instance, ct).ConfigureAwait(false))!;
            cond = CallCondition.CallPath(frames);
            envNotes.Add("Call path: " + instance);
        }
        else if (instance is not null && !(GraphMonitor.IsGraph(src) && !instance.Contains('.')))
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ApplyFlags(host, cpu.Firmware, password);
                var frames = await new InstancePathResolver(client, decomp, allBlocks, cacheDir, log).ResolveAsync(blk, instance, ct).ConfigureAwait(false);
                cond = CallCondition.CallPath(frames);
                envNotes.Add("Call path: " + string.Join(" -> ", frames.AsEnumerable().Reverse().Select(f =>
                    $"{(f.Caller.BlockType == 1 ? "OB" : f.Caller.BlockType == 2 ? "FC" : "FB")}{f.Caller.Number}@{f.ReturnCodePoint:X}")) + $" -> {blk.Type}{blk.Number}");
            }
            finally { Gate.Release(); }
        }

        if (GraphMonitor.IsGraph(src))
        {
            // GRAPH: like the CLI, the instance DB ("DBn", a DB name, or "<FB>_DB" by default) selects the instance
            (int, ulong)? hdb = null;
            var notes = new List<string>(envNotes);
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
            return new PreparedMonitor
            {
                Source = src, Graph = gm, Jobs = new[] { gl }, WatchRef = gm.WatchRef with { Condition = cond },
                Verdict = PositionVerdict.Graph, VerdictReason = "GRAPH sequence: one job at code point 0", Notes = notes,
            };
        }

        var prepNotes = new List<string>(envNotes);
        if (blk.Type == "FC")
        {
            var res = await CallSiteResolver.ResolveAsync(client, decomp, allBlocks, src).ConfigureAwait(false);
            CallSiteResolver.Apply(src, res);
            prepNotes.AddRange(res.Select(r => $"Parameter #{r.Parameter} = {r.ActualName} (call sites: {r.CallSites})"));
        }

        BlockMonitor mon;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ApplyFlags(host, cpu.Firmware, password);
            mon = await BlockMonitor.PrepareAsync(client, src, cacheDir, log, ct).ConfigureAwait(false);
        }
        finally { Gate.Release(); }

        var positions = MonitorSafety.CheckPositions(src, mon);
        bool overrideUsed = false;
        if (!positions.Verified)
        {
            string why = $"{blk.Type}{blk.Number}: the positions of the measuring points are NOT verified for this block version (" +
                         positions.Reason + "). Values and 'executed' marks may be shown on the wrong statement or rung.";
            if (!allowUnverifiedPositions) throw new MonitorSafetyException(why);
            if (!MonitorSafety.IsSimulatorHost(host))
                throw new MonitorSafetyException(why + " The override is accepted only for the PLCSIM adapter range, never for a real CPU.");
            overrideUsed = true;
        }
        var jobs = mon.BuildJobs();
        foreach (var j in jobs) MonitorSafety.CheckLayout(mon, j);
        return new PreparedMonitor
        {
            Source = src, Monitor = mon, Jobs = jobs, WatchRef = src.WatchRef with { Condition = cond },
            Verdict = positions.Verified ? PositionVerdict.Verified : PositionVerdict.Unverified,
            VerdictReason = positions.Reason, UnverifiedOverride = overrideUsed, Notes = prepNotes,
            Mapping = mon.DescribeMapping(),
        };
    }
}

/// <summary>
/// A running monitor on its own connection: <see cref="NextAsync"/> returns one evaluated sample at a time. A block
/// with more jobs than the CPU runs at once (more than 50 code points) is sampled job after job, like the CLI.
/// Dispose deletes the job(s) and closes the connection.
/// </summary>
internal sealed class MonitorRun : IAsyncDisposable
{
    private readonly S7CommPlusClient _client;
    private readonly PreparedMonitor _prep;
    private readonly TimeSpan _timeout;
    private WatchSession? _session;
    private WatchSample? _first;
    private readonly bool _keepWaiting;
    private WatchSample?[]? _parts;
    private int _turn;
    private int _count;

    /// <summary>A job that does not record although its code is executed is started anew after this time.</summary>
    internal static readonly TimeSpan RestartAfter = TimeSpan.FromSeconds(2);

    /// <summary>True after a sample did not arrive in time: the connection is closed and the run is over.</summary>
    public bool TimedOut { get; private set; }

    /// <param name="keepWaiting">A block that is not executed does not end the run: the wait goes on until the caller ends it.</param>
    public MonitorRun(S7CommPlusClient client, PreparedMonitor prepared, TimeSpan timeout, bool keepWaiting = false)
    {
        _client = client; _prep = prepared; _timeout = timeout; _keepWaiting = keepWaiting;
    }

    /// <summary>The next evaluated sample, or null when none arrived within the timeout (block not executed).</summary>
    public async Task<MonitorSnapshot?> NextAsync()
    {
        if (TimedOut) return null;
        if (_prep.Jobs.Count == 1)
        {
            WatchSample? s;
            if (_session is null)
            {
                (_session, _first) = await WatchSession.StartAndReadAsync(_client, _prep.WatchRef, _prep.Jobs[0], _timeout).ConfigureAwait(false);
                s = _first;
            }
            else s = await _session.ReadSampleAsync(_timeout).ConfigureAwait(false);
            // not executed at the moment: the job stays and the wait goes on (only the wait was given up)
            while (s is null && _keepWaiting) s = await _session.ReadSampleAsync(_timeout).ConfigureAwait(false);
            if (s is null) { TimedOut = true; return null; }
            _count++;
            if (_prep.Graph is { } g)
            {
                var (steps, trans) = g.Evaluate(s);
                return new MonitorSnapshot(DateTime.Now, _count, null, steps, trans);
            }
            return new MonitorSnapshot(DateTime.Now, _count, _prep.Monitor!.Evaluate(s), null, null);
        }
        // Several jobs: the CPU runs one job of a block at a time, so the jobs take turns. Every job that has recorded
        // gives a sample with the newest values of the other parts; the first sample waits for every part.
        _parts ??= new WatchSample?[_prep.Jobs.Count];
        bool recorded = false;
        do
        {
            var (session, part) = await WatchSession.StartAndReadAsync(_client, _prep.WatchRef, _prep.Jobs[_turn], _timeout,
                restartAfter: RestartAfter, singleResult: true).ConfigureAwait(false);
            await using var _s = session;
            if (part is null && _keepWaiting) continue;   // not executed at the moment: the same job again
            if (part is null) { TimedOut = true; return null; }
            _parts[_turn] = part;
            _turn = (_turn + 1) % _parts.Length;
            recorded = true;
        }
        while (!recorded || _parts.Any(p => p is null));
        _count++;
        return new MonitorSnapshot(DateTime.Now, _count, _prep.Monitor!.Evaluate(_parts!), null, null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null && !TimedOut) await _session.DisposeAsync().ConfigureAwait(false);
        _client.Dispose();
    }
}
