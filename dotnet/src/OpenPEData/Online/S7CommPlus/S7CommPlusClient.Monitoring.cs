using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>
/// Program status ("Monitoring on" in the TIA block editor) — the TIS watch-job mechanism.
///
/// Sequence as used by TIA Portal V21 against an S7-1500:
/// <list type="number">
/// <item>CreateObject (request id = session id) of class 2709 <c>TisWatchJob_n</c> with attribute
///   2693 = job definition (which code points / operands to record) and 2694 = block reference
///   (block type/number + code timestamp).</item>
/// <item>CreateObject (request id = SessionId2) of a subscription (class 1001) on the job's result
///   attributes 2688 (Bool), 2692 (UInt state) and 2695 (result blob), with a child object of class
///   2712 <c>TisSubscriptionRef</c> (relation 2697 → job).</item>
/// <item>SetMultiVariables job.2687 = TRUE (start) and ref.2711 = 1.</item>
/// <item>For every notification: SetVariable ref.2711 = 1 (request the next sample).</item>
/// <item>DeleteObject of the subscription and the job.</item>
/// </list>
/// </summary>
internal sealed partial class S7CommPlusClient
{
    public const uint ClassTisWatchJob = 2709, ClassTisSubscriptionRef = 2712;
    public const uint AttrWatchJobStart = 2687, AttrWatchJobFlag = 2688, AttrWatchJobState = 2692,
        AttrWatchJobDefinition = 2693, AttrWatchJobBlockRef = 2694, AttrWatchJobResult = 2695,
        RelSubscriptionRefJob = 2697, AttrSubscriptionRefRequest = 2711;

    private const uint FirstWatchRelId = 0x7FFFC101, LastWatchRelId = 0x7FFFFFF0;
    private uint _watchRelId = FirstWatchRelId;

    /// <summary>
    /// The next relative id for an object of a watch job. The ids stay below 0x80000000: a block watched in several
    /// jobs creates objects for every sample, and they are deleted again, so the range is used anew from its start.
    /// </summary>
    private uint NextWatchRelId()
    {
        if (_watchRelId > LastWatchRelId) _watchRelId = FirstWatchRelId;
        return _watchRelId++;
    }
    /// <summary>
    /// Change counter of a new subscription of a watch job. Always the first one: with a higher number the CPU first
    /// repeats that many older results, and after 255 subscriptions on a connection the number would be 0.
    /// </summary>
    private const byte WatchChangeCounter = 1;

    /// <summary>
    /// Create the server session and register the client as a programming device (PG), the way TIA Portal
    /// does on its dedicated monitoring connection: the session object (class 287) carries a PG/PC identity
    /// (name, connection descriptor, user, host) and a named child SubscriptionContainer (class 255).
    /// <para>
    /// S7-PLCSIM Advanced refuses a TisWatchJob with return value 0x…8081 on a session created the plain way
    /// (<see cref="CreateSessionAsync"/>); it accepts one on a PG-registered session. Real S7-1500 CPUs accept
    /// a TisWatchJob on either session, so this is only needed for the simulator and is never the default.
    /// </para>
    /// The identity strings are generic placeholders (no real host or user names); the simulator checks that
    /// the registration is present, not its content (verified: a generic identity is accepted).
    /// </summary>
    public async Task<byte[]> CreateSessionAsPgAsync(CancellationToken ct = default)
    {
        if (_session is null) throw new InvalidOperationException("Not connected / TLS not established.");
        // Pre-TLS (G1): the session is created by the plain CreateObject of the handshake and cannot be created
        // again on the authenticated connection. TIA puts its PG identity into that first CreateObject, so do the
        // same: reconnect once and run the legacy handshake with the PG request (S7-PLCSIM Advanced simulating V2.x).
        if (IsLegacy)
        {
            if (!_legacyAsPg) await ReconnectLegacyAsync(_host!, _port, ct, asPg: true).ConfigureAwait(false);
            return _legacyCreateObjectResp!;
        }
        byte[] resp = await _session.RequestAsync(version: 0x01, PgCreateObjectRequest(), ct).ConfigureAwait(false);
        ParseCreateObjectResponse(resp);
        return resp;
    }

