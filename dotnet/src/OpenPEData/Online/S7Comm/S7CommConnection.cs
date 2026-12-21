using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7Comm.Protocol;
using OpenPEData.Online.S7Comm.Transport;

namespace OpenPEData.Online.S7Comm;

/// <summary>Connection to an S7-300/400 CPU (or another CPU with the S7comm protocol, such as ET 200 CPUs, WinAC and
/// S7-1200/1500 with PUT/GET) over ISO-on-TCP: status, system status lists, values, blocks, program status and the
/// diagnostic buffer. Writing (values, operating state, clock, download) needs the permissions in
/// <see cref="S7CommOptions"/>; without them the connection only reads. One request runs at a time.</summary>
public sealed partial class S7CommConnection : IDisposable, IAsyncDisposable
{
    private readonly IS7Channel _channel;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>One upload at a time: the CPU answers a second upload that runs between the parts of the first with an error.</summary>
    private readonly SemaphoreSlim _uploadGate = new(1, 1);
    private readonly TimeSpan _timeout;
    private readonly S7CommOptions _options;
    private ushort _reference;
    private readonly Queue<S7Pdu> _pushes = new();

    /// <summary>Host name or address of the CPU.</summary>
    public string Host { get; }

    /// <summary>Rack the connection goes to.</summary>
    public int Rack { get; }

    /// <summary>Slot the connection goes to.</summary>
    public int Slot { get; }

    /// <summary>PDU length the CPU agreed to (bytes of one request or answer).</summary>
    public int PduLength { get; private set; } = 240;

    /// <summary>CPU family, recognized from the order number when connecting (<see cref="S7CommFamily.Other"/> when the
    /// CPU does not name it).</summary>
    public S7CommFamily Family { get; internal set; }

    /// <summary>Order number of the CPU as read when connecting; null when the CPU does not name it.</summary>
    public string? OrderNumber { get; private set; }

    /// <summary>What this connection offers for the family of the CPU. A call outside it throws
    /// <see cref="PlcOperationNotSupportedException"/>.</summary>
    public S7CommCapabilities Capabilities => Family is S7CommFamily.S7_1200 or S7CommFamily.S7_1500
        ? S7CommCapabilities.Values
        : S7CommCapabilities.Status | S7CommCapabilities.Values | S7CommCapabilities.Blocks | S7CommCapabilities.Upload |
          S7CommCapabilities.Diagnostics;

    private S7CommConnection(IS7Channel channel, string host, int rack, int slot, S7CommOptions options)
    {
        _channel = channel;
        Host = host;
        Rack = rack;
        Slot = slot;
        _options = options;
        _timeout = options.Timeout;
    }

    /// <summary>Connects to the CPU, agrees on the PDU length and, with <see cref="S7CommOptions.Password"/>, sends the
    /// password. Without a slot in the options slot 2 is tried first, then slot 3.</summary>
    /// <exception cref="PlcConnectionException">The CPU cannot be reached or does not accept S7comm.</exception>
    /// <exception cref="PlcAccessDeniedException">The password is wrong.</exception>
    public static async Task<S7CommConnection> ConnectAsync(string host, S7CommOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new S7CommOptions();
        int[] slots = options.Slot is { } s ? [s] : [2, 3];
        Exception? last = null;
        foreach (var slot in slots)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(options.Timeout);
            IS7Channel? channel = null;
            try
            {
                channel = await TcpS7Channel.ConnectAsync(host, options.Port, options.ConnectionType, options.Rack, slot, cts.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                last = e;
                if (e is SocketException) break; // nothing listens: another slot will not help
                continue;
            }
            var connection = new S7CommConnection(channel, host, options.Rack, slot, options);
            try
            {
                await connection.SetupAsync(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(options.Password))
                    await connection.SendPasswordAsync(options.Password, cancellationToken).ConfigureAwait(false);
                await connection.IdentifyAsync(cancellationToken).ConfigureAwait(false);
                return connection;
            }
            catch (PlcAccessDeniedException)
            {
                connection.Dispose();
                throw;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or PlcConnectionException
                                      && !cancellationToken.IsCancellationRequested)
            {
                connection.Dispose();
                last = e;
            }
        }
        throw new PlcConnectionException(
            $"No S7comm connection to {host} (rack {options.Rack}, slot {string.Join(" or ", slots)}): " +
            (last?.Message ?? "no answer"), host, last);
    }

