using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Transport;
using OpenPEData.Internal.Transport;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>
/// Standalone S7CommPlus client for S7-1200/1500 — no TIA Portal and no project required.
/// Establishes the ISO-on-TCP/COTP transport, performs the plaintext InitSSL exchange, and brings up
/// TLS 1.3, over which the S7CommPlus session runs.
/// </summary>
internal sealed partial class S7CommPlusClient : IDisposable
{
    private TpktCotpClient _cotp = new();
    private CotpStream? _cotpStream;
    private Org.BouncyCastle.Tls.TlsClientProtocol? _protocol;
    private BcTlsClient? _bcClient;
    private S7Session? _session;

    public bool IsSecure => _bcClient?.IsHandshakeComplete == true;

    /// <summary>
    /// The OMS exporter secret (TLS RFC 5705 exporter, label "EXPERIMENTAL_OMS", 32 bytes) used by
    /// the new (UMAC) legitimation. Captured during the TLS handshake.
    /// </summary>
    public byte[] GetOmsExporterSecret() =>
        _bcClient?.OmsExporterSecret ?? throw new InvalidOperationException("TLS not established.");

    /// <summary>Server session id assigned by <see cref="CreateSessionAsync"/>.</summary>
    public uint SessionId { get; private set; }
    public uint SessionId2 { get; private set; }

    /// <summary>Decoded CreateObject response object (server session), once a session is created.</summary>
    public PObject? ServerSessionObject { get; private set; }

    /// <summary>The ServerSessionVersion attribute (id 306), decoded.</summary>
    public PValue? ServerSessionVersion { get; private set; }

