using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>
/// A block in the format TIA Portal V21 imports it from: SIMATIC SD (.s7dcl, .s7res) for LAD, FBD, SCL, data blocks and
/// PLC data types. SIMATIC SD has no notation for STL and GRAPH; TIA reads STL blocks from an external source (.awl) and
/// GRAPH blocks from SimaticML (.xml).
/// </summary>
internal static class BlockDocument
{
    /// <summary>File extension and content of the files of the block, the one to import first.</summary>
    /// <exception cref="NotSupportedException">TIA has no text format for the block, or a part of it is not known.</exception>
    public static List<(string extension, string content)> Write(BlockModel b)
    {
        if (b.IsCode && b.IsGraph) return [(".xml", SimaticMlWriter.Write(b))];
        int stl = b.IsCode ? b.Networks.Count(n => ExternalSourceWriter.NetLang(n) == "STL") : 0;
        if (stl > 0)
        {
            if (stl < b.Networks.Count) throw new NotSupportedException("STL networks next to networks of another language");
            return [(".awl", ExternalSourceWriter.Write(b))];
        }
        var (document, resources) = SdWriter.Write(b);
        return resources is null ? [(".s7dcl", document)] : [(".s7dcl", document), (".s7res", resources)];
    }
}
