using System.Text.RegularExpressions;

namespace OpenPEData.Viewer;

/// <summary>How a program uses an object.</summary>
internal static class Access
{
    public const string Read = "Read", Write = "Write", Both = "Read/write", Call = "Call", Instance = "Instance", Type = "Data type", Open = "Open";

    /// <summary>The access of a block to the actual parameter of a call, by the section of the parameter.</summary>
    public static string? OfSection(string? section) => section?.Replace("_", "").ToUpperInvariant() switch
    {
        "INPUT" or "IN" => Read, "OUTPUT" or "OUT" or "RETURN" => Write, "INOUT" => Both, _ => null,
    };
}

/// <summary>The language a program text is written in.</summary>
/// <param name="Statements">Statement list (STL), else SCL.</param>
/// <param name="Step7">STEP 7: absolute addresses without a percent sign.</param>
/// <param name="German">Addresses with German mnemonics.</param>
internal sealed record CodeLanguage(bool Statements = false, bool Step7 = false, bool German = false);

/// <summary>An object named in a program text.</summary>
/// <param name="Access">Null when the text alone does not tell it.</param>
/// <param name="Line">Counted from 1.</param>
internal sealed record CodeReference(string Text, int Start, int Line, string? Access);

/// <summary>Finds the objects named in SCL and STL texts: "global".member, #local, %address and, in STEP 7 blocks, I 0.0 or FB 1.</summary>
internal static partial class CodeReferences
{
    private const string Skip = @"(?<skip>//[^\n]*|\(\*[\s\S]*?\*\)|/\*[\s\S]*?\*/|'(?:[^'$\n]|\$.)*'|^[ \t]*REGION\b[^\n]*|\{[^}\n]*\})";
    private const string Name = @"(?:(?<!\w)\#(?:""[^""\r\n]+""|\w+)|""[^""\r\n]+""|%[A-Za-z]+\d+(?:\.\w+)?(?::P)?)(?:\.(?:""[^""\r\n]+""|%?\w+)|\[(?>[^\[\]\n]|(?<deep>\[)|(?<-deep>\]))*(?(deep)(?!))\])*";
    private const string Address = @"(?<![\w.\#""%])(?:DB\d+\.DB[XBWD]\s?\d+(?:\.\d)?|D[BI]\s?\d+|(?:OB|FB|FC|SFB|SFC|UDT|VAT)\s?\d+|(?:P?[IQEA]|M)[BWD]\s?\d+|[IQEAM]\s?\d+\.\d|[TCZ]\s?\d+)(?!\w)|(?<=\bFB\s?\d+\.)DB\d+(?!\w)";

    [GeneratedRegex(Skip + "|(?<name>" + Name + @")|(?<open>\()|(?<close>\))", RegexOptions.Multiline)]
    private static partial Regex Tia();

    [GeneratedRegex(Skip + "|(?<name>" + Name + "|" + Address + @")|(?<open>\()|(?<close>\))", RegexOptions.Multiline)]
    private static partial Regex Step7();

    [GeneratedRegex(@"(?<parameter>\w+|""[^""\r\n]+"")\s*(?<sign>:=|=>)\s*$")]
    private static partial Regex Parameter();

    [GeneratedRegex(@"^\s*(?:\w+\s*:(?!=)\s*)?(?<operation>[^\s:]+)(?=\s|$)(?!\s*:=)")]
    private static partial Regex Operation();

    private static readonly HashSet<string> Writes = ["=", "S", "R", "T", "SP", "SE", "SD", "SS", "SF", "SI", "SV", "SA", "FR", "CU", "CD", "ZV", "ZR"];

