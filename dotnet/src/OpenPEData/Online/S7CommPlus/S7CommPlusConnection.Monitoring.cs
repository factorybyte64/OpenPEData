using System.Runtime.CompilerServices;
using OpenPEData.Online.S7CommPlus.Monitoring;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>Options of <see cref="S7CommPlusConnection.MonitorBlockAsync"/>.</summary>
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
    /// <see cref="S7CommPlusConnection.ReadBlockNetworksAsync"/>. Empty for GRAPH blocks.</summary>
    public IReadOnlyList<MonitoredNetwork> Networks { get; init; } = [];

    /// <summary>Steps of a GRAPH block; empty for other blocks.</summary>
    public IReadOnlyList<MonitoredStep> Steps { get; init; } = [];

    /// <summary>Transitions of a GRAPH block; empty for other blocks.</summary>
    public IReadOnlyList<MonitoredTransition> Transitions { get; init; } = [];
}

public sealed partial class S7CommPlusConnection
{
    // A cancelled monitoring gives up its wait, deletes its job and then ends the session, so nothing is left in the
    // CPU. A CPU that does not answer any more is given this long for it; then the connection is dropped.
    private static readonly TimeSpan EndGrace = TimeSpan.FromSeconds(5);

    private static async Task<T> EndInTime<T>(Task<T> step, CancellationToken cancelled)
    {
        if (!step.IsCompleted)
        {
            var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancelled.Register(() => asked.TrySetResult());
            if (await Task.WhenAny(step, asked.Task).ConfigureAwait(false) != step)
                return await step.WaitAsync(EndGrace).ConfigureAwait(false);
        }
        return await step.ConfigureAwait(false);
    }

