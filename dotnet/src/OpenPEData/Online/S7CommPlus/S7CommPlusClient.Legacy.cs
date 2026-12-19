using System;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Auth;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Extensions;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.PublicKeys.Impl;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Auth;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Extensions;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Transport;
using OpenPEData.Internal.Transport;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>
/// Pre-TLS ("legacy", generation G1) support for S7-1500 firmware before V2.9 and S7-1200 before V4.5.
/// This is the TLS boundary (does the CPU speak TLS at all) and is DISTINCT from the legitimation-scheme
/// boundary in <see cref="S7CommPlusClient.LegitimateAutoAsync"/> (SHA1-XOR vs UMAC/AES, within TLS: S7-1500
/// V3.1, S7-1200 V4.7). A firmware can be past the TLS boundary yet still on the older SHA1-XOR scheme
/// (e.g. an S7-1200 V4.5/V4.6). Sources: TLS for S7-1200 from V4.5 and S7-1500 from V2.9 (TIA V17+ secure
/// PG/PC communication).
/// These CPUs have no TLS for PG/PC communication: they refuse InitSSL (error 0x05A9). Instead the session is
/// secured with a challenge/key-blob authentication and a per-PDU HMAC-SHA256 integrity digest. The crypto is provided by HarpoS7 (MIT).
/// </summary>
internal sealed partial class S7CommPlusClient
{
    // CreateObject request on the NullServerSession (function 0x04CA), as used on the TLS path. On a legacy CPU
    // the same request is sent directly over COTP (no InitSSL/TLS); the response carries the public-key
    // fingerprint and the 20-byte challenge.
    private static readonly byte[] CreateObjectRequestData =
    {
        0x31, 0x00, 0x00, 0x04, 0xCA, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x01, 0x20, 0x36, 0x00,
        0x00, 0x01, 0x1D, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0xA1, 0x00, 0x00, 0x00, 0xD3,
        0x82, 0x1F, 0x00, 0x00, 0xA3, 0x82, 0x2C, 0x00, 0x12, 0x80, 0xC3, 0xC9, 0x01, 0xA1, 0x00,
        0x00, 0x00, 0xD3, 0x81, 0x7F, 0x00, 0x00, 0xA2, 0xA2, 0x00, 0x00, 0x00, 0x00,
    };

    /// <summary>True when the legacy session was created with the PG identity (<see cref="CreateSessionAsPgAsync"/>).</summary>
    private bool _legacyAsPg;

    // Key material of the current legacy session, kept so a later password legitimation can solve the
    // legitimation challenge (HarpoS7 SolveLegitimateChallenge*). Set by DoLegacyHandshakeAsync.
    private byte[]? _legacyPublicKey;
    private byte[]? _legacySessionKey;
    private EPublicKeyFamily _legacyFamily;

    // Session attributes used for the legacy (G1) password legitimation, confirmed by decoding a TIA V21
    // legitimation of a protected V2.8 S7-1500 on S7-PLCSIM Advanced:
    // the 20-byte challenge is read from attribute 303 and the solved blob is written to attribute 1846.
    private const ushort LegacyLegitimateChallengeAttr = 303;
    private const ushort LegacyLegitimateBlobAttr = 1846;

    /// <summary>True once <see cref="ConnectLegacyAsync"/> has established a pre-TLS (G1) session.</summary>
    public bool IsLegacy { get; private set; }

    /// <summary>The public-key fingerprint the CPU reported during the legacy handshake (e.g. "00:181B…").</summary>
    public string? LegacyFingerprint { get; private set; }