    /// <summary>Connect, run InitSSL and complete the TLS 1.3 handshake.</summary>
    public async Task ConnectAsync(string host, int port = 102, CancellationToken ct = default)
    {
        _host = host; _port = port;
        await _cotp.ConnectAsync(host, port, ct: ct).ConfigureAwait(false);
        if (!await InitSslAsync(ct).ConfigureAwait(false))
        {
            // Pre-TLS (legacy, G1) CPU: authenticate with the challenge/blob scheme on the same connection.
            await DoLegacyHandshakeAsync(ct).ConfigureAwait(false);
            return;
        }

        _cotpStream = new CotpStream(_cotp);
        // BouncyCastle TLS 1.3 over the COTP tunnel (exposes the RFC 5705 exporter for legitimation).
        _protocol = new Org.BouncyCastle.Tls.TlsClientProtocol(_cotpStream);
        _bcClient = new BcTlsClient();
        try
        {
            await Task.Run(() => _protocol.Connect(_bcClient), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (Monitoring.MonitorSafety.IsSimulatorHost(host) &&
                                   ex is System.IO.IOException or Org.BouncyCastle.Tls.TlsException)
        {
            // S7-PLCSIM Advanced V8.0 simulating a pre-TLS firmware (S7-1500 V2.0..V2.8) accepts InitSSL, unlike the
            // real CPU (0x05A9), but resets the TLS handshake. TIA
            // knows the firmware from its project and skips TLS; this client learns it only from the session, so on a
            // simulator host (and only there) it reconnects and runs the legacy (G1) handshake without InitSSL.
            await ReconnectLegacyAsync(host, port, ct).ConfigureAwait(false);
            return;
        }
        _session = new S7Session(_protocol.Stream);
    }

    private string? _host;
    private int _port = 102;

    private async Task ReconnectLegacyAsync(string host, int port, CancellationToken ct, bool asPg = false)
    {
        _protocol = null;
        _bcClient = null;
        _cotpStream?.Dispose();
        _cotpStream = null;
        _cotp.Dispose();
        _cotp = new TpktCotpClient();
        _session = null;
        await _cotp.ConnectAsync(host, port, ct: ct).ConfigureAwait(false);
        await DoLegacyHandshakeAsync(ct, asPg).ConfigureAwait(false);
    }

    /// <summary>
    /// Create the server session (CreateObject on the NullServerSession) and read back the assigned
    /// session ids. Returns the raw response data for inspection.
    /// </summary>
    public async Task<byte[]> CreateSessionAsync(CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected / TLS not established.");

        // On a legacy (pre-TLS) connection the session is already created and authenticated by the handshake in
        // ConnectAsync; return the stored CreateObject response so the normal command flow works unchanged.
        if (IsLegacy && _legacyCreateObjectResp is { } legacyResp)
            return legacyResp;

        // NullServerSession CreateObject request (function 0x04CA), captured from an S7-1500 session.
        byte[] data =
        {
            0x31, 0x00, 0x00, 0x04, 0xCA, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x01, 0x20, 0x36, 0x00,
            0x00, 0x01, 0x1D, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0xA1, 0x00, 0x00, 0x00, 0xD3,
            0x82, 0x1F, 0x00, 0x00, 0xA3, 0x82, 0x2C, 0x00, 0x12, 0x80, 0xC3, 0xC9, 0x01, 0xA1, 0x00,
            0x00, 0x00, 0xD3, 0x81, 0x7F, 0x00, 0x00, 0xA2, 0xA2, 0x00, 0x00, 0x00, 0x00,
        };
        byte[] resp = await _session.RequestAsync(version: 0x01, data, ct).ConfigureAwait(false);
        ParseCreateObjectResponse(resp);
        return resp;
    }

    private ushort _seq = 2;      // CreateObject used seq 2
    private uint _integrityId;     // integrity counter for GET-type functions (GetMultiVariables, GetVarSubStreamed)
    private uint _integrityIdSet;  // separate integrity counter for SET-type functions (SetVariable, SetMultiVariables)

    /// <summary>
    /// Read a single attribute of an object by id (GetVarSubStreamed, function 0x0586).
    /// Used for object attributes such as the operating state or protection level.
    /// </summary>
    public async Task<(ulong returnValue, PValue value)> GetVarSubStreamedAsync(uint inObjectId, ushort address, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.GetVarSubStreamed, ++_seq, SessionId, 0x34);
        w.WriteUInt32(inObjectId);
        w.WriteByte(0x20);                      // address array
        w.WriteByte((byte)S7Datatype.UDInt);
        w.WriteByte(1);                         // array size
        w.WriteVlqU32(address);
        S7Messages.WriteObjectQualifier(w);
        w.WriteUInt16(0x0001);                  // 2 bytes, fixed
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ParseGetVarSubStreamedResponse(resp);
    }

    private static (ulong returnValue, PValue value) ParseGetVarSubStreamedResponse(byte[] resp)
    {
        var r = new S7Reader(resp);
        r.ReadByte();                   // opcode
        r.ReadUInt16();                 // reserved1
        ushort func = r.ReadUInt16();
        r.ReadUInt16();                 // reserved2
        r.ReadUInt16();                 // seqnum
        r.ReadByte();                   // transport flags
        ulong returnValue = r.ReadVlqU64();
        if (func != S7Func.GetVarSubStreamed)
            throw new System.IO.IOException($"Unexpected GetVarSubStreamed response func=0x{func:X4}");
        r.ReadByte();                   // one unknown byte
        return (returnValue, PValue.Deserialize(r));
    }

    /// <summary>True when the firmware named in the session identity ("1;6ES7 511-1AK02-0AB0;V2.9") takes the
    /// password with the legacy legitimation: S7-1500 before V3.1, S7-1200 before V4.7.</summary>
    internal static bool UsesLegacyLegitimation(string? identity)
    {
        var fields = (identity ?? "").Split(';');
        if (fields.Length < 3) return false;
        string order = fields[1].Replace(" ", "");
        string version = fields[^1].Trim();
        if (version.Length < 2 || version[0] is not ('V' or 'S')) return false;
        var numbers = version[1..].Split('.');
        var style = System.Globalization.NumberStyles.None;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (numbers.Length != 2 || !int.TryParse(numbers[0], style, culture, out int major)
            || !int.TryParse(numbers[1], style, culture, out int minor)) return false;
        var firmware = (major, minor);
        return FamilyDigit(order) switch
        {
            '5' => firmware.CompareTo((3, 1)) < 0,
            '2' => !order.Contains("50-0XB0", StringComparison.Ordinal) && firmware.CompareTo((4, 7)) < 0,
            '6' => true,
            _ => false,
        };
    }

    /// <summary>First digit of the type in an order number: "6ES7512-1DM03-0AB0" gives 5, the simulator's
    /// "6ES7SIM-01500-APLC" gives 5 as well.</summary>
    private static char FamilyDigit(string order)
    {
        if (order.Length > 4 && char.IsAsciiDigit(order[4])) return order[4];
        int sim = order.IndexOf("SIM-01", StringComparison.Ordinal);
        return sim >= 0 && sim + 6 < order.Length ? order[sim + 6] : '\0';
    }

    /// <summary>The PAOM string of the server session version (e.g. "1;6ES7 511-1AK02-0AB0 ;V2.9"), if present.</summary>
    public string? SessionPaomString =>
        ServerSessionVersion?.Members is { } m && m.TryGetValue(319, out var v) ? v.Scalar as string : null;

    /// <summary>
    /// Legitimate with the scheme the firmware needs: S7-1500 below
    /// FW 3.1 and S7-1200 below 4.7 use the legacy SHA1-XOR response, newer firmware the UMAC/AES scheme.
    /// This legitimation-scheme boundary runs INSIDE the TLS path and is distinct from the pre-TLS/G1
    /// boundary in <see cref="S7CommPlusClient"/>.Legacy (S7-1500 V2.9, S7-1200 V4.5).
    /// Returns "legacy" or "new".
    /// </summary>
    public async Task<string> LegitimateAutoAsync(string password, string username = "", CancellationToken ct = default)
    {
        var (_, before) = await GetVarSubStreamedAsync(SessionId, (ushort)S7Ids.EffectiveProtectionLevel, ct).ConfigureAwait(false);
        _protectionBeforeLegitimation = before.Scalar is uint b ? b : 4;
        bool legacy = UsesLegacyLegitimation(SessionPaomString);
        string mode;
        if (legacy && username.Length == 0) { await LegitimateAsync(password, ct).ConfigureAwait(false); mode = "legacy"; }
        else { await LegitimateNewAsync(password, username, ct).ConfigureAwait(false); mode = "new"; }
        // The SetVariable return value does not tell a wrong password apart (both are positive on the
        // 1511 FW 2.9); the effective protection level does: it drops to the level of the password.
        var (rv, lvl) = await GetVarSubStreamedAsync(SessionId, (ushort)S7Ids.EffectiveProtectionLevel, ct).ConfigureAwait(false);
        if (lvl.Scalar is uint level && level > 1 && level >= _protectionBeforeLegitimation)
            throw new System.IO.IOException($"legitimation ({mode}) rejected: protection level still {level} — wrong password?");
        return mode;
    }

    /// <summary>
    /// Legitimate against a protected CPU using the LEGACY challenge-response (SHA1(password) XOR
    /// challenge). This is correct for older firmware (S7-1500 FW &lt; V3.0, older S7-1200). Newer
    /// firmware uses the UMAC scheme (<see cref="LegitimateNewAsync"/>).
    /// </summary>
    public async Task LegitimateAsync(string password, CancellationToken ct = default)
    {
        // 1) read the challenge
        var (crv, challengeVal) = await GetVarSubStreamedAsync(SessionId, (ushort)S7Ids.ServerSessionRequest, ct).ConfigureAwait(false);
        if (crv != 0 || challengeVal.Items is null)
            throw new System.IO.IOException($"legitimation: could not read challenge (returnValue=0x{crv:X})");
        byte[] challenge = new byte[challengeVal.Items.Count];
        for (int i = 0; i < challenge.Length; i++) challenge[i] = Convert.ToByte(challengeVal.Items[i]);

        // 2) response = SHA1(password) XOR challenge
        byte[] hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(password));
        if (hash.Length != challenge.Length)
            throw new System.IO.IOException($"legitimation: challenge length {challenge.Length} != SHA1 length {hash.Length}");
        var resp = new byte[hash.Length];
        for (int i = 0; i < hash.Length; i++) resp[i] = (byte)(hash[i] ^ challenge[i]);

        // 3) write the response back
        ulong rv = await SetVariableUSIntArrayAsync(SessionId, (ushort)S7Ids.ServerSessionResponse, resp, ct).ConfigureAwait(false);
        short errorCode = unchecked((short)rv);
        if (errorCode < 0)
            throw new System.IO.IOException($"legitimation failed (error code {errorCode}, returnValue=0x{rv:X}) — wrong password?");
    }

