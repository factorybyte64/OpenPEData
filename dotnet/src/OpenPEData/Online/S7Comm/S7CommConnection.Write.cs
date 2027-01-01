using System;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7Comm.Protocol;

namespace OpenPEData.Online.S7Comm;

public sealed partial class S7CommConnection
{
    /// <summary>Order number of S7-PLCSIM (V5): the simulation may be written even when it simulates a fail-safe or H CPU.</summary>
    internal bool IsSimulation => OrderNumber?.StartsWith("6ES7 841", StringComparison.Ordinal) == true;

    /// <summary>Fail-safe CPU by order number: the letter after the digit behind the hyphen is F (6ES7 315-2FJ14, 6ES7 151-7FA21);
    /// S7-1200: the second letter is F (6ES7 214-1AF40); S7-1500: F, S, G, U, W and J, drive controllers, software controllers.</summary>
    internal static bool IsFailSafeOrder(string? order) =>
        order is { Length: > 10 } o && o[8] == '-' && o[10] == 'F' ||
        order is not null && Regex.IsMatch(order.Trim(), @"^6(?:ES7|AG1|AG2)\s?(?:21\d-\d[A-Z]F|51\d-\d[FSGUWJ]|58\d-\dF|615-|67[27]-\d[FSUW])", RegexOptions.CultureInvariant);

    /// <summary>H (fault-tolerant) CPU by order number: 6ES7 41x-4H…/5H…/3H….</summary>
    internal static bool IsHighAvailabilityOrder(string? order) => order is { Length: > 10 } o && o[8] == '-' && o[10] == 'H';

    /// <summary>The operating state (SZL 16#0424) and the mode selector (SZL 16#0232 index 4, null when not reported).</summary>
    internal async Task<(string State, string? Selector)> ReadOperatingStateAsync(CancellationToken ct)
    {
        var state = await ReadSzlAsync(0x0424, 0, ct).ConfigureAwait(false);
        string? selector = null;
        try
        {
            var protection = await ReadSzlAsync(0x0232, 4, ct).ConfigureAwait(false);
            if (protection.Records.FirstOrDefault(r => r.Length >= 10) is { } pr)
                selector = S7CommTexts.ModeSelector(S7Read.U16(pr, 8));
        }
        catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
        {
        }
        return (state.Records.FirstOrDefault(r => r.Length >= 4) is { } st ? S7CommTexts.OperatingState(st[3]) : "", selector);
    }

    /// <summary>The central check of every write action: the permission in the options, fail-safe and H CPUs (only a
    /// simulation), then the action itself; every outcome goes to <see cref="S7CommOptions.Audit"/>. Nothing is repeated.</summary>
    /// <param name="action">Name in the audit record.</param>
    /// <param name="target">Address, block or CPU.</param>
    /// <param name="permission">Name of the option that allows the action, or null when <paramref name="allowed"/> is true.</param>
    /// <param name="run">The action; gets the operating state before and returns its result with the values before and after.</param>
    private async Task<T> GuardedAsync<T>(string action, string target, bool allowed, string permission,
        Func<string?, CancellationToken, Task<(T Result, string? Before, string? After)>> run, CancellationToken ct,
        bool recordResult = true)
    {
        string? state = null;
        try
        {
            if (!allowed)
                throw new PlcOperationNotAllowedException($"S7comm: {action} is not allowed: set S7CommOptions.{permission}.", Host);
            if (!IsSimulation && IsFailSafeOrder(OrderNumber))
                throw new PlcOperationNotAllowedException(
                    $"S7comm: {OrderNumber} is a fail-safe CPU; {action} is only allowed in a simulation.", Host);
            if (!IsSimulation && IsHighAvailabilityOrder(OrderNumber))
                throw new PlcOperationNotAllowedException(
                    $"S7comm: {OrderNumber} is an H CPU; it is only read, {action} is not offered.", Host);
            if ((Capabilities & S7CommCapabilities.Status) != 0)
                state = (await ReadOperatingStateAsync(ct).ConfigureAwait(false)).State;
            var (result, before, after) = await run(state, ct).ConfigureAwait(false);
            if (recordResult) Record(action, target, state, before, after, null);
            return result;
        }
        catch (Exception e) when (e is PlcConnectionException or FormatException or ArgumentException or OperationCanceledException)
        {
            Record(action, target, state, null, null, e is OperationCanceledException ? "cancelled" : e.Message);
            throw;
        }
    }

    private void Record(string action, string target, string? state, string? before, string? after, string? error)
        => _options.Audit?.Invoke(new S7CommAuditEntry(DateTime.Now, Host, OrderNumber, state, action, target, before, after, error));

