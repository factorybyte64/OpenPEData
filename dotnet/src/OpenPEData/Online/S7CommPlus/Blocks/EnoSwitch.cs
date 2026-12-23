using System;
using System.Collections.Generic;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// The enable output of a LAD/FBD box. <c>DisableENO="true"</c> marks an instruction whose ENO is switched off: ENO then
/// equals EN. Without it the instruction or the called block decides, and ENO can be false although EN is true.
/// </summary>
internal static class EnoSwitch
{
    /// <summary>ENO only passes EN on.</summary>
    public static bool FollowsEn(XElement part) => (string?)part.Attribute("DisableENO") == "true";

    /// <summary>
    /// ENO was switched on in the editor. The block data does not mark this: the attribute is missing, as it is for
    /// instructions without the switch, so the instruction has to be known.
    /// </summary>
    /// <param name="libraryName">Name of the library instruction of an LRef; not used for a Part.</param>
    public static bool IsOn(XElement part, string libraryName) => !FollowsEn(part) && part.Name.LocalName switch
    {
        "Part" => Gates.Contains((string?)part.Attribute("Gate") ?? ""),
        "LRef" => LibraryInstructions.Contains(libraryName),
        _ => false,   // called blocks have no switch
    };

    /// <summary>Gates seen with <c>DisableENO</c> in TIA Portal V21 projects, and CALCULATE.</summary>
    private static readonly HashSet<string> Gates = new(StringComparer.Ordinal)
    {
        "Abs", "Acos", "Add", "And", "Asin", "Atan", "Calc", "Ceil", "Convert", "Cos", "Dec", "Div", "Exp", "Expt",
        "FillBlockI", "FillBlockU", "Floor", "Frac", "Inc", "Inv", "Ln", "Lower_Bound", "Mod", "Move", "MoveBlockI",
        "MoveBlockU", "Mul", "Neg", "Normalize", "Or", "Rl", "Round", "Rr", "S_Move", "Scale", "Shl", "Shr", "Sin", "Sqr",
        "Sqrt", "Sub", "Swap", "Tan", "Trunc", "Upper_Bound", "Xor",
    };

    /// <summary>The same for library instructions. The gate Scale (SCALE_X) has the switch, the library's SCALE has not.</summary>
    private static readonly HashSet<string> LibraryInstructions = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONCAT", "DECO", "DELETE", "ENCO", "FIND", "GATHER", "GATHER_BLK", "INSERT", "LEFT", "LEN", "LIMIT", "MAX", "MID",
        "MIN", "REPLACE", "RIGHT", "S_CONV", "SCATTER", "SCATTER_BLK",
    };
}
