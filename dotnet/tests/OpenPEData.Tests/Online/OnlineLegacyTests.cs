using System.Collections.Concurrent;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Transport;
using OpenPEData.Online;

namespace OpenPEData.Tests.Online;

/// <summary>Framing and authentication PDUs of connections without TLS, and the session's read/write handling.</summary>
public static class OnlineLegacyTests
{
    const byte Protocol = 0x72;
    const int DigestLength = 32;

    static readonly byte[] Trailer = [Protocol, 0x03, 0x00, 0x00];

    static byte[] Frame(byte version, byte[] body)
    {
        var f = new byte[4 + body.Length];
        f[0] = Protocol;
        f[1] = version;
        f[2] = (byte)(body.Length >> 8);
        f[3] = (byte)body.Length;
        body.CopyTo(f, 4);
        return f;
    }

    /// <summary>Fragment body of a connection without TLS: 0x20, 32-byte digest, payload.</summary>
    static byte[] LegacyBody(byte[] payload, byte digestFill)
    {
        var b = new byte[1 + DigestLength + payload.Length];
        b[0] = 0x20;
        b.AsSpan(1, DigestLength).Fill(digestFill);
        payload.CopyTo(b, 1 + DigestLength);
        return b;
    }

    static byte[] Wire(params byte[][] frames) => [.. frames.SelectMany(f => f), .. Trailer];

    static byte[] ReadBack(byte[] wire, byte[]? integrityKey) =>
        new S7Session(new MemoryStream(wire)) { IntegrityKey = integrityKey }.ReadPduDataAsync().GetAwaiter().GetResult();

    static byte[] Seq(int n, int start) => [.. Enumerable.Range(0, n).Select(i => (byte)(start + i))];

    /// <summary>Which firmware takes the password with the legacy legitimation.</summary>
    [Test]
    public static void LegitimationByFirmware()
    {
        var c = new Check("legitimation by firmware");
        bool Legacy(string identity) => OpenPEData.Online.S7CommPlus.S7CommPlusClient.UsesLegacyLegitimation(identity);
        c.True(Legacy("1;6ES7 511-1AK02-0AB0;V2.5"), "S7-1500 V2.5");
        c.True(Legacy("1;6ES7 511-1AK02-0AB0;V2.9"), "S7-1500 V2.9");
        c.True(Legacy("1;6ES7 511-1AK02-0AB0;V3.0"), "S7-1500 V3.0");
        c.True(!Legacy("1;6ES7 512-1DM03-0AB0;V3.1"), "S7-1500 V3.1");
        c.True(!Legacy("1;6ES7 512-1DM03-0AB0;V4.1"), "S7-1500 V4.1");
        c.True(Legacy("1;6AG1 512-1DK01-2AB0;V2.8"), "other order number prefix");
        c.True(Legacy("1;6ES7 211-1AE40-0XB0 ;V4.6"), "S7-1200 V4.6");
        c.True(!Legacy("1;6ES7 211-1AE40-0XB0 ;V4.7"), "S7-1200 V4.7");
        c.True(!Legacy("1;6ES7 212-1AG50-0XB0;V1.0"), "S7-1200 of the newer series");
        c.True(Legacy("1;6ES7 SIM-01500-APLC;S2.9"), "simulated S7-1500 V2.9");
        c.True(!Legacy("1;6ES7 SIM-01500-APLC;S4.1"), "simulated S7-1500 V4.1");
        c.True(!Legacy(""), "no identity");
        c.True(!Legacy("1;6ES7 511-1AK02-0AB0;x"), "no version");
        c.Done();
    }