    /// <param name="section">The section of a parameter of a called block (block as written, name of the parameter), when it is known.</param>
    public static List<CodeReference> Read(string text, CodeLanguage language, Func<string, string, string?>? section = null)
    {
        var found = new List<CodeReference>();
        var calls = new Stack<string?>();
        var scan = language.Step7 ? Step7() : Tia();
        string? before = null, called = null;   // the name in front of a bracket; the block a statement list calls
        int line = 1, counted = 0, end = 0, statement = -1;
        string? operation = null;

        void Add(int start, string name, string? access)
        {
            for (; counted < start; counted++) if (text[counted] == '\n') line++;
            found.Add(new CodeReference(name, start, line, access));
        }

        void Index(int start, string name)
        {
            // what stands in the brackets of an array is read
            if (name.IndexOf('[') is >= 0 and var from)
                foreach (Match inner in scan.Matches(name[from..]))
                    if (inner.Groups["name"].Success) { Add(start + from + inner.Index, inner.Value, Access.Read); Index(start + from + inner.Index, inner.Value); }
        }

        foreach (Match m in scan.Matches(text))
        {
            if (m.Groups["skip"].Success) continue;
            if (m.Groups["open"].Success)
            {
                calls.Push(before is not null && string.IsNullOrWhiteSpace(text[end..m.Index]) ? before : calls.Count > 0 ? calls.Peek() : null);
                continue;
            }
            if (m.Groups["close"].Success) { if (calls.Count > 0) calls.Pop(); before = null; continue; }

            string name = m.Value;
            int after = m.Index + m.Length;
            while (after < text.Length && text[after] is ' ' or '\t' or '\r' or '\n' && !(language.Statements && text[after] == '\n')) after++;
            string next = after < text.Length ? text[after..Math.Min(text.Length, after + 3)] : "";
            int lineStart = text.LastIndexOf('\n', Math.Max(0, m.Index - 1)) + 1;
            if (m.Index == 0) lineStart = 0;
            var assigned = Parameter().Match(text[Math.Max(0, m.Index - 160)..m.Index]);
            string? access;
            string? callee = language.Statements ? called : calls.Count > 0 ? calls.Peek() : null;
            if (language.Statements && statement != lineStart)
            {
                statement = lineStart;
                operation = Operation().Match(text[lineStart..m.Index]) is { Success: true } o ? o.Groups["operation"].Value : null;
                if (operation is "CALL" or "UC" or "CC") callee = called = null;
                else if (operation is not null && !assigned.Success) callee = called = null;
            }
            if (assigned.Success && (callee is not null || language.Statements || calls.Count > 0))
                access = assigned.Groups["sign"].Value == "=>" ? Access.Write
                    : callee is not null && section?.Invoke(callee, assigned.Groups["parameter"].Value.Trim('"')) is { } kind ? Access.OfSection(kind) : language.Statements ? null : Access.Read;
            else if (language.Statements)
            {
                access = operation switch
                {
                    "CALL" or "UC" or "CC" => called is null ? Access.Call : Access.Instance,
                    "OPN" or "OPNDI" or "AUF" => Access.Open,
                    "FP" or "FN" => Access.Both,
                    not null when Writes.Contains(operation) => Access.Write,
                    _ => Access.Read,
                };
                if (access == Access.Call) called = name;
            }
            else
                access = next.StartsWith(":=", StringComparison.Ordinal) ? Access.Write
                    : next.Length > 1 && next[1] == '=' && next[0] is ('+' or '-' or '*' or '/') ? Access.Both
                    : next.StartsWith('(') || language.Step7 && next.StartsWith(".DB", StringComparison.Ordinal) ? Access.Call : Access.Read;
            Add(m.Index, name, access);
            Index(m.Index, name);
            (before, end) = (name, m.Index + m.Length);
        }
        return [.. found.OrderBy(r => r.Start).ThenByDescending(r => r.Text.Length)];
    }

    /// <summary>The object at a place of the text: the innermost one, so that the index of an array can be chosen too.</summary>
    public static CodeReference? At(IEnumerable<CodeReference> references, int position) =>
        references.Where(r => position >= r.Start && position < r.Start + r.Text.Length).MinBy(r => r.Text.Length);
}

/// <summary>The name of an object as programs write it.</summary>
/// <param name="Root">The object itself: a tag, block or variable without its elements; an address without spaces.</param>
/// <param name="Path">The whole name without quotation marks.</param>
internal sealed partial record ObjectName(string Root, string Path, bool IsLocal = false, bool IsAddress = false)
{
    [GeneratedRegex(@"""(?<quoted>[^""]*)""|(?<plain>[^.""\[]+)|(?<index>\[[^\]]*\]+)|\.")]
    private static partial Regex Part();

    [GeneratedRegex(@"^(?<block>DB\s?\d+)\.(?<data>DB[XBWD]\s?\d+(?:\.\d)?)$|^(?:OB|FB|FC|DB|DI|SFB|SFC|UDT|VAT)\s?\d+$|^(?:P?[IQEA]|M)[BWD]?\s?\d+(?:\.\d)?$|^[TCZ]\s?\d+$")]
    private static partial Regex Absolute();

    public static ObjectName? Parse(string? text, CodeLanguage? language = null)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (language?.Step7 == true && Absolute().Match(text) is { Success: true } a)
        {
            var address = text.Replace(" ", "");
            if (language.German) address = German(address);
            return new(a.Groups["block"].Success ? a.Groups["block"].Value.Replace(" ", "") : address.StartsWith("DI", StringComparison.Ordinal) ? "DB" + address[2..] : address, address, IsAddress: true);
        }
        if (text[0] == '%')
        {
            var address = text.EndsWith(":P", StringComparison.Ordinal) ? text[1..^2] : text[1..];
            var dot = address.StartsWith("DB", StringComparison.Ordinal) ? address.IndexOf('.') : -1;
            return new(dot > 0 ? address[..dot] : address, address, IsAddress: true);
        }
        bool local = text[0] == '#';
        string root = "", path = "";
        foreach (Match m in Part().Matches(local ? text[1..] : text))
        {
            var part = m.Groups["quoted"].Success ? m.Groups["quoted"].Value : m.Value;
            if (root.Length == 0) root = part;
            path += part;
        }
        return root.Length == 0 ? null : new(root, path, IsLocal: local);
    }

    /// <summary>I, Q and C for E, A and Z.</summary>
    private static string German(string address) => address[0] switch
    {
        'E' => "I" + address[1..], 'A' => "Q" + address[1..], 'Z' => "C" + address[1..],
        'P' when address.Length > 1 && address[1] is 'E' or 'A' => "P" + (address[1] == 'E' ? "I" : "Q") + address[2..],
        _ => address,
    };
}
