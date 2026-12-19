// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Auth;
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Auth;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Extensions;

internal static class EPublicKeyFamilyExtensions
{
    public static EPublicKeyFamily ToPublicKeyFamily(this string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length < 2 || !int.TryParse(s[..2], out var family))
        {
            throw new ArgumentException("Fingerprint must start with a two-digit Siemens OMS key-family prefix.", nameof(s));
        }

        if (!Enum.IsDefined(typeof(EPublicKeyFamily), family))
        {
            throw new ArgumentException($"Unsupported Siemens OMS key-family prefix '{s[..2]}'.", nameof(s));
        }

        return (EPublicKeyFamily)family;
    }

    public static string GetSiemensFamilyName(this EPublicKeyFamily family) =>
        SiemensCsiKeyFlags.GetSiemensFamilyName(family);
}
