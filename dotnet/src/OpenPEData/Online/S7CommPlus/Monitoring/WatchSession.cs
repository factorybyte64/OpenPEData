using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>
/// A running watch job on one block: created, subscribed and started; samples are read one by one
/// (each read requests the next sample, as TIA does). Dispose/StopAsync deletes subscription and job.
/// </summary>
internal sealed class WatchSession : IAsyncDisposable
{
    private static int _jobCounter = new Random().Next(1, 200);
    private readonly S7CommPlusClient _client;
    private readonly byte[] _echo;        // first 8 bytes of every result blob
    private bool _stopped;

    public WatchJobLayout Layout { get; }
    public uint JobId { get; }
    public uint SubscriptionId { get; }
    public uint RefId { get; }

    private WatchSession(S7CommPlusClient client, WatchJobLayout layout, byte[] echo, uint job, uint sub, uint rf)
    {
        _client = client; Layout = layout; _echo = echo; JobId = job; SubscriptionId = sub; RefId = rf;
    }

    /// <summary>Next job number (1..250). TIA numbers its jobs from 4 per connection; numbers must be 1 byte.</summary>
    internal static byte NextJobNumber() => (byte)(Interlocked.Increment(ref _jobCounter) % 250 + 1);

    public static async Task<WatchSession> StartAsync(S7CommPlusClient client, WatchBlockRef block,
        WatchJobLayout layout, CancellationToken ct = default, bool singleResult = false)
    {
        byte jobNo = NextJobNumber();
        uint tag = (uint)Random.Shared.Next() | 0x01000000u;
        byte[] bref = block.Encode(jobNo, tag);
        string name = "WatchJob_" + jobNo;
        uint job = await client.CreateWatchJobAsync("Tis" + name, layout.Definition, bref, ct).ConfigureAwait(false);
        uint sub, rf;
        try
        {
            (sub, rf) = await client.SubscribeWatchJobAsync(job, name, ct).ConfigureAwait(false);
        }
        catch
        {
            try { await client.DeleteObjectAsync(job, ct).ConfigureAwait(false); } catch { /* best effort */ }
            throw;
        }
        ulong rv = await client.StartWatchJobAsync(job, rf, ct).ConfigureAwait(false);
        var s = new WatchSession(client, layout, bref.AsSpan(1, 8).ToArray(), job, sub, rf) { SingleResult = singleResult };
        if (rv != 0)
        {
            await s.StopAsync().ConfigureAwait(false);
            throw new S7ReturnCodeException("start watch job", rv);
        }
        return s;
    }

    /// <summary>
    /// Wait for the next sample of this job. Notifications of other (or already deleted) jobs are skipped.
    /// Note: the wait is not cancellable without breaking the PDU framing; the CPU answers every request.
    /// </summary>
    public async Task<WatchSample> ReadSampleAsync(CancellationToken ct = default)
    {
        int faulted = 0;
        while (true)
        {
            // also checked here: while the CPU repeats an older result the wait below returns at once every time
            ct.ThrowIfCancellationRequested();
            var n = await NextNotificationAsync(ct).ConfigureAwait(false);
            byte[]? blob = n.SubscriptionObjectId == SubscriptionId && n.Values.TryGetValue(1, out var v) &&
                           v.Scalar is byte[] b && b.Length >= 8 ? b : null;
            bool mine = blob is not null && blob.AsSpan(0, 8).SequenceEqual(_echo);
            // this job in any state (byte 1 of the echo is the job state)
            bool ours = blob is not null && blob[0] == _echo[0] && blob.AsSpan(2, 6).SequenceEqual(_echo.AsSpan(2, 6));
            bool complete = mine && blob!.Length >= Layout.ResultSize;
            // The next result is requested only for a result of this job, and not after the one result a job that is
            // deleted right away is started for. The CPU reuses the object numbers: a result that was requested and
            // not read arrives under the same subscription number while a later job runs. Requesting again for such
            // a leftover leaves one more behind with every job, and every job waits longer than the one before.
            if (ours && !(complete && SingleResult))
                await _client.RequestWatchSampleAsync(RefId).ConfigureAwait(false);
            // byte 1 of the echo is a job state: 0 = recording; 5 was seen on FW V2.9 for jobs with a call
            // condition that never record (all data zero), intermittently (~1 of 10 starts). Restarting helps.
            if (!mine && blob is not null && blob[1] != 0 && blob[0] == _echo[0] && blob.AsSpan(2, 6).SequenceEqual(_echo.AsSpan(2, 6)))
            {
                if (++faulted >= FaultLimit) throw new WatchJobFaultException(blob[1]);
                continue;
            }
            if (!mine) continue;
            var data = (byte[])n.Values[1].Scalar!;
            if (data.Length < Layout.ResultSize) continue;   // first (empty) notification right after the start
            return WatchSample.Parse(Layout, data);
        }
    }

