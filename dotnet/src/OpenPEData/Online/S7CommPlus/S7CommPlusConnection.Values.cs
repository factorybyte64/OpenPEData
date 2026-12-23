using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Values;

namespace OpenPEData.Online.S7CommPlus;

public sealed partial class S7CommPlusConnection
{
    // Items per read request if the CPU does not tell its limit; it is 50 for an S7-1200 and 100 for an S7-1500.
    private const int DefaultItemsPerRead = 20;

    // Bytes of a read request besides the addresses: header 18, counts 4, object qualifier 23, integrity id 5, end 4.
    private const int RequestOverhead = 54;

    private VariableReader? _reader;

    /// <summary>
    /// Reads the current values of variables. A variable is given as for <see cref="WatchAsync"/>: a PLC tag (name or
    /// address such as "%M10.0") or a data block variable ("DbName.Member"). A structure gives all its elements; a
    /// one-dimensional array of numbers, bools or strings gives one value with all of them. A variable that is not found or
    /// cannot be read carries an error; the others are still read.
    /// </summary>
    /// <remarks>
    /// The names are resolved with the first reading and kept, so reading the same variables again takes one request, or
    /// several for long lists. A variable that was changed in the CPU is refused by it and resolved anew. The values need not
    /// come from the same cycle of the CPU.
    /// </remarks>
    /// <param name="variables">The variables to read.</param>
    /// <exception cref="PlcConnectionException">The CPU does not answer.</exception>
    public Task<IReadOnlyList<OnlineValue>> ReadValuesAsync(IReadOnlyList<string> variables, CancellationToken cancellationToken = default)
    {
        CheckVariables(variables);
        return RunStepsAsync("read the values", async (ct, nextStep) =>
        {
            _reader ??= new VariableReader(_client.ReadMultiVariablesAsync, ResolveForReadingAsync,
                await ReadLimitsAsync(ct).ConfigureAwait(false), TimeProvider.System);
            return await _reader.ReadAsync(variables, nextStep, ct).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>
    /// Polls variables: reads them with <see cref="ReadValuesAsync"/> at a fixed interval until
    /// <paramref name="cancellationToken"/> is canceled. Other requests of the connection run in between.
    /// <see cref="WatchAsync"/> lets the CPU report changes instead; <see cref="S7CommPlusPoller"/> also connects again after
    /// an interruption.
    /// </summary>
    /// <param name="variables">The variables to read.</param>
    /// <param name="interval">Time from one reading to the next (default 1 s). Zero reads again as soon as the values have
    /// arrived, which adds to the communication load of the CPU. A reading that takes longer than the interval is followed
    /// by the next one at once; missed readings are not made up for.</param>
    /// <param name="onlyChanges">Report the first reading and then only those in which a value or an error changed.</param>
    /// <param name="cancellationToken">Ends the polling.</param>
    /// <exception cref="PlcConnectionException">The connection was lost.</exception>
    public IAsyncEnumerable<OnlineSample> PollValuesAsync(IReadOnlyList<string> variables, TimeSpan? interval = null,
        bool onlyChanges = false, CancellationToken cancellationToken = default)
    {
        CheckVariables(variables);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var options = new PollOptions { Interval = interval ?? TimeSpan.FromSeconds(1), OnlyChanges = onlyChanges };
        options.Validate();
        return PollLoop.RunAsync(_ => Task.FromResult<IPollSource>(new S7CommPlusPoller.Source(this, variables, owned: false)), options,
            reconnect: false, TimeProvider.System, cancellationToken);
    }

    internal static void CheckVariables(IReadOnlyList<string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (variables.Count == 0 || variables.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("At least one variable is needed, and no name may be empty.", nameof(variables));
    }

    private async Task<ReadLimits> ReadLimitsAsync(CancellationToken ct)
    {
        var limits = await _client.ReadSystemLimitsAsync(ct).ConfigureAwait(false);
        int items = limits.GetValueOrDefault(1u)?.Scalar is { } limit && Convert.ToInt32(limit) is > 0 and var max ? max : DefaultItemsPerRead;
        return new ReadLimits(items, IsEncrypted ? int.MaxValue : S7Session.MaxLegacyRequest - RequestOverhead);
    }

    private async Task<IReadOnlyList<ReadTarget>> ResolveForReadingAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        _blocks = null;     // the program may have changed
        return await LookUpAsync(names, expand: true, wholeArrays: true, ct).ConfigureAwait(false);
    }
}
