using System.Globalization;
using System.Text;

namespace OpenPEData.Blocks.Mc7;

/// <summary>Turns the compiled code of an S7-300/400 block (MC7) into statements.</summary>
public static class Mc7Decoder
{
    /// <summary>The statements of a block or of a part of it. Bytes that are no known statement come back as statements
    /// with IsKnown false, two bytes each; nothing is thrown.</summary>
    /// <param name="code">The compiled code.</param>
    /// <param name="names">The names of the variables of the block; without them a parameter of a function is written as
    /// PAR and its number, e.g. #PAR1, and the other variables as addresses.</param>
    public static IReadOnlyList<Mc7Statement> Decode(ReadOnlySpan<byte> code, Mc7Names? names = null)
    {
        var c = code.ToArray();
        names ??= Mc7Names.None;
        var list = new List<Mc7Statement>();
        var o = 0;
        while (o + 1 < c.Length)
        {
            var s = One(c, o, names);
            list.Add(s);
            o += s.Length;
        }
        if (o < c.Length)
            list.Add(Unknown(c, o, c.Length - o));

        // labels: the given names, the others numbered in the order of the code
        var byOffset = new Dictionary<int, Mc7Statement>();
        foreach (var s in list)
            byOffset[s.Offset] = s;
        var number = 0;
        foreach (var target in list.Where(s => s.JumpTarget >= 0).Select(s => s.JumpTarget).Distinct().Order())
            if (byOffset.TryGetValue(target, out var at))
            {
                number++;
                at.Label = names.Labels is not null && names.Labels.TryGetValue(target, out var name) && name.Length > 0
                    ? name
                    : "M" + number.ToString("000", CultureInfo.InvariantCulture);
            }
        foreach (var s in list.Where(s => s.JumpTarget >= 0))
            if (byOffset.TryGetValue(s.JumpTarget, out var at))
                s.Operand = at.Label;
        return list;
    }

    private static Mc7Statement Unknown(byte[] c, int o, int length) => new()
    {
        Offset = o,
        Length = length,
        Operation = "?",
        Operand = Convert.ToHexString(c, o, length),
        IsKnown = false,
    };

    private static int U16(byte[] c, int o) => (c[o] << 8) | c[o + 1];
    private static int I16(byte[] c, int o) => (short)U16(c, o);
    private static uint U32(byte[] c, int o) => ((uint)U16(c, o) << 16) | (uint)U16(c, o + 2);
    private static string N(long v) => v.ToString(CultureInfo.InvariantCulture);

    private static readonly string[] BitAreas = ["", "I", "Q", "M", "DBX", "DIX", "L", ""];
    private static readonly string[] DataAreas = ["P", "I", "Q", "M", "DB", "DI", "L", ""];
    private static readonly string[] DoublePointers = ["", "", "", "MD", "DBD", "DID", "LD", ""];
    private static readonly string[] WordPointers = ["", "", "", "MW", "DBW", "DIW", "LW", ""];

    /// <summary>B, W or D behind the area; the peripheral area is PI for loading and PQ for transferring.</summary>
    private static string DataArea(int area, char size, bool transfer) =>
        area == 0 ? (transfer ? "PQ" : "PI") + size : DataAreas[area] + size;

    private static string BitPointer(int bits) => $"P#{N(bits >> 3)}.{bits & 7}";

    /// <summary>A pointer of four bytes: the area, then the bit address.</summary>
    private static string Pointer(byte[] c, int o)
    {
        var bits = (int)(U32(c, o) & 0x00FFFFFF);
        var area = c[o] switch
        {
            0x00 => "",
            0x80 => "P ",
            0x81 => "I ",
            0x82 => "Q ",
            0x83 => "M ",
            0x84 => "DBX ",
            0x85 => "DIX ",
            0x86 => "L ",
            0x87 => "V ",
            var other => "B#16#" + other.ToString("X") + " ",
        };
        return $"P#{area}{N(bits >> 3)}.{bits & 7}";
    }