    /// <summary>The CreateObject request data of a PG-registered session (see <see cref="CreateSessionAsPgAsync"/>).</summary>
    internal static byte[] PgCreateObjectRequest()
    {
        var w = new S7Writer();
        // CreateObject on the NullServerSession, version-1 framing, request id 0x120 (as CreateSessionAsync).
        w.WriteBytes(new byte[] { 0x31, 0x00, 0x00, 0x04, 0xCA, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x01, 0x20,
            0x36, 0x00, 0x00, 0x01, 0x1D, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00 });
        w.WriteByte(0xA1); w.WriteUInt32(0x000000D3);     // new object, relation id 0xD3
        w.WriteByte(0x82); w.WriteByte(0x1F);             // class 287 (connection / session object)
        w.WriteByte(0x00); w.WriteByte(0x00);
        void Str(uint attr, string s)
        {
            PAttr(w, attr);
            var b = Encoding.UTF8.GetBytes(s);
            w.WriteByte(0x00); w.WriteByte(0x15); w.WriteByte((byte)b.Length); w.WriteBytes(b);
        }
        Str(233, "OpenPEData:::6.0");                       // PG identity name
        Str(289, "1:::6.0::OpenPEData.TCPIP.1");            // connection descriptor
        Str(296, "openpedata");                            // user
        Str(297, "");
        Str(298, "OpenPEData");                            // host
        PAttr(w, 299); w.WriteBytes(new byte[] { 0x00, 0x04, 0x01 });
        PAttr(w, 300); w.WriteBytes(new byte[] { 0x00, 0x12, 0x00, 0x2D, 0xC6, 0xC3 });
        Str(301, "");
        w.WriteByte(0xA1); w.WriteUInt32(0x000000D3);     // child object
        w.WriteByte(0x81); w.WriteByte(0x7F);             // class 255 (SubscriptionContainer)
        w.WriteByte(0x00); w.WriteByte(0x00);
        Str(233, "SubscriptionContainer");
        w.WriteByte(0xA2);                                // end child
        w.WriteByte(0xA2);                                // end object
        w.WriteUInt32(0x00000000);
        return w.ToArray();
    }

    /// <summary>Generic request: header + body + returns the full response data.</summary>
    private async Task<byte[]> RequestRawAsync(ushort func, byte transportFlags, Action<S7Writer> body, CancellationToken ct)
    {
        if (_session is null) throw new InvalidOperationException("Not connected.");
        var w = new S7Writer();
        S7Messages.WriteRequestHeader(w, func, NextSequence(), SessionId, transportFlags);
        body(w);
        return await _session.RequestAsync(0x02, w.ToArray(), ct).ConfigureAwait(false);
    }

    private static (ulong rv, S7Reader r) ReadResponseHeader(byte[] resp, ushort expectedFunc)
    {
        var r = new S7Reader(resp);
        byte opcode = r.ReadByte();
        r.ReadUInt16();
        ushort func = r.ReadUInt16();
        r.ReadUInt16(); r.ReadUInt16(); r.ReadByte();
        ulong rv = r.ReadVlqU64();
        if (opcode != S7Messages.OpcodeResponse || func != expectedFunc)
            throw new System.IO.IOException($"Unexpected response opcode=0x{opcode:X2} func=0x{func:X4} (want 0x{expectedFunc:X4})");
        return (rv, r);
    }

    private static List<uint> ReadObjectIds(S7Reader r)
    {
        var ids = new List<uint>();
        byte n = r.ReadByte();
        for (int i = 0; i < n; i++) ids.Add(r.ReadVlqU32());
        return ids;
    }

    /// <summary>Create a TIS watch job object (class 2709). Returns its object id.</summary>
    public async Task<uint> CreateWatchJobAsync(string name, byte[] definition, byte[] blockRef, CancellationToken ct = default)
    {
        byte[] resp = await RequestRawAsync(S7Func.CreateObject, 0x36, w =>
        {
            w.WriteUInt32(SessionId);                             // request id: the session object
            w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(0);
            w.WriteUInt32(0);
            w.WriteVlqU32(++_integrityIdSet);
            w.WriteByte(0xA1);
            w.WriteUInt32(NextWatchRelId());
            w.WriteVlqU32(ClassTisWatchJob);
            w.WriteVlqU32(0); w.WriteVlqU32(0);
            PAttr(w, S7Ids.ObjectVariableTypeName); PWString(w, name);
            PAttr(w, AttrWatchJobDefinition); PBlob(w, definition);
            PAttr(w, AttrWatchJobBlockRef); PBlob(w, blockRef);
            w.WriteByte(0xA2);
            w.WriteUInt32(0);
        }, ct).ConfigureAwait(false);
        var (rv, r) = ReadResponseHeader(resp, S7Func.CreateObject);
        var ids = ReadObjectIds(r);
        if (rv != 0 || ids.Count == 0)
            throw new S7ReturnCodeException("CreateObject(TisWatchJob)", rv);
        return ids[0];
    }

