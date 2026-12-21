namespace OpenPEData.Projects.Step7.Structure;

/// <summary>The sections of a source text: each block of a source starts with a keyword and its name (FUNCTION FC20,
/// FUNCTION_BLOCK "Name", ...) and ends with the matching END_ keyword.</summary>
internal static class SourceSections
{
    private static readonly (string Keyword, string End)[] Kinds =
    [
        ("FUNCTION_BLOCK", "END_FUNCTION_BLOCK"),
        ("FUNCTION", "END_FUNCTION"),
        ("ORGANIZATION_BLOCK", "END_ORGANIZATION_BLOCK"),
        ("DATA_BLOCK", "END_DATA_BLOCK"),
        ("TYPE", "END_TYPE"),
    ];

    /// <summary>The section of a block: the lines from its keyword to its END_ keyword; null when the source does
    /// not hold the block. The block is named by type and number (FC20, FC 20) or by a symbol.</summary>
    public static string? Find(string source, string block, IReadOnlyCollection<string> symbols)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var inComment = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = Code(lines[i], ref inComment).TrimStart();
            foreach (var (keyword, end) in Kinds)
            {
                if (!StartsWithWord(line, keyword))
                    continue;
                if (!Names(line[keyword.Length..], block, symbols))
                    break;
                var last = i;
                var comment = false;
                for (var k = i; k < lines.Length; k++)
                    if (StartsWithWord(Code(lines[k], ref comment).TrimStart(), end))
                    {
                        last = k;
                        break;
                    }
                return last > i ? string.Join("\r\n", lines[i..(last + 1)]) : null;
            }
        }
        return null;
    }

    /// <summary>The line without its comments: // to the end of the line, (* ... *) also over several lines.</summary>
    private static string Code(string line, ref bool inComment)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            if (inComment)
            {
                if (line[i] == '*' && i + 1 < line.Length && line[i + 1] == ')')
                {
                    inComment = false;
                    i++;
                }
            }
            else if (line[i] == '(' && i + 1 < line.Length && line[i + 1] == '*')
            {
                inComment = true;
                i++;
            }
            else if (line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
                break;
            else
                text.Append(line[i]);
        }
        return text.ToString();
    }

    private static bool StartsWithWord(string line, string word) =>
        line.StartsWith(word, StringComparison.OrdinalIgnoreCase)
        && (line.Length == word.Length || !(char.IsLetterOrDigit(line[word.Length]) || line[word.Length] == '_'));

    /// <summary>Whether the text behind the keyword names the block: FC20, FC 20 or "symbol", up to the colon of the
    /// return type.</summary>
    private static bool Names(string rest, string block, IReadOnlyCollection<string> symbols)
    {
        rest = rest.Trim();
        if (rest.StartsWith('"'))
        {
            var close = rest.IndexOf('"', 1);
            return close > 0 && symbols.Contains(rest[1..close], StringComparer.OrdinalIgnoreCase);
        }
        var colon = rest.IndexOf(':');
        if (colon >= 0)
            rest = rest[..colon];
        var name = rest.Replace(" ", "").Replace("\t", "");
        return name.Equals(block, StringComparison.OrdinalIgnoreCase) || symbols.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