    private static Mc7Statement One(byte[] c, int o, Mc7Names names)
    {
        int b0 = c[o], b1 = c[o + 1];
        var left = c.Length - o;
        Mc7Statement S(int length, string operation, string operand = "", int jump = -1) =>
            new() { Offset = o, Length = length, Operation = operation, Operand = operand, JumpTarget = jump };
        var w = left >= 4 ? U16(c, o + 2) : 0;

        // a bit of I, Q, M, DBX, DIX, L with a 16 bit byte address: the area in the high half of the second byte
        // (plus 8 for the second operation), the bit in the low half
        Mc7Statement? BitLong(string first, string? second)
        {
            int hi = b1 >> 4, bit = b1 & 15;
            var operation = hi >= 8 ? second : first;
            if (left < 4 || operation is null || bit > 7 || (hi & 7) is 0 or 7)
                return null;
            if ((hi & 7) == 6 && names.Local?.Invoke(w * 8 + bit, 1) is { } local)
                return S(4, operation, "#" + local);
            return S(4, operation, $"{BitAreas[hi & 7]} {N(w)}.{bit}");
        }

        // a bit addressed by a pointer in memory: the pointer area in bits 4 to 6, the area of the bit in bits 0 to 2
        Mc7Statement? BitIndirect(string operation)
        {
            int pointer = (b1 >> 4) & 7, area = b1 & 7;
            if (left < 4 || pointer < 3 || pointer > 6 || area is 0 or 7)
                return null;
            return S(4, operation, $"{BitAreas[area]} [{DoublePointers[pointer]} {N(w)}]");
        }

        Mc7Statement Call(string operation, string operand, int length)
        {
            // a call of a function is followed by a jump over the pointers to its actual parameters
            var next = o + length;
            if (next + 4 <= c.Length && c[next] == 0x70 && c[next + 1] == 0x0B)
            {
                var words = I16(c, next + 2);
                var end = next + words * 2;
                if (words >= 2 && words % 2 == 0 && end <= c.Length)
                {
                    var parameters = new List<string>();
                    var pointers = new List<uint>();
                    for (var p = next + 4; p < end; p += 4)
                    {
                        parameters.Add(Pointer(c, p));
                        pointers.Add(U32(c, p));
                    }
                    return new Mc7Statement { Offset = o, Length = end - o, Operation = operation, Operand = operand, Parameters = parameters, Pointers = pointers };
                }
            }
            return S(length, operation, operand);
        }

        Mc7Statement? result = null;
        switch (b0)
        {
            case 0x00: result = b1 == 0 ? S(2, "NOP", "0") : BitLong("A", "AN"); break;
            case 0x01: result = b1 == 0 ? S(2, "INVI") : BitLong("O", "ON"); break;
            case 0x05: result = b1 == 0 ? S(2, "BEC") : BitLong("X", "XN"); break;
            case 0x09: result = b1 == 0 ? S(2, "NEGI") : BitLong("S", "R"); break;
            case 0x41: result = b1 == 0 ? S(2, "AW") : BitLong("=", null); break;
            case 0x49: result = b1 == 0 ? S(2, "OW") : BitLong("FP", "FN"); break;

            case 0x02: result = S(2, "L", "T " + N(b1)); break;
            case 0x04: result = S(2, "FR", "T " + N(b1)); break;
            case 0x0A: result = S(2, "L", "MB " + N(b1)); break;
            case 0x0B: result = S(2, "T", "MB " + N(b1)); break;
            case 0x0C: result = S(2, "LC", "T " + N(b1)); break;
            case 0x10: result = S(2, "BLD", N(b1)); break;
            case 0x11: result = S(2, "INC", N(b1)); break;
            case 0x12: result = S(2, "L", "MW " + N(b1)); break;
            case 0x13: result = S(2, "T", "MW " + N(b1)); break;
            case 0x14: result = S(2, "SF", "T " + N(b1)); break;
            case 0x19: result = S(2, "DEC", N(b1)); break;
            case 0x1A: result = S(2, "L", "MD " + N(b1)); break;
            case 0x1B: result = S(2, "T", "MD " + N(b1)); break;
            case 0x1C: result = S(2, "SE", "T " + N(b1)); break;
            case 0x1D: result = Call("CC", "FC " + N(b1), 2); break;
            case 0x20: result = S(2, "OPN", "DB " + N(b1)); break;
            case 0x24: result = S(2, "SD", "T " + N(b1)); break;
            case 0x28: result = S(2, "L", "B#16#" + b1.ToString("X")); break;
            case 0x29: result = S(2, "SLD", N(b1)); break;
            case 0x2C: result = S(2, "SS", "T " + N(b1)); break;
            case 0x34: result = S(2, "SP", "T " + N(b1)); break;
            case 0x3C: result = S(2, "R", "T " + N(b1)); break;
            case 0x3D: result = Call("UC", "FC " + N(b1), 2); break;
            case 0x42: result = S(2, "L", "C " + N(b1)); break;
            case 0x44: result = S(2, "FR", "C " + N(b1)); break;
            case 0x4C: result = S(2, "LC", "C " + N(b1)); break;
            case 0x54: result = S(2, "CD", "C " + N(b1)); break;
            case 0x55: result = S(2, "CC", "FB " + N(b1)); break;
            case 0x5C: result = S(2, "S", "C " + N(b1)); break;
            case 0x61: result = S(2, "SLW", N(b1)); break;
            case 0x64: result = S(2, "RLD", N(b1)); break;
            case 0x69: result = S(2, "SRW", N(b1)); break;
            case 0x6C: result = S(2, "CU", "C " + N(b1)); break;
            case 0x71: result = S(2, "SSD", N(b1)); break;
            case 0x74: result = S(2, "RRD", N(b1)); break;
            case 0x75: result = S(2, "UC", "FB " + N(b1)); break;
            case 0x7C: result = S(2, "R", "C " + N(b1)); break;
            case 0xB8: result = S(2, "A", "C " + N(b1)); break;
            case 0xB9: result = S(2, "O", "C " + N(b1)); break;
            case 0xBC: result = S(2, "AN", "C " + N(b1)); break;
            case 0xBD: result = S(2, "ON", "C " + N(b1)); break;
            case 0xF8: result = S(2, "A", "T " + N(b1)); break;
            case 0xF9: result = S(2, "O", "T " + N(b1)); break;
            case 0xFC: result = S(2, "AN", "T " + N(b1)); break;
            case 0xFD: result = S(2, "ON", "T " + N(b1)); break;

            // inputs up to byte 127 and outputs up to byte 127 (bit 7 of the address set) in the short form
            case 0x4A: result = S(2, "L", (b1 >= 128 ? "QB " : "IB ") + N(b1 & 127)); break;
            case 0x4B: result = S(2, "T", (b1 >= 128 ? "QB " : "IB ") + N(b1 & 127)); break;
            case 0x52: result = S(2, "L", (b1 >= 128 ? "QW " : "IW ") + N(b1 & 127)); break;
            case 0x53: result = S(2, "T", (b1 >= 128 ? "QW " : "IW ") + N(b1 & 127)); break;
            case 0x5A: result = S(2, "L", (b1 >= 128 ? "QD " : "ID ") + N(b1 & 127)); break;
            case 0x5B: result = S(2, "T", (b1 >= 128 ? "QD " : "ID ") + N(b1 & 127)); break;

            case 0x21: result = Compare(b1, "I") is { } ci ? S(2, ci) : null; break;
            case 0x31: result = Compare(b1, "R") is { } cr ? S(2, cr) : null; break;
            case 0x39: result = Compare(b1, "D") is { } cd ? S(2, cd) : null; break;

            case 0x30:
                if (left >= 4 && Constant16(b1, c, o + 2) is { } c16)
                    result = S(4, "L", c16);
                break;
            case 0x38:
                if (left >= 6 && Constant32(b1, c, o + 2) is { } c32)
                    result = S(6, "L", c32);
                break;

            case 0x51:
                result = b1 == 0 ? S(2, "XOW") : BitIndirect(((b1 & 8) != 0 ? "O" : "A") + ((b1 & 0x80) != 0 ? "N" : ""));
                break;
            case 0x58:
                if (b1 == 0)
                    result = left >= 4 ? S(4, "+", N(I16(c, o + 2))) : null;
                else
                    result = BitIndirect((b1 & 8) != 0 ? ((b1 & 0x80) != 0 ? "R" : "S") : ((b1 & 0x80) != 0 ? "XN" : "X"));
                break;
            case 0x59:
                if (b1 == 0)
                    result = S(2, "-I");
                else if ((b1 & 8) != 0)
                    result = BitIndirect((b1 & 0x80) != 0 ? "FN" : "FP");
                else if ((b1 & 0x80) == 0)
                    result = BitIndirect("=");
                break;

            case 0x60:
                if (b1 == 0x05)
                    result = left >= 6 ? S(6, "+", "L#" + N((int)U32(c, o + 2))) : null;
                else if (Arithmetic.TryGetValue(b1, out var a))
                    result = S(2, a);
                break;
            case 0x65:
                result = b1 switch { 0 => S(2, "BE"), 1 => S(2, "BEU"), _ => null };
                break;
            case 0x68:
                if (b1 is 0x34 or 0x44 or 0x54)
                    result = left >= 4 ? S(4, b1 switch { 0x34 => "AW", 0x44 => "OW", _ => "XOW" }, "W#16#" + w.ToString("X")) : null;
                else if (b1 is 0x36 or 0x46 or 0x56)
                    result = left >= 6 ? S(6, b1 switch { 0x36 => "AD", 0x46 => "OD", _ => "XOD" }, "DW#16#" + U32(c, o + 2).ToString("X")) : null;
                else if ((b1 & 15) == 1)
                    result = S(2, "SSI", N(b1 >> 4));
                else if (Accumulator.TryGetValue(b1, out var acc))
                    result = S(2, acc);
                break;
            case 0x70:
                result = b1 switch
                {
                    0x02 => S(2, "TAK"),
                    0x06 => S(2, "L", "STW"),
                    0x07 => S(2, "T", "STW"),
                    0x08 when left >= 4 => S(4, "LOOP", N(I16(c, o + 2)), o + I16(c, o + 2) * 2),
                    // the jump list: as many unconditional jumps follow as the number says; the label is behind them
                    0x09 when left >= 4 => S(4, "JL", N(w), o + 4 + w * 4),
                    0x0B when left >= 4 => S(4, "JU", N(I16(c, o + 2)), o + I16(c, o + 2) * 2),
                    _ => null,
                };
                break;

            case 0x79:
                if (b1 == 0)
                    result = S(2, "+I");
                else if (left >= 4)
                {
                    int hi = b1 >> 4, k = b1 & 7;
                    var operation = hi < 8
                        ? k switch { 0 => "A", 1 => "AN", 2 => "O", 3 => "ON", 4 => "X", 5 => "XN", _ => null }
                        : k switch { 0 => "S", 1 => "R", 2 => "=", 4 => "FP", 5 => "FN", _ => null };
                    if (operation is not null && (hi & 7) == 5 && (b1 & 8) != 0 && names.Instance?.Invoke(w, 1) is { } member)
                        result = S(4, operation, "#" + member);
                    else if (operation is not null && (hi & 7) is not (0 or 7))
                        result = S(4, operation, $"{BitAreas[hi & 7]} [{((b1 & 8) != 0 ? "AR2" : "AR1")},{BitPointer(w)}]");
                }
                break;

            case 0x7E:
            {
                int area = b1 >> 4, k = b1 & 15;
                if (left >= 4 && area <= 6 && k is (>= 1 and <= 3) or (>= 5 and <= 7))
                    result = area == 6 && names.Local?.Invoke(w * 8, 4 << (k & 3)) is { } local
                        ? S(4, k < 4 ? "L" : "T", "#" + local)
                        : S(4, k < 4 ? "L" : "T", DataArea(area, "BWD"[(k & 3) - 1], k > 4) + " " + N(w));
                break;
            }

            case 0xBA:
            case 0xBB:
                if (b1 == 0)
                    result = S(2, b0 == 0xBA ? "A(" : "O(");
                else if (left >= 4)
                {
                    int pointer = (b1 >> 4) & 7, area = b1 & 7;
                    var size = b0 == 0xBA ? 'B' : (b1 & 8) != 0 ? 'D' : 'W';
                    var transfer = (b1 & 0x80) != 0;
                    if (pointer is >= 3 and <= 6 && area <= 6 && (b0 == 0xBB || (b1 & 8) == 0))
                        result = S(4, transfer ? "T" : "L", $"{DataArea(area, size, transfer)} [{DoublePointers[pointer]} {N(w)}]");
                }
                break;
            case 0xBE:
            {
                int area = b1 >> 4, k = b1 & 7;
                if (left >= 4 && area <= 6 && k is (>= 1 and <= 3) or (>= 5 and <= 7))
                    result = area == 5 && (b1 & 8) != 0 && names.Instance?.Invoke(w, 4 << (k & 3)) is { } member
                        ? S(4, k < 4 ? "L" : "T", "#" + member)
                        : S(4, k < 4 ? "L" : "T", $"{DataArea(area, "BWD"[(k & 3) - 1], k > 4)} [{((b1 & 8) != 0 ? "AR2" : "AR1")},{BitPointer(w)}]");
                break;
            }
            case 0xBF:
                if (b1 == 0)
                    result = S(2, ")");
                else if (left >= 4)
                {
                    int pointer = (b1 >> 4) & 7;
                    var counter = (b1 & 0x80) != 0;
                    if (pointer is >= 3 and <= 6 && TimerOperation(b1 & 15, counter) is { } operation)
                        result = S(4, operation, $"{(counter ? "C" : "T")} [{WordPointers[pointer]} {N(w)}]");
                }
                break;

            case 0xFB: result = Extended(b1, left, w, S, Call, names.Parameter); break;
            case 0xFE: result = Registers(c, o, b1, left, w, S); break;
            case 0xFF:
                if (b1 == 0xFF)
                    result = S(2, "NOP", "1");
                else if ((b1 & 15) == 8)
                    result = left >= 4 && Jumps.TryGetValue(b1, out var jump) ? S(4, jump, N(I16(c, o + 2)), o + I16(c, o + 2) * 2) : null;
                else if (b1 is 0xF1 or 0xF3 or 0xF4 or 0xF5)
                    result = S(2, b1 switch { 0xF1 => "AN(", 0xF3 => "ON(", 0xF4 => "X(", _ => "XN(" });
                else if ((b1 & 15) <= 5 && Conditions.TryGetValue(b1 >> 4, out var condition))
                    result = S(2, BitOperations[b1 & 15], condition);
                break;

            default:
                if (b0 is >= 0x80 and <= 0xB7)
                {
                    // a memory bit up to byte 255
                    var operation = (b0 & 0xF8) switch { 0x80 => "A", 0x88 => "O", 0x90 => "S", 0x98 => "=", 0xA0 => "AN", 0xA8 => "ON", _ => "R" };
                    result = S(2, operation, $"M {N(b1)}.{b0 & 7}");
                }
                else if (b0 is >= 0xC0 and <= 0xF7)
                {
                    // an input or output bit up to byte 127; bit 7 of the address marks the output
                    var operation = (b0 & 0xF8) switch { 0xC0 => "A", 0xC8 => "O", 0xD0 => "S", 0xD8 => "=", 0xE0 => "AN", 0xE8 => "ON", _ => "R" };
                    result = S(2, operation, $"{(b1 >= 128 ? "Q" : "I")} {N(b1 & 127)}.{b0 & 7}");
                }
                break;
        }
        return result ?? Unknown(c, o, 2);
    }