    /// <summary>
    /// Subscribe to the results of a watch job. Returns (subscription id, subscription-ref id).
    /// Reference ids: 3 = 2688 flag, 2 = 2692 state, 1 = 2695 result blob (the notification refs).
    /// </summary>
    public async Task<(uint subscriptionId, uint refId)> SubscribeWatchJobAsync(uint jobId, string name, CancellationToken ct = default)
    {
        byte[] resp = await RequestRawAsync(S7Func.CreateObject, 0x34, w =>
        {
            w.WriteUInt32(SessionId2);
            w.WriteByte(0x00); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(0);
            w.WriteUInt32(0);
            w.WriteVlqU32(++_integrityIdSet);
            w.WriteByte(0xA1);
            w.WriteUInt32(NextWatchRelId());
            w.WriteVlqU32(SubscriptionCodec.ClassSubscription);
            w.WriteVlqU32(0); w.WriteVlqU32(0);
            PAttr(w, S7Ids.ObjectVariableTypeName); PWString(w, "Subscription_" + name);
            PAttr(w, 1082); PUSInt(w, 1);           // FunctionClassId
            PAttr(w, 1002); PUInt(w, 0);            // MissedSendings
            PAttr(w, 1003); w.WriteByte(0); w.WriteByte((byte)S7Datatype.LInt); w.WriteByte(0);
            PAttr(w, 1040); PUSInt(w, 1);           // RouteMode
            PAttr(w, 1041); w.WriteByte(0); w.WriteByte((byte)S7Datatype.Bool); w.WriteByte(1);
            PAttr(w, 1048);                          // ReferenceList
            var la = new List<uint> { 0x80000000u | ((uint)WatchChangeCounter << 16), 0, 3 };
            uint[] attrs = { AttrWatchJobFlag, AttrWatchJobState, AttrWatchJobResult };
            for (int i = 0; i < 3; i++)
                la.AddRange(new[] { 0x80120001u, (uint)(3 - i), SessionId, jobId, 0u, attrs[i] });
            w.WriteByte(0x20); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32((uint)la.Count);
            foreach (uint v in la) w.WriteVlqU32(v);
            PAttr(w, 1049); w.WriteByte(0); w.WriteByte((byte)S7Datatype.UDInt); w.WriteVlqU32(0);
            PAttr(w, 1051); PUSInt(w, 0);
            PAttr(w, 1052); PUSInt(w, 0);
            PAttr(w, 1053); w.WriteByte(0); w.WriteByte((byte)S7Datatype.Int); w.WriteUInt16(0xFFFF);
            PAttr(w, 1054); PUInt(w, 0xFFFF);
            PAttr(w, 1055); PUSInt(w, 0);
            // child: TisSubscriptionRef
            w.WriteByte(0xA1);
            w.WriteUInt32(NextWatchRelId());
            w.WriteVlqU32(ClassTisSubscriptionRef);
            w.WriteVlqU32(0); w.WriteVlqU32(0);
            PAttr(w, S7Ids.ObjectVariableTypeName); PWString(w, "TisSubscriptionRef_" + name);
            PAttr(w, 1005); PUSInt(w, 1);
            PAttr(w, AttrSubscriptionRefRequest); PUSInt(w, 0);
            w.WriteByte(0xA4); w.WriteVlqU32(RelSubscriptionRefJob); w.WriteUInt32(jobId);
            w.WriteByte(0xA2);
            w.WriteByte(0xA2);
            w.WriteUInt32(0);
        }, ct).ConfigureAwait(false);
        var (rv, r) = ReadResponseHeader(resp, S7Func.CreateObject);
        var ids = ReadObjectIds(r);
        if (rv != 0 || ids.Count < 2)
            throw new S7ReturnCodeException("CreateObject(watch subscription)", rv);
        return (ids[0], ids[1]);
    }