    /// <summary>
    /// Program status of a code block, as "Monitoring on" in the block editor: one sample per execution until
    /// <paramref name="cancellationToken"/> is canceled. Only reads; uses a connection of its own on port 102.
    /// The sequence ends without a sample if the block is not executed within <see cref="BlockMonitorOptions.SampleTimeout"/>.
    /// </summary>
    /// <remarks>
    /// Monitoring sets the measuring points of the debug information the CPU holds for the block, the ones the block
    /// editor uses; a GRAPH sequence gets one measuring point at its start. On a real CPU the operating state is checked
    /// after every sample and monitoring ends when the CPU leaves RUN. It is refused for a block without debug
    /// information, for CPU types it was not verified with and for firmware older than V2.5; a fail-safe CPU is refused
    /// unless it is a simulation.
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
            throw new PlcConnectionException(NoDictionaries, Host);
        var (client, exact, prepared) = await PrepareMonitorAsync(type, number, options, cancellationToken).ConfigureAwait(false);
        if (exact is not null)
        {
            await using var exactRun = new DebugInfoRun(client, exact, options.SampleTimeout, options.KeepWaiting);
            foreach (string note in exact.Notes) options.Progress?.Report(note);
            options.Progress?.Report("Measuring points from the debug information of the block.");
            while (!cancellationToken.IsCancellationRequested)
            {
                (int Number, List<ElementValue> Values)? sample;
                try { sample = await EndInTime(exactRun.NextAsync(cancellationToken), cancellationToken).ConfigureAwait(false); }
                catch (TimeoutException) { break; }
                catch (Exception e) { throw Wrap(e, Host, "monitor the block"); }
                if (sample is null)
                {
                    if (cancellationToken.IsCancellationRequested) break;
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
                yield return new BlockMonitorSample(sample.Value.Number, DateTime.Now, NetworkStatusText.Render(networks))
                {
                    Networks = [.. networks.Select(ToPublic)],
                };
            }
            yield break;
        }
        await using var run = new GraphRun(client, prepared!, options.SampleTimeout, options.KeepWaiting);
        foreach (string note in prepared!.Notes) options.Progress?.Report(note);
        while (!cancellationToken.IsCancellationRequested)
        {
            (int Number, List<GraphStepStatus> Steps, List<GraphTransitionStatus> Transitions)? snapshot;
            try { snapshot = await EndInTime(run.NextAsync(cancellationToken), cancellationToken).ConfigureAwait(false); }
            catch (TimeoutException) { break; }
            catch (Exception e) { throw Wrap(e, Host, "monitor the block"); }
            if (snapshot is null)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (run.LeftRun) throw new PlcConnectionException("The CPU left RUN: monitoring stopped.", Host);
                break;
            }
            var (count, steps, transitions) = snapshot.Value;
            yield return new BlockMonitorSample(count, DateTime.Now, GraphMonitor.Render((steps, transitions), prepared.Graph.PositionNotes()))
            {
                Steps = ToPublic(steps),
                Transitions = ToPublic(transitions),
            };
        }
    }

    private static MonitoredStep[] ToPublic(List<GraphStepStatus> steps) => [.. steps.Select(s => new MonitoredStep(s.Number, s.Name, s.Initial, s.Active,
        s.TimeMs, s.UninterruptedMs, [.. s.Actions.Select(a => new MonitoredAction(a.Qualifier, a.Operand, a.Value, a.Time))],
        [.. s.Interlock.Select(ToPublic)], [.. s.Supervision.Select(ToPublic)], s.Successors))];

    private static MonitoredTransition[] ToPublic(List<GraphTransitionStatus> transitions) => [.. transitions.Select(t => new MonitoredTransition(t.Number,
        t.Name, t.Valid, t.Fulfilled, [.. t.Condition.Select(ToPublic)], t.Target))];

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
                new("Measuring points", "from the debug information the CPU holds for the block; a GRAPH sequence: one at its start", false),
                new("Blocks without debug information", "not shown", false),
                new("Real CPU", s.Simulator ? "simulation" : "RUN is checked after every sample; monitoring ends when the CPU leaves RUN", !s.Simulator),
            ]);
        }, cancellationToken);

    /// <summary>Assesses whether the program status of a code block can be shown. Reads the block; sets no measuring
    /// point.</summary>
    /// <param name="type">"OB", "FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    public Task<BlockMonitorAssessment> AssessBlockMonitoringAsync(string type, int number, CancellationToken cancellationToken = default)
    {
        if (_dictionaries.DictionaryCount == 0)
            throw new PlcConnectionException(NoDictionaries, Host);
        return RunAsync("assess the block", async ct =>
        {
            var blocks = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            var safety = await CpuSafetyAsync(ct).ConfigureAwait(false);
            var a = await MonitorPipeline.AssessAsync(_client, block, _dictionaries, safety, ct).ConfigureAwait(false);
            return new BlockMonitorAssessment(new OnlineBlock(block.Type, block.Number, block.Name, null), (BlockMonitorVerdict)(int)a.Verdict,
                a.Reason, a.Networks, a.HasDebugInfo, a.KnowHowProtected);
        }, cancellationToken);
    }

    /// <summary>Lists the ways a function or function block is called in the program of the CPU, for
    /// <see cref="BlockMonitorOptions.Instance"/>. Reads the calling blocks; the first call can take a while.</summary>
    /// <param name="type">"FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    public async Task<IReadOnlyList<OnlineCallEnvironment>> ReadCallEnvironmentsAsync(string type, int number,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_dictionaries.DictionaryCount == 0)
            throw new PlcConnectionException(NoDictionaries, Host);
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

    /// <summary>Reads the networks of a code block and the operands they use, for a graphic view of LAD and FBD.</summary>
    /// <param name="type">"OB", "FB" or "FC".</param>
    /// <param name="number">Block number.</param>
    public Task<OnlineBlockNetworks> ReadBlockNetworksAsync(string type, int number, CancellationToken cancellationToken = default) =>
        RunAsync("read the networks", async ct =>
        {
            var blocks = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            if (_dictionaries.DictionaryCount == 0)
                throw new PlcConnectionException(NoDictionaries, Host);
            if (block.Type is not ("OB" or "FB" or "FC"))
                throw new PlcConnectionException($"{block.Type}{block.Number} is not a code block.", Host);
            var source = await BlockSource.LoadAsync(_client, block, _dictionaries, ct).ConfigureAwait(false);
            var texts = await NetworkTexts.ReadAsync(_client, block, _dictionaries, TextLanguage, ct).ConfigureAwait(false);
            return ToNetworks(source, texts);
        }, cancellationToken);

    /// <summary>Reads the interface of a code block: sections, members and start values.</summary>
    internal Task<Blocks.Export.BlockInterface> ReadBlockInterfaceAsync(string type, int number, CancellationToken cancellationToken = default) =>
        RunAsync("read the interface", async ct =>
        {
            var blocks = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            if (_dictionaries.DictionaryCount == 0) throw new PlcConnectionException(NoDictionaries, Host);
            var read = await Blocks.BlockSourceReader.ReadAsync(_client, block, blocks, _dictionaries, ct).ConfigureAwait(false);
            var names = blocks.Where(b => b.IsProgramBlock).ToDictionary(b => b.RelationId, b => b.Name);
            return Blocks.Export.BlockInterface.Parse(read.Xml("2544") is { } xml ? System.Xml.Linq.XElement.Parse(xml) : null, block.Type,
                Blocks.Export.BlockInterface.ParseComments(read.Attributes.FirstOrDefault(a => a.Id == 2546 && a.Xml is not null)?.Xml),
                id => names.GetValueOrDefault(id), valuesInDeclaration: true);
        }, cancellationToken);

    internal static OnlineBlockNetworks ToNetworks(BlockSource source, IReadOnlyDictionary<string, NetworkText> texts)
    {
        var names = Blocks.ReferenceNames.Parse(source.IntRefData);
        var networks = source.Networks.Select((x, i) =>
        {
            string language = (string?)x.Attribute("Lang") ?? "";
            var (lines, at) = EditorLines(i + 1, language, x, names, source.IntRefData);
            var text = (string?)x.Attribute("RefID") is { } id ? texts.GetValueOrDefault(id) : null;
            return new OnlineNetwork(i + 1, language, x.ToString(System.Xml.Linq.SaveOptions.DisableFormatting))
            {
                Title = string.IsNullOrWhiteSpace(text?.Title) ? null : text.Title,
                Comment = string.IsNullOrWhiteSpace(text?.Comment) ? null : text.Comment,
                Lines = lines, StatementLines = at,
            };
        }).ToList();
        var operands = source.Operands.ToDictionary(o => o.Key, o => new NetworkOperand(o.Value.Name, o.Value.Address?.Text,
            o.Value.Size.Bytes, o.Value.IsBool, o.Value.Constant));
        if (!GraphMonitor.IsGraph(source)) return new OnlineBlockNetworks(ToPublic(source.Info, null), networks, operands);
        var (steps, transitions) = new GraphMonitor(source).Evaluate(null);
        return new OnlineBlockNetworks(ToPublic(source.Info, null), networks, operands) { Steps = ToPublic(steps), Transitions = ToPublic(transitions) };
    }

    /// <summary>The lines of an STL or SCL network and the line of each statement that gets a status.</summary>
    private static (List<string>? Lines, List<int> StatementLines) EditorLines(int number, string language, System.Xml.Linq.XElement network,
        Dictionary<string, string> names, System.Xml.Linq.XElement? intRef)
    {
        if (language.StartsWith("STL", StringComparison.Ordinal))
        {
            List<string> lines = [];
            List<int> at = [];
            foreach (string statement in Blocks.StlRenderer.EditorLines(network, names, intRef))
            {
                at.Add(lines.Count);
                lines.AddRange(statement.Split('\n'));
            }
            return (lines, at);
        }
        if (network.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootStatements") is not { } root) return (null, []);
        return Blocks.SclRenderer.EditorLines(root, new SclNetwork(number, network).Statements.Select(s => s.Element!));
    }

    private async Task<(S7CommPlusClient Client, DebugInfoPrepared? Exact, PreparedGraph? Prepared)> PrepareMonitorAsync(string type, int number,
        BlockMonitorOptions options, CancellationToken ct)
    {
        S7CommPlusClient? client = null;
        try
        {
            var blocks = await RunAsync("read the blocks", c => LoadBlocksAsync(refresh: false, c), ct).ConfigureAwait(false);
            var block = Find(blocks, type, number);
            if (block.Type is not ("OB" or "FB" or "FC"))
                throw new PlcConnectionException($"{block.Type}{block.Number} is not a code block.", Host);
            client = await MonitorPipeline.OpenAsync(Host, _options.Password, ct).ConfigureAwait(false);
            // the measuring points of the debug information, as the block editor; null for a GRAPH sequence and for a
            // block without debug information
            var exact = await DebugInfoPipeline.PrepareAsync(client, Host, block, _dictionaries, options.Progress, ct, options.Instance)
                .ConfigureAwait(false);
            if (exact is { Jobs.Count: 0 })
                throw new PlcOperationNotAllowedException(
                    $"{block.Type}{block.Number}: the block has no measuring points, there is no program status to show.", Host);
            if (exact is not null) return (client, exact, null);
            var graph = await MonitorPipeline.PrepareGraphAsync(client, Host, block, _dictionaries, ct, options.Instance).ConfigureAwait(false);
            if (graph is null)
                throw new PlcOperationNotAllowedException(
                    $"{block.Type}{block.Number}: the CPU holds no debug information for this block, its program status cannot be shown.", Host);
            return (client, null, graph);
        }
        catch (Exception e)
        {
            client?.Dispose();
            if (e is PlcConnectionException) throw;
            if (e is OperationCanceledException && ct.IsCancellationRequested) throw;
            if (e is MonitorSafetyException) throw new PlcOperationNotAllowedException(e.Message, Host);
            throw Wrap(e, Host, "prepare the monitoring");
        }
    }
}
