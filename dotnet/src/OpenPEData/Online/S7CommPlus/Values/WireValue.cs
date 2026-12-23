using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Values;

/// <summary>Turns a value as the CPU sends it into a .NET value, and a .NET value into the text of the block editors.</summary>
internal static class WireValue
{
    /// <summary>Data type numbers (Softdatatype) of the type information.</summary>
    private static class Sd
    {
        public const int Bool = 1, Byte = 2, Char = 3, Word = 4, Int = 5, DWord = 6, DInt = 7, Real = 8, String = 19, BBool = 40,
            LReal = 48, ULInt = 49, LInt = 50, LWord = 51, USInt = 52, UInt = 53, UDInt = 54, SInt = 55, WChar = 61, WString = 62;
    }

    /// <summary>Whether an array of this type is read as one item.</summary>
    public static bool ReadsAsArray(int softdatatype) => softdatatype is Sd.Bool or Sd.BBool or Sd.Byte or Sd.Word or Sd.Int or Sd.DWord or Sd.DInt or Sd.Real
        or Sd.LReal or Sd.ULInt or Sd.LInt or Sd.LWord or Sd.USInt or Sd.UInt or Sd.UDInt or Sd.SInt or Sd.String or Sd.WString;

    /// <summary>A single value: a number, bool or string as such, another type as text.</summary>
    public static object Single(PValue value, int softdatatype)
    {
        if (softdatatype is Sd.String or Sd.WString)
            return value.Items is { } characters ? Text(characters, 0, characters.Count, softdatatype) : throw Unexpected(value);
        if (IsPlain(softdatatype))
            return Plain(value.Scalar, softdatatype) ?? throw Unexpected(value);
        byte[] bytes = value switch
        {
            { Members: { Count: 1 } m } when m.Values.First().Scalar is byte[] packed => packed,        // DTL
            { Items: { } items } => [.. items.SelectMany(BigEndian)],                                   // Date_And_Time
            { Scalar: { } scalar } => BigEndian(scalar),
            _ => throw Unexpected(value),
        };
        string text = DbReader.Decode(bytes, new DbVariable("", softdatatype, 'C', 0, 0, null, []));
        return softdatatype switch
        {
            Sd.Char => text[1..^1],
            Sd.WChar => text["WCHAR#'".Length..^1],
            _ => text,
        };
    }

    /// <summary>A whole array as a .NET array of the element type.</summary>
    /// <param name="count">Elements by the type information; another number means that the variable has changed.</param>
    public static Array Array(PValue value, int softdatatype, int count)
    {
        if (value.Items is not { } items) throw Unexpected(value);
        if (softdatatype is Sd.String or Sd.WString)
        {
            // the strings follow each other, each with its maximum length, its length and all its characters
            if (count == 0 || items.Count % count != 0) throw WrongCount(items.Count, count);
            int width = items.Count / count;
            return Enumerable.Range(0, count).Select(i => Text(items, i * width, width, softdatatype)).ToArray();
        }
        // bools come in groups of eight
        if (softdatatype is Sd.Bool or Sd.BBool && items.Count == (count + 7) / 8 * 8) items = items.GetRange(0, count);
        if (items.Count != count) throw WrongCount(items.Count, count);
        return softdatatype switch
        {
            Sd.Bool or Sd.BBool => Typed<bool>(items),
            Sd.Byte or Sd.USInt => Typed<byte>(items),
            Sd.SInt => Typed<sbyte>(items),
            Sd.Word or Sd.UInt => Typed<ushort>(items),
            Sd.Int => Typed<short>(items),
            Sd.DWord or Sd.UDInt => Typed<uint>(items),
            Sd.DInt => Typed<int>(items),
            Sd.LWord or Sd.ULInt => Typed<ulong>(items),
            Sd.LInt => Typed<long>(items),
            Sd.Real => Typed<float>(items),
            Sd.LReal => Typed<double>(items),
            _ => throw Unexpected(value),
        };
    }