    /// <summary>Writes values by absolute address, as for <see cref="ReadValuesAsync"/>: <c>MW10:INT</c> = <c>-5</c>,
    /// <c>DB1.DBD4:REAL</c> = <c>1.5</c>, <c>M1.0</c> = <c>TRUE</c>, <c>DB2.DBB0:STRING[20]</c> = <c>'text'</c>,
    /// <c>QB0</c> = <c>16#0F</c>. Each address is read before and after writing; the result names the value read back
    /// and an error when it differs (the program may overwrite outputs and bit memory in RUN). Needs
    /// <see cref="S7CommOptions.AllowWrite"/>, for inputs and peripheral addresses also
    /// <see cref="S7CommOptions.AllowInputAndPeripheryWrite"/>. Timers and counters are not written.</summary>
    /// <exception cref="PlcOperationNotAllowedException">The permission is missing, or the CPU is a fail-safe or H CPU.</exception>
    public Task<IReadOnlyList<S7CommWriteResult>> WriteValuesAsync(IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        Require(S7CommCapabilities.Values, "writing values");
        var addresses = values.Keys.ToList();
        var parsed = new S7Address?[addresses.Count];
        var data = new byte[addresses.Count][];
        var errors = new string?[addresses.Count];
        bool ioArea = false;
        for (int i = 0; i < addresses.Count; i++)
        {
            try
            {
                parsed[i] = S7Address.Parse(addresses[i]);
                ioArea |= parsed[i]!.Area is S7Area.Inputs or S7Area.Peripheral;
                data[i] = S7Encode.Value(parsed[i]!, values[addresses[i]] ?? "");
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                errors[i] = $"the value \"{values[addresses[i]]}\" cannot be written: {e.Message}";
            }
        }
        bool allowed = _options.AllowWrite && (!ioArea || _options.AllowInputAndPeripheryWrite);
        var permission = _options.AllowWrite ? nameof(S7CommOptions.AllowInputAndPeripheryWrite) : nameof(S7CommOptions.AllowWrite);
        return GuardedAsync<IReadOnlyList<S7CommWriteResult>>("write", string.Join(", ", addresses), allowed, permission, async (state, ct) =>
        {
            var before = await ReadValuesAsync(addresses, ct).ConfigureAwait(false);
            var writable = Enumerable.Range(0, addresses.Count).Where(i => errors[i] is null).ToList();
            await WriteItemsAsync(writable.Select(i => (parsed[i]!, data[i], i)).ToList(), errors, ct).ConfigureAwait(false);
            var after = await ReadValuesAsync(addresses, ct).ConfigureAwait(false);
            var results = new List<S7CommWriteResult>();
            for (int i = 0; i < addresses.Count; i++)
            {
                var error = errors[i];
                if (error is null && after[i].Error is { } readError) error = "written, but not read back: " + readError;
                else if (error is null && !after[i].Bytes.AsSpan().SequenceEqual(data[i]))
                    error = $"written, but the CPU shows {after[i].Value} (the program may overwrite the address)";
                results.Add(new S7CommWriteResult(addresses[i], before[i].Value, errors[i] is null ? after[i].Value : null, error));
                Record("write", addresses[i] + " = " + values[addresses[i]], state, before[i].Value, results[i].Value, error);
            }
            return (results, null, null);
        }, cancellationToken, recordResult: false);
    }

    /// <summary>Write Var with as many items per request as fit; values longer than a request are written in parts.
    /// Errors of single items go to <paramref name="errors"/>.</summary>
    private async Task WriteItemsAsync(List<(S7Address Address, byte[] Data, int Index)> items, string?[] errors, CancellationToken ct)
    {
        int maxPiece = Math.Max(2, (PduLength - 28) & ~1);
        var pieces = new List<(S7Address Address, byte[] Data, int Offset, int Index)>();
        foreach (var (a, d, index) in items)
            if (a.IsBit) pieces.Add((a, d, 0, index));
            else
                for (int o = 0; o < d.Length; o += maxPiece)
                    pieces.Add((a, d[o..Math.Min(d.Length, o + maxPiece)], o, index));
        int next = 0;
        while (next < pieces.Count)
        {
            int count = 0, size = 10 + 2;
            while (next + count < pieces.Count && count < MaxItemsPerRequest)
            {
                int len = pieces[next + count].Data.Length;
                int need = 12 + 4 + len + (len % 2);
                if (count > 0 && size + need > PduLength) break;
                size += need;
                count++;
            }
            var batch = pieces.GetRange(next, count);
            next += count;
            var param = new List<byte> { 0x05, (byte)batch.Count };
            var payload = new List<byte>();
            for (int k = 0; k < batch.Count; k++)
            {
                var (a, d, offset, _) = batch[k];
                param.AddRange(a.Item(offset, d.Length));
                bool bit = a.IsBit;
                int bits = bit ? 1 : d.Length * 8;
                payload.AddRange([0x00, bit ? (byte)0x03 : (byte)0x04, (byte)(bits >> 8), (byte)bits]);
                payload.AddRange(d);
                if (d.Length % 2 == 1 && k < batch.Count - 1) payload.Add(0);
            }
            var answer = await ExchangeAsync(S7PduType.Job, param.ToArray(), payload.ToArray(), ct).ConfigureAwait(false);
            for (int k = 0; k < batch.Count; k++)
            {
                byte rc = k < answer.Data.Length ? answer.Data[k] : (byte)0;
                if (rc != 0xFF) errors[batch[k].Index] ??= "not written: " + S7Pdu.ReturnCodeText(rc);
            }
        }
    }