    private static readonly string[] BitOperations = ["A", "AN", "O", "ON", "X", "XN"];

    private static string? Compare(int b1, string type) => b1 switch
    {
        0x20 => ">" + type,
        0x40 => "<" + type,
        0x60 => "<>" + type,
        0x80 => "==" + type,
        0xA0 => ">=" + type,
        0xC0 => "<=" + type,
        _ => null,
    };

    private static readonly Dictionary<int, string> Conditions = new()
    {
        [0x0] = "OS", [0x1] = "OV", [0x2] = ">0", [0x4] = "<0", [0x5] = "UO", [0x6] = "<>0", [0x8] = "==0", [0xA] = ">=0",
        [0xC] = "<=0", [0xE] = "BR",
    };

    private static readonly Dictionary<int, string> Jumps = new()
    {
        [0x08] = "JOS", [0x18] = "JO", [0x28] = "JP", [0x48] = "JM", [0x58] = "JUO", [0x68] = "JN", [0x78] = "JNBI",
        [0x88] = "JZ", [0x98] = "JNB", [0xA8] = "JPZ", [0xB8] = "JCN", [0xC8] = "JMZ", [0xD8] = "JCB", [0xE8] = "JBI",
        [0xF8] = "JC",
    };

    private static readonly Dictionary<int, string> Arithmetic = new()
    {
        [0x00] = "/I", [0x01] = "MOD", [0x02] = "ABS", [0x03] = "/R", [0x04] = "*I", [0x06] = "NEGR", [0x07] = "*R",
        [0x08] = "ENT", [0x09] = "-D", [0x0A] = "*D", [0x0B] = "-R", [0x0D] = "+D", [0x0E] = "/D", [0x0F] = "+R",
        [0x10] = "SIN", [0x11] = "COS", [0x12] = "TAN", [0x13] = "LN", [0x14] = "SQRT", [0x18] = "ASIN", [0x19] = "ACOS",
        [0x1A] = "ATAN", [0x1B] = "EXP", [0x1C] = "SQR",
    };

