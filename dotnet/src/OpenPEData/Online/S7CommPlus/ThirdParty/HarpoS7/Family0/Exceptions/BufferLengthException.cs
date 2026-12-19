// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Utils;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Exceptions;

internal class BufferLengthException : Exception
{
    public override string Message { get; }

    public BufferLengthException(string argumentName, bool isSourceBuffer, int minimalLength, int actualLength)
    {
        var bufferTypeStr = isSourceBuffer ? "source" : "destination";
        Message = $"The {bufferTypeStr} ({argumentName}) buffer must be at least {minimalLength} bytes long (actual length: {actualLength})";
    }

    public static void ThrowIfBufferTooSmall(string argumentName, ReadOnlySpan<byte> buffer, int monolithIndex)
    {
        var isSourceBuffer = argumentName == "source";
        var minimalLength = isSourceBuffer
            ? MonolithBufferSizes.GetSourceBufferSize(monolithIndex)
            : MonolithBufferSizes.GetDestinationBufferSize(monolithIndex);
        
        if (buffer.Length < minimalLength)
        {
            throw new BufferLengthException(argumentName, isSourceBuffer, minimalLength, buffer.Length);   
        }
    }
}