using System;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Internal.Transport;

namespace OpenPEData.Online.S7Comm.Transport;

/// <summary>Carries one S7 PDU to the CPU and returns the answer. Tests replace it with recorded PDUs.</summary>
internal interface IS7Channel : IDisposable
{
    Task<byte[]> ExchangeAsync(byte[] pdu, CancellationToken ct);

    /// <summary>Waits for the next PDU the CPU sends on its own (a push of a running job such as the block status).</summary>
    Task<byte[]> ReceiveAsync(CancellationToken ct);

    /// <summary>Sends a PDU without waiting for an answer (the answer to a job of the CPU, as in a download).</summary>
    Task SendAsync(byte[] pdu, CancellationToken ct);
}

/// <summary>ISO-on-TCP channel with the S7comm TSAPs: source 0x0100, destination connection type and rack/slot.</summary>
internal sealed class TcpS7Channel : IS7Channel
{
    private readonly TpktCotpClient _client = new();

    public static byte[] DestinationTsap(S7CommConnectionType type, int rack, int slot)
        => [(byte)type, (byte)((rack & 0x07) << 5 | (slot & 0x1F))];

    public static async Task<TcpS7Channel> ConnectAsync(string host, int port, S7CommConnectionType type, int rack, int slot,
        CancellationToken ct)
    {
        var channel = new TcpS7Channel();
        try
        {
            await channel._client.ConnectAsync(host, port, 0x0100, DestinationTsap(type, rack, slot), ct).ConfigureAwait(false);
            return channel;
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    public async Task<byte[]> ExchangeAsync(byte[] pdu, CancellationToken ct)
    {
        await _client.SendDataAsync(pdu, ct).ConfigureAwait(false);
        return await _client.ReceiveDataAsync(ct).ConfigureAwait(false);
    }

    public Task<byte[]> ReceiveAsync(CancellationToken ct) => _client.ReceiveDataAsync(ct);

    public Task SendAsync(byte[] pdu, CancellationToken ct) => _client.SendDataAsync(pdu, ct);

    public void Dispose() => _client.Dispose();
}
