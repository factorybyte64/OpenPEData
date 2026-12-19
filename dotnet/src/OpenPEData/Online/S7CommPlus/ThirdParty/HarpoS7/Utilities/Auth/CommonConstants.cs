// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Auth;

internal static class CommonConstants
{
    public const int EncryptedBlobLengthRealPlc = 180;
    public const int EncryptedBlobLengthPlcSim = 216;
 
    public const int EncryptedLegitimationBlobOverhead = 68;
    public const int EncryptedLegitimationBlobLengthRealPlc = EncryptedBlobLengthRealPlc + EncryptedLegitimationBlobOverhead;
    public const int EncryptedLegitimationBlobLengthPlcSim = EncryptedBlobLengthPlcSim + EncryptedLegitimationBlobOverhead;

    public const int PublicKeyLengthRealPlc = 40;
    public const int PublicKeyLengthPlcSim = 64;
    
    public const int EncryptedSeedLengthRealPlc = 60;
    public const int EncryptedSeedLength = 96;
    
    public const int AesKeyLengthInBytes = 128 / 8;
    public const int AesIvLength = 16;
    public const int AesBlockLength = 128 / 8;
    public const int AesBlockSize = 256 / 8;
}
