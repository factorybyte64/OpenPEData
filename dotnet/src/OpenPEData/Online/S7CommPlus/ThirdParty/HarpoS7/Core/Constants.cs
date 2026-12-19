// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7;

internal static class Constants
{
    public const int PublicKeyLengthPlcSim = 64;
    public const int ChallengeLength = 20;
    public const int FinalBlobDataLength = 216;
    public const int SymmetricKeyLength = 24;
    public const int SessionKeyLength = 24;
    public const int KeyIdLength = 8;
}