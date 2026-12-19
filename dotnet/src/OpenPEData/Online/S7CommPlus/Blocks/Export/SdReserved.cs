using System;
using System.Collections.Generic;

namespace OpenPEData.Online.S7CommPlus.Blocks.Export;

/// <summary>
/// Identifiers TIA V21 quotes in SIMATIC SD documents although they are plain identifiers: keywords, data type
/// names, instruction names and address mnemonics (I/Q/M/E/A/P/DB/DI forms). Measured by importing two
/// probe PLC data types with 1,204 candidate member names into a V21 project and reading TIA's
/// export back: these 206 were written quoted, the others plain. Names outside the probe set are written plain.
/// </summary>
internal static class SdReserved
{
    public static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "a0", "a1", "ab", "abs", "acos", "ad", "add", "and", "any", "array", "asin", "at", "atan", "author",
        "aw", "b", "begin", "block_db", "bool", "br", "by", "byte", "c", "call", "case", "ceil", "char", "concat",
        "constant", "continue", "cos", "counter", "d", "data_block", "date", "date_and_time", "db", "db_specific",
        "dbb", "dbd", "dbno", "dbw", "dbx", "delete", "di", "dib", "did", "dino", "dint", "div", "diw", "dix", "do",
        "dt", "dword", "e", "eb", "ed", "else", "en", "eno", "eq", "ew", "exit", "exp", "false", "family", "fb", "fc",
        "find", "floor", "for", "function", "function_block", "ge", "goto", "gt", "i", "ib", "id", "if", "insert",
        "int", "iw", "l", "label", "label__", "lb", "ldate_and_time", "ldt", "le", "left", "len", "limit", "lint",
        "ln", "log", "lreal", "lt", "ltime", "ltod", "lw", "lword", "m", "max", "mb", "md", "mid", "min", "mod",
        "move", "mul", "mux", "mw", "name", "ne", "network", "non_retain", "not", "nu", "null", "ob", "of", "on",
        "or", "organization_block", "os", "ov", "p", "pa", "pab", "pad", "paw", "pb", "pd", "pe", "peb", "ped", "pew",
        "pi", "pib", "pid", "piw", "pointer", "pq", "pqb", "pqd", "pqw", "pw", "qb", "qw", "real", "ref", "region",
        "repeat", "replace", "ret_val", "retain", "return", "right", "rol", "ror", "rung", "s5t", "s5time", "sel",
        "shl", "shr", "sin", "sint", "sqrt", "string", "struct", "sub", "t", "tan", "then", "this", "time",
        "time_of_day", "timer", "title", "to", "tod", "true", "trunc", "type", "udint", "uint", "ulint", "until",
        "uo", "usint", "var", "variant", "version", "void", "w", "wchar", "while", "wire", "word", "wstring", "xor",
        "z",
    };

    /// <summary>
    /// Identifiers TIA V21 quotes in classic external sources (.scl/.db/.udt/.awl), a subset of <see cref="Names"/>:
    /// measured the same way with a probe DB of the 1,204 candidate names, imported as source and generated back.
    /// </summary>
    public static readonly HashSet<string> SourceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "any", "array", "at", "author", "begin", "block_db", "bool", "byte", "char", "constant", "counter",
        "data_block", "date", "date_and_time", "db", "db_specific", "dint", "dt", "dword", "false", "family", "fb",
        "fc", "function", "function_block", "int", "label__", "lint", "lreal", "lword", "name", "network",
        "non_retain", "null", "ob", "of", "organization_block", "pointer", "real", "ref", "retain", "s5time", "sint",
        "string", "struct", "this", "time", "time_of_day", "timer", "title", "tod", "true", "type", "udint", "uint",
        "ulint", "usint", "var", "version", "void", "wchar", "word", "wstring",
    };
}