    /// <summary>Connection over a given channel (tests replay recorded PDUs).</summary>
    internal static async Task<S7CommConnection> ConnectAsync(IS7Channel channel, string host, int rack, int slot,
        CancellationToken ct = default, bool identify = true, S7CommOptions? options = null)
    {
        var connection = new S7CommConnection(channel, host, rack, slot, options ?? new S7CommOptions());
        await connection.SetupAsync(ct).ConfigureAwait(false);
        if (identify) await connection.IdentifyAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Reads the order number (SZL 16#0011) for <see cref="Family"/>; a CPU without the list stays Other.</summary>
    private async Task IdentifyAsync(CancellationToken ct)
    {
        try
        {
            var ident = await ReadSzlAsync(0x0011, 0, ct).ConfigureAwait(false);
            foreach (var r in ident.Records)
                if (r.Length >= 22 && S7Read.U16(r, 0) == 1)
                {
                    OrderNumber = S7Read.Text(r, 2, 20);
                    Family = S7CommTexts.Family(OrderNumber);
                }
        }
        catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
        {
            Family = S7CommFamily.Other;
        }
    }

    /// <summary>Throws <see cref="PlcOperationNotSupportedException"/> when the family of the CPU does not offer the function.</summary>
    private void Require(S7CommCapabilities capability, string what)
    {
        if ((Capabilities & capability) == 0)
            throw new PlcOperationNotSupportedException($"S7comm: {what} is not offered for {Family} over S7comm (only values with PUT/GET)", Host);
    }

    private async Task SetupAsync(CancellationToken ct)
    {
        byte[] param = [0xF0, 0x00, 0x00, 0x01, 0x00, 0x01, 0x03, 0xC0];
        var answer = await ExchangeAsync(S7PduType.Job, param, [], ct).ConfigureAwait(false);
        if (answer.Parameter.Length >= 8 && answer.Parameter[0] == 0xF0)
            PduLength = BinaryPrimitives.ReadUInt16BigEndian(answer.Parameter.AsSpan(6));
        if (PduLength < 64) throw new PlcConnectionException("S7comm: the CPU offered a PDU length of " + PduLength, Host);
    }

    /// <summary>UserData PDU the CPU sends on its own (parameter type 0, neither request nor response).</summary>
    private static bool IsPush(S7Pdu pdu)
        => pdu.Type == S7PduType.UserData && pdu.Parameter.Length >= 8 && pdu.Parameter[2] == 0x12 && (pdu.Parameter[5] & 0xF0) == 0;

    /// <summary>Waits for the next push of a running job (kept from an exchange or read from the channel); null when none
    /// arrives within the time given.</summary>
    internal async Task<S7Pdu?> ReceivePushAsync(TimeSpan wait, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pushes.TryDequeue(out var kept)) return kept;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(wait);
            try
            {
                while (true)
                {
                    var pdu = S7Pdu.Decode(await _channel.ReceiveAsync(cts.Token).ConfigureAwait(false));
                    if (IsPush(pdu)) return pdu;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sends one PDU and returns the answer; throws on header errors.</summary>
    internal async Task<S7Pdu> ExchangeAsync(S7PduType type, byte[] parameter, byte[] data, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeout);
            var request = new S7Pdu { Type = type, Reference = ++_reference, Parameter = parameter, Data = data };
            S7Pdu answer;
            try
            {
                answer = S7Pdu.Decode(await _channel.ExchangeAsync(request.Encode(), cts.Token).ConfigureAwait(false));
                // A push of a running job can arrive before the answer: keep it for ReceivePushAsync. A late answer to an
                // earlier request that was cancelled is dropped.
                while (IsPush(answer) || answer.Reference != request.Reference)
                {
                    if (IsPush(answer)) _pushes.Enqueue(answer);
                    answer = S7Pdu.Decode(await _channel.ReceiveAsync(cts.Token).ConfigureAwait(false));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new PlcConnectionException("S7comm: no answer within " + _timeout.TotalSeconds + " s", Host);
            }
            if (answer.ErrorClass != 0 || answer.ErrorCode != 0)
                throw Error(answer.ErrorClass << 8 | answer.ErrorCode, S7Pdu.HeaderErrorText(answer.ErrorClass, answer.ErrorCode));
            return answer;
        }
        finally
        {
            _gate.Release();
        }
    }

    private PlcConnectionException Error(int code, string text)
    {
        var message = $"S7comm: {text} (0x{code:X4})";
        return (code >> 8) == 0xD6 || code == 0xD241
            ? new PlcAccessDeniedException(message, Host)
            : code == 0x8104
                ? new PlcOperationNotSupportedException(message, Host)
                : new PlcConnectionException(message, Host);
    }

    /// <summary>UserData request with all follow-up parts joined.</summary>
    /// <param name="noData">The function answers without data on success (return code 16#0A, no payload): password.</param>
    internal async Task<byte[]> UserDataAsync(byte group, byte subfunction, byte[] payload, CancellationToken ct, bool noData = false)
    {
        var all = new MemoryStream();
        byte sequence = 0;
        var (param, data) = S7UserData.Request(group, subfunction, payload);
        for (int part = 0; part < 1000; part++)
        {
            var answer = S7UserData.Parse(await ExchangeAsync(S7PduType.UserData, param, data, ct).ConfigureAwait(false));
            if (answer.ErrorCode != 0)
                throw Error(answer.ErrorCode, S7Pdu.HeaderErrorText((byte)(answer.ErrorCode >> 8), (byte)answer.ErrorCode));
            if (noData && answer.ReturnCode == 0x0A && answer.Payload.Length == 0)
                return [];
            if (answer.ReturnCode != 0xFF)
                throw new PlcConnectionException("S7comm: " + S7Pdu.ReturnCodeText(answer.ReturnCode), Host);
            all.Write(answer.Payload);
            if (answer.LastUnit) return all.ToArray();
            sequence = answer.Sequence;
            (param, data) = S7UserData.Request(group, subfunction, [], sequence);
        }
        throw new PlcConnectionException("S7comm: the answer does not end", Host);
    }

    /// <summary>Reads a system status list (SZL) part: ID and index as in the CPU manuals, for example 0x0011/0 for the
    /// identification or 0x0424/0 for the operating state.</summary>
    /// <exception cref="PlcConnectionException">The CPU does not know the list or the index.</exception>
    public async Task<S7CommSzl> ReadSzlAsync(int id, int index, CancellationToken cancellationToken = default)
    {
        byte[] request = [(byte)(id >> 8), (byte)id, (byte)(index >> 8), (byte)index];
        var p = await UserDataAsync(S7UserData.GroupSzl, 0x01, request, cancellationToken).ConfigureAwait(false);
        if (p.Length < 8) throw new PlcConnectionException("S7comm: SZL answer too short", Host);
        int length = S7Read.U16(p, 4), count = S7Read.U16(p, 6);
        var records = new List<byte[]>();
        for (int i = 0, o = 8; i < count && length > 0 && o + length <= p.Length; i++, o += length)
            records.Add(p.AsSpan(o, length).ToArray());
        return new S7CommSzl(S7Read.U16(p, 0), S7Read.U16(p, 2), length, records);
    }

    /// <summary>Reads the clock of the CPU (local time of the CPU, no time zone).</summary>
    internal async Task<DateTime?> ReadClockAsync(CancellationToken cancellationToken = default)
    {
        Require(S7CommCapabilities.Status, "the clock");
        var p = await UserDataAsync(S7UserData.GroupTime, 0x01, [], cancellationToken).ConfigureAwait(false);
        // reserved, year high (BCD), then DATE_AND_TIME from the two-digit year on
        return p.Length >= 10 ? S7Bcd.DateAndTime(p.AsSpan(2)) : null;
    }

    /// <summary>The password as the CPU expects it: eight characters, padded with blanks, each XOR 0x55 and from the third
    /// on also XOR the encoded character two places before.</summary>
    internal static byte[] EncodePassword(string password)
    {
        var p = new byte[8];
        for (int i = 0; i < 8; i++) p[i] = i < password.Length ? (byte)password[i] : (byte)' ';
        p[0] ^= 0x55;
        p[1] ^= 0x55;
        for (int i = 2; i < 8; i++) p[i] = (byte)(p[i] ^ 0x55 ^ p[i - 2]);
        return p;
    }

    internal async Task SendPasswordAsync(string password, CancellationToken ct)
    {
        var p = EncodePassword(password);
        try
        {
            await UserDataAsync(S7UserData.GroupSecurity, 0x01, p, ct, noData: true).ConfigureAwait(false);
        }
        catch (PlcConnectionException e) when (e is not PlcAccessDeniedException)
        {
            throw new PlcAccessDeniedException("S7comm: the CPU refused the password (" + e.Message + ")", Host, e);
        }
    }

    /// <summary>Closes the connection.</summary>
    public void Dispose()
    {
        _channel.Dispose();
        _gate.Dispose();
        _uploadGate.Dispose();
    }

    /// <summary>Closes the connection.</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