    /// <summary>The value in the notation of the block editors; the elements of an array in brackets.</summary>
    public static string Format(object value, int softdatatype)
    {
        var ci = CultureInfo.InvariantCulture;
        return value switch
        {
            Array array => "[" + string.Join(", ", array.Cast<object>().Select(x => Format(x, softdatatype))) + "]",
            bool b => b ? "TRUE" : "FALSE",
            byte b when softdatatype is Sd.Byte => $"16#{b:X2}",
            ushort w when softdatatype is Sd.Word => $"16#{w:X4}",
            uint d when softdatatype is Sd.DWord => $"16#{d:X8}",
            ulong l when softdatatype is Sd.LWord => $"16#{l:X16}",
            float f => f.ToString("R", ci),
            double d => d.ToString("R", ci),
            string s => softdatatype switch
            {
                Sd.String or Sd.Char => $"'{s}'",
                Sd.WString => $"WSTRING#'{s}'",
                Sd.WChar => $"WCHAR#'{s}'",
                _ => s,
            },
            IFormattable f => f.ToString(null, ci),
            _ => value.ToString() ?? "",
        };
    }

    private static bool IsPlain(int softdatatype) => ReadsAsArray(softdatatype) && softdatatype is not (Sd.String or Sd.WString);

    private static object? Plain(object? scalar, int softdatatype) => (softdatatype, scalar) switch
    {
        (Sd.Bool or Sd.BBool, bool) or (Sd.Byte or Sd.USInt, byte) or (Sd.SInt, sbyte) or (Sd.Word or Sd.UInt, ushort) or (Sd.Int, short) or
            (Sd.DWord or Sd.UDInt, uint) or (Sd.DInt, int) or (Sd.LWord or Sd.ULInt, ulong) or (Sd.LInt, long) or (Sd.Real, float) or (Sd.LReal, double) => scalar,
        _ => null,
    };

    private static T[] Typed<T>(List<object?> items)
    {
        var typed = new T[items.Count];
        for (int i = 0; i < typed.Length; i++)
            typed[i] = items[i] is T x ? x : throw new InvalidDataException($"unexpected element type {items[i]?.GetType().Name}");
        return typed;
    }

    /// <summary>A string: maximum length, length, characters (bytes in Windows-1252 or UTF-16 words).</summary>
    private static string Text(List<object?> items, int start, int width, int softdatatype)
    {
        if (width < 2) throw new InvalidDataException("string without length");
        int length = Math.Min(Convert.ToInt32(items[start + 1], CultureInfo.InvariantCulture), width - 2);
        var characters = items.GetRange(start + 2, length);
        return softdatatype is Sd.WString
            ? string.Concat(characters.Select(x => (char)Convert.ToUInt16(x, CultureInfo.InvariantCulture)))
            : DbReader.Cp1252.GetString([.. characters.Select(x => Convert.ToByte(x, CultureInfo.InvariantCulture))]);
    }

    private static byte[] BigEndian(object? scalar)
    {
        var bytes = new byte[8];
        switch (scalar)
        {
            case byte x: return [x];
            case sbyte x: return [(byte)x];
            case ushort x: BinaryPrimitives.WriteUInt16BigEndian(bytes, x); return bytes[..2];
            case short x: BinaryPrimitives.WriteInt16BigEndian(bytes, x); return bytes[..2];
            case uint x: BinaryPrimitives.WriteUInt32BigEndian(bytes, x); return bytes[..4];
            case int x: BinaryPrimitives.WriteInt32BigEndian(bytes, x); return bytes[..4];
            case ulong x: BinaryPrimitives.WriteUInt64BigEndian(bytes, x); return bytes;
            case long x: BinaryPrimitives.WriteInt64BigEndian(bytes, x); return bytes;
            case byte[] x: return x;
            default: throw new InvalidDataException($"unexpected value {scalar?.GetType().Name ?? "null"}");
        }
    }

    private static InvalidDataException Unexpected(PValue value) => new("unexpected value " + value);

    private static InvalidDataException WrongCount(int got, int expected) => new($"{got} values instead of {expected} elements");
}
