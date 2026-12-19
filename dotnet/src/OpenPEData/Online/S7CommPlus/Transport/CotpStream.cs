using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace OpenPEData.Online.S7CommPlus.Transport;

/// <summary>
/// A <see cref="Stream"/> that tunnels bytes (TLS records) over COTP DT TPDUs, so that
/// <see cref="System.Net.Security.SslStream"/> can run the TLS 1.3 handshake and record layer on top
/// of the ISO-on-TCP transport. Each write becomes one COTP data block; reads are served from the
/// reassembled DT user data.
/// </summary>
internal sealed class CotpStream : Stream
{
    private readonly TpktCotpClient _cotp;
    private byte[] _rxBuffer = Array.Empty<byte>();
    private int _rxPos;

    public CotpStream(TpktCotpClient cotp) => _cotp = cotp;

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (_rxPos >= _rxBuffer.Length)
        {
            _rxBuffer = await _cotp.ReceiveDataAsync(ct).ConfigureAwait(false);
            _rxPos = 0;
            if (_rxBuffer.Length == 0) return 0;
        }
        int n = Math.Min(buffer.Length, _rxBuffer.Length - _rxPos);
        _rxBuffer.AsMemory(_rxPos, n).CopyTo(buffer);
        _rxPos += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        => new(_cotp.SendDataAsync(buffer, ct));

    public override void Write(byte[] buffer, int offset, int count)
        => _cotp.SendDataAsync(buffer.AsMemory(offset, count)).GetAwaiter().GetResult();
}
