using OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Integrity;

namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>
/// Checksum of the symbolic path of a variable, sent with its address. The CPU compares it with its own and refuses the
/// access when the variable was renamed or changed its type; with checksum 0 it does not compare. The length of
/// an array is not part of the checksum.
/// </summary>
internal static class SymbolChecksum
{
    private const byte Separator = 0x89;

    /// <param name="levels">The checksum of each level of the path as the type information holds it
    /// (<see cref="VarTypeElement.SymbolCrc"/>): name and type. An array index is not a level.</param>
    public static uint OfPath(IReadOnlyList<uint> levels)
    {
        var crc = new HarpoCrc32();
        for (int i = 0; i < levels.Count; i++)
        {
            if (i > 0) crc.UpdateWith(Separator);
            crc.UpdateWith(levels[i]);      // little-endian
        }
        return crc.Result;
    }
}
