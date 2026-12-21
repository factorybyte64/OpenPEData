// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Transforms;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Utils;

internal static class TransformBufferSizes
{
    public static int[] SrcSizes { get; } = 
    [
        PreSeedTransform.SourceSize,
        KeyDerivationTransform.SourceSize,
        LutGenerator.SourceSize,
        0x00,
        0x00,
        0x00,
        0x00,
        0x00,
        0x00,
        BigIntSquare.SourceSize,
        0x00,
        0x00,
        Transform13.SourceSize
    ];
    public static int[] DstSizes { get; } = 
    [
        PreSeedTransform.DestinationSize,
        KeyDerivationTransform.DestinationSize,
        LutGenerator.DestinationSize,
        ChecksumTransform.DestinationSize,
        0x00,
        SeedTransform.DestinationSize,
        0x00,
        BigIntAddition.DestinationSize,
        BigIntMultiplication.DestinationSize,
        BigIntSquare.DestinationSize,
        BigIntSubtraction.DestinationSize,
        0x00,
        Transform13.DestinationSize
    ];
}