using System.Reflection;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Tests.Online;

/// <summary>Value codec, DB blob decoding and value encoding of the online part; no connection.</summary>
public static class OnlineCodecTests
{
    [Test]
    public static void VlqAndValues()
    {
        var c = new Check("codec");
        var r = new S7Reader(H.Bytes("DFAE9CFFFEEDF5BDC1"));
        var v = r.ReadVlqU64();
        c.Eq(9, r.Pos, "9-byte VLQ length");
        c.True(v == 13742989349005999553UL, "9-byte VLQ value");

        foreach (var x in new[] { 0L, -1L, 63L, -64L, 64L, -65L, 8191L, -8192L, (1L << 55) - 1, 1L << 55, -(1L << 55), (1L << 56) - 1,
                     -(1L << 56), 1234567890123456789L, long.MaxValue, long.MinValue })
        {
            var w = new S7Writer();
            w.WriteVlqI64(x);
            var rr = new S7Reader(w.ToArray());
            c.True(rr.ReadVlqI64() == x, "signed VLQ " + x);
            c.Eq(w.Length, rr.Pos, "signed VLQ length " + x);
        }
        foreach (var x in new[] { 0, -1, 63, -64, 64, -65, 1 << 27, -(1 << 27), int.MaxValue, int.MinValue })
        {
            var w = new S7Writer();
            w.WriteVlqI32(x);
            var rr = new S7Reader(w.ToArray());
            c.True(rr.ReadVlqI32() == x, "signed VLQ 32 " + x);
            c.Eq(w.Length, rr.Pos, "signed VLQ 32 length " + x);
        }
        string Signed(long x) { var w = new S7Writer(); w.WriteVlqI64(x); return Convert.ToHexString(w.ToArray()); }
        c.Eq("7F", Signed(-1), "signed VLQ of -1");
        c.Eq("8040", Signed(64), "signed VLQ of 64");
        c.Eq("FF3F", Signed(-65), "signed VLQ of -65");
        c.Eq(8, Signed((1L << 55) - 1).Length / 2, "signed VLQ: 8 bytes below 2^55");
        c.Eq(9, Signed(1L << 55).Length / 2, "signed VLQ: 9 bytes from 2^55");
        c.True(new S7Reader(H.Bytes("40")).ReadVlqI64() == -64, "signed VLQ: shortest form of -64");
        foreach (var x in new[] { 0UL, 127UL, 128UL, 0x00FFFFFFFFFFFFFFUL, 0x0100000000000000UL, ulong.MaxValue })
        {
            var w = new S7Writer();
            w.WriteVlqU64(x);
            c.True(w.Length <= 9, "unsigned VLQ size " + x);
            var rr = new S7Reader(w.ToArray());
            c.True(rr.ReadVlqU64() == x, "unsigned VLQ " + x);
            c.Eq(w.Length, rr.Pos, "unsigned VLQ length " + x);
        }

        // flags 00, Blob 0x14, root id 0, length 3
        H.Bytes(c, [1, 2, 3], (byte[]?)PValue.Deserialize(new S7Reader(H.Bytes("0014000301 0203"))).Scalar, "blob");

        // Blob with struct root id 1848, 8 reserved bytes, blob type 00, two members, end 0, one trailing byte
        var sr = new S7Reader(H.Bytes("0014" + "8E38" + "0000000000000000" + "00" + "8E39" + "0014" + "00" + "00" +
                                     "8E3A" + "0014" + "00" + "02" + "AABB" + "00" + "77"));
        var sv = PValue.Deserialize(sr);
        c.True(sv.StructId == 1848u, "struct id");
        c.True(sv.Members is not null, "struct members");
        H.Bytes(c, [], (byte[]?)sv.Members![1849].Scalar, "member 1849");
        H.Bytes(c, [0xAA, 0xBB], (byte[]?)sv.Members[1850].Scalar, "member 1850");
        c.Eq(0x77, (int)sr.ReadByte(), "trailing byte stays unread");

        // flags 0x40 (sparse), WString: key 1 "ab", key 2 "c", key 0 = end
        var sp = PValue.Deserialize(new S7Reader(H.Bytes("4015" + "01" + "02" + "6162" + "02" + "01" + "63" + "00")));
        c.Eq("1,2", string.Join(",", sp.SparseKeys!), "sparse keys");
        c.Eq("ab,c", string.Join(",", sp.Items!), "sparse values");
        c.Done();
    }

    [Test]
    public static void LegitimationPayload()
    {
        var m = typeof(S7CommPlusClient).GetMethod("BuildLegitimationPayload", BindingFlags.NonPublic | BindingFlags.Static)!;
        var bytes = (byte[])m.Invoke(null, ["pw", ""])!;
        var sha1 = System.Security.Cryptography.SHA1.HashData("pw"u8.ToArray());
        var w = new S7Writer();
        w.WriteByte(0); w.WriteByte(0x17); w.WriteUInt32(40400);
        w.WriteVlqU32(40401); w.WriteByte(0); w.WriteByte(0x04); w.WriteVlqU32(1);
        w.WriteVlqU32(40402); w.WriteByte(0); w.WriteByte(0x14); w.WriteVlqU32(0); w.WriteVlqU32(0);
        w.WriteVlqU32(40403); w.WriteByte(0); w.WriteByte(0x14); w.WriteVlqU32(0); w.WriteVlqU32(20); w.WriteBytes(sha1);
        w.WriteByte(0);
        Assert.Eq(H.Hex(w.ToArray()), H.Hex(bytes), "legitimation payload");
    }

