using System.Runtime.CompilerServices;

namespace OpenPEData.Online.S7CommPlus.Values;

/// <summary>What a poll loop reads from.</summary>
internal interface IPollSource : IAsyncDisposable
{
    Task<IReadOnlyList<OnlineValue>> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Reads at a fixed interval until it is canceled, and connects again after an interruption.</summary>
internal static class PollLoop
{
    // Pause when nothing can be read, also at interval 0: no request would slow the loop down.
    private static readonly TimeSpan IdlePause = TimeSpan.FromSeconds(1);

    /// <param name="connect">Opens the source; its first call may fail and ends the loop then.</param>
    /// <param name="reconnect">False: a lost connection ends the loop with its exception.</param>
    public static async IAsyncEnumerable<OnlineSample> RunAsync(Func<CancellationToken, Task<IPollSource>> connect, PollOptions options,
        bool reconnect, TimeProvider time, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IPollSource? source = null;
        IReadOnlyList<OnlineValue>? last = null;
        long number = 0, due = time.GetTimestamp();
        int failures = 0;
        bool connected = false;
        try
        {
            while (true)
            {
                OnlineSample? sample = null;
                PlcConnectionException? lost = null;
                try
                {
                    if (source is null)
                    {
                        source = await connect(cancellationToken).ConfigureAwait(false);
                        if (connected) options.Connection?.Report(new PollConnectionState(true, Now(), null, null));
                        connected = true;
                    }
                    await PauseAsync(time.GetElapsedTime(time.GetTimestamp(), due)).ConfigureAwait(false);
                    long start = time.GetTimestamp();
                    // from the time the reading was due, so delays do not add up; missed ones are not made up for
                    due = (due + Ticks(options.Interval) >= start ? due : start) + Ticks(options.Interval);
                    var values = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
                    sample = new OnlineSample(++number, Now(), time.GetElapsedTime(start), values);
                    failures = 0;
                    if (values.All(v => !v.Succeeded)) due = Math.Max(due, time.GetTimestamp() + Ticks(IdlePause));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { yield break; }
                catch (PlcConnectionException e) when (reconnect && connected && e is not PlcAccessDeniedException) { lost = e; }

                if (lost is not null)
                {
                    if (source is not null) await source.DisposeAsync().ConfigureAwait(false);
                    source = null;
                    var delay = RetryDelay(failures++, options.MaxReconnectDelay);
                    options.Connection?.Report(new PollConnectionState(false, Now(), lost.Message, delay));
                    try { await PauseAsync(delay).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { yield break; }
                    continue;
                }
                if (options.OnlyChanges && last is not null && Same(last, sample!.Values)) continue;
                last = sample!.Values;
                yield return sample;
            }
        }
        finally
        {
            if (source is not null) await source.DisposeAsync().ConfigureAwait(false);
        }

        DateTime Now() => time.GetUtcNow().UtcDateTime;
        long Ticks(TimeSpan span) => (long)(span.TotalSeconds * time.TimestampFrequency);
        Task PauseAsync(TimeSpan span)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return span > TimeSpan.Zero ? Task.Delay(span, time, cancellationToken) : Task.CompletedTask;
        }
    }

    /// <summary>1, 2, 4, 8 … seconds, at most <paramref name="max"/>.</summary>
    internal static TimeSpan RetryDelay(int failures, TimeSpan max)
    {
        var delay = TimeSpan.FromSeconds(1 << Math.Min(failures, 16));
        return delay < max ? delay : max;
    }

    internal static bool Same(IReadOnlyList<OnlineValue> a, IReadOnlyList<OnlineValue> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Error == p.Second.Error &&
            System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(p.First.Value, p.Second.Value));
}