    [Test]
    public static void FragmentReassembly()
    {
        var c = new Check("fragments");
        var key = Enumerable.Repeat((byte)0x5A, 24).ToArray();
        byte[] p0 = Seq(300, 0), p1 = Seq(300, 7), p2 = Seq(50, 11);
        // every fragment carries its own digest header, not only the first
        H.Bytes(c, [.. p0, .. p1, .. p2], ReadBack(Wire(Frame(3, LegacyBody(p0, 0xA1)), Frame(3, LegacyBody(p1, 0xB2)), Frame(3, LegacyBody(p2, 0xC3))), key),
            "three fragments with digest");
        H.Bytes(c, Seq(64, 0), ReadBack(Wire(Frame(3, LegacyBody(Seq(64, 0), 0x9F))), key), "one fragment with digest");
        byte[] q0 = Seq(200, 0), q1 = Seq(80, 3);
        H.Bytes(c, [.. q0, .. q1], ReadBack(Wire(Frame(2, q0), Frame(2, q1)), null), "TLS fragments are not stripped");
        c.Done();
    }

    // key ids are read as little-endian ulong; a top octet != 0 gives the full 9-byte VLQ
    static readonly byte[] FullPubId = [1, 2, 3, 4, 5, 6, 7, 0x81];
    static readonly byte[] FullSymId = [9, 8, 7, 6, 5, 4, 3, 0x92];

    [Test]
    public static void AuthPdu()
    {
        var c = new Check("auth pdu");
        var blob = Seq(216, 0x10);
        var pdu = LegacyAuth.BuildAuthPdu(0x70000FD7, FullPubId, FullSymId, blob, plcSim: true);
        c.Eq(0x72, (int)pdu[0], "protocol id");
        c.Eq(0x02, (int)pdu[1], "version");
        c.Eq(pdu.Length - 8, (pdu[2] << 8) | pdu[3], "data length");
        H.Bytes(c, [0x72, 0x02, 0x00, 0x00], pdu[^4..], "trailer");
        H.Bytes(c, [0x31, 0x00, 0x00, 0x05, 0x42, 0x00, 0x00, 0x00, 0x02], pdu[4..13], "request header");
        H.Bytes(c, [0x70, 0x00, 0x0F, 0xD7, 0x34, 0x70, 0x00, 0x0F, 0xD7], pdu[13..22], "session id");
        H.Bytes(c, [0x04, 0x04, 0x8E, 0x26, 0x82, 0x32, 0x82, 0x2B, 0x8E, 0x6E], pdu[22..32], "item list");
        var blobAt = H.IndexOf(pdu, [0x00, 0x81, 0x58]) + 3;
        H.Bytes(c, blob, pdu[blobAt..(blobAt + 216)], "blob");
        c.True(H.IndexOf(pdu, [0x82, 0x40, 0x00, 0x15, 0x00]) > 0, "empty device string");

        var full = LegacyAuth.BuildAuthPdu(1, FullPubId, FullSymId, blob, plcSim: true);
        var shortId = LegacyAuth.BuildAuthPdu(1, FullPubId, [5, 0, 0, 0, 0, 0, 0, 0], blob, plcSim: true);
        c.Eq(full.Length - 8, shortId.Length, "short key id shortens the PDU");
        c.Eq(shortId.Length - 8, (shortId[2] << 8) | shortId[3], "short key id: data length");
        blobAt = H.IndexOf(shortId, [0x00, 0x81, 0x58]) + 3;
        H.Bytes(c, blob, shortId[blobAt..(blobAt + 216)], "short key id: blob");

        H.Throws<ArgumentException>(c, () => LegacyAuth.BuildAuthPdu(1, FullPubId, FullSymId, new byte[180], plcSim: true), "blob length of the other variant");

        var blob180 = Seq(180, 0x20);
        var a = LegacyAuth.BuildAuthPdu(0x12345678, FullPubId, FullSymId, blob180);
        H.Bytes(c, a, LegacyAuth.BuildAuthPdu(0x12345678, FullPubId, FullSymId, blob180, plcSim: false), "default variant");
        H.Bytes(c, blob180, a[(0x7D - 7)..(0x7D - 7 + 180)], "blob position");
        c.Done();
    }

