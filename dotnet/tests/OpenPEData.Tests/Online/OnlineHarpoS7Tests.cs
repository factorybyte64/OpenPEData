using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Auth;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Extensions;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Keys;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.PublicKeys.Impl;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Auth;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Extensions;

namespace OpenPEData.Tests.Online;

/// <summary>
/// Fixed vectors for the vendored HarpoS7 code, computed with the HarpoS7 1.2.0 packages: public keys, key
/// derivations and the authentication and legitimation blobs must stay identical byte for byte. The blobs contain
/// random material; SpanExtensions.StaticFillSequence makes it fixed for the test and is reset afterwards.
/// </summary>
public static class OnlineHarpoS7Tests
{
    const string Fp00 = "00:1B580465BB0551B2";
    const string Fp01 = "01:A95850575DF7B3DE";
    const string Fp03 = "03:09013727CCBFBF3C";

    static byte[] Seq(int n, int start) => [.. Enumerable.Range(0, n).Select(i => (byte)(start + i))];

    static byte[] PublicKey(string fingerprint)
    {
        var store = new DefaultPublicKeyStore();
        var k = new byte[store.GetPublicKeyLength(fingerprint)];
        store.ReadPublicKey(k, fingerprint);
        return k;
    }

    [Test]
    public static void PublicKeysAndDerivations()
    {
        var c = new Check("harpos7 keys");
        c.Eq("D1C451071E18C526A423A9CD21349F01B6CCD9F2DDA9E4DC2FF11356C9116B6DBA611DC02995C097", H.Hex(PublicKey(Fp00)), "key family 00");
        c.Eq("DEAD01D78404E753F0804D1038EBD16CEF9788CCC3C78A972C978CE7EFD3BAF5002CB03E4FCE1128", H.Hex(PublicKey(Fp01)), "key family 01");
        c.Eq("2B5D9A1AEC74C6CEFA5FAB75EDD0EA202D5BFF1341DE87C1B6F066D291BA08714D6689AB229E147556EEAC59A8A157F7B1E7C1D5C12E4EB03CB11A810757F644",
            H.Hex(PublicKey(Fp03)), "key family 03");
        c.True(Fp00.ToPublicKeyFamily() == EPublicKeyFamily.S71500, "family 00");
        c.True(Fp01.ToPublicKeyFamily() == EPublicKeyFamily.S71200, "family 01");
        c.True(Fp03.ToPublicKeyFamily() == EPublicKeyFamily.PlcSim, "family 03");

        var sk = new byte[24];
        KeyUtilities.DeriveSessionKey(sk, Seq(24, 0x40), Seq(20, 0));
        c.Eq("0DCB1638499ED80B5FF8E0B1185C73461C755BBF23356116", H.Hex(sk), "session key");
        var ck = new byte[16];
        KeyUtilities.DeriveChallengeEncryptionKey(ck, Seq(24, 0x40));
        c.Eq("9D6BEE83D14BFA3A1DFD8EB370E1D81D", H.Hex(ck), "challenge encryption key");
        var lk = new byte[24];
        KeyUtilities.DeriveLegitimationChallengeKey(lk, Seq(24, 0xA0));
        c.Eq("B9A1F8E9AF9927C0CEBEA43F9E3711B27420B675CB424C5F", H.Hex(lk), "legitimation challenge key");
        c.Done();
    }

    static void Seam() => SpanExtensions.StaticFillSequence = [0x33];

