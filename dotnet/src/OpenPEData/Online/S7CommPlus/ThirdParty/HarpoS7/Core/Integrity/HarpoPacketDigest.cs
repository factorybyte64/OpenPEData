// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using System.Security.Cryptography;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Integrity;

/// <summary>
/// A wrapper for the <see cref="HMACSHA256"/>
/// </summary>
internal static class HarpoPacketDigest
{
    /// <summary>
    /// Length of the calculated packet digest (in bytes)
    /// </summary>
    public const int DigestLength = 32;

    /// <summary>
    /// Calculates the digest for verifying the integrity of a S7CommPlus packet.
    /// </summary>
    /// <param name="destination">The destination of the digest</param>
    /// <param name="data">The packet data</param>
    /// <param name="sessionKey">The session key (see: <see cref="OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Keys.KeyUtilities.DeriveSessionKey"/>)</param>
    /// <exception cref="ArgumentException"></exception>
    /// <exception cref="Exception"></exception>
    public static void CalculateDigest(Span<byte> destination, ReadOnlySpan<byte> data, ReadOnlySpan<byte> sessionKey)
    {
        if (destination.Length < DigestLength)
        {
            throw new ArgumentException($"Destination must be at least {DigestLength} bytes long (actual length: {destination.Length}",
                nameof(destination));
        }
        if (sessionKey.Length < Constants.SessionKeyLength)
        {
            throw new ArgumentException($"Session key must be at least {Constants.SessionKeyLength} bytes long (actual length: {sessionKey.Length})",
                nameof(sessionKey));
        }

        OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Compatibility.CryptoCompatibility.HmacSha256(
            sessionKey[..Constants.SessionKeyLength], data, destination);
    }
}
