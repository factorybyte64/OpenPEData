using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace OpenPEData.Blocks.Mc7;

/// <summary>A block of an S7-300/400 in the load memory format, as an upload from the CPU returns it: a 36-byte header
/// ("pp"), the MC7 code (or the data of a data block), the interface, the network table and a 36-byte footer with name,
/// family, author, version and checksum.</summary>
public sealed record Mc7Block
{
    private const int HeaderLength = 36;
    private const int FooterLength = 36;

    /// <summary>Block type: OB, DB, SDB, FC, SFC, FB or SFB.</summary>
    public string Type { get; private init; } = "";

    /// <summary>Block number.</summary>
    public int Number { get; private init; }

    /// <summary>Language code of the block (1 STL, 2 LAD, 3 FBD, 4 SCL, 5 DB, 6 GRAPH, 7 SDB …).</summary>
    public int LanguageCode { get; private init; }

    /// <summary>Language as text, see <see cref="LanguageName"/>.</summary>
    public string Language => LanguageName(LanguageCode);

    /// <summary>Attribute byte of the header (bit 0: linked, bit 5: non-retain).</summary>
    public int Attributes { get; private init; }

    /// <summary>Length in the load memory in bytes (the whole block).</summary>
    public int LoadLength { get; private init; }

    /// <summary>Code (MC7) or data length in bytes.</summary>
    public int Mc7Length { get; private init; }

    /// <summary>Local data the block needs, in bytes.</summary>
    public int LocalDataLength { get; private init; }

    /// <summary>Know-how protection is set.</summary>
    public bool IsKnowHowProtected => Security == 3;

    /// <summary>Block security of the header (bytes 12-15): 0 none, 3 know-how protection.</summary>
    internal int Security { get; private init; }

    /// <summary>Time stamp of the code (local time of the engineering station).</summary>
    public DateTime? CodeTimestamp { get; private init; }

    /// <summary>Time stamp of the interface.</summary>
    public DateTime? InterfaceTimestamp { get; private init; }

    /// <summary>Header name of the block (up to 8 characters).</summary>
    public string Name { get; private init; } = "";

    /// <summary>Family (up to 8 characters).</summary>
    public string Family { get; private init; } = "";

    /// <summary>Author (up to 8 characters).</summary>
    public string Author { get; private init; } = "";

    /// <summary>Version as major.minor.</summary>
    public string Version { get; private init; } = "";

    /// <summary>Checksum of the block.</summary>
    public int Checksum { get; private init; }

    /// <summary>The MC7 code of a code block or the actual values of a data block.</summary>
    public byte[] Code { get; private init; } = [];

    /// <summary>The interface part (parameters and their start values) as in the load memory.</summary>
    public byte[] Interface { get; private init; } = [];

    /// <summary>The part behind the interface (for code blocks the lengths of the networks).</summary>
    public byte[] NetworkTable { get; private init; } = [];

    /// <summary>The whole block as read.</summary>
    public byte[] Bytes { get; private init; } = [];