    private static readonly Dictionary<int, string> Accumulator = new()
    {
        [0x06] = "DTR", [0x07] = "NEGD", [0x08] = "ITB", [0x0A] = "DTB", [0x0C] = "BTI", [0x0D] = "INVD", [0x0E] = "BTD",
        [0x12] = "SLW", [0x13] = "SLD", [0x17] = "RLD", [0x18] = "RLDA", [0x1A] = "CAW", [0x1B] = "CAD", [0x1C] = "CLR",
        [0x1D] = "SET", [0x1E] = "ITD", [0x22] = "SRW", [0x23] = "SRD", [0x24] = "SSI", [0x25] = "SSD", [0x27] = "RRD",
        [0x28] = "RRDA", [0x2C] = "SAVE", [0x2D] = "NOT", [0x2E] = "PUSH", [0x37] = "AD", [0x3A] = "MCRA", [0x3B] = "MCRD",
        [0x3C] = "MCR(", [0x3D] = ")MCR", [0x3E] = "POP", [0x47] = "OD", [0x4E] = "LEAVE", [0x57] = "XOD", [0x5C] = "RND",
        [0x5D] = "RND-", [0x5E] = "RND+", [0x5F] = "TRUNC",
    };

    /// <summary>The operation on a timer or counter by its number 0 to 15.</summary>
    private static string? TimerOperation(int k, bool counter) => k switch
    {
        0 => "A",
        1 => "AN",
        2 => "O",
        3 => "ON",
        4 => "X",
        5 => "XN",
        6 => "L",
        8 => "FR",
        9 => "LC",
        10 => counter ? "CD" : "SF",
        11 => counter ? "S" : "SE",
        12 => counter ? null : "SD",
        13 => counter ? "CU" : "SS",
        14 => counter ? null : "SP",
        15 => "R",
        _ => null,
    };

