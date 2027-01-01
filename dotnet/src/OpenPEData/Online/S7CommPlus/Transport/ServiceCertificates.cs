using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace OpenPEData.Online.S7CommPlus.Transport;

/// <summary>
/// The certificates that the web server and the OPC UA server of a CPU present to every client. They are only read, not checked:
/// the connection ends before any data is exchanged.
/// </summary>
internal static class ServiceCertificates
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    const string NoSecurity = "http://opcfoundation.org/UA/SecurityPolicy#None";
    const int OpenSecureChannelRequest = 446, GetEndpointsRequest = 428, GetEndpointsResponse = 431, OpenSecureChannelResponse = 449, LargestMessage = 1 << 20;

    /// <summary>The certificate of the web server, DER encoded; null when it does not answer.</summary>
    public static Task<byte[]?> WebServerAsync(string host, int port, CancellationToken ct) => ReadAsync(host, port, (stream, token) => WebServerAsync(stream, host, token), ct);

    /// <summary>The certificate of the OPC UA server, DER encoded; null when it does not answer.</summary>
    public static Task<byte[]?> OpcUaServerAsync(string host, int port, CancellationToken ct) => ReadAsync(host, port, (stream, token) => OpcUaServerAsync(stream, $"opc.tcp://{host}:{port}", token), ct);

    /// <summary>Starts a TLS handshake and ends it with the certificate.</summary>
    internal static async Task<byte[]?> WebServerAsync(Stream stream, string host, CancellationToken token)
    {
        byte[]? certificate = null;
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = host,
            RemoteCertificateValidationCallback = (_, shown, _, _) => { certificate = shown?.GetRawCertData(); return false; }, // ends the handshake
        };
        using var tls = new SslStream(stream, leaveInnerStreamOpen: true);
        try { await tls.AuthenticateAsClientAsync(options, token).ConfigureAwait(false); }
        catch (AuthenticationException) { }
        return certificate;
    }

    /// <summary>Asks for the endpoints (request GetEndpoints without security); each one holds the certificate.</summary>
    internal static async Task<byte[]?> OpcUaServerAsync(Stream stream, string url, CancellationToken token)
    {
        await SendAsync(stream, "HEL", new Writer().UInt32(0).UInt32(65536).UInt32(65536).UInt32(0).UInt32(0).String(url), token).ConfigureAwait(false);
        if ((await ReceiveAsync(stream, token).ConfigureAwait(false)).Type != "ACK") return null;

        await SendAsync(stream, "OPN", RequestHeader(new Writer().UInt32(0).String(NoSecurity).Int32(-1).Int32(-1).UInt32(1).UInt32(1), OpenSecureChannelRequest)
            .UInt32(0).UInt32(0).UInt32(1).Int32(-1).UInt32(60_000), token).ConfigureAwait(false);
        var (type, body) = await ReceiveAsync(stream, token).ConfigureAwait(false);
        if (type != "OPN") return null;
        var r = new Reader(body, 4);
        r.Bytes(); r.Bytes(); r.Bytes(); r.Skip(8); // security policy, certificates, sequence
        if (!r.ResponseHeader(OpenSecureChannelResponse)) return null;
        r.Skip(4);
        uint channel = r.UInt32(), key = r.UInt32();

        await SendAsync(stream, "MSG", RequestHeader(new Writer().UInt32(channel).UInt32(key).UInt32(2).UInt32(2), GetEndpointsRequest).String(url).Int32(-1).Int32(-1), token).ConfigureAwait(false);
        (type, body) = await ReceiveAsync(stream, token).ConfigureAwait(false);
        r = new Reader(body, 16);
        if (type != "MSG" || !r.ResponseHeader(GetEndpointsResponse) || r.Int32() < 1) return null;
        r.Bytes(); r.Bytes(); r.Bytes(); // endpoint, application and product
        int text = r.Byte();
        if ((text & 1) != 0) r.Bytes();
        if ((text & 2) != 0) r.Bytes();
        r.Skip(4); r.Bytes(); r.Bytes(); // type, gateway, profile
        for (int n = r.Int32(); n > 0; n--) r.Bytes();
        return r.Bytes();
    }

    static async Task<byte[]?> ReadAsync(string host, int port, Func<Stream, CancellationToken, Task<byte[]?>> read, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            return await read(tcp.GetStream(), limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is SocketException or IOException or System.ComponentModel.Win32Exception) { return null; }
    }

    static Writer RequestHeader(Writer w, ushort request) =>
        w.Raw([1, 0]).UInt16(request).Raw([0, 0]).Raw(new byte[8]).UInt32(1).UInt32(0).Int32(-1).UInt32(5000).Raw([0, 0, 0]);

    static async Task SendAsync(Stream stream, string type, Writer body, CancellationToken ct)
    {
        byte[] content = body.ToArray(), message = new byte[8 + content.Length];
        Encoding.ASCII.GetBytes(type + "F", message);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), message.Length);
        content.CopyTo(message, 8);
        await stream.WriteAsync(message, ct).ConfigureAwait(false);
    }

    /// <summary>One message; the parts of a divided one are joined, each without its own header.</summary>
    static async Task<(string Type, byte[] Body)> ReceiveAsync(Stream stream, CancellationToken ct)
    {
        var body = new List<byte>();
        byte[] head = new byte[8];
        while (true)
        {
            await stream.ReadExactlyAsync(head, ct).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4)) - head.Length;
            if (length < 0 || body.Count + length > LargestMessage) throw new InvalidDataException("The length of the message is not valid.");
            byte[] part = new byte[length];
            await stream.ReadExactlyAsync(part, ct).ConfigureAwait(false);
            body.AddRange(body.Count == 0 ? part : part.Skip(16));
            if (head[3] != 'C') return (Encoding.ASCII.GetString(head, 0, 3), [.. body]);
        }
    }

    sealed class Writer
    {
        readonly MemoryStream _data = new();

        public Writer Raw(byte[] bytes) { _data.Write(bytes); return this; }
        public Writer UInt16(ushort v) => Raw([(byte)v, (byte)(v >> 8)]);
        public Writer UInt32(uint v) => UInt16((ushort)v).UInt16((ushort)(v >> 16));
        public Writer Int32(int v) => UInt32(unchecked((uint)v));
        public Writer String(string s) => Int32(Encoding.UTF8.GetByteCount(s)).Raw(Encoding.UTF8.GetBytes(s));
        public byte[] ToArray() => _data.ToArray();
    }

    sealed class Reader(byte[] data, int position)
    {
        int _position = position;

        ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > data.Length - _position) throw new InvalidDataException("The message is too short.");
            _position += count;
            return data.AsSpan(_position - count, count);
        }

        public void Skip(int count) => Take(count);
        public byte Byte() => Take(1)[0];
        public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public byte[]? Bytes() => Int32() is >= 0 and var length ? Take(length).ToArray() : null;

        /// <summary>True for the expected answer without error.</summary>
        public bool ResponseHeader(int response)
        {
            if (Byte() != 1 || Byte() != 0 || BinaryPrimitives.ReadUInt16LittleEndian(Take(2)) != response) return false;
            Skip(12); // time and handle
            if (UInt32() != 0 || Byte() != 0) return false;
            for (int n = Int32(); n > 0; n--) Bytes();
            Skip(3);
            return true;
        }
    }
}
