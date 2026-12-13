using System.Runtime.CompilerServices;
using OpenPEData.Online.Monitoring;

namespace OpenPEData.Online;

/// <summary>Options of <see cref="PlcConnection.MonitorBlockAsync"/>.</summary>
public sealed record BlockMonitorOptions
{
    /// <summary>Call environment: an instance data block ("DB18"), an instance path ("InstanceDb.member.member") or a
    /// call path (<see cref="OnlineCallEnvironment.Path"/>). Null monitors every call of the block.</summary>
    public string? Instance { get; init; }

    /// <summary>Time to wait for one sample. No sample in this time means the block (or the instance) is not executed.</summary>
    public TimeSpan SampleTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// True: a block (or instance) that is not executed does not end the monitoring; it goes on waiting until it is
    /// canceled, as the block editor does. On a real CPU the operating state is still checked every
    /// <see cref="SampleTimeout"/>. False (default): the sequence ends after <see cref="SampleTimeout"/> without a sample.
    /// </summary>
    public bool KeepWaiting { get; init; }

    /// <summary>Folder for data kept between runs (measuring points per block version). Null: a folder below the local
    /// application data of the user.</summary>
    public string? CacheFolder { get; init; }

    /// <summary>Releases the monitoring of a real CPU with the measuring points of the debug information the CPU holds
    /// for the block (the points the block editor uses). S7-1500 standard CPUs with firmware V2.5 or later, only in
    /// RUN; the operating state is checked after every sample. False: a real CPU is monitored only when the positions of
    /// the block are verified, which firmware V2.x does not offer. A simulation needs no release.</summary>
    public bool AllowRealCpu { get; init; }

    /// <summary>Receives progress messages while the block is prepared.</summary>
    public IProgress<string>? Progress { get; init; }
}

/// <summary>One sample of the program status of a block.</summary>
/// <param name="Number">Running number, from 1.</param>
/// <param name="Timestamp">Local time the sample was received.</param>
/// <param name="Text">The networks with signal flow and values (LAD, FBD, STL, SCL) or the steps and transitions (GRAPH).</param>
public sealed record BlockMonitorSample(int Number, DateTime Timestamp, string Text)
{
    /// <summary>The networks with the status of their elements, for a graphic view together with
    /// <see cref="PlcConnection.ReadBlockNetworksAsync"/>. Empty for GRAPH blocks.</summary>
    public IReadOnlyList<MonitoredNetwork> Networks { get; init; } = [];

    /// <summary>Steps of a GRAPH block; empty for other blocks.</summary>
    public IReadOnlyList<MonitoredStep> Steps { get; init; } = [];

    /// <summary>Transitions of a GRAPH block; empty for other blocks.</summary>
    public IReadOnlyList<MonitoredTransition> Transitions { get; init; } = [];
}