    private static Mc7Statement? Extended(int b1, int left, int w,
        Func<int, string, string, int, Mc7Statement> s, Func<string, string, int, Mc7Statement> call, Func<int, string> parameter)
    {
        if (b1 == 0)
            return s(2, "O", "", -1);
        int hi = b1 >> 4, lo = b1 & 15;
        var register = (lo & 8) != 0 ? "AR2" : "AR1";
        switch (hi)
        {
            case 0:
                // the area comes from the address register
                if (left >= 4 && (lo & 7) is (>= 1 and <= 3) or (>= 5 and <= 7))
                    return s(4, (lo & 7) < 4 ? "L" : "T", $"{"BWD"[(lo & 3) - 1]} [{register},{BitPointer(w)}]", -1);
                return null;
            case 1:
                return left >= 4 && (lo & 7) <= 5 ? s(4, BitOperations[lo & 7], $"[{register},{BitPointer(w)}]", -1) : null;
            case 2:
            {
                var operation = (lo & 7) switch { 0 => "S", 1 => "R", 2 => "=", 4 => "FP", 5 => "FN", _ => null };
                return left >= 4 && operation is not null ? s(4, operation, $"[{register},{BitPointer(w)}]", -1) : null;
            }
            case 3 or 4 or 5 or 6:
                if (lo == 0xC && hi <= 4)
                    return s(2, "L", hi == 3 ? "DBLG" : "DBNO", -1);
                if (lo == 0xD && hi <= 4)
                    return s(2, "L", hi == 3 ? "DILG" : "DINO", -1);
                if (left < 4)
                    return null;
                var address = $"[{WordPointers[hi]} {N(w)}]";
                return lo switch
                {
                    0 => call("UC", "FC " + address, 4),
                    1 => call("CC", "FC " + address, 4),
                    2 => s(4, "UC", "FB " + address, -1),
                    3 => s(4, "CC", "FB " + address, -1),
                    8 => s(4, "OPN", "DB " + address, -1),
                    9 => s(4, "OPN", "DI " + address, -1),
                    _ => null,
                };
            case 7:
                if (lo == 0xC)
                    return s(2, "CDB", "", -1);
                if (left < 4)
                    return null;
                return lo switch
                {
                    0 => call("UC", "FC " + N(w), 4),
                    1 => call("CC", "FC " + N(w), 4),
                    2 => s(4, "UC", "FB " + N(w), -1),
                    3 => s(4, "CC", "FB " + N(w), -1),
                    4 => call("UC", "SFC " + N(w), 4),
                    6 => s(4, "UC", "SFB " + N(w), -1),
                    8 => s(4, "OPN", "DB " + N(w), -1),
                    9 => s(4, "OPN", "DI " + N(w), -1),
                    _ => null,
                };
            case >= 8 and <= 0xD:
            {
                // a parameter of a function: the address is twice its number
                if (left < 4 || w == 0 || w % 2 != 0)
                    return null;
                var name = parameter(w / 2);
                var operation = hi switch
                {
                    0x8 => lo <= 5 ? BitOperations[lo] : null,
                    0x9 => lo switch { 0 => "S", 1 => "R", 2 => "=", 4 => "FP", 5 => "FN", _ => null },
                    0xA => TimerOperation(lo, false),
                    0xB => TimerOperation(lo, true),
                    // B: the pointer to the parameter itself
                    0xC => lo switch { 1 or 2 or 3 or 0xB => "L", 5 or 6 or 7 => "T", _ => null },
                    _ => lo switch { 0 or 2 => "UC", 8 or 9 => "OPN", _ => null },
                };
                if (operation is null)
                    return null;
                if (hi == 0xC && lo == 0xB)
                    name = "P#" + name;
                if (hi == 0xD && lo == 9)
                    name = "DI " + name;
                return hi == 0xD && lo == 0 ? call(operation, name, 4) : s(4, operation, name, -1);
            }
            case 0xE or 0xF:
                // timers and counters above 255
                return left >= 4 && TimerOperation(lo, hi == 0xF) is { } operation16
                    ? s(4, operation16, (hi == 0xF ? "C " : "T ") + N(w), -1)
                    : null;
            default:
                return null;
        }
    }

