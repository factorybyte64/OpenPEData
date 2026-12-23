using OpenPEData.Online.S7CommPlus.Values;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>Options of <see cref="S7CommPlusPoller.RunAsync"/>.</summary>
public sealed record PollOptions
{
    /// <summary>Time from one reading to the next (default 1 s). Zero reads again as soon as the values have arrived, which
    /// adds to the communication load of the CPU.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Report the first reading and then only those in which a value or an error changed.</summary>
    public bool OnlyChanges { get; init; }

    /// <summary>Longest pause between two attempts to connect again (default 30 s); the pauses start at 1 s and double.</summary>
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Receives each loss of the connection and each new connection.</summary>
    public IProgress<PollConnectionState>? Connection { get; init; }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Interval, TimeSpan.Zero, nameof(Interval));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Interval, TimeSpan.FromDays(1), nameof(Interval));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxReconnectDelay, TimeSpan.Zero, nameof(MaxReconnectDelay));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxReconnectDelay, TimeSpan.FromDays(1), nameof(MaxReconnectDelay));
    }
}

/// <summary>A change of the connection of <see cref="S7CommPlusPoller"/>.</summary>
/// <param name="IsConnected">True: connected again; false: the connection was lost, or an attempt to connect failed.</param>
/// <param name="TimestampUtc">Time of the change (UTC).</param>
/// <param name="Error">Why the connection was lost.</param>
/// <param name="RetryIn">Pause until the next attempt.</param>
public sealed record PollConnectionState(bool IsConnected, DateTime TimestampUtc, string? Error, TimeSpan? RetryIn);

/// <summary>Polls variables of an S7-1200 or S7-1500 CPU over a long time: it opens its own connection and opens a new one
/// when the connection is lost.</summary>
public static class S7CommPlusPoller
{
    /// <summary>
    /// Reads variables at a fixed interval until <paramref name="cancellationToken"/> is canceled. After an interruption it
    /// connects again and resolves the variables anew. The sequence only ends with an exception if the first connection
    /// fails or the CPU refuses the login.
    /// </summary>
    /// <param name="host">Host name or IP address of the CPU.</param>
    /// <param name="variables">The variables, as for <see cref="S7CommPlusConnection.ReadValuesAsync"/>.</param>
    /// <param name="connection">Options of the connection; null for the defaults.</param>
    /// <param name="options">Options of the polling; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the polling.</param>
    /// <exception cref="PlcConnectionException">The first connection failed.</exception>
    /// <exception cref="PlcAccessDeniedException">The CPU refused the password.</exception>
    public static IAsyncEnumerable<OnlineSample> RunAsync(string host, IReadOnlyList<string> variables,
        S7CommPlusOptions? connection = null, PollOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        S7CommPlusConnection.CheckVariables(variables);
        options ??= new PollOptions();
        options.Validate();
        return PollLoop.RunAsync(async ct => new Source(await S7CommPlusConnection.ConnectAsync(host, connection, ct).ConfigureAwait(false),
            variables, owned: true), options, reconnect: true, TimeProvider.System, cancellationToken);
    }

    /// <summary>A connection as the source of a poll loop.</summary>
    /// <param name="owned">Close the connection with the loop.</param>
    internal sealed class Source(S7CommPlusConnection plc, IReadOnlyList<string> variables, bool owned) : IPollSource
    {
        public Task<IReadOnlyList<OnlineValue>> ReadAsync(CancellationToken cancellationToken) => plc.ReadValuesAsync(variables, cancellationToken);

        public ValueTask DisposeAsync() => owned ? plc.DisposeAsync() : ValueTask.CompletedTask;
    }
}
