// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Utils;

internal static class MonolithBufferSizes
{
    internal static readonly int[] SrcSizes =
    [
        0x12 * sizeof(uint),
        0x12 * sizeof(uint),
        0x2A * sizeof(uint),
        0x24 * sizeof(uint),
        0x36 * sizeof(uint),
        0x36 * sizeof(uint),
        0x18 * sizeof(uint),
        0x12 * sizeof(uint),
        0xC5 * sizeof(uint),
        0x12 * sizeof(uint),
        0x1E * sizeof(uint)
    ];
    
    internal static readonly int[] DstSizes =
    [
        0x12 * sizeof(uint),
        0x05 * sizeof(uint),
        0x24 * sizeof(uint),
        0x12 * sizeof(uint),
        0x0C * sizeof(uint),
        0x24 * sizeof(uint),
        0x24 * sizeof(uint),
        0x0F * sizeof(uint),
        0x06 * sizeof(uint),
        0xC0 * sizeof(uint),
        0x05 * sizeof(uint)
    ];

    public static int GetSourceBufferSize(int monolithIndex) => SrcSizes[monolithIndex - 1];
    public static int GetDestinationBufferSize(int monolithIndex) => DstSizes[monolithIndex - 1];
}