using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>Operand texts of a block by RefId, from the reference data (IntRefData) the CPU serves.</summary>
internal static class ReferenceNames
{
    public static Dictionary<string, string> Parse(XElement? root)
    {
        var d = new Dictionary<string, string>();
        foreach (var id in root?.Elements().Where(e => e.Name.LocalName == "Ident") ?? [])
            if ((string?)id.Attribute("RefId") is { } r && (string?)id.Attribute("Name") is { } n)
                d.TryAdd(r, Text(id, XmlConvert.DecodeName(n)));
        return d;
    }

    private static string Text(XElement ident, string name)
    {
        if (name.Length == 0) return Absolute(ident) ?? "\"\"";
        // a variable of the block carries its #, a local constant does not
        if ((string?)ident.Attribute("Scope") == "Local" && !name.StartsWith('#') && Access(ident)?.Name.LocalName == "Constant") return "#" + name;
        // a system data type as the value of a parameter (IEC_TIMER): RID 0x0200nnnn
        if (Access(ident) is { Name.LocalName: "DataTypeBlock" } type && ((uint?)(long?)type.Attribute("TypeRId") ?? 0) >> 24 == 2) return name;
        // plain global PLC tags are written quoted ("Tag"); accesses to a data block already carry quotes
        return (string?)ident.Attribute("Scope") == "Global" && !name.Contains('"') && !name.StartsWith('%') ? "\"" + name + "\"" : name;
    }

    private static XElement? Access(XElement ident) =>
        ident.Elements().FirstOrDefault(e => e.Name.LocalName == "Access")?.Elements().FirstOrDefault();

    /// <summary>Absolute operand of STL without a name: %DBW0 and %DIW0 of an opened data block, %DB100 of OPN.</summary>
    private static string? Absolute(XElement ident)
    {
        var access = Access(ident);
        switch (access?.Name.LocalName)
        {
            case "AufDBBlock" or "DepDBBlock" when (string?)access.Attribute("BlockNumber") is { } number:
                return "%" + ((string?)access.Attribute("BlockType") ?? "DB") + number;
            case "SimpleAccess" when int.TryParse((string?)access.Attribute("AbsOffset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bits):
                string? area = (string?)access.Attribute("Range") switch
                {
                    "Data" => "DB", "XData" => "DI", "Memory" => "M", "Input" => "I", "Output" => "Q", _ => null,
                };
                if (area is null) return null;
                if ((string?)access.Attribute("Type") == "Bool")
                    return string.Create(CultureInfo.InvariantCulture, $"%{area}{(area is "DB" or "DI" ? "X" : "")}{bits / 8}.{bits % 8}");
                string? size = (string?)access.Attribute("Type") switch
                {
                    "Byte" or "Char" or "SInt" or "USInt" => "B",
                    "Word" or "Int" or "UInt" or "Date" or "S5Time" or "WChar" => "W",
                    "DWord" or "DInt" or "UDInt" or "Real" or "Time" or "Time_Of_Day" => "D",
                    _ => null,
                };
                return size is null ? null : string.Create(CultureInfo.InvariantCulture, $"%{area}{size}{bits / 8}");
            default:
                return null;
        }
    }
}
