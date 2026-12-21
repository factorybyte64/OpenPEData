// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
using System.Reflection;

namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Data;

internal static class BlobReader
{
    private static Memory<byte> _t12Metadata = Memory<byte>.Empty;

    public static ReadOnlyMemory<byte> Transform12Metadata
    {
        get
        {
            if (_t12Metadata.IsEmpty)
            {
                ReadTransform12Metadata();
            }

            return _t12Metadata;
        }
    }
    
    public static void ReadTransform12Metadata()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Family0.Data.Blobs.Transform12Metadata.bin");
        if (stream == null)
        {
            throw new Exception("Transform12 metadata stream was null");
        }
        
        var metadata = new byte[stream.Length];
        var offset = 0;
        while (offset < metadata.Length)
        {
            var bytesRead = stream.Read(metadata, offset, metadata.Length - offset);
            if (bytesRead == 0)
            {
                throw new EndOfStreamException("Transform12 metadata stream ended unexpectedly");
            }

            offset += bytesRead;
        }

        _t12Metadata = metadata;
    }
}