    // Only the wait for a notification is cancelled; the PDU being read is always read to its end by the
    // session (S7Session.ReadPduDataAsync), and the next request picks the pending read up.
    private Task<SubscriptionNotification> NextNotificationAsync(CancellationToken ct) => _client.ReadNotificationAsync(ct);

    /// <summary>
    /// Like <see cref="ReadSampleAsync(CancellationToken)"/>, but gives up after <paramref name="timeout"/> (e.g. the
    /// block is not called, or a call condition never matches) or when <paramref name="abort"/> fires (Ctrl+C).
    /// Only the wait is given up: the connection stays usable, so the caller deletes the job and closes the session
    /// in the regular way (dropping the connection with a read pending makes the CPU
    /// log 16#4427 "System initiated session termination").
    /// </summary>
    public async Task<WatchSample?> ReadSampleAsync(TimeSpan timeout, CancellationToken abort = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(abort);
        cts.CancelAfter(timeout);
        try { return await ReadSampleAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (abort.IsCancellationRequested) Aborted = true; else TimedOut = true;
            return null;
        }
    }

    /// <summary>The job is started for one result and then deleted: no further result is requested after it.</summary>
    public bool SingleResult { get; init; }

    /// <summary>Consecutive notifications with a job state other than 0 before the job counts as faulted.</summary>
    public static int FaultLimit { get; set; } = 20;

    /// <summary>
    /// Start a job and read its first sample; a job that reports a fault state (see <see cref="WatchJobFaultException"/>)
    /// is deleted and started again, up to <paramref name="attempts"/> times. Returns the session and its first sample,
    /// or a null sample after a timeout (the connection must then be closed).
    /// <para>With <paramref name="restartAfter"/> a job that has not recorded within that time is deleted and started
    /// again until <paramref name="timeout"/> is over: now and then a job that is started does not record although its
    /// code is executed, and a new start helps.</para>
    /// </summary>
    public static async Task<(WatchSession Session, WatchSample? First)> StartAndReadAsync(S7CommPlusClient client,
        WatchBlockRef block, WatchJobLayout layout, TimeSpan timeout, int attempts = 3, CancellationToken abort = default,
        TimeSpan? restartAfter = null, bool singleResult = false)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 1; ; )
        {
            var s = await StartAsync(client, block, layout, singleResult: singleResult).ConfigureAwait(false);
            try
            {
                var left = timeout - watch.Elapsed;
                bool last = restartAfter is not { } r || left <= r;
                var sample = await s.ReadSampleAsync(last ? (left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1)) : restartAfter!.Value, abort).ConfigureAwait(false);
                if (sample is not null || last || s.Aborted) return (s, sample);
                await s.StopAsync().ConfigureAwait(false);   // not recorded in time: only the wait was given up, start anew
            }
            catch (WatchJobFaultException) when (i < attempts)
            {
                i++;
                await s.StopAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>A sample did not arrive in time (the job is still there until <see cref="StopAsync"/>).</summary>
    public bool TimedOut { get; private set; }

    /// <summary>The wait was given up on request (Ctrl+C).</summary>
    public bool Aborted { get; private set; }

    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        try { await _client.DeleteObjectAsync(SubscriptionId).ConfigureAwait(false); } catch { /* ignore */ }
        try { await _client.DeleteObjectAsync(JobId).ConfigureAwait(false); } catch { /* ignore */ }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}

/// <summary>The CPU reports the watch job in a state other than "recording" (byte 1 of the result echo).</summary>
internal sealed class WatchJobFaultException(byte state)
    : Exception($"The CPU reports the watch job in state {state} (not recording); the job was restarted too often.")
{
    public byte State { get; } = state;
}
