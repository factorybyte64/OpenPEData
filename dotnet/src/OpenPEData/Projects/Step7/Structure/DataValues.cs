using System.Globalization;
using System.Text;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Projects.Step7.Dbf;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Reads the values of the variables of a data block from its data, by the addresses of its declaration.</summary>
internal static class DataValues
{
    /// <summary>The value of a variable as STEP 7 writes it; empty when the data ends before it or the type has no
    /// single value.</summary>
    public static string Read(byte[] data, PlacedVariable variable)
    {
        var at = variable.BitAddress / 8;
        if (variable.Bits == 1)
            return at < data.Length ? ((data[at] >> (variable.BitAddress % 8)) & 1) != 0 ? "TRUE" : "FALSE" : "";
        if (variable.Bits > 0)
        {
            var bytes = variable.Bits / 8;
            if (at + bytes > data.Length)
                return "";
            uint value = 0;
            for (var i = 0; i < bytes; i++)
                value = (value << 8) | data[at + i];
            return Mc7Decoder.Constant(variable.Type, value) ?? value.ToString(CultureInfo.InvariantCulture);
        }
        if (variable.Type is "DATE_AND_TIME" or "DT")
            return at + 8 <= data.Length ? DateAndTime(data.AsSpan(at, 8)) : "";
        if (variable.Type.StartsWith("STRING", StringComparison.Ordinal) && at + 2 <= data.Length)
        {
            var length = Math.Min(Math.Min(data[at], data[at + 1]), data.Length - at - 2);
            var text = new StringBuilder("'");
            foreach (var c in Ansi.Default.GetString(data, at + 2, length))
                text.Append(c is '\'' or '$' ? "$" + c : c < ' ' ? "$" + ((int)c).ToString("X2", CultureInfo.InvariantCulture) : c.ToString());
            return text.Append('\'').ToString();
        }
        return "";
    }

    /// <summary>True for a type whose value Read gives.</summary>
    public static bool HasValue(PlacedVariable variable) =>
        variable.Bits > 0 || variable.Type is "DATE_AND_TIME" or "DT" || variable.Type.StartsWith("STRING", StringComparison.Ordinal);

    /// <summary>Eight bytes in binary coded decimals: year, month, day, hour, minute, second, milliseconds and the day
    /// of the week.</summary>
    private static string DateAndTime(ReadOnlySpan<byte> b)
    {
        static int Bcd(int value) => (value >> 4) * 10 + (value & 15);
        var milliseconds = Bcd(b[6]) * 10 + (b[7] >> 4);
        return string.Create(CultureInfo.InvariantCulture,
            $"DT#{Bcd(b[0])}-{Bcd(b[1])}-{Bcd(b[2])}-{Bcd(b[3])}:{Bcd(b[4])}:{Bcd(b[5])}.{milliseconds:000}");
    }
}