    static string Decode(int softdatatype, char area, string hex, uint? strLen = null) =>
        DbReader.Decode(H.Bytes(hex), new DbVariable("x", softdatatype, area, 0, 0, strLen, new List<uint> { 1 }));

    [Test]
    public static void DbBlobValues()
    {
        var c = new Check("db blob");
        c.Eq("32767", Decode(5, 'V', "FF7F"), "Int V");
        // an S7-1200 stores every area big-endian
        c.Eq("12345", DbReader.Decode(H.Bytes("3039"), new DbVariable("x", 5, 'V', 0, 0, null, new List<uint> { 1 }), bigEndian: true), "Int V, S7-1200");
        c.True(DbReader.IsS71200("1;6ES7 211-1AE40-0XB0 ;V4.7") && DbReader.IsS71200("1;6AG1 214-1AG40-2XB0;V4.5"), "S7-1200 identification");
        c.True(!DbReader.IsS71200("1;6ES7 511-1AK02-0AB0;V2.5") && !DbReader.IsS71200(null), "S7-1500 identification");
        c.Eq("-32768", Decode(5, 'V', "0080"), "Int V min");
        c.Eq("-32768", Decode(5, 'C', "8000"), "Int C is big-endian");
        c.Eq("1.5", Decode(8, 'V', "0000C03F"), "Real");
        c.Eq("D#1990-01-01", Decode(9, 'V', "0000"), "Date");
        c.Eq("T#-16764871MS", Decode(11, 'V', "393000FF"), "Time");
        c.Eq("'€ab'", Decode(19, 'V', "0A03806162", 10), "String is Windows-1252");
        c.Eq("DTL#2008-10-25-08:12:34.567000000", Decode(67, 'V', "D8070A1907080C22" + "C0BBCB21"), "DTL");
        c.Eq("WCHAR#' '", Decode(61, 'V', "2000"), "WChar blank");
        c.Eq("WCHAR#'X'", Decode(61, 'V', "5800"), "WChar X");
        c.Eq("WCHAR#'ä'", Decode(61, 'V', "E400"), "WChar umlaut");
        c.Eq("WCHAR#'Σ'", Decode(61, 'V', "A303"), "WChar sigma");
        c.Eq("WCHAR#'Σ'", Decode(61, 'C', "03A3"), "WChar sigma, classic area");
        c.Eq("WSTRING#'Test'", Decode(62, 'V', "040004005400650073007400", 4), "WString V, little-endian");
        c.Eq("WSTRING#'Test'", Decode(62, 'V', "000400040054006500730074", 4), "WString V");
        c.Eq("WSTRING#'Test'", Decode(62, 'C', "000400040054006500730074", 4), "WString C");
        c.Eq("WSTRING#''", Decode(62, 'V', "00FE0000", 254), "WString empty");
        c.Eq("WSTRING#'Init ΣΛΔ'", Decode(62, 'V', "00140008" + "0049006E006900740020" + "03A3039B0394", 20), "WString non-Latin");
        c.Eq("WSTRING#'T'", Decode(62, 'V', "000400040054", 4), "WString short blob is clamped");
        c.Done();
    }

    [Test]
    public static void ValueEncoding()
    {
        var c = new Check("value encoding");
        c.Eq(2000, ValueEncoder.ParseTimeMs("T#2S"), "T#2S");
        c.Eq(90000, ValueEncoder.ParseTimeMs("T#1M_30S"), "T#1M_30S");
        c.Eq(-1234000, ValueEncoder.ParseTimeMs("T#-20M_34S"), "T#-20M_34S");
        c.Eq(500, ValueEncoder.ParseTimeMs("500"), "plain milliseconds");

        var w = new S7Writer();
        ValueEncoder.For(5, "-2")(w);
        ValueEncoder.For(1, "TRUE")(w);
        c.Eq("0007FFFE" + "000101", H.Hex(w.ToArray()), "Int and Bool");

        // current value: String[4] "Test" as delivered (USInt array max, len, chars)
        var current = new PValue { Datatype = S7Datatype.USInt, Items = new List<object?> { (byte)4, (byte)4, (byte)'T', (byte)'e', (byte)'s', (byte)'t' } };
        w = new S7Writer();
        ValueEncoder.For(19, "'a€'", current)(w);
        c.Eq("1002" + "06" + "0402" + "6180" + "0000", H.Hex(w.ToArray()), "String keeps the declared maximum");
        H.Throws<FormatException>(c, () => ValueEncoder.For(19, "'too long'", current), "String longer than declared");

        w = new S7Writer();
        ValueEncoder.For(9, "D#1990-01-02")(w);
        ValueEncoder.For(14, "DT#2026-11-30-20:15:30.123")(w);
        c.Eq("00030001" + "100208" + "2611302015301230", H.Hex(w.ToArray()), "Date and DT");
        c.True(ValueEncoder.ParseLTimeNs("LT#-1D_2H_3US_4NS") == -93600000003004L, "LTime");

        var bit = new VarTypeElement { Softdatatype = 1, BitOffsetInfo = 0x3B, Offset = new OffsetInfo { OptAddress = 10 } };
        c.Eq("%M10.3", TagReader.Address("M", bit), "bit address");
        var word = new VarTypeElement { Softdatatype = 5, Offset = new OffsetInfo { OptAddress = 20 } };
        c.Eq("%MW20", TagReader.Address("M", word), "word address");
        c.Eq("%T20 %C20", TagReader.Address("T", word) + " " + TagReader.Address("C", word), "timer and counter");
        c.Done();
    }
}