    private static Mc7Statement? Registers(byte[] c, int o, int b1, int left, int w, Func<int, string, string, int, Mc7Statement> s)
    {
        if (b1 >= 0xC0)
            return s(2, "SRD", N(b1 - 0xC0), -1);
        switch (b1)
        {
            case 0x01: return s(2, "LAR1", "AR2", -1);
            case 0x04: return s(2, "LAR1", "", -1);
            case 0x05: return s(2, "TAR1", "", -1);
            case 0x06: return s(2, "+AR1", "", -1);
            case 0x08: return s(2, "CAR", "", -1);
            case 0x09: return s(2, "TAR1", "AR2", -1);
            case 0x0C: return s(2, "LAR2", "", -1);
            case 0x0D: return s(2, "TAR2", "", -1);
            case 0x0E: return s(2, "+AR2", "", -1);
            case 0x02 or 0x0A:
                return left >= 4 ? s(4, b1 == 0x02 ? "+AR1" : "+AR2", BitPointer(w), -1) : null;
            case 0x03 or 0x0B:
                return left >= 6 ? s(6, b1 == 0x03 ? "LAR1" : "LAR2", Pointer(c, o + 2), -1) : null;
        }
        // loading from and transferring to a double word: the area in the high half, 3 LAR1, 7 TAR1, B LAR2, F TAR2
        int area = b1 >> 4;
        var operation = (b1 & 15) switch { 0x3 => "LAR1", 0x7 => "TAR1", 0xB => "LAR2", 0xF => "TAR2", _ => null };
        if (left >= 4 && operation is not null && area is >= 3 and <= 6)
            return s(4, operation, $"{DoublePointers[area]} {N(w)}", -1);
        return null;
    }