    /// <summary>Sets the clock of the CPU (local time of the CPU, no time zone; milliseconds as given). Needs
    /// <see cref="S7CommOptions.AllowStateChange"/>. Returns the clock read back.</summary>
    /// <exception cref="PlcOperationNotAllowedException">The permission is missing, or the CPU is a fail-safe or H CPU.</exception>
    public Task<DateTime?> SetClockAsync(DateTime time, CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Status, "setting the clock");
        var target = time.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        return GuardedAsync("clock", target, _options.AllowStateChange, nameof(S7CommOptions.AllowStateChange), async (_, ct) =>
        {
            var before = await ReadClockAsync(ct).ConfigureAwait(false);
            var payload = new byte[10];
            payload[1] = S7Bcd.ToBcd(time.Year / 100);
            S7Encode.DateAndTime(time).CopyTo(payload, 2);
            await UserDataAsync(S7UserData.GroupTime, 0x02, payload, ct, noData: true).ConfigureAwait(false);
            var after = await ReadClockAsync(ct).ConfigureAwait(false);
            return (after, Text(before), Text(after));
        }, cancellationToken);

        static string? Text(DateTime? t) => t?.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>STOP, warm restart or cold restart. Needs <see cref="S7CommOptions.AllowStateChange"/>. A restart needs the
    /// mode selector in RUN or RUN-P. Waits up to
    /// <paramref name="wait"/> (default 10 s) for the new state and returns the operating state then.</summary>
    /// <exception cref="PlcOperationNotAllowedException">The permission is missing, the CPU is a fail-safe or H CPU, or the
    /// mode selector stands at STOP.</exception>
    public Task<string> SetOperatingStateAsync(S7CommStateRequest request, TimeSpan? wait = null,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(request)) throw new ArgumentOutOfRangeException(nameof(request));
        Require(S7CommCapabilities.Status, "changing the operating state");
        var action = request switch
        {
            S7CommStateRequest.Stop => "stop",
            S7CommStateRequest.WarmRestart => "warm-restart",
            _ => "cold-restart",
        };
        return GuardedAsync(action, "CPU", _options.AllowStateChange, nameof(S7CommOptions.AllowStateChange), async (state, ct) =>
        {
            var (_, selector) = await ReadOperatingStateAsync(ct).ConfigureAwait(false);
            if (request != S7CommStateRequest.Stop && selector == "STOP")
                throw new PlcOperationNotAllowedException("S7comm: the mode selector of the CPU stands at STOP; the CPU cannot be started.", Host);
            if (request == S7CommStateRequest.Stop)
            {
                var name = Encoding.ASCII.GetBytes("P_PROGRAM");
                await ExchangeAsync(S7PduType.Job, [0x29, 0, 0, 0, 0, 0, (byte)name.Length, .. name], [], ct).ConfigureAwait(false);
            }
            else
            {
                byte[] block = request == S7CommStateRequest.ColdRestart ? [(byte)'C', (byte)' '] : [];
                await PiServiceAsync("P_PROGRAM", block, ct).ConfigureAwait(false);
            }
            string want = request == S7CommStateRequest.Stop ? "STOP" : "RUN";
            var until = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(10));
            string now = state ?? "";
            while (true)
            {
                now = (await ReadOperatingStateAsync(ct).ConfigureAwait(false)).State;
                if (now == want || DateTime.UtcNow >= until) break;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
            return (now, state, now);
        }, cancellationToken);
    }

    /// <summary>Calls a program invocation service (PI, function 16#28) with a parameter block and the service name.</summary>
    internal async Task<S7Pdu> PiServiceAsync(string service, byte[] parameterBlock, CancellationToken ct)
    {
        var name = Encoding.ASCII.GetBytes(service);
        var param = new List<byte> { 0x28, 0, 0, 0, 0, 0, 0, 0xFD, (byte)(parameterBlock.Length >> 8), (byte)parameterBlock.Length };
        param.AddRange(parameterBlock);
        param.Add((byte)name.Length);
        param.AddRange(name);
        return await ExchangeAsync(S7PduType.Job, param.ToArray(), [], ct).ConfigureAwait(false);
    }
}