    /// <summary>
    /// Establish a pre-TLS (G1) session with a legacy CPU: CreateObject over plain COTP, authenticate with the
    /// challenge and the per-family public key (HarpoS7), send the SetMultiVariables auth, and switch the session
    /// to per-PDU HMAC-SHA256 integrity. After this, the normal read methods (e.g. <see cref="GetVarSubStreamedAsync"/>)
    /// work. Anonymous read needs no legitimation; a protected CPU still needs the legacy legitimation (not yet
    /// wired here). No TLS is used. This performs the session-setup handshake only; it does not write to the program.
    /// </summary>
    public async Task ConnectLegacyAsync(string host, int port = 102, CancellationToken ct = default)
    {
        _host = host; _port = port;
        await _cotp.ConnectAsync(host, port, ct: ct).ConfigureAwait(false);
        await DoLegacyHandshakeAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Stored CreateObject response of the legacy handshake, so <see cref="CreateSessionAsync"/> need not repeat it.</summary>
    private byte[]? _legacyCreateObjectResp;

    /// <summary>
    /// The pre-TLS handshake assuming COTP is already connected: CreateObject, challenge authentication and the
    /// switch to per-PDU integrity. Used by <see cref="ConnectLegacyAsync"/> and by <c>ConnectAsync</c> when the
    /// CPU refuses InitSSL.
    /// </summary>
    internal async Task DoLegacyHandshakeAsync(CancellationToken ct = default, bool asPg = false)
    {
        // 1. CreateObject (v01) over plain COTP; the response carries the session id, fingerprint and challenge.
        //    With asPg the request carries the PG identity (needed for watch jobs on S7-PLCSIM Advanced).
        byte[] coPdu = S7CommPlusFraming.Frame(version: 0x01, asPg ? PgCreateObjectRequest() : CreateObjectRequestData);
        _legacyAsPg = asPg;
        await _cotp.SendDataAsync(coPdu, ct).ConfigureAwait(false);
        byte[] coBlock = await _cotp.ReceiveDataAsync(ct).ConfigureAwait(false);
        var (_, coResp) = S7CommPlusFraming.Parse(coBlock);
        ParseCreateObjectResponse(coResp);
        _legacyCreateObjectResp = coResp;

        string fingerprint = LegacyAuth.FindFingerprint(coResp)
            ?? throw new System.IO.IOException("Legacy auth: no public-key fingerprint in the CreateObject response.");
        byte[] challenge = LegacyAuth.FindChallenge(coResp)
            ?? throw new System.IO.IOException("Legacy auth: no challenge in the CreateObject response.");
        LegacyFingerprint = fingerprint;

        // 2. Load the per-family public key and compute the auth blob + the 24-byte session key (HarpoS7).
        var store = new DefaultPublicKeyStore();
        var publicKey = new byte[store.GetPublicKeyLength(fingerprint)];
        store.ReadPublicKey(publicKey.AsSpan(), fingerprint);
        var family = fingerprint.ToPublicKeyFamily();

        var sessionKey = new byte[Constants.SessionKeyLength];
        var blob = new byte[fingerprint.StartsWith("03:") ? CommonConstants.EncryptedBlobLengthPlcSim : CommonConstants.EncryptedBlobLengthRealPlc];
        LegacyAuthenticationScheme.Authenticate(blob.AsSpan(), sessionKey.AsSpan(), challenge.AsSpan(), publicKey.AsSpan(), family);

        // Keep the key material for a possible password legitimation later in the session.
        _legacyPublicKey = publicKey;
        _legacySessionKey = sessionKey;
        _legacyFamily = family;

        // 3. Derive the key ids and send the SetMultiVariables auth request.
        var pubKeyId = new byte[Constants.KeyIdLength];
        var sessionKeyId = new byte[Constants.KeyIdLength];
        publicKey.DeriveKeyId(pubKeyId);
        sessionKey.DeriveKeyId(sessionKeyId);

        byte[] authPdu = LegacyAuth.BuildAuthPdu(SessionId, pubKeyId, sessionKeyId, blob, plcSim: fingerprint.StartsWith("03:"));
        await _cotp.SendDataAsync(authPdu, ct).ConfigureAwait(false);
        byte[] authBlock = await _cotp.ReceiveDataAsync(ct).ConfigureAwait(false);
        var (_, authResp) = S7CommPlusFraming.Parse(authBlock);
        int authFunc = authResp.Length >= 5 ? (authResp[3] << 8) | authResp[4] : -1;
        if (authResp.Length < 5 || authResp[0] != 0x32 || authFunc != 0x0542)
            throw new System.IO.IOException($"Legacy auth: unexpected SetMultiVariables response opcode=0x{(authResp.Length>0?authResp[0]:0):X2} func=0x{authFunc:X4}");
        // Return value of the auth (VLQ after opcode, reserved, function, reserved, sequence and transport flags).
        // A real S7-1500 answers 0. S7-PLCSIM Advanced V8.0 answers 0 to TIA, which sends the PAOM of its project
        // (attribute 0x8240), and 0x...FFFD (error code -3) to this client, which cannot know the configured device and
        // leaves it empty; the session works all the same. Any other value is
        // a refusal (e.g. -258 for the older HarpoS7 PLCSIM template), which otherwise only shows up as a closed
        // connection at the first digested request.
        if (LegacyAuth.ReadAuthReturnValue(authResp) is { } authRv && authRv != 0 &&
            !(fingerprint.StartsWith("03:") && LegacyAuth.ErrorCode(authRv) == LegacyAuth.PlcSimUnknownDeviceCode))
            throw new System.IO.IOException($"Legacy auth refused by the CPU (return value 0x{authRv:X}, error code {LegacyAuth.ErrorCode(authRv)}).");

        // 4. The session is authenticated: every further PDU carries the HMAC-SHA256 integrity digest.
        _cotpStream = new CotpStream(_cotp);
        _session = new S7Session(_cotpStream) { IntegrityKey = sessionKey };
        IsLegacy = true;
    }

    /// <summary>The effective protection level of the session before and after a legacy legitimation.</summary>
    public readonly record struct LegacyLegitimationResult(uint BeforeLevel, uint AfterLevel, ulong SetReturnValue)
    {
        /// <summary>True when the access level rose (number fell) to full access (1) — the password was accepted.</summary>
        public bool Succeeded => AfterLevel < BeforeLevel || AfterLevel <= 1;
    }

    /// <summary>
    /// Raise the access level of a pre-TLS (G1) session with a password (legacy legitimation). On these CPUs the
    /// legitimation is a challenge/response over the authenticated (HMAC-digested) session, not the TLS-path
    /// SHA1-XOR of <see cref="LegitimateAsync"/>: a 20-byte challenge is read from session attribute 303 and the
    /// client answers by writing a key-bound blob (HarpoS7 SolveLegitimateChallenge*, 0xDEADBEEF fragment framing)
    /// to attribute 1846. The scheme and attributes were confirmed by decoding a TIA V21 legitimation of a
    /// protected V2.8 S7-1500 on S7-PLCSIM Advanced. A wrong password is rejected by the CPU and leaves its
    /// operating state untouched (the legitimation only reads attributes and writes the legitimation blob).
    /// Requires an established legacy session (<see cref="ConnectLegacyAsync"/>).
    /// </summary>
    public async Task<LegacyLegitimationResult> LegitimateLegacyAsync(string password, CancellationToken ct = default)
    {
        if (!IsLegacy || _legacyPublicKey is null || _legacySessionKey is null)
            throw new InvalidOperationException("LegitimateLegacyAsync requires an established legacy (G1) session.");

        // Effective protection level before legitimation (attribute 1842).
        var (_, beforeVal) = await GetVarSubStreamedAsync(SessionId, (ushort)S7Ids.EffectiveProtectionLevel, ct).ConfigureAwait(false);
        uint beforeLevel = beforeVal.Scalar is uint b ? b : 4;

        // 1) read the 20-byte legitimation challenge (attribute 303, a USInt array).
        var (crv, challengeVal) = await GetVarSubStreamedAsync(SessionId, LegacyLegitimateChallengeAttr, ct).ConfigureAwait(false);
        if (crv != 0 || challengeVal.Items is null)
            throw new System.IO.IOException($"legacy legitimation: could not read the challenge (returnValue=0x{crv:X})");
        if (challengeVal.Items.Count != Constants.ChallengeLength)
            throw new System.IO.IOException($"legacy legitimation: unexpected challenge length {challengeVal.Items.Count} (expected {Constants.ChallengeLength})");
        byte[] challenge = new byte[challengeVal.Items.Count];
        for (int i = 0; i < challenge.Length; i++) challenge[i] = Convert.ToByte(challengeVal.Items[i]);

        // 2) solve the challenge into the legitimation blob (family-specific; S7-PLCSIM Advanced uses family 03).
        bool plcSim = LegacyFingerprint is { } fp && fp.StartsWith("03:");
        byte[] legitBlob = new byte[plcSim
            ? CommonConstants.EncryptedLegitimationBlobLengthPlcSim
            : CommonConstants.EncryptedLegitimationBlobLengthRealPlc];
        if (plcSim)
            LegitimateScheme.SolveLegitimateChallengePlcSim(
                legitBlob.AsSpan(), challenge.AsSpan(), _legacyPublicKey.AsSpan(), _legacySessionKey.AsSpan(), password);
        else
            LegitimateScheme.SolveLegitimateChallengeRealPlc(
                legitBlob.AsSpan(), challenge.AsSpan(), _legacyPublicKey.AsSpan(), _legacyFamily, _legacySessionKey.AsSpan(), password);

        // 3) write the blob to the legitimation attribute (1846).
        ulong rv = await SetVariableBlobAsync(SessionId, LegacyLegitimateBlobAttr, legitBlob, ct).ConfigureAwait(false);

        // 4) re-read the effective protection level: a correct password lowers it (e.g. 3 -> 1).
        var (_, afterVal) = await GetVarSubStreamedAsync(SessionId, (ushort)S7Ids.EffectiveProtectionLevel, ct).ConfigureAwait(false);
        uint afterLevel = afterVal.Scalar is uint a ? a : beforeLevel;
        return new LegacyLegitimationResult(beforeLevel, afterLevel, rv);
    }

    /// <summary>
    /// Read-only probe for a legacy (pre-TLS) CPU: connect COTP and send CreateObject (version 0x01) directly,
    /// without InitSSL or TLS, and return the raw S7CommPlus response data. Creates and immediately abandons a
    /// server session object (torn down when the connection closes); it does not touch the user program or the
    /// operating state. Safe to run against a running CPU.
    /// </summary>
    public async Task<byte[]> ProbeLegacyCreateObjectAsync(string host, int port = 102, CancellationToken ct = default)
    {
        await _cotp.ConnectAsync(host, port, ct: ct).ConfigureAwait(false);
        byte[] pdu = S7CommPlusFraming.Frame(version: 0x01, CreateObjectRequestData);
        await _cotp.SendDataAsync(pdu, ct).ConfigureAwait(false);
        byte[] block = await _cotp.ReceiveDataAsync(ct).ConfigureAwait(false);
        var (_, respData) = S7CommPlusFraming.Parse(block);
        return respData;
    }
}