    /// <summary>Reads a block in the load memory format.</summary>
    /// <exception cref="InvalidDataException">The bytes are not such a block.</exception>
    public static Mc7Block Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderLength + FooterLength || bytes[0] != 0x70 || bytes[1] != 0x70)
            throw new InvalidDataException("MC7: not a block in load memory format");
        int interfaceLength = U16(bytes, 28), tableLength = U16(bytes, 30), mc7 = U16(bytes, 34);
        int codeEnd = HeaderLength + mc7;
        int interfaceEnd = Math.Min(codeEnd + interfaceLength, bytes.Length - FooterLength);
        int tableEnd = Math.Min(interfaceEnd + tableLength, bytes.Length - FooterLength);
        if (codeEnd > bytes.Length - FooterLength)
            throw new InvalidDataException("MC7: the code length exceeds the block");
        return Head(bytes[..HeaderLength], bytes[^FooterLength..]) with
        {
            Code = bytes[HeaderLength..codeEnd].ToArray(),
            Interface = bytes[codeEnd..interfaceEnd].ToArray(),
            NetworkTable = bytes[interfaceEnd..tableEnd].ToArray(),
            Bytes = bytes.ToArray(),
        };
    }

    /// <summary>Head data only, from the 36-byte header and the 36-byte footer (the block information of a CPU).</summary>
    internal static Mc7Block Head(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> footer)
    {
        if (bytes.Length < HeaderLength || footer.Length < FooterLength || bytes[0] != 0x70 || bytes[1] != 0x70)
            throw new InvalidDataException("MC7: not a block header");
        return new Mc7Block
        {
            Attributes = bytes[3],
            Security = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes[12..]),
            LanguageCode = bytes[4],
            Type = TypeName(bytes[5]),
            Number = U16(bytes, 6),
            LoadLength = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]),
            CodeTimestamp = Timestamp(bytes[16..22]),
            InterfaceTimestamp = Timestamp(bytes[22..28]),
            LocalDataLength = U16(bytes, 32),
            Mc7Length = U16(bytes, 34),
            Author = Text(footer[..8]),
            Family = Text(footer[8..16]),
            Name = Text(footer[16..24]),
            Version = $"{footer[24] >> 4}.{footer[24] & 0x0F}",
            Checksum = U16(footer, 26),
        };
    }

    /// <summary>Lengths of the networks in bytes of code, from the network table; empty for blocks without one.</summary>
    public IReadOnlyList<int> NetworkLengths => NetworkLengthsOf(NetworkTable);

    /// <summary>Lengths of the networks from a network table (the additional part of a compiled block): a count and one
    /// 16-bit length per network, both little-endian.</summary>
    internal static IReadOnlyList<int> NetworkLengthsOf(ReadOnlySpan<byte> table)
    {
        if (table.Length < 2)
            return [];
        int count = BinaryPrimitives.ReadUInt16LittleEndian(table);
        if (2 + count * 2 > table.Length)
            return [];
        var lengths = new int[count];
        for (int i = 0; i < count; i++)
            lengths[i] = BinaryPrimitives.ReadUInt16LittleEndian(table[(2 + i * 2)..]);
        return lengths;
    }

    /// <summary>The statements of a code block (STL); empty for data blocks and know-how protected blocks.</summary>
    public IReadOnlyList<Mc7Statement> Decode(Mc7Names? names = null)
        => Type is "DB" or "SDB" || IsKnowHowProtected || Code.Length == 0 ? [] : Mc7Decoder.Decode(Code, names);

    /// <summary>Block type from the sub-block type code of the header (0x08 OB, 0x0A DB, 0x0B SDB, 0x0C FC, 0x0D SFC,
    /// 0x0E FB, 0x0F SFB).</summary>
    internal static string TypeName(int code) => code switch
    {
        0x08 => "OB",
        0x0A => "DB",
        0x0B => "SDB",
        0x0C => "FC",
        0x0D => "SFC",
        0x0E => "FB",
        0x0F => "SFB",
        _ => "0x" + code.ToString("X2"),
    };

    /// <summary>Language as text: STL, LAD, FBD, SCL, DB, GRAPH, SDB; F-STL, F-LAD, F-FBD, F-DB, F-CALL for the blocks of
    /// a safety program; "L" and the code for others; empty for 0.</summary>
    internal static string LanguageName(int code) => code switch
    {
        0 => "",
        1 => "STL",
        2 => "LAD",
        3 => "FBD",
        4 => "SCL",
        5 => "DB",
        6 => "GRAPH",
        7 => "SDB",
        31 => "F-STL",
        32 => "F-LAD",
        33 => "F-FBD",
        34 => "F-DB",
        35 => "F-CALL",
        _ => "L" + code,
    };

    /// <summary>Time stamp of the S7 format: milliseconds since midnight (4 bytes) and days since 1984-01-01 (2 bytes).
    /// Null for zero.</summary>
    internal static DateTime? Timestamp(ReadOnlySpan<byte> b)
    {
        if (b.Length < 6) return null;
        uint ms = BinaryPrimitives.ReadUInt32BigEndian(b);
        int days = U16(b, 4);
        if (ms == 0 && days == 0 || ms >= 86_400_000) return null;
        return new DateTime(1984, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddDays(days).AddMilliseconds(ms);
    }

    static int U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b[o..]);

    static string Text(ReadOnlySpan<byte> b)
    {
        int end = b.IndexOf((byte)0);
        return System.Text.Encoding.Latin1.GetString(end >= 0 ? b[..end] : b).Trim();
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Type}{Number}";
}
