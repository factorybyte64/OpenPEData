using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPEData.Internal.Transport;

/// <summary>
/// ISO-on-TCP transport (RFC 1006 TPKT + ISO 8073/X.224 COTP) to a SIMATIC CPU on port 102.
/// Performs the COTP connection (CR/CC) and carries payload in COTP DT TPDUs. On top of this,
/// S7-1500 runs TLS 1.3 whose records travel inside the DT user data (see <see cref="CotpStream"/>).
/// </summary>
internal sealed class TpktCotpClient : IDisposable
{
    // COTP TPDU types (high nibble of the type byte).
    private const byte TpduConnectionRequest = 0xE0;
    private const byte TpduConnectionConfirm = 0xD0;
    private const byte TpduData = 0xF0;
    private const byte EotFlag = 0x80;

    // Default programming-device TSAPs used by the engineering online connection.
    private const ushort DefaultSourceTsap = 0x0600;
    private const string DefaultDestTsap = "SIMATIC-ROOT-ES";

    private readonly TcpClient _tcp = new();
    private NetworkStream _net = null!;

    /// <summary>Negotiated maximum TPDU size in bytes (default 1024).</summary>
    public int TpduSize { get; private set; } = 1024;

    public Task ConnectAsync(string host, int port = 102, ushort sourceTsap = DefaultSourceTsap,
        string destTsap = DefaultDestTsap, CancellationToken ct = default)
        => ConnectAsync(host, port, sourceTsap, System.Text.Encoding.ASCII.GetBytes(destTsap), ct);

    /// <summary>Connect with a binary destination TSAP (S7comm: connection type, rack and slot in two bytes).</summary>
    public async Task ConnectAsync(string host, int port, ushort sourceTsap, byte[] destTsap, CancellationToken ct = default)
    {
        await _tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
        _tcp.NoDelay = true;
        _net = _tcp.GetStream();

        await SendTpktAsync(BuildConnectionRequest(sourceTsap, destTsap), ct).ConfigureAwait(false);
        byte[] cc = await ReadTpktAsync(ct).ConfigureAwait(false);
        ParseConnectionConfirm(cc);
    }

    private static byte[] BuildConnectionRequest(ushort sourceTsap, byte[] dst)
    {
        // COTP CR: LI | 0xE0 | dstRef(2)=0 | srcRef(2) | class(1)=0 | params...
        var ms = new MemoryStream();
        ms.WriteByte(0);                 // placeholder for length indicator
        ms.WriteByte(TpduConnectionRequest);
        ms.WriteByte(0); ms.WriteByte(0);        // dst reference
        ms.WriteByte(0x00); ms.WriteByte(0x01);  // src reference (arbitrary non-zero)
        ms.WriteByte(0x00);              // class 0, no options
        // param 0xC0: TPDU size (0x0A = 2^10 = 1024)
        ms.WriteByte(0xC0); ms.WriteByte(0x01); ms.WriteByte(0x0A);
        // param 0xC1: source TSAP (2 bytes, big-endian)
        ms.WriteByte(0xC1); ms.WriteByte(0x02); ms.WriteByte((byte)(sourceTsap >> 8)); ms.WriteByte((byte)sourceTsap);
        // param 0xC2: destination TSAP (ASCII string)
        ms.WriteByte(0xC2); ms.WriteByte((byte)dst.Length); ms.Write(dst, 0, dst.Length);

        byte[] buf = ms.ToArray();
        buf[0] = (byte)(buf.Length - 1); // length indicator = whole header minus the LI byte itself
        return buf;
    }

    private void ParseConnectionConfirm(byte[] cotp)
    {
        if (cotp.Length < 2 || (cotp[1] & 0xF0) != TpduConnectionConfirm)
            throw new IOException("COTP: expected Connection Confirm, got 0x" + (cotp.Length > 1 ? cotp[1].ToString("X2") : "??"));
        int li = cotp[0];
        int i = 7; // LI, type, dstRef(2), srcRef(2), class(1)
        while (i + 2 <= li + 1)
        {
            byte code = cotp[i], len = cotp[i + 1];
            if (code == 0xC0 && len == 1) TpduSize = 1 << cotp[i + 2];
            i += 2 + len;
        }
    }

    /// <summary>Send one block of user data, split across DT TPDUs no larger than the negotiated TPDU size.</summary>
    public async Task SendDataAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        int maxUser = TpduSize - 3; // DT header (LI, type+EOT, nr) is 3 bytes inside the TPKT
        int offset = 0;
        do
        {
            int chunk = Math.Min(maxUser, data.Length - offset);
            bool last = offset + chunk >= data.Length;
            var cotp = new byte[3 + chunk];
            cotp[0] = 0x02;                                   // LI
            cotp[1] = TpduData;                               // DT TPDU type
            cotp[2] = (byte)(last ? EotFlag : 0x00);          // TPDU-NR, EOT flag (bit 7) on the last TPDU
            data.Slice(offset, chunk).CopyTo(cotp.AsMemory(3));
            await SendTpktAsync(cotp, ct).ConfigureAwait(false);
            offset += chunk;
        } while (offset < data.Length);
    }

    /// <summary>Receive one complete block of user data (reassembling DT TPDUs until EOT).</summary>
    public async Task<byte[]> ReceiveDataAsync(CancellationToken ct = default)
    {
        var ms = new MemoryStream();
        while (true)
        {
            byte[] cotp = await ReadTpktAsync(ct).ConfigureAwait(false);
            if ((cotp[1] & 0xF0) != TpduData)
                throw new IOException("COTP: expected DT, got 0x" + cotp[1].ToString("X2"));
            int li = cotp[0];
            int userStart = li + 1;
            ms.Write(cotp, userStart, cotp.Length - userStart);
            if ((cotp[2] & EotFlag) != 0) break; // EOT flag lives in the TPDU-NR byte
        }
        return ms.ToArray();
    }

    private async Task SendTpktAsync(byte[] cotp, CancellationToken ct)
    {
        int total = cotp.Length + 4;
        var tpkt = new byte[total];
        tpkt[0] = 0x03; tpkt[1] = 0x00;
        tpkt[2] = (byte)(total >> 8); tpkt[3] = (byte)total;
        Buffer.BlockCopy(cotp, 0, tpkt, 4, cotp.Length);
        await _net.WriteAsync(tpkt, ct).ConfigureAwait(false);
        await _net.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<byte[]> ReadTpktAsync(CancellationToken ct)
    {
        byte[] header = await ReadExactAsync(4, ct).ConfigureAwait(false);
        if (header[0] != 0x03) throw new IOException("TPKT: bad version 0x" + header[0].ToString("X2"));
        int total = (header[2] << 8) | header[3];
        if (total < 4 || total > 70000) throw new IOException("TPKT: bad length " + total);
        byte[] body = await ReadExactAsync(total - 4, ct).ConfigureAwait(false);
        return body;
    }

    private async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
    {
        var buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await _net.ReadAsync(buf.AsMemory(read, count - read), ct).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("COTP: connection closed by peer");
            read += n;
        }
        return buf;
    }

    public void Dispose()
    {
        _net?.Dispose();
        _tcp.Dispose();
    }
}
