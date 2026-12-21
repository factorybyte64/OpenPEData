using System;
using System.Collections.Generic;
using System.IO;
using Org.BouncyCastle.Utilities.Zlib;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// Decompresses the zlib blobs of program blocks (interface description, comments, ES identity,
/// compiler settings, body description …). TIA compresses them with a <b>preset dictionary</b>
/// (zlib FDICT); the dictionary is identified by the Adler-32 DICTID in the zlib header. Blobs carry a
/// 4-byte version prefix (e.g. 0x98000002) before the zlib stream.
/// The dictionaries are separate files <c>&lt;dictid-hex&gt;.bin</c> in the folder <c>dictionaries</c> next to the
/// assembly (<see cref="DefaultFolder"/>).
/// </summary>
internal sealed class BlobDecompressor
{
    private readonly Dictionary<uint, byte[]> _dicts = new();

    public int DictionaryCount => _dicts.Count;

    /// <summary>Content kind of a blob by the DICTID of its preset dictionary.</summary>
    public static string KindOf(uint dictId) => dictId switch
    {
        0x845fc605 or 0xfd69ac74 => "NetworkTitles",
        0xab6fa31e or 0xc5d26ac3 => "NetworkComments",
        0xefaeae49 => "BodyDescription",
        0x1bac39f0 => "DebugInfo",
        0x66052b13 => "InterfaceDescription",
        0x9b6a3a92 => "ExtRefData",
        0xda4a88f4 or 0xb0155ff8 => "IntRefData",
        0xce9b821b => "InterfaceDescriptionTags",
        0x4b8416f0 => "InterfaceDescription",
        0xe2729ea1 => "TagLineComments",
        0x79b2bda3 or 0x3c55436a => "LineComments",
        0xdf91b6bb or 0x81d8db20 or 0x5814b03b => "IdentES",
        0x1398a37f => "CompilerSettings",
        _ => $"dict_{dictId:x8}",
    };

    /// <summary>
    /// Content kind of a blob of block attribute <paramref name="attributeId"/>. Attribute 2589 (FunctionalObject.DebugInfo)
    /// shares the dictionary 0x66052b13 with the interface description but holds the compiler's debug information
    /// (XML <c>&lt;DebugInfo&gt;</c>, the same document TIA stores in the project).
    /// </summary>
    public static string KindOf(uint dictId, uint attributeId) => attributeId == 2589 ? "DebugInfo" : KindOf(dictId);

    /// <summary>The folder <c>dictionaries</c> next to the application.</summary>
    public static string DefaultFolder => Path.Combine(AppContext.BaseDirectory, "dictionaries");

    public static BlobDecompressor LoadFrom(string directory)
    {
        var d = new BlobDecompressor();
        if (Directory.Exists(directory))
            foreach (var f in Directory.GetFiles(directory, "*.bin"))
                if (uint.TryParse(Path.GetFileNameWithoutExtension(f), System.Globalization.NumberStyles.HexNumber, null, out uint id))
                    d._dicts[id] = File.ReadAllBytes(f);
        return d;
    }

    /// <summary>Find the zlib header (0x78 xx) at offset 0 or 4 and return its offset, or -1.</summary>
    public static int FindZlibStart(byte[] blob)
    {
        foreach (int off in new[] { 4, 0 })
            if (blob.Length > off + 2 && blob[off] == 0x78 && ((blob[off] << 8) | blob[off + 1]) % 31 == 0)
                return off;
        return -1;
    }

    /// <summary>DICTID (Adler-32 of the preset dictionary) of a blob, or null if none.</summary>
    public static uint? DictId(byte[] blob)
    {
        int off = FindZlibStart(blob);
        if (off < 0 || (blob[off + 1] & 0x20) == 0 || blob.Length < off + 6) return null;
        return (uint)(blob[off + 2] << 24 | blob[off + 3] << 16 | blob[off + 4] << 8 | blob[off + 5]);
    }

    /// <summary>Decompress a blob. Throws if it is not zlib or the needed dictionary is missing.</summary>
    public byte[] Decompress(byte[] blob)
    {
        int off = FindZlibStart(blob);
        if (off < 0) throw new InvalidDataException("not a zlib blob");
        var z = new ZStream();
        z.inflateInit();
        z.next_in = blob; z.next_in_index = off; z.avail_in = blob.Length - off;
        var output = new MemoryStream();
        var buf = new byte[16384];
        while (true)
        {
            z.next_out = buf; z.next_out_index = 0; z.avail_out = buf.Length;
            int rc = z.inflate(JZlib.Z_NO_FLUSH);
            if (rc == JZlib.Z_NEED_DICT)
            {
                uint id = (uint)z.adler;
                if (!_dicts.TryGetValue(id, out var dict))
                    throw new InvalidDataException($"zlib dictionary 0x{id:X8} not available");
                if (z.inflateSetDictionary(dict, dict.Length) != JZlib.Z_OK)
                    throw new InvalidDataException($"zlib dictionary 0x{id:X8} rejected");
                continue;
            }
            output.Write(buf, 0, buf.Length - z.avail_out);
            if (rc == JZlib.Z_STREAM_END) break;
            if (rc != JZlib.Z_OK) throw new InvalidDataException($"inflate error {rc}: {z.msg}");
            if (z.avail_in == 0 && z.avail_out != 0) break;
        }
        z.inflateEnd();
        return output.ToArray();
    }
}