    static byte[] Response(string returnValueHex) => H.Bytes("320000054200000002" + "34" + returnValueHex + "0000000000");

    [Test]
    public static void AuthReturnValue()
    {
        var c = new Check("auth return value");
        c.True(LegacyAuth.ReadAuthReturnValue(Response("00")) == 0UL, "accepted");
        var rv = LegacyAuth.ReadAuthReturnValue(Response("D381B5B0808ED3FFFD"))!.Value;
        c.True(rv == 0xA605AB0003A9FFFDUL, "value");
        c.Eq((int)LegacyAuth.PlcSimUnknownDeviceCode, (int)LegacyAuth.ErrorCode(rv), "unknown device code");
        rv = LegacyAuth.ReadAuthReturnValue(Response("D381B8808091F1FEFE"))!.Value;
        c.Eq(-258, (int)LegacyAuth.ErrorCode(rv), "refusal");
        c.Done();
    }

    [Test]
    public static void StlTokenSpacing()
    {
        var c = new Check("stl spacing");
        // body without NumBLs attributes: tokens are separated by one blank
        var st = XElement.Parse(
            "<Statements><Statement><Token Kw=\"1\" DispName=\"A\" /><OpdAccess RefId=\"1\" /></Statement>" +
            "<Statement><Label><OpdAccess RefId=\"2\" /><Token Kw=\":\" /></Label><Token Kw=\"239\" DispName=\"NOP\" />" +
            "<UserToken Type=\"Constant\" DispName=\"0\" /></Statement></Statements>");
        var lines = StlRenderer.Render(st, new Dictionary<string, string> { ["1"] = "#inA", ["2"] = "M1" }).ToArray();
        c.Eq("A #inA;", lines[0], "statement");
        c.Eq("M1: NOP 0;", lines[1], "label");
        st = XElement.Parse(
            "<Statements><Statement><Token NumBLs=\"6\" Kw=\"1\" DispName=\"A\" /><OpdAccess NumBLs=\"5\" RefId=\"1\" /></Statement></Statements>");
        c.Eq("      A     #inA;", StlRenderer.Render(st, new Dictionary<string, string> { ["1"] = "#inA" }).Single(), "editor layout");
        c.Done();
    }

    /// <summary>Duplex stream with blocking Read/Write only: async calls go through the base Stream, which
    /// serializes reads and writes like the TLS stream.</summary>
    sealed class BlockingDuplex : Stream
    {
        readonly BlockingCollection<byte> input = [];
        public readonly ConcurrentQueue<byte[]> Written = new();

        public void Feed(byte[] b)
        {
            foreach (var x in b)
                input.Add(x);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer[offset] = input.Take();
            var n = 1;
            while (n < count && input.TryTake(out var x))
                buffer[offset + n++] = x;
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count) => Written.Enqueue(buffer.AsSpan(offset, count).ToArray());
        public override void Flush() { }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>After a notification wait was given up, a request must still be sent and answered on the same
    /// connection (otherwise a watch job could not be deleted cleanly).</summary>
    [Test]
    public static void RequestAfterAbandonedNotificationWait()
    {
        var stream = new BlockingDuplex();
        var session = new S7Session(stream);
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            try
            {
                session.ReadNotificationAsync(cts.Token).GetAwaiter().GetResult();
                throw new TestFailure("notification wait did not end");
            }
            catch (OperationCanceledException)
            {
            }
        }
        var request = session.RequestAsync(0x02, [0x31, 0x04, 0xD4]);
        Assert.True(SpinWait.SpinUntil(() => !stream.Written.IsEmpty, TimeSpan.FromSeconds(5)), "request written while a read is pending");
        stream.Feed(S7CommPlusFraming.Frame(0x02, [0x32, 0x04, 0xD4]));
        Assert.True(request.Wait(TimeSpan.FromSeconds(5)), "request answered");
        Assert.Eq("3204D4", H.Hex(request.Result), "reply");
    }
}