    /// <summary>
    /// Legitimate against a protected CPU using the NEW (UMAC) scheme used by newer firmware
    /// (S7-1500 FW ≥ V3.0): key = SHA256(OMS exporter secret), iv = first 16 bytes of the challenge,
    /// response = AES-256-CBC(legitimation payload, key, iv), written to the Legitimate attribute.
    /// Pass a username for user-management logins; otherwise a password-only (legacy-type) login.
    /// </summary>
    public async Task LegitimateNewAsync(string password, string username = "", CancellationToken ct = default)
    {
        var (crv, challengeVal) = await GetVarSubStreamedAsync(SessionId, (ushort)S7Ids.ServerSessionRequest, ct).ConfigureAwait(false);
        if (crv != 0 || challengeVal.Items is null || challengeVal.Items.Count < 16)
            throw new System.IO.IOException($"legitimation: could not read challenge (returnValue=0x{crv:X})");
        byte[] challenge = new byte[challengeVal.Items.Count];
        for (int i = 0; i < challenge.Length; i++) challenge[i] = Convert.ToByte(challengeVal.Items[i]);

        byte[] key = System.Security.Cryptography.SHA256.HashData(GetOmsExporterSecret());
        byte[] iv = challenge.AsSpan(0, 16).ToArray();
        byte[] payload = BuildLegitimationPayload(password, username);

        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        byte[] cipher = aes.EncryptCbc(payload, iv, System.Security.Cryptography.PaddingMode.PKCS7);

        ulong rv = await SetVariableBlobAsync(SessionId, (ushort)S7Ids.Legitimate, cipher, ct).ConfigureAwait(false);
        if (unchecked((short)rv) < 0)
            throw new System.IO.IOException($"legitimation failed: access denied (returnValue=0x{rv:X}) — wrong password?");
    }

