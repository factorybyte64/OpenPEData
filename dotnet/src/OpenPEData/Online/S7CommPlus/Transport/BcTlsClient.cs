using System;
using System.Collections.Generic;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace OpenPEData.Online.S7CommPlus.Transport;

/// <summary>
/// BouncyCastle TLS 1.3 client for the S7-1500 connection. Unlike .NET's SslStream it exposes the
/// RFC 5705 TLS exporter (via <see cref="TlsContext.ExportKeyingMaterial"/>), which the CPU's new
/// (UMAC) legitimation requires. Accepts the CPU's self-signed certificate.
/// </summary>
internal sealed class BcTlsClient : DefaultTlsClient
{
    public bool IsHandshakeComplete { get; private set; }

    /// <summary>
    /// The OMS exporter secret (RFC 5705 TLS exporter, label "EXPERIMENTAL_OMS", 32 bytes). Captured
    /// during <see cref="NotifyHandshakeComplete"/> because BouncyCastle only allows the export there.
    /// </summary>
    public byte[]? OmsExporterSecret { get; private set; }

    /// <summary>The certificate the CPU presents for the secure communication, DER encoded.</summary>
    public byte[]? ServerCertificate { get; private set; }

    public BcTlsClient() : base(new BcTlsCrypto())
    {
    }

    protected override ProtocolVersion[] GetSupportedVersions() => new[] { ProtocolVersion.TLSv13 };

    public override TlsAuthentication GetAuthentication() => new TrustAllAuthentication(this);

    public override void NotifyHandshakeComplete()
    {
        base.NotifyHandshakeComplete();
        IsHandshakeComplete = true;
        // TLS 1.3 exporter, no context (matches OpenSSL SSL_export_keying_material with useContext=0).
        OmsExporterSecret = m_context.ExportKeyingMaterial("EXPERIMENTAL_OMS", null, 32);
    }

    /// <summary>Trust the server certificate unconditionally (CPU presents a self-signed cert).</summary>
    private sealed class TrustAllAuthentication(BcTlsClient client) : TlsAuthentication
    {
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate) =>
            client.ServerCertificate = serverCertificate.Certificate is { IsEmpty: false } chain ? chain.GetCertificateAt(0).GetEncoded() : null;

        public TlsCredentials GetClientCredentials(CertificateRequest certificateRequest) => null!; // no client cert
    }
}