public sealed partial class PlcConnection
{
    /// <summary>
    /// Program status of a code block, as "Monitoring on" in the block editor: one sample per execution until
    /// <paramref name="cancellationToken"/> is canceled. Only reads; uses a connection of its own on port 102.
    /// The sequence ends without a sample if the block is not executed within <see cref="BlockMonitorOptions.SampleTimeout"/>.
    /// </summary>
    /// <remarks>
    /// Monitoring sets measuring points in the running program. It is refused for CPU types it was not verified with, for
    /// firmware older than V2.5 and for a block whose measuring points are not known; a fail-safe CPU is refused unless
    /// it is a simulation.
    /// Needs <see cref="OnlineOptions.DictionaryPath"/>.
    /// </remarks>
    /// <param name="type">"OB", "FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    /// <param name="options">Options; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the monitoring.</param>
    /// <exception cref="PlcOperationNotAllowedException">Monitoring this CPU or this block is refused.</exception>
    public async IAsyncEnumerable<BlockMonitorSample> MonitorBlockAsync(string type, int number, BlockMonitorOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        options ??= new BlockMonitorOptions();
        if (_dictionaries.DictionaryCount == 0)
            throw new PlcConnectionException("No dictionaries: set OnlineOptions.DictionaryPath to monitor blocks.", Host);
        string cacheRoot = options.CacheFolder ?? DefaultCacheFolder;

        var (client, exact, prepared) = await PrepareMonitorAsync(type, number, options, cacheRoot, cancellationToken).ConfigureAwait(false);
        if (exact is not null)
        {
            await using var exactRun = new DebugInfoRun(client, exact, options.SampleTimeout, options.KeepWaiting);
            foreach (string note in exact.Notes) options.Progress?.Report(note);
            options.Progress?.Report("Measuring points from the debug information of the block.");
            while (!cancellationToken.IsCancellationRequested)
            {
                (int Number, List<ElementValue> Values)? sample;
                try { sample = await exactRun.NextAsync().WaitAsync(cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { throw Wrap(e, Host, "monitor the block"); }
                if (sample is null)
                {
                    if (exactRun.LeftRun) throw new PlcConnectionException("The CPU left RUN: monitoring stopped.", Host);
                    break;
                }
                if (exact.Source.Networks.Count == 0)
                {
                    // know-how protected: no networks, the values only
                    var lines = sample.Value.Values.Where(v => v.Valid).GroupBy(v => v.Network).OrderBy(g => g.Key).SelectMany(g =>
                        new[] { $"Network {g.Key}" }.Concat(g.GroupBy(v => (v.ElementId, v.Key)).Select(x => $"   {x.First().TypeName,-8} {x.First().Text}")));
                    yield return new BlockMonitorSample(sample.Value.Number, DateTime.Now, string.Join(Environment.NewLine, lines));
                    continue;
                }
                var networks = DebugInfoStatus.Build(exact.Source, sample.Value.Values);
                yield return new BlockMonitorSample(sample.Value.Number, DateTime.Now, BlockMonitor.Render(networks))
                {
                    Networks = [.. networks.Select(ToPublic)],
                };
            }
            yield break;
        }
        await using var run = new MonitorRun(client, prepared!, options.SampleTimeout, options.KeepWaiting);
        foreach (string note in prepared!.Notes) options.Progress?.Report(note);
        while (!cancellationToken.IsCancellationRequested)
        {
            MonitorSnapshot? snapshot;
            try { snapshot = await run.NextAsync().WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { throw Wrap(e, Host, "monitor the block"); }
            if (snapshot is null) break;
            string text = snapshot.Networks is { } networks
                ? BlockMonitor.Render(networks)
                : GraphMonitor.Render((snapshot.Steps!.ToList(), snapshot.Transitions!.ToList()), prepared.Graph!.PositionNotes());
            yield return new BlockMonitorSample(snapshot.Number, snapshot.Time, text)
            {
                Networks = snapshot.Networks is { } status ? [.. status.Select(ToPublic)] : [],
                Steps = snapshot.Steps is { } steps ? [.. steps.Select(s => new MonitoredStep(s.Number, s.Name, s.Initial, s.Active, s.TimeMs,
                    s.UninterruptedMs, [.. s.Actions.Select(a => new MonitoredAction(a.Qualifier, a.Operand, a.Value, a.Time))],
                    [.. s.Interlock.Select(ToPublic)], [.. s.Supervision.Select(ToPublic)], s.Successors))] : [],
                Transitions = snapshot.Transitions is { } transitions ? [.. transitions.Select(t => new MonitoredTransition(t.Number, t.Name,
                    t.Valid, t.Fulfilled, [.. t.Condition.Select(ToPublic)], t.Target))] : [],
            };
        }
    }

    private static NetworkElementStatus ToPublic(ElementStatus e) => new(e.Uid, e.Kind, e.Text, e.PowerIn, e.PowerOut,
        [.. e.Operands.Select(o => new NetworkPinValue(o.Pin, o.Name, o.Value))]);

    private static MonitoredNetwork ToPublic(NetworkStatus n) => new(n.Number, n.Language, n.Executed, [.. n.Elements.Select(ToPublic)])
    {
        Statements = [.. n.Statements.Select(s => new MonitoredStatement(s.Statement.Text, s.Statement.Depth, s.Executed, s.Rlo,
            [.. s.Reads.Select(r => new NamedValue(r.Name, r.Value))], s.Target is { } t ? new NamedValue(t.Name, t.Value) : null))],
    };

    private CallEnvironments? _callEnvironments;
    private CpuSafety? _cpuSafety;

    private async Task<CpuSafety> CpuSafetyAsync(CancellationToken ct)
    {
        if (_cpuSafety is not null) return _cpuSafety;
        var cpu = await _client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
        var evidence = await SimulatorEvidence.ForCheckAsync(_client, Host, cpu, ct).ConfigureAwait(false);
        return _cpuSafety = MonitorPipeline.AssessCpu(Host, cpu, evidence);
    }

    /// <summary>Reads the rules for monitoring blocks on this CPU. Sets no measuring point.</summary>
    public Task<MonitorSafetyInfo> ReadMonitorSafetyAsync(CancellationToken cancellationToken = default) =>
        RunAsync("read the monitoring rules", async ct =>
        {
            var s = await CpuSafetyAsync(ct).ConfigureAwait(false);
            return new MonitorSafetyInfo(s.MonitoringAllowed, s.Refusal, s.Simulator,
            [
                new("Monitoring", s.MonitoringAllowed ? "allowed" : "refused: " + s.Refusal, !s.MonitoringAllowed),
                new("CPU family", s.FamilyVerified ? "verified" : "not verified", !s.FamilyVerified),
                new("Firmware", !s.FirmwareVerified ? $"not supported (supported: V{MonitorSafety.MinimumFirmware} and later)"
                    : s.Evidence is null ? "supported" : "supported, checked on " + s.Evidence, !s.FirmwareVerified),
                new("Determining measuring points", s.ProbingRefused ? "not on this firmware: the measuring points of the debug information are used, with the release for this CPU"
                    : s.FastProbe ? "with started jobs" : "jobs are created but never started", s.ProbingRefused),
                new("Blocks calling an FC without parameters", s.ParameterlessFcCallsRefused ? "refused on this firmware" : "allowed",
                    s.ParameterlessFcCallsRefused),
                new("Unverified positions", "always refused", false),
                new("Real CPU", s.Simulator ? "simulation" : "only with the release for this CPU or with verified positions; RUN is checked after every sample", !s.Simulator),
            ]);
        }, cancellationToken);

    /// <summary>Assesses whether the program status of a code block can be shown. Reads the block; sets no measuring
    /// point. Needs <see cref="OnlineOptions.DictionaryPath"/>.</summary>
    /// <param name="type">"OB", "FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    /// <param name="cacheFolder">Folder with the measuring points of earlier runs; null for the default of
    /// <see cref="BlockMonitorOptions.CacheFolder"/>.</param>
    public Task<BlockMonitorAssessment> AssessBlockMonitoringAsync(string type, int number, string? cacheFolder = null,
        CancellationToken cancellationToken = default)
    {
        if (_dictionaries.DictionaryCount == 0)
            throw new PlcConnectionException("No dictionaries: set OnlineOptions.DictionaryPath to assess blocks.", Host);
        return RunAsync("assess the block", async ct =>
        {
            var blocks = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            var safety = await CpuSafetyAsync(ct).ConfigureAwait(false);
            string cacheDir = MonitorPipeline.CacheDir(cacheFolder ?? DefaultCacheFolder, string.Join("_", Host.Split(Path.GetInvalidFileNameChars())));
            var a = await MonitorPipeline.AssessAsync(_client, block, _dictionaries, cacheDir, safety, ct).ConfigureAwait(false);
            return new BlockMonitorAssessment(new OnlineBlock(block.Type, block.Number, block.Name, null), (BlockMonitorVerdict)(int)a.Verdict,
                a.Reason, a.Networks, a.Mapping, a.HasDebugInfo, a.KnowHowProtected);
        }, cancellationToken);
    }

    private static string DefaultCacheFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPEData", "online-cache");

    /// <summary>Lists the ways a function or function block is called in the program of the CPU, for
    /// <see cref="BlockMonitorOptions.Instance"/>. Reads the calling blocks; the first call can take a while.
    /// Needs <see cref="OnlineOptions.DictionaryPath"/>.</summary>
    /// <param name="type">"FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    public async Task<IReadOnlyList<OnlineCallEnvironment>> ReadCallEnvironmentsAsync(string type, int number,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_dictionaries.DictionaryCount == 0)
            throw new PlcConnectionException("No dictionaries: set OnlineOptions.DictionaryPath to read call environments.", Host);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var blocks = await LoadBlocksAsync(refresh: false, cancellationToken).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            _callEnvironments ??= CallEnvironments.FromCpu(_client, _dictionaries, blocks);
            var list = await _callEnvironments.ListAsync(block, cancellationToken).ConfigureAwait(false);
            return [.. list.Select(e => new OnlineCallEnvironment(e.Label, e.Spec, e.InstancePath))];
        }
        catch (PlcConnectionException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception e) { throw Wrap(e, Host, "read the call environments"); }
        finally { _gate.Release(); }
    }

    /// <summary>Reads the networks of a code block and the operands they use, for a graphic view of LAD and FBD.
    /// Needs <see cref="OnlineOptions.DictionaryPath"/>.</summary>
    /// <param name="type">"OB", "FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    public Task<OnlineBlockNetworks> ReadBlockNetworksAsync(string type, int number, CancellationToken cancellationToken = default) =>
        RunAsync("read the networks", async ct =>
        {
            var blocks = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            if (_dictionaries.DictionaryCount == 0)
                throw new PlcConnectionException("No dictionaries: set OnlineOptions.DictionaryPath to read networks.", Host);
            if (block.Type is not ("OB" or "FB" or "FC"))
                throw new PlcConnectionException($"{block.Type}{block.Number} is not a code block.", Host);
            var source = await BlockSource.LoadAsync(_client, block, _dictionaries, ct).ConfigureAwait(false);
            var texts = await NetworkTexts.ReadAsync(_client, block, _dictionaries, null, ct).ConfigureAwait(false);
            return ToNetworks(source, texts);
        }, cancellationToken);

    internal static OnlineBlockNetworks ToNetworks(BlockSource source, IReadOnlyDictionary<string, NetworkText> texts)
    {
        var networks = source.Networks.Select((x, i) =>
        {
            var text = (string?)x.Attribute("RefID") is { } id ? texts.GetValueOrDefault(id) : null;
            return new OnlineNetwork(i + 1, (string?)x.Attribute("Lang") ?? "", x.ToString(System.Xml.Linq.SaveOptions.DisableFormatting))
            {
                Title = string.IsNullOrWhiteSpace(text?.Title) ? null : text.Title,
                Comment = string.IsNullOrWhiteSpace(text?.Comment) ? null : text.Comment,
            };
        }).ToList();
        var operands = source.Operands.ToDictionary(o => o.Key, o => new NetworkOperand(o.Value.Name, o.Value.Address?.Text,
            o.Value.Size.Bytes, o.Value.IsBool, o.Value.Constant));
        return new OnlineBlockNetworks(ToPublic(source.Info), networks, operands);
    }

    private async Task<(S7CommPlusClient Client, DebugInfoPrepared? Exact, PreparedMonitor? Prepared)> PrepareMonitorAsync(string type, int number,
        BlockMonitorOptions options, string cacheRoot, CancellationToken ct)
    {
        S7CommPlusClient? client = null;
        try
        {
            var blocks = await RunAsync("read the blocks", c => LoadBlocksAsync(refresh: false, c), ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            if (block.Type is not ("OB" or "FB" or "FC"))
                throw new PlcConnectionException($"{block.Type}{block.Number} is not a code block.", Host);
            client = await MonitorPipeline.OpenAsync(Host, _options.Password, ct).ConfigureAwait(false);
            string cacheDir = MonitorPipeline.CacheDir(cacheRoot, string.Join("_", Host.Split(Path.GetInvalidFileNameChars())));
            // first the measuring points of the debug information (as the block editor); null when that way does not apply
            // firmware V2.x: with the release only the measuring points of the debug information are used
            var exact = await DebugInfoPipeline.PrepareAsync(client, Host, block, _dictionaries, cacheDir, options.AllowRealCpu,
                options.Progress, ct, options.Instance, v2DiTriggers: options.AllowRealCpu).ConfigureAwait(false);
            if (exact is not null) return (client, exact, null);
            var prepared = await MonitorPipeline.PrepareAsync(client, Host, _options.Password, block, _dictionaries,
                cacheDir, allowUnverifiedPositions: false, options.Progress, ct, options.Instance).ConfigureAwait(false);
            return (client, null, prepared);
        }
        catch (Exception e)
        {
            client?.Dispose();
            if (e is PlcConnectionException) throw;
            if (e is OperationCanceledException && ct.IsCancellationRequested) throw;
            // without the release the model has to know the measuring points; with it the debug information gives them
            if (e is MonitorSafetyException && !options.AllowRealCpu && !MonitorSafety.IsSimulatorHost(Host))
                throw new PlcOperationNotAllowedException(e.Message +
                    " With the release for this CPU the measuring points of the debug information are used.", Host);
            throw Wrap(e, Host, "prepare the monitoring");
        }
    }
}