    private static byte[] BuildLegitimationPayload(string password, string username)
    {
        var w = new S7Writer();
        w.WriteByte(0x00);                       // struct flags
        w.WriteByte((byte)S7Datatype.Struct);
        w.WriteUInt32(S7Ids.LegitPayloadStruct); // struct id 40400
        if (username != "")
        {
            WriteUDIntMember(w, S7Ids.LegitPayloadType, 2);                                  // LegitimationType.New
            WriteBlobMember(w, S7Ids.LegitPayloadUsername, System.Text.Encoding.UTF8.GetBytes(username));
            WriteBlobMember(w, S7Ids.LegitPayloadPassword, System.Text.Encoding.UTF8.GetBytes(password));
        }
        else
        {
            byte[] hashedPw = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(password));
            WriteUDIntMember(w, S7Ids.LegitPayloadType, 1);                                  // LegitimationType.Legacy
            WriteBlobMember(w, S7Ids.LegitPayloadUsername, Array.Empty<byte>());
            WriteBlobMember(w, S7Ids.LegitPayloadPassword, hashedPw);
        }
        w.WriteByte(0x00);                       // struct terminator
        return w.ToArray();
    }

    private static void WriteUDIntMember(S7Writer w, uint key, uint value)
    {
        w.WriteVlqU32(key);
        w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(value);
    }

    private static void WriteBlobMember(S7Writer w, uint key, byte[] data)
    {
        w.WriteVlqU32(key);
        w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.Blob);
        w.WriteVlqU32(0);                        // blob root id
        w.WriteVlqU32((uint)data.Length);
        w.WriteBytes(data);
    }

    private async Task<ulong> SetVariableBlobAsync(uint inObjectId, ushort address, byte[] blob, CancellationToken ct)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.SetVariable, ++_seq, SessionId, 0x34);
        w.WriteUInt32(inObjectId);
        w.WriteVlqU32(1);
        w.WriteVlqU32(address);
        // value: blob
        w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.Blob);
        w.WriteVlqU32(0);                        // blob root id
        w.WriteVlqU32((uint)blob.Length);
        w.WriteBytes(blob);
        S7Messages.WriteObjectQualifier(w);
        w.WriteByte(0x00);
        w.WriteVlqU32(++_integrityIdSet);        // SET-type integrity counter
        w.WriteUInt32(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ReadResponseReturnValue(resp, S7Func.SetVariable);
    }

    private async Task<ulong> SetVariableUSIntArrayAsync(uint inObjectId, ushort address, byte[] data, CancellationToken ct)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.SetVariable, ++_seq, SessionId, 0x34);
        w.WriteUInt32(inObjectId);
        w.WriteVlqU32(1);
        w.WriteVlqU32(address);
        // value: USInt array
        w.WriteByte(0x10);                      // array flag
        w.WriteByte((byte)S7Datatype.USInt);
        w.WriteVlqU32((uint)data.Length);
        w.WriteBytes(data);
        S7Messages.WriteObjectQualifier(w);
        w.WriteByte(0x00);
        w.WriteVlqU32(++_integrityIdSet);        // SET-type integrity counter
        w.WriteUInt32(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ReadResponseReturnValue(resp, S7Func.SetVariable);
    }

    /// <summary>
    /// Explore (function 0x04BB): enumerate the object tree below <paramref name="exploreId"/>,
    /// returning the requested attributes (<paramref name="attributes"/>) for each object.
    /// </summary>
    public async Task<(ulong returnValue, List<PObject> objects)> ExploreAsync(
        uint exploreId, IReadOnlyList<uint> attributes, bool recursive = true, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.Explore, ++_seq, SessionId, 0x34);
        w.WriteUInt32(exploreId);
        w.WriteVlqU32(0);                       // explore request id (none)
        w.WriteByte(recursive ? (byte)1 : (byte)0);
        w.WriteByte(1);                         // unknown, always 1
        w.WriteByte(0);                         // explore parents
        w.WriteByte(0);                         // no filter objects
        w.WriteVlqU32((uint)attributes.Count);
        foreach (uint a in attributes) w.WriteVlqU32(a);
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);
        w.WriteByte(0);                         // 5 fill bytes (4 are not accepted by newer FW)

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);

        var r = new S7Reader(resp);
        byte opcode = r.ReadByte();
        r.ReadUInt16();
        ushort func = r.ReadUInt16();
        r.ReadUInt16();
        r.ReadUInt16();                         // seqnum
        r.ReadByte();                           // transport flags
        if (opcode != S7Messages.OpcodeResponse || func != S7Func.Explore)
            throw new System.IO.IOException($"Explore: unexpected response opcode=0x{opcode:X2} func=0x{func:X4}");
        ulong rv = r.ReadVlqU64();
        var objects = new List<PObject>();
        if (unchecked((long)rv) < 0) return (rv, objects);
        r.ReadUInt32();                         // explore id echo
        r.ReadVlqU32();                         // integrity id
        while (r.Remaining > 0 && r.PeekByte() == 0xA1)
            objects.Add(PObject.Decode(r));
        return (rv, objects);
    }

    /// <summary>
    /// List all program blocks (OB, FB, FC, DB, …) in the CPU: Explore of the PLC program object,
    /// reading name and number of each block. The block type is derived from the class / RelId area.
    /// </summary>
    public async Task<List<BlockInfo>> ListBlocksAsync(CancellationToken ct = default)
    {
        var (rv, objs) = await ExploreAsync(S7Ids.PlcProgramRid,
            new[] { S7Ids.ObjectVariableTypeName, S7Ids.BlockNumber, S7Ids.AsObjectEsComment }, true, ct).ConfigureAwait(false);
        if (unchecked((long)rv) < 0)
            throw new System.IO.IOException($"Explore of PLC program failed (returnValue=0x{rv:X})");
        var result = new List<BlockInfo>();
        void Walk(PObject o)
        {
            if (o.ClassId != S7Ids.PlcProgramClass && o.RelationId != 0)
            {
                o.Attributes.TryGetValue(S7Ids.ObjectVariableTypeName, out var name);
                o.Attributes.TryGetValue(S7Ids.BlockNumber, out var num);
                o.Attributes.TryGetValue(S7Ids.AsObjectEsComment, out var comment);
                result.Add(new BlockInfo(
                    BlockInfo.TypeFromRelId(o.RelationId),
                    num?.Scalar is null ? (int)(o.RelationId & 0xFFFF) : Convert.ToInt32(num.Scalar),
                    name?.Scalar as string ?? "",
                    o.RelationId, o.ClassId,
                    comment?.Items is { } ci ? string.Join(" | ", ci.OfType<string>().Where(t => t.Length > 0)) : comment?.Scalar as string));
            }
            foreach (var c in o.Children) Walk(c);
        }
        foreach (var o in objs) Walk(o);
        return result;
    }

    /// <summary>
    /// Request an operating state change (SetVariable on CPUexecUnit.operatingStateReq 2167, DInt):
    /// 1 = STOP, 3 = RUN.
    /// </summary>
    public async Task<ulong> RequestOperatingStateAsync(int state, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.SetVariable, ++_seq, SessionId, 0x34);
        w.WriteUInt32(S7Ids.CpuExecUnitRid);
        w.WriteVlqU32(1);
        w.WriteVlqU32(S7Ids.CpuExecUnitOperatingState);
        w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.DInt);
        w.WriteVlqI32(state);
        S7Messages.WriteObjectQualifier(w);
        w.WriteByte(0x00);
        w.WriteVlqU32(++_integrityIdSet);
        w.WriteUInt32(0);
        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ReadResponseReturnValue(resp, S7Func.SetVariable);
    }

    /// <summary>
    /// Read the CPU operating state. Found by comparing RUN and STOP on a 1512SP FW V4.1: object
    /// CPUexecUnit (RID 52), attribute 2237 (struct 0xD99), member 3486 — 8 = RUN, 4 = STOP.
    /// </summary>
    public async Task<(int raw, string text)> ReadOperatingStateAsync(CancellationToken ct = default)
    {
        var (rv, pv) = await GetVarSubStreamedAsync(S7Ids.CpuExecUnitRid, (ushort)S7Ids.CpuExecUnitStateInfo, ct).ConfigureAwait(false);
        if (unchecked((long)rv) < 0 || pv.Members is null || !pv.Members.TryGetValue(S7Ids.CpuStateInfoOperatingState, out var st) || st.Scalar is null)
            throw new System.IO.IOException($"operating state not readable (returnValue=0x{rv:X})");
        int raw = Convert.ToInt32(st.Scalar);
        return (raw, OperatingStateText(raw));
    }

    private static string OperatingStateText(int s) => s switch
    {
        0 => "Undefined/Unknown",
        1 => "STOP (firmware update)",
        2 => "STOP (self-init)",
        3 => "STOP (internal)",
        4 => "STOP",
        5 => "STARTUP",
        6 => "RUN (6)",
        7 => "HALT",
        8 => "RUN",
        _ => $"state {s}",
    };

    /// <summary>CPU status: operating state, cycle times and identification (all from CPUexecUnit, RID 52).</summary>
    public async Task<CpuStatus> ReadCpuStatusAsync(CancellationToken ct = default)
    {
        var (raw, text) = await ReadOperatingStateAsync(ct).ConfigureAwait(false);
        async Task<long?> Ns(uint attr)
        {
            var (rv, pv) = await GetVarSubStreamedAsync(S7Ids.CpuExecUnitRid, (ushort)attr, ct).ConfigureAwait(false);
            return unchecked((long)rv) >= 0 && pv.Scalar is long l ? l : null;
        }
        long? maxCfg = await Ns(2171).ConfigureAwait(false), minCfg = await Ns(2172).ConfigureAwait(false);
        long? longest = await Ns(2173).ConfigureAwait(false), shortest = await Ns(2174).ConfigureAwait(false), last = await Ns(2175).ConfigureAwait(false);
        string? order = null, serial = null, firmware = null;
        int? hardware = null;
        byte[]? ident = null;
        var (irv, ipv) = await GetVarSubStreamedAsync(S7Ids.CpuExecUnitRid, 3753, ct).ConfigureAwait(false);
        if (unchecked((long)irv) >= 0 && ipv.Scalar is byte[] ib && ib.Length >= 28)
        {
            ident = ib;
            order = System.Text.Encoding.ASCII.GetString(ib, 8, 20).Trim();
            int serEnd = Array.IndexOf(ib, (byte)0, 28);
            if (serEnd > 28) serial = System.Text.Encoding.ASCII.GetString(ib, 28, Math.Min(serEnd, ib.Length) - 28).Trim();
            // after the serial: 00, hardware version, 'V', major, minor, patch
            int v = serEnd > 0 ? Array.IndexOf(ib, (byte)'V', serEnd) : -1;
            if (v > 0 && v + 3 < ib.Length)
            {
                firmware = $"V{ib[v + 1]}.{ib[v + 2]}.{ib[v + 3]}";
                hardware = ib[v - 1];
            }
        }
        return new CpuStatus(raw, text, maxCfg, minCfg, longest, shortest, last, order, serial, firmware, hardware, ident);
    }

    private uint _subscriptionRelId = 0x7FFFC001;
    private byte _subscriptionChangeCounter = 1;

    /// <summary>
    /// Create a subscription (CreateObject class 1001 below SessionId2) for the given item addresses.
    /// Returns the object id of the subscription; values then arrive via <see cref="ReadNotificationAsync"/>.
    /// </summary>
    public async Task<uint> CreateSubscriptionAsync(IReadOnlyList<ItemAddress> items, uint cycleMs, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.CreateObject, ++_seq, SessionId, 0x34);
        w.WriteUInt32(SessionId2);                       // request id: the session's subscription container
        w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(0);   // request value
        w.WriteUInt32(0);                                // unknown
        w.WriteVlqU32(++_integrityIdSet);
        SubscriptionCodec.WriteSubscriptionObject(w, _subscriptionRelId++, items, cycleMs, _subscriptionChangeCounter++);
        w.WriteUInt32(0);
        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);

        var r = new S7Reader(resp);
        byte opcode = r.ReadByte(); r.ReadUInt16();
        ushort func = r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16(); r.ReadByte();
        ulong rv = r.ReadVlqU64();
        if (opcode != S7Messages.OpcodeResponse || func != S7Func.CreateObject)
            throw new System.IO.IOException($"CreateObject(subscription): unexpected response 0x{opcode:X2}/0x{func:X4}");
        byte n = r.ReadByte();
        uint objId = n > 0 ? r.ReadVlqU32() : 0;
        if (unchecked((long)rv) < 0 || rv != 0)
            throw new System.IO.IOException($"subscription rejected (returnValue=0x{rv:X}, object 0x{objId:X8})");
        return objId;
    }

    /// <summary>Wait for the next notification of a subscription.</summary>
    public async Task<SubscriptionNotification> ReadNotificationAsync(CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        return SubscriptionCodec.ParseNotification(await _session.ReadNotificationAsync(ct).ConfigureAwait(false));
    }

    /// <summary>DeleteObject (0x04D4), e.g. to end a subscription.</summary>
    public async Task<ulong> DeleteObjectAsync(uint objectId, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.DeleteObject, ++_seq, SessionId, 0x34);
        w.WriteUInt32(objectId);
        w.WriteByte(0x00);
        S7Messages.WriteObjectQualifier(w);
        w.WriteVlqU32(++_integrityIdSet);
        w.WriteUInt32(0);
        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ReadResponseReturnValue(resp, S7Func.DeleteObject);
    }

    /// <summary>Read the CPU's session system limits (max tags per read/write, subscriptions, …).</summary>
    public async Task<Dictionary<uint, PValue>> ReadSystemLimitsAsync(CancellationToken ct = default)
    {
        var items = new List<ItemAddress>();
        foreach (uint lid in new uint[] { 1000, 1001, 0, 1, 2 })
        {
            var addr = new ItemAddress(S7Ids.ObjectRoot, S7Ids.SystemLimits);
            addr.Lid.Add(lid);
            items.Add(addr);
        }
        return await GetMultiVariablesAsync(items, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Session setup: write the ServerSessionVersion back to the session object (SetMultiVariables).
    /// Required before variable reads are accepted.
    /// </summary>
    public async Task SessionSetupAsync(CancellationToken ct = default)
    {
        if (_session is null || ServerSessionObject is null)
            throw new InvalidOperationException("Create the session first.");
        if (!ServerSessionObject.AttributeRaw.TryGetValue(S7Ids.ServerSessionVersion, out var versionRaw))
            throw new System.IO.IOException("ServerSessionVersion not present in session object.");

        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.SetMultiVariables, ++_seq, SessionId, 0x34);
        w.WriteUInt32(SessionId);                 // inObjectId
        w.WriteVlqU32(1);                         // valueList length
        w.WriteVlqU32(1);                         // addressList length (inObjectId > 0 branch)
        w.WriteVlqU32(S7Ids.ServerSessionVersion);
        w.WriteVlqU32(1);                         // value index
        w.WriteBytes(versionRaw);                 // echo the ServerSessionVersion value verbatim
        w.WriteByte(0);
        S7Messages.WriteObjectQualifier(w);
        // session setup carries no integrity id
        w.WriteUInt32(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        ReadResponseReturnValue(resp, S7Func.SetMultiVariables); // throws on error
    }

    /// <summary>
    /// Write several variables in one SetMultiVariables request (InObjectId 0 = item addresses).
    /// Each value is given as a writer callback that emits the typed value (flags, datatype, data).
    /// Returns the overall return value and the per-item error codes (item number -> return value).
    /// </summary>
    public async Task<(ulong returnValue, Dictionary<uint, ulong> errors)> SetMultiVariablesAsync(
        IReadOnlyList<(ItemAddress address, Action<S7Writer> writeValue)> items, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.SetMultiVariables, ++_seq, SessionId, 0x34);
        w.WriteUInt32(0);                         // InObjectId 0: item addresses follow
        w.WriteVlqU32((uint)items.Count);
        int fields = 0;
        foreach (var it in items) fields += it.address.FieldCount;
        w.WriteVlqU32((uint)fields);
        foreach (var it in items) it.address.Serialize(w);
        uint n = 1;
        foreach (var it in items) { w.WriteVlqU32(n++); it.writeValue(w); }
        w.WriteByte(0x00);
        S7Messages.WriteObjectQualifier(w);
        w.WriteVlqU32(++_integrityIdSet);
        w.WriteUInt32(0);
        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);

        var r = new S7Reader(resp);
        byte opcode = r.ReadByte(); r.ReadUInt16();
        ushort func = r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16(); r.ReadByte();
        if (opcode != S7Messages.OpcodeResponse || func != S7Func.SetMultiVariables)
            throw new System.IO.IOException($"SetMultiVariables: unexpected response 0x{opcode:X2}/0x{func:X4}");
        ulong rv = r.ReadVlqU64();
        var errors = new Dictionary<uint, ulong>();
        uint item = r.ReadVlqU32();
        while (item > 0)
        {
            errors[item] = r.ReadVlqU64();
            item = r.ReadVlqU32();
        }
        return (rv, errors);
    }

    /// <summary>Read several item addresses in one GetMultiVariables request.</summary>
    public async Task<Dictionary<uint, PValue>> GetMultiVariablesAsync(IReadOnlyList<ItemAddress> items, CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.GetMultiVariables, ++_seq, SessionId, 0x34);
        w.WriteUInt32(0);                         // linkId
        w.WriteVlqU32((uint)items.Count);
        int fieldCount = 0;
        foreach (var it in items) fieldCount += it.FieldCount;
        w.WriteVlqU32((uint)fieldCount);
        foreach (var it in items) it.Serialize(w);
        S7Messages.WriteObjectQualifier(w);
        w.WriteVlqU32(++_integrityId);
        w.WriteUInt32(0);

        byte[] resp = await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        return ParseGetMultiVariablesResponse(resp);
    }

    private static ulong ReadResponseReturnValue(byte[] resp, ushort expectedFunc)
    {
        var r = new S7Reader(resp);
        byte opcode = r.ReadByte();
        r.ReadUInt16();                 // reserved1
        ushort func = r.ReadUInt16();
        r.ReadUInt16();                 // reserved2
        r.ReadUInt16();                 // seqnum
        r.ReadByte();                   // transport flags
        ulong returnValue = r.ReadVlqU64();
        if (opcode != S7Messages.OpcodeResponse || func != expectedFunc)
            throw new System.IO.IOException($"Unexpected response opcode=0x{opcode:X2} func=0x{func:X4} (want 0x{expectedFunc:X4})");
        return returnValue;
    }

    private static Dictionary<uint, PValue> ParseGetMultiVariablesResponse(byte[] resp)
    {
        var r = new S7Reader(resp);
        r.ReadByte();                   // opcode
        r.ReadUInt16();                 // reserved1
        ushort func = r.ReadUInt16();
        r.ReadUInt16();                 // reserved2
        r.ReadUInt16();                 // seqnum
        r.ReadByte();                   // transport flags
        r.ReadVlqU64();                 // overall return value
        if (func != S7Func.GetMultiVariables)
            throw new System.IO.IOException($"Unexpected GetMultiVariables response func=0x{func:X4}");
        var values = new Dictionary<uint, PValue>();
        uint itemnr = r.ReadVlqU32();
        while (itemnr > 0)
        {
            values[itemnr] = PValue.Deserialize(r);
            itemnr = r.ReadVlqU32();
        }
        // error list and integrity id follow; not needed by the caller here.
        return values;
    }

    private void ParseCreateObjectResponse(ReadOnlySpan<byte> resp)
    {
        var r = new ByteReader(resp);
        byte opcode = r.ReadByte();          // 0x32 Response
        r.ReadUInt16();                      // reserved1
        ushort func = r.ReadUInt16();        // 0x04CA
        r.ReadUInt16();                      // reserved2
        r.ReadUInt16();                      // sequence number
        r.ReadByte();                        // transport flags
        r.ReadVlqUInt64();                   // return value
        if (opcode != 0x32 || func != 0x04CA)
            throw new System.IO.IOException($"CreateObject: unexpected response opcode=0x{opcode:X2} func=0x{func:X4}");
        byte idCount = r.ReadByte();
        if (idCount >= 1) SessionId = r.ReadVlqUInt32();
        if (idCount >= 2) SessionId2 = r.ReadVlqUInt32();

        // The remainder is the server session PObject; decode it and pull out ServerSessionVersion (306).
        var or = new S7Reader(resp.ToArray(), r.Pos);
        ServerSessionObject = PObject.Decode(or);
        const uint serverSessionVersionId = 306;
        if (ServerSessionObject.Attributes.TryGetValue(serverSessionVersionId, out var ver))
            ServerSessionVersion = ver;
    }

    /// <summary>
    /// Plaintext InitSSL exchange (S7CommPlus function 0x05B3), the last unencrypted PDU; request captured
    /// verbatim from an S7-1500 online session. Returns <c>true</c> when the CPU switches to TLS (response 0x05B3),
    /// <c>false</c> when it refuses because it has no TLS for PG/PC communication (error 0x05A9 — S7-1500
    /// firmware before V2.9); the caller then uses the legacy (pre-TLS, G1) handshake on the same connection.
    /// Throws on any other unexpected response.
    /// </summary>
    private async Task<bool> InitSslAsync(CancellationToken ct)
    {
        // data: opcode 0x31 (Request), reserved, func 0x05B3, reserved, seqnum 0x0001, fixed payload.
        byte[] data =
        {
            0x31, 0x00, 0x00, 0x05, 0xB3, 0x00, 0x00, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x00, 0x30, 0x00, 0x00, 0x00, 0x00,
        };
        byte[] pdu = S7CommPlusFraming.Frame(version: 0x01, data);
        await _cotp.SendDataAsync(pdu, ct).ConfigureAwait(false);

        byte[] block = await _cotp.ReceiveDataAsync(ct).ConfigureAwait(false);
        var (_, respData) = S7CommPlusFraming.Parse(block);
        // response: opcode 0x32 (Response), func 0x05B3
        int func = respData.Length >= 5 ? (respData[3] << 8) | respData[4] : -1;
        // S7-1500 firmware before V2.9 has no TLS for PG/PC communication: it answers InitSSL with the
        // error response 0x05A9.
        if (respData.Length >= 5 && respData[0] == 0x32 && func == 0x05A9)
            return false;   // no TLS: fall back to the legacy (pre-TLS) handshake
        if (respData.Length < 5 || respData[0] != 0x32 || func != 0x05B3)
            throw new System.IO.IOException("InitSSL: unexpected response");
        return true;
    }

    /// <summary>
    /// End the session cleanly: DeleteObject on the own session id before the connection is closed.
    /// Without it the CPU logs "System initiated session termination" (16#4427) in the diagnostic
    /// buffer for every connection. The CPU may close the connection instead of answering.
    /// </summary>
    public async Task CloseSessionAsync(CancellationToken ct = default)
    {
        if (_session is null || SessionId == 0 || _sessionClosed) return;
        _sessionClosed = true;
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, S7Func.DeleteObject, ++_seq, SessionId, 0x34);
        w.WriteUInt32(SessionId);
        w.WriteByte(0x00);
        S7Messages.WriteObjectQualifier(w);
        w.WriteVlqU32(++_integrityIdSet);        // request with integrity id,
        w.WriteUInt32(0);                        // the response for the own session has none
        try
        {
            await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // the CPU may close the connection instead of answering
        }
    }

    private bool _sessionClosed;
    private uint _protectionBeforeLegitimation = 4;

    public void Dispose()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            CloseSessionAsync(cts.Token).Wait(TimeSpan.FromMilliseconds(2000));
        }
        catch { /* ignore */ }
        try { _protocol?.Close(); } catch { /* ignore */ }
        _cotpStream?.Dispose();
        _cotp.Dispose();
    }
}