    [Test]
    public static void AuthAndLegitimationBlobs()
    {
        var c = new Check("harpos7 blobs");
        try
        {
            byte[] ch = Seq(20, 0), sess = Seq(24, 0xA0);
            byte[] pk00 = PublicKey(Fp00), pk03 = PublicKey(Fp03);

            Seam();
            var authReal = new byte[CommonConstants.EncryptedBlobLengthRealPlc];
            var sessReal = new byte[24];
            LegacyAuthenticationScheme.AuthenticateRealPlc(authReal, sessReal, ch, pk00, EPublicKeyFamily.S71500);
            c.Eq("ADDEE1FEB40000000100000001000000630A0A72D208C8E20100000000000000B25105BB6504581B1000000000000000E0A38120E3137FB7D3F1B6AE281D291786D155A9E8FF5F42D43F3F30F657EC0737C987D6E79DB01C3333333333333333333333333333333333333333333333333333333333333333333333337C92923A3324728C7A3FA26A970FE081E044BD025BED43098F27122DB297738E6E55D6FB2E9B4617B12D48C47FE5462AA7AB8A4483C6B8BA",
                H.Hex(authReal), "authentication blob");
            c.Eq("71C02F9F4544D1683CF508AC0CA6F00A2F7DFBE93EFFD9EF", H.Hex(sessReal), "session key");

            Seam();
            var authSim = new byte[CommonConstants.EncryptedBlobLengthPlcSim];
            var sessSim = new byte[24];
            LegacyAuthenticationScheme.AuthenticatePlcSim(authSim, sessSim, ch, pk03);
            c.Eq("ADDEE1FED80000000100000001000000630A0A72D208C8E201030000000000003CBFBFCC27370109100300000000000051A7580833898EA1B183CBD7350A4099078C6EF1C1E18E970CD7683035F25E7D0110522712B0B5A7CFF081685486984A94E6831EDAC46E7360FA9D834A7A81A1169D65F446CE2E2ECD5314F162468ABC43E57F1986D56218B88B5A8B8BE79EF73333333333333333333333333333333387813AE97676236500D56A3B3D0EC48B0D3F3B562729D6193AF3198ABDC2764C4F17F357922768F04C51F2233A0CFB4F57825638BBE3660B",
                H.Hex(authSim), "authentication blob, simulation");
            c.Eq("71C02F9F4544D1683CF508AC0CA6F00A2F7DFBE93EFFD9EF", H.Hex(sessSim), "session key, simulation");

            Seam();
            var legReal = new byte[CommonConstants.EncryptedLegitimationBlobLengthRealPlc];
            LegitimateScheme.SolveLegitimateChallengeRealPlc(legReal, ch, pk00, EPublicKeyFamily.S71500, sess, "test");
            c.Eq("EFBEADDE7C0000000100000002000000000000000004000000000000B25105BB6504581B100000000000000045C31E1B281141B701000000000000003C00000063FDB9B58ABD19A0494F9CDD3AE4465991D691C4E8FF5F42D43F3F30F657EC0737C987D6E79DB01C3333333333333333333333333333333333333333EFBEADDE0000000040000000333333333333333333333333333333331B6580142B0DD0C9E867C7D7DA3526B891B37C6E56AD4439CEE5E9336C54745656C080B815E337A46CD1C7EDE18C8BAFEFBEADDE0100000018000000190AEC4E247F13C8143E89384744FA3EF9A1153FE5F46529EFBEADDE0200000000000000",
                H.Hex(legReal), "legitimation blob");

            Seam();
            var legSim = new byte[CommonConstants.EncryptedLegitimationBlobLengthPlcSim];
            LegitimateScheme.SolveLegitimateChallengePlcSim(legSim, ch, pk03, sess, "test");
            c.Eq("EFBEADDEA000000001000000020000000000000000040000000000003CBFBFCC27370109100300000000000045C31E1B281141B701030000000000006000000051A7580833898EA1B183CBD7350A4099078C6EF1C1E18E970CD7683035F25E7D0110522712B0B5A7CFF081685486984A94E6831EDAC46E7360FA9D834A7A81A1901DB31B3BCD1DE4C916AD5A18DC1709008362B14878B708355093A58C207BEEEFBEADDE000000004000000033333333333333333333333333333333812C2C17931088BCE5BF6CB4BBB118BE94F4381624692E30FE1196AD79C6BA1F09592ADD43169B22EE96708D64BB5729EFBEADDE010000001800000086DE9CE86DE1F577AC2BBFE4A5A5F6D93F690E33735F23CEEFBEADDE0200000000000000",
                H.Hex(legSim), "legitimation blob, simulation");
        }
        finally
        {
            SpanExtensions.StaticFillSequence = null;
        }
        c.True(SpanExtensions.StaticFillSequence is null, "random source restored");
        c.Done();
    }
}