    /// <summary>Start the watch job: job.2687 = TRUE and ref.2711 = 1 (SetMultiVariables).</summary>
    public async Task<ulong> StartWatchJobAsync(uint jobId, uint refId, CancellationToken ct = default)
    {
        byte[] resp = await RequestRawAsync(S7Func.SetMultiVariables, 0x34, w =>
        {
            w.WriteUInt32(0);
            w.WriteVlqU32(2);           // items
            w.WriteVlqU32(8);           // fields
            new ItemAddress(jobId, AttrWatchJobStart).Serialize(w);
            new ItemAddress(refId, AttrSubscriptionRefRequest).Serialize(w);
            w.WriteVlqU32(1); w.WriteByte(0); w.WriteByte((byte)S7Datatype.Bool); w.WriteByte(1);
            w.WriteVlqU32(2); PUSInt(w, 1);
            w.WriteByte(0);
            S7Messages.WriteObjectQualifier(w);
            w.WriteVlqU32(++_integrityIdSet);
            w.WriteUInt32(0);
        }, ct).ConfigureAwait(false);
        return ReadResponseHeader(resp, S7Func.SetMultiVariables).rv;
    }

    /// <summary>Request the next sample of a running watch job (ref.2711 = 1), as TIA does after each notification.</summary>
    public async Task<ulong> RequestWatchSampleAsync(uint refId, CancellationToken ct = default)
    {
        byte[] resp = await RequestRawAsync(S7Func.SetVariable, 0x34, w =>
        {
            w.WriteUInt32(refId);
            w.WriteVlqU32(1);
            w.WriteVlqU32(AttrSubscriptionRefRequest);
            PUSInt(w, 1);
            S7Messages.WriteObjectQualifier(w);
            w.WriteByte(0);
            w.WriteVlqU32(++_integrityIdSet);
            w.WriteUInt32(0);
        }, ct).ConfigureAwait(false);
        return ReadResponseHeader(resp, S7Func.SetVariable).rv;
    }

    /// <summary>SetVariable of one Bool attribute (e.g. job.2687 = FALSE to stop a watch job).</summary>
    public async Task<ulong> SetBoolAttributeAsync(uint objectId, uint attribute, bool value, CancellationToken ct = default)
    {
        byte[] resp = await RequestRawAsync(S7Func.SetVariable, 0x34, w =>
        {
            w.WriteUInt32(objectId);
            w.WriteVlqU32(1);
            w.WriteVlqU32(attribute);
            w.WriteByte(0); w.WriteByte((byte)S7Datatype.Bool); w.WriteByte(value ? (byte)1 : (byte)0);
            S7Messages.WriteObjectQualifier(w);
            w.WriteByte(0);
            w.WriteVlqU32(++_integrityIdSet);
            w.WriteUInt32(0);
        }, ct).ConfigureAwait(false);
        return ReadResponseHeader(resp, S7Func.SetVariable).rv;
    }

    /// <summary>Read a single object attribute (GetVarSubStreamed) — convenience for block metadata.</summary>
    public async Task<PValue?> ReadAttributeAsync(uint objectId, uint attribute, CancellationToken ct = default)
    {
        var (rv, v) = await GetVarSubStreamedAsync(objectId, (ushort)attribute, ct).ConfigureAwait(false);
        return unchecked((long)rv) < 0 ? null : v;
    }

    private static void PAttr(S7Writer w, uint id) { w.WriteByte(0xA3); w.WriteVlqU32(id); }
    private static void PUSInt(S7Writer w, byte v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.USInt); w.WriteByte(v); }
    private static void PUInt(S7Writer w, ushort v) { w.WriteByte(0); w.WriteByte((byte)S7Datatype.UInt); w.WriteUInt16(v); }
    private static void PWString(S7Writer w, string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        w.WriteByte(0); w.WriteByte((byte)S7Datatype.WString); w.WriteVlqU32((uint)b.Length); w.WriteBytes(b);
    }
    private static void PBlob(S7Writer w, byte[] b)
    {
        w.WriteByte(0); w.WriteByte((byte)S7Datatype.Blob); w.WriteVlqU32(0); w.WriteVlqU32((uint)b.Length); w.WriteBytes(b);
    }
}

/// <summary>A negative/non-zero S7CommPlus return value.</summary>
internal sealed class S7ReturnCodeException(string what, ulong rv)
    : System.IO.IOException($"{what} failed: return value 0x{rv:X16}")
{
    /// <summary>Answer to a second watch job on a block that another connection monitors (seen on a S7-1500, FW V4.1).</summary>
    public const ulong BlockAlreadyMonitored = 0xC000AF0700008017;

    public ulong ReturnValue { get; } = rv;
}
