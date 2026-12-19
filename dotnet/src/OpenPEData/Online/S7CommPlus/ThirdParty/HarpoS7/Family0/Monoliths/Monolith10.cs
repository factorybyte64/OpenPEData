// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Exceptions;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Monoliths;

internal static class Monolith10
{
    public static void Execute(Span<byte> destination, ReadOnlySpan<byte> source)
    {
        BufferLengthException.ThrowIfBufferTooSmall(
            nameof(destination), destination, 10);
        BufferLengthException.ThrowIfBufferTooSmall(
            nameof(source), source, 10);
        
        Span<uint> locals = stackalloc uint[301];
        Ten.Part1.Execute(source, locals);
        Ten.Part2.Execute(locals);
        Ten.Part3.Execute(destination, locals);
    }
}