    // ---- constants -------------------------------------------------------------------------------------------------------

    private static string? Constant16(int format, byte[] c, int o)
    {
        var v = U16(c, o);
        return format switch
        {
            // 0: a word the compiler writes itself, e.g. the head of an ANY pointer it builds for a call
            0x00 or 0x07 => "W#16#" + v.ToString("X"),
            0x02 => "2#" + Convert.ToString(v, 2),
            0x03 => N((short)v),
            0x05 => c[o] == 0 ? $"'{Char(c[o + 1])}'" : $"'{Char(c[o])}{Char(c[o + 1])}'",
            0x06 => $"B#({c[o]},{c[o + 1]})",
            0x08 => "C#" + v.ToString("X"),
            0x0A => "D#" + new DateTime(1990, 1, 1).AddDays(v).ToString("yyyy-M-d", CultureInfo.InvariantCulture),
            0x0C => "S5T#" + Duration((v & 0xFFF).ToString("X") is var digits && int.TryParse(digits, out var count)
                ? count * 10L * (long)Math.Pow(10, (v >> 12) & 3)
                : 0),
            _ => null,
        };
    }

    private static string? Constant32(int format, byte[] c, int o)
    {
        var v = U32(c, o);
        switch (format)
        {
            case 0x01:
                var real = BitConverter.Int32BitsToSingle((int)v);
                return float.IsFinite(real) ? ((double)real).ToString("0.000000e+000", CultureInfo.InvariantCulture) : "DW#16#" + v.ToString("X");
            case 0x02: return "2#" + Convert.ToString(v, 2);
            case 0x03: return "L#" + N((int)v);
            case 0x04: return Pointer(c, o);
            case 0x05:
                var text = new StringBuilder("'");
                var started = false;
                for (var i = 0; i < 4; i++)
                {
                    if (c[o + i] == 0 && !started && i < 3)
                        continue;
                    started = true;
                    text.Append(Char(c[o + i]));
                }
                return text.Append('\'').ToString();
            case 0x06: return $"B#({c[o]},{c[o + 1]},{c[o + 2]},{c[o + 3]})";
            case 0x07: return "DW#16#" + v.ToString("X");
            case 0x09:
                var ms = (int)v;
                return "T#" + (ms < 0 ? "-" : "") + Duration(Math.Abs((long)ms));
            case 0x0B:
                var t = TimeSpan.FromMilliseconds(v);
                return $"TOD#{(int)t.TotalHours}:{t.Minutes}:{t.Seconds}.{t.Milliseconds:000}";
            default: return null;
        }
    }

