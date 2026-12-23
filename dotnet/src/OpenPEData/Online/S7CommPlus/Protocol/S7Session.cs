using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// Exchanges S7CommPlus PDUs over an established (TLS) stream: writes a framed PDU and reads one full
/// reply PDU, reassembling it from the stream using the 72/length framing.
/// </summary>
internal sealed class S7Session
{
    private readonly Stream _stream; // the TLS SslStream

    private readonly System.Collections.Generic.Queue<byte[]> _notifications = new();
    private const byte OpcodeNotification = 0x33;

    public S7Session(Stream stream) => _stream = stream;

    /// <summary>
    /// 24-byte session key for a legacy (pre-TLS, G1) session. When set, every sent PDU is framed as protocol
    /// version 0x03 with an integrity header <c>20 &lt;digest32&gt;</c> (digest = HMAC-SHA256(key[0..24], data))
    /// in front of the data, and version-0x03 replies have that 33-byte header stripped before parsing. Null on
    /// a TLS session, where TLS provides the protection. Set only after the authentication handshake succeeds.
    /// </summary>
    public byte[]? IntegrityKey { get; set; }

    private const int IntegrityKeyLength = 24;
    private const int DigestLength = 32;
    private const byte DigestMarker = 0x20;

    /// <summary>Longest request of a session without TLS.</summary>
    public const int MaxLegacyRequest = S7CommPlusFraming.MaxFragment - 1 - DigestLength;

    /// <summary>Send a pre-serialized S7CommPlus data block (without 72-framing) and return the reply's data.
    /// Notifications (opcode 0x33) that arrive in between are queued for <see cref="ReadNotificationAsync"/>. The answer
    /// to an earlier request, whose caller stopped waiting (timeout, cancellation), is dropped.</summary>
    public async Task<byte[]> RequestAsync(byte version, byte[] data, CancellationToken ct = default)
    {
        await SendAsync(version, data, ct).ConfigureAwait(false);
        while (true)
        {
            byte[] reply = await ReadPduDataAsync(ct).ConfigureAwait(false);
            if (reply.Length > 0 && reply[0] == OpcodeNotification) { _notifications.Enqueue(reply); continue; }
            if (!S7Messages.IsAnswerTo(reply, data)) continue;
            return reply;
        }
    }

    /// <summary>Send without waiting for a reply (e.g. SetVariable with transport flag "no response").</summary>
    public async Task SendAsync(byte version, byte[] data, CancellationToken ct = default)
    {
        List<byte[]> fragments;
        if (IntegrityKey is { } key)
        {
            // Legacy integrity: prepend 0x20 + HMAC-SHA256(key[0..24], data) and send as protocol version 0x03. How the
            // digest of a further fragment is formed is not known, so a request has to fit into one.
            if (data.Length > MaxLegacyRequest)
                throw new NotSupportedException($"The request is too long for a CPU without TLS ({data.Length} bytes, at most {MaxLegacyRequest}); use fewer variables.");
            byte[] digest = System.Security.Cryptography.HMACSHA256.HashData(key.AsSpan(0, IntegrityKeyLength), data);
            fragments = [S7CommPlusFraming.Frame(0x03, [DigestMarker, .. digest, .. data])];
        }
        else
        {
            fragments = [.. S7CommPlusFraming.Fragments(version, data)];
        }
        ct.ThrowIfCancellationRequested();
        // Synchronous write on a pool thread: the base Stream's async read and write share one semaphore, so with
        // a read pending (a watch job waiting for its next sample) WriteAsync would wait for that read forever. The
        // TLS stream itself reads and writes independently; this lets a timed-out wait delete its watch job and
        // close the session in the regular way (else the CPU logs 16#4427).
        await Task.Run(() =>
        {
            foreach (byte[] fragment in fragments) _stream.Write(fragment);
            _stream.Flush();
        }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Next notification PDU (data part, starting with opcode 0x33); other PDUs are skipped.</summary>
    public async Task<byte[]> ReadNotificationAsync(CancellationToken ct = default)
    {
        if (_notifications.Count > 0) return _notifications.Dequeue();
        while (true)
        {
            byte[] pdu = await ReadPduDataAsync(ct).ConfigureAwait(false);
            if (pdu.Length > 0 && pdu[0] == OpcodeNotification) return pdu;
        }
    }

    /// <summary>Read one complete S7CommPlus PDU and return its data part (trailer consumed).</summary>
    public async Task<byte[]> ReadPduDataAsync(CancellationToken ct = default)
    {
        // Cancellation safe: the PDU itself is always read to its end (without the caller's token);
        // a cancelled caller only stops waiting, and the next call picks up the same pending read.
        // Cancelling inside a PDU would otherwise leave the stream in the middle of a frame.
        _pendingRead ??= ReadPduCoreAsync();
        byte[] pdu;
        try { pdu = await _pendingRead.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { _pendingRead = null; throw; }
        _pendingRead = null;
        return pdu;
    }

    private Task<byte[]>? _pendingRead;

    private async Task<byte[]> ReadPduCoreAsync()
    {
        var ct = CancellationToken.None;
        byte[] header = await ReadExactAsync(4, ct).ConfigureAwait(false);
        if (header[0] != S7CommPlusFraming.ProtocolId)
            throw new IOException("S7CommPlus: bad protocol id 0x" + header[0].ToString("X2"));
        byte version = header[1];
        int len = (header[2] << 8) | header[3];
        var data = new MemoryStream();
        WriteFragment(data, await ReadExactAsync(len, ct).ConfigureAwait(false), version);
        // Large replies (e.g. Explore, GetVarSubStreamed) are split into several 72-frames: only the last
        // fragment is followed by the trailer (72 ver 00 00); a non-zero length means another fragment follows.
        // On a legacy (pre-TLS, v03) connection EACH fragment — not just the first — carries its own integrity
        // header (0x20 + 32-byte digest), so the header must be stripped per fragment before reassembly, or the
        // embedded digests corrupt the data at every fragment boundary.
        while (true)
        {
            byte[] next = await ReadExactAsync(4, ct).ConfigureAwait(false);
            if (next[0] != S7CommPlusFraming.ProtocolId)
                throw new IOException("S7CommPlus: bad protocol id in continuation 0x" + next[0].ToString("X2"));
            int nlen = (next[2] << 8) | next[3];
            if (nlen == 0) break; // trailer
            WriteFragment(data, await ReadExactAsync(nlen, ct).ConfigureAwait(false), next[1]);
        }
        return data.ToArray();
    }

    /// <summary>
    /// Append one 72-frame fragment's data part to the reassembly buffer. On a legacy connection
    /// (<see cref="IntegrityKey"/> set) a version-0x03 fragment is prefixed with a 33-byte integrity header
    /// (<c>0x20</c> + 32-byte HMAC-SHA256 digest); that prefix is dropped here, per fragment, so only the real
    /// data is reassembled. (S7CommPlus opcodes are 0x31/0x32/0x33/0x02, never 0x20, so the marker is unambiguous.)
    /// </summary>
    private void WriteFragment(MemoryStream data, byte[] body, byte fragVersion)
    {
        int offset = 0;
        if (IntegrityKey is not null && fragVersion == 0x03 && body.Length >= 1 + DigestLength && body[0] == DigestMarker)
            offset = 1 + DigestLength;
        data.Write(body, offset, body.Length - offset);
    }

    private async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
    {
        var buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await _stream.ReadAsync(buf.AsMemory(read, count - read), ct).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("S7CommPlus: stream closed");
            read += n;
        }
        return buf;
    }
}
