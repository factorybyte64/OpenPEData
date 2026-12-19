// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.PublicKeys.Exceptions;

internal class UnknownPublicKeyException : Exception
{
    public override string Message { get; }

    public UnknownPublicKeyException(string fingerprint)
    {
        Message = $"The key store does not contain a public key for the \"{fingerprint}\" fingerprint";
    }
}