    /// <summary>A value as the constant of an elementary data type, e.g. W#16#1234 for a WORD; null for other types.</summary>
    internal static string? Constant(string type, uint value)
    {
        byte[] b = [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        return type switch
        {
            "BYTE" => "B#16#" + (value & 0xFF).ToString("X"),
            "CHAR" => $"'{Char(b[3])}'",
            "WORD" => Constant16(0x07, b, 2),
            "INT" => Constant16(0x03, b, 2),
            "DATE" => Constant16(0x0A, b, 2),
            "S5TIME" => Constant16(0x0C, b, 2),
            "DWORD" => Constant32(0x07, b, 0),
            "DINT" => Constant32(0x03, b, 0),
            "REAL" => Constant32(0x01, b, 0),
            "TIME" => Constant32(0x09, b, 0),
            "TIME_OF_DAY" or "TOD" => Constant32(0x0B, b, 0),
            _ => null,
        };
    }

    /// <summary>The value of a constant that is written as a number: 5, -5, L#5, B#16#5, W#16#5, DW#16#5, 2#101.</summary>
    internal static bool TryNumber(string constant, out uint value)
    {
        value = 0;
        var hash = constant.LastIndexOf('#');
        var digits = constant[(hash + 1)..];
        switch (hash < 0 ? "" : constant[..hash])
        {
            case "" or "L":
                if (!long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) || number < int.MinValue || number > uint.MaxValue)
                    return false;
                value = (uint)number;
                return true;
            case "B#16" or "W#16" or "DW#16":
                return uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
            case "2":
                if (digits.Length is 0 or > 32 || digits.Any(d => d is not ('0' or '1')))
                    return false;
                value = Convert.ToUInt32(digits, 2);
                return true;
            default:
                return false;
        }
    }

    private static string Char(byte b) => b is >= 0x20 and < 0x7F && b != (byte)'\'' && b != (byte)'$'
        ? ((char)b).ToString()
        : "$" + b.ToString("X2");

    /// <summary>A duration as days, hours, minutes, seconds and milliseconds, e.g. 2M30S.</summary>
    private static string Duration(long ms)
    {
        if (ms == 0)
            return "0MS";
        var text = new StringBuilder();
        void Part(long unit, string name)
        {
            if (ms >= unit)
            {
                text.Append(N(ms / unit)).Append(name);
                ms %= unit;
            }
        }
        Part(86_400_000, "D");
        Part(3_600_000, "H");
        Part(60_000, "M");
        Part(1000, "S");
        Part(1, "MS");
        return text.ToString();
    }
}

/// <summary>The names of the variables of a block, for statements that read like the source.</summary>
public sealed class Mc7Names
{
    internal static readonly Mc7Names None = new();

    /// <summary>The parameters of a function in the order of its declaration: inputs, outputs, in/outs.</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];
    /// <summary>The name of the temporary variable at a bit address of the local data with a size of 1, 8, 16 or 32
    /// bits; null when there is none.</summary>
    public Func<int, int, string?>? Local { get; init; }
    /// <summary>The name of the variable of a function block at a bit address of its instance with a size of 1, 8, 16 or
    /// 32 bits; null when there is none.</summary>
    public Func<int, int, string?>? Instance { get; init; }
    /// <summary>The names of jump labels by the offset of the statement they stand in front of.</summary>
    public IReadOnlyDictionary<int, string>? Labels { get; init; }

    internal string Parameter(int number) =>
        "#" + (number >= 1 && number <= Parameters.Count && Parameters[number - 1].Length > 0 ? Parameters[number - 1] : "PAR" + number);
}