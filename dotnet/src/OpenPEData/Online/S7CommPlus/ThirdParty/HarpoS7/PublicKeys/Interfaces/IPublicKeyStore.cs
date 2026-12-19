// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.PublicKeys.Exceptions;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.PublicKeys.Interfaces;

internal interface IPublicKeyStore
{
    /// <summary>
    /// Gets the public key length based on the public key family
    /// </summary>
    /// <param name="variableNameFingerprint">The ObjectVariableTypeName value from the CreateObject response</param>
    /// <returns>Public key length in bytes</returns>
    int GetPublicKeyLength(string variableNameFingerprint);
    
    /// <summary>
    /// Writes a public key based on the fingerprint to the <see cref="destination"/>
    /// </summary>
    /// <param name="destination">The public key bytes destination</param>
    /// <param name="variableNameFingerprint">The ObjectVariableTypeName value from the CreateObject response</param>
    /// <exception cref="UnknownPublicKeyException">Thrown when the store does not contain a valid public key for the specified fingerprint</exception>
    void ReadPublicKey(Span<byte> destination, string variableNameFingerprint);
}