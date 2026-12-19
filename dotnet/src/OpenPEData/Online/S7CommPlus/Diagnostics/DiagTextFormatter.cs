using System;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7CommPlus.Diagnostics;

/// <summary>
/// Builds diagnostic buffer texts from the CPU's own text lists (<see cref="CpuTextLibrary"/>),
/// the same way TIA shows them — no TIA text database needed.
/// <list type="bullet">
/// <item>Prefix by event class (record byte 3) from list 0xFF: "CPU info: ", "Security information: ", "Error: " …</item>
/// <item>Event text: list 0x0002, key = event id, e.g. 16#4427 "System initiated session termination\n SessionID @3W%u@-@4W%u@".</item>
/// <item>Placeholder <c>@nT%fmt@</c>: associated value n of type T taken from the record:
///   W (word) at byte 12 + 2(n−1), X (dword) at 12 + 4(n−1), Y (byte) at 12 + (n−1);
///   value 1 is the event id itself. Formats: %u / %d decimal, %X / %8X hex, %s character, %t#7W text lookup in list 0x0002, %t#nK in list n.</item>
/// </list>
/// A non-zero word at record bytes 20..21 selects a reaction text in the same list (mode change, summary).
/// Help texts ("Resolution: …") are in list 0x8002 with the same key.
/// </summary>
internal sealed class DiagTextFormatter
{
    public const int EventList = 0x0002, ClassPrefixList = 0x00FF, HelpList = 0x8002;
    private static readonly Regex Placeholder = new(@"@(\d+)([WXYB])%([^@]*)@", RegexOptions.Compiled);
    private readonly CpuTextLibrary _lib;

    public DiagTextFormatter(CpuTextLibrary lib) => _lib = lib;

    public string? Format(DiagBufferEntry e)
    {
        string? body = _lib.Get(EventList, e.EventId);
        if (body is null) return null;
        string prefix = "";
        if (_lib.Get(ClassPrefixList, e.EventClass) is { } p && p.IndexOf('@') is var at and > 0)
            prefix = p[..at];
        string text = prefix + Substitute(body, e.Raw).TrimEnd();
        // reaction / supplementary text: word at record bytes 20..21 is a key into the same list
        // (0x1000 "CPU changes from … to … mode", 0x1023 "Current CPU operating mode: …", 0x1080 summary message …)
        if (e.InfoFlags != 0 && _lib.Get(EventList, e.InfoFlags) is { } reaction)
            text += "\n" + Substitute(reaction, e.Raw).TrimEnd();
        return text;
    }

    public string? Help(DiagBufferEntry e) => _lib.Get(HelpList, e.EventId) is { } h ? Substitute(h, e.Raw).TrimEnd() : null;

    private string Substitute(string template, byte[] r) => Placeholder.Replace(template, m =>
    {
        int n = int.Parse(m.Groups[1].Value);
        char type = m.Groups[2].Value[0];
        string fmt = m.Groups[3].Value;
        long? v = type switch
        {
            'W' => Read(r, 12 + 2 * (n - 1), 2),
            'X' => Read(r, 12 + 4 * (n - 1), 4),
            _ => Read(r, 12 + (n - 1), 1),
        };
        if (v is not long value) return "?";
        if (fmt.StartsWith("t#"))
        {
            // "%t#7W" / "%t#2W": event text list 0x0002; "%t#<n>K": text list n (e.g. 32770 = 0x8002) if present
            int list = EventList;
            var lm = Regex.Match(fmt, @"^t#(\d+)K");
            if (lm.Success && int.TryParse(lm.Groups[1].Value, out int l) && _lib.Lists.ContainsKey(l)) list = l;
            return _lib.Get(list, (int)value)?.TrimEnd() ?? $"16#{value:X}";
        }
        if (fmt.EndsWith("s"))
            return value is >= 0x20 and < 0x7F ? ((char)value).ToString() : "";
        if (fmt.EndsWith("X", StringComparison.OrdinalIgnoreCase))
        {
            int width = int.TryParse(fmt.TrimEnd('X', 'x'), out int w) ? w : 0;
            return "16#" + value.ToString("X" + width);
        }
        return value.ToString();
    });

    private static long? Read(byte[] r, int off, int len)
    {
        if (off < 0 || off + len > r.Length) return null;
        long v = 0;
        for (int i = 0; i < len; i++) v = (v << 8) | r[off + i];
        return v;
    }
}
