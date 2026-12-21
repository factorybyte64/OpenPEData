using System.Globalization;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>A variable of a declaration.</summary>
internal sealed class DeclaredVariable
{
    public string Name { get; init; } = "";
    /// <summary>The data type with single spaces, e.g. INT, UDT 1, ARRAY [1..4] OF WORD, STRING[8], STRUCT.</summary>
    public string Type { get; set; } = "";
    public string Initial { get; init; } = "";
    public string Comment { get; set; } = "";
    /// <summary>The members of a structure or of the structure an array is made of.</summary>
    public List<DeclaredVariable> Members { get; } = [];
}

/// <summary>A section of a declaration: IN, OUT, IN_OUT, STAT or TEMP.</summary>
internal sealed record DeclaredSection(string Name, List<DeclaredVariable> Variables);

/// <summary>The declaration of a block as STEP 7 keeps it as text: sections VAR_INPUT ... END_VAR for code blocks, one
/// STRUCT ... END_STRUCT for data blocks and data types.</summary>
internal static class DeclarationText
{
    public static List<DeclaredSection> Parse(string text)
    {
        var sections = new List<DeclaredSection>();
        DeclaredSection? section = null;
        // the open structures; the variable a STRUCT line belongs to is the last one of the level above
        var open = new Stack<List<DeclaredVariable>>();
        DeclaredVariable? last = null;

        foreach (var raw in text.Split('\n'))
        {
            var (line, comment) = SplitComment(raw);
            line = line.Trim();
            if (line.Length == 0)
                continue;
            var word = line.TrimEnd(';').Trim();
            switch (word)
            {
                case "VAR_INPUT" or "VAR_OUTPUT" or "VAR_IN_OUT" or "VAR" or "VAR_TEMP":
                    section = new DeclaredSection(word switch
                    {
                        "VAR_INPUT" => "IN",
                        "VAR_OUTPUT" => "OUT",
                        "VAR_IN_OUT" => "IN_OUT",
                        "VAR" => "STAT",
                        _ => "TEMP",
                    }, []);
                    sections.Add(section);
                    open.Clear();
                    open.Push(section.Variables);
                    last = null;
                    continue;
                case "END_VAR":
                    section = null;
                    open.Clear();
                    last = null;
                    continue;
                case "STRUCT":
                    if (open.Count == 0)
                    {
                        // the structure of a data block or data type
                        section = new DeclaredSection("STAT", []);
                        sections.Add(section);
                        open.Push(section.Variables);
                    }
                    else if (last is not null)
                    {
                        // the structure of an array: the line before ended with OF
                        if (last.Comment.Length == 0)
                            last.Comment = comment;
                        last.Type = (last.Type + " STRUCT").Trim();
                        open.Push(last.Members);
                    }
                    last = null;
                    continue;
                case "END_STRUCT":
                    if (open.Count > 0)
                        open.Pop();
                    last = null;
                    continue;
            }
            if (open.Count == 0)
                continue;
            if (last is not null && last.Type.EndsWith(" OF", StringComparison.Ordinal))
            {
                // the type of the elements of an array stands in a line of its own when a comment follows OF
                var assigned = word.IndexOf(":=", StringComparison.Ordinal);
                last.Type += " " + NormalizeType(assigned < 0 ? word : word[..assigned].Trim());
                continue;
            }

            var colon = FindColon(line);
            if (colon <= 0)
                continue;
            var name = line[..colon].Trim();
            var brace = name.IndexOf('{');   // attributes of the variable
            if (brace > 0)
                name = name[..brace].Trim();
            var rest = line[(colon + 1)..].Trim().TrimEnd(';').Trim();
            var initial = "";
            var assign = rest.IndexOf(":=", StringComparison.Ordinal);
            if (assign >= 0)
            {
                initial = rest[(assign + 2)..].Trim();
                rest = rest[..assign].Trim();
            }
            var variable = new DeclaredVariable { Name = name, Type = NormalizeType(rest), Initial = initial, Comment = comment };
            open.Peek().Add(variable);
            last = variable;
            // a structure, or an array of structures written in one line
            if (variable.Type == "STRUCT" || variable.Type.EndsWith(" OF STRUCT", StringComparison.Ordinal))
            {
                open.Push(variable.Members);
                last = null;
            }
        }
        return sections;
    }

    private static (string Line, string Comment) SplitComment(string raw)
    {
        var quoted = false;
        for (var i = 0; i + 1 < raw.Length; i++)
        {
            if (raw[i] == '\'')
                quoted = !quoted;
            else if (!quoted && raw[i] == '/' && raw[i + 1] == '/')
                return (raw[..i], raw[(i + 2)..].Trim());
        }
        return (raw, "");
    }

    /// <summary>The colon between name and type; not the one of := and not one inside the attributes.</summary>
    private static int FindColon(string line)
    {
        var depth = 0;
        for (var i = 0; i < line.Length; i++)
        {
            switch (line[i])
            {
                case '{': depth++; break;
                case '}': depth--; break;
                case ':' when depth == 0:
                    return i + 1 < line.Length && line[i + 1] == '=' ? -1 : i;
            }
        }
        return -1;
    }

    /// <summary>ARRAY  [1 .. 4 ] OF WORD becomes ARRAY [1..4] OF WORD, STRING  [8 ] becomes STRING[8].</summary>
    private static string NormalizeType(string type)
    {
        var parts = type.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var text = string.Join(' ', parts);
        var open = text.IndexOf('[');
        var close = text.IndexOf(']');
        if (open < 0 || close < open)
            return text;
        var inner = text[(open + 1)..close].Replace(" ", "");
        var head = text[..open].TrimEnd();
        var tail = text[(close + 1)..].Trim();
        return head == "STRING"
            ? $"STRING[{inner}]{(tail.Length > 0 ? " " + tail : "")}"
            : $"{head} [{inner}]{(tail.Length > 0 ? " " + tail : "")}";
    }
}

/// <summary>Where a variable lies: its path (Motor.Speed, Values[2]), its bit address, its size in bits (0 when it is
/// more than one value: a structure, an array, a pointer) and its type.</summary>
internal readonly record struct PlacedVariable(string Path, int BitAddress, int Bits, string Type, string Initial = "", string Comment = "");

/// <summary>The addresses of the variables of a declaration by the rules of S7-300/400: bits are packed, bytes follow
/// each other, everything larger starts at an even byte, and structures, arrays and strings also end at one.</summary>
internal sealed class DeclarationLayout
{
    /// <summary>Above this number of variables the single elements of arrays are no longer listed.</summary>
    private const int MaxPlaced = 20000;

    private readonly Func<string, List<DeclaredSection>?> _typeOf;
    private readonly List<PlacedVariable> _placed = [];
    private int _depth;

    /// <param name="typeOf">The declaration of a data type or function block by its name, e.g. UDT 1 or FB 5.</param>
    public DeclarationLayout(Func<string, List<DeclaredSection>?> typeOf) => _typeOf = typeOf;

    public IReadOnlyList<PlacedVariable> Placed => _placed;

    /// <summary>Places the sections one after the other, each from an even byte; returns the bit address behind them,
    /// a negative number when a type is not known and the rest could not be placed.</summary>
    public int Place(IEnumerable<DeclaredSection> sections, int cursor = 0, string prefix = "")
    {
        foreach (var section in sections)
        {
            cursor = Even(cursor);
            foreach (var v in section.Variables)
            {
                cursor = Place(v, cursor, prefix + v.Name, section.Name == "IN_OUT");
                if (cursor < 0)
                    return cursor;
            }
            cursor = Even(cursor);
        }
        return cursor;
    }

    /// <summary>Places the members of one type from address 0; their paths begin with a dot.</summary>
    public int PlaceType(string type, List<DeclaredVariable> members) => Place(type, members, 0, "", false);

    private static int Even(int bits) => (bits + 15) & ~15;
    private static int Byte(int bits) => (bits + 7) & ~7;

    /// <summary>Size in bits of a type that is one value, 0 for the others.</summary>
    public static int SimpleBits(string type) => type switch
    {
        "BOOL" => 1,
        "BYTE" or "CHAR" => 8,
        "WORD" or "INT" or "DATE" or "S5TIME" => 16,
        "DWORD" or "DINT" or "REAL" or "TIME" or "TIME_OF_DAY" or "TOD" => 32,
        "TIMER" or "COUNTER" or "BLOCK_FB" or "BLOCK_FC" or "BLOCK_DB" or "BLOCK_SDB" => 16,
        _ => 0,
    };

    private DeclaredVariable? _current;

    private void Add(string path, int address, int bits, string type)
    {
        if (_placed.Count < MaxPlaced)
            _placed.Add(new PlacedVariable(path, address, bits, type, _current?.Initial ?? "", _current?.Comment ?? ""));
    }

    private int Place(DeclaredVariable v, int cursor, string path, bool inOut)
    {
        _current = v;
        return Place(v.Type, v.Members, cursor, path, inOut);
    }

    private int Place(string type, List<DeclaredVariable> members, int cursor, string path, bool inOut)
    {
        var bits = SimpleBits(type);
        if (bits == 1)
        {
            Add(path, cursor, 1, type);
            return cursor + 1;
        }
        if (bits == 8)
        {
            cursor = Byte(cursor);
            Add(path, cursor, 8, type);
            return cursor + 8;
        }
        cursor = Even(cursor);
        if (bits > 0)
        {
            Add(path, cursor, bits, type);
            return cursor + bits;
        }
        Add(path, cursor, 0, type);
        switch (type)
        {
            case "POINTER": return cursor + 48;
            case "ANY": return cursor + 80;
        }
        // an in/out parameter of a function block that is no single value is kept as a pointer
        if (inOut)
            return cursor + 48;
        if (type is "DATE_AND_TIME" or "DT")
            return cursor + 64;
        if (type.StartsWith("STRING", StringComparison.Ordinal))
        {
            var length = 254;
            int open = type.IndexOf('['), close = type.IndexOf(']');
            if (open > 0 && close > open && int.TryParse(type.AsSpan(open + 1, close - open - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                length = n;
            return Even(cursor + (length + 2) * 8);
        }
        if (type == "STRUCT")
        {
            foreach (var m in members)
            {
                cursor = Place(m, cursor, path + "." + m.Name, false);
                if (cursor < 0)
                    return cursor;
            }
            return Even(cursor);
        }
        if (type.StartsWith("ARRAY", StringComparison.Ordinal))
            return PlaceArray(type, members, cursor, path);

        // a data type or the instance of a function block
        if (_depth < 16 && _typeOf(type) is { } declared)
        {
            _depth++;
            foreach (var section in declared.Where(s => s.Name != "TEMP"))
            {
                cursor = Even(cursor);
                foreach (var m in section.Variables)
                {
                    cursor = Place(m, cursor, path + "." + m.Name, section.Name == "IN_OUT");
                    if (cursor < 0)
                    {
                        _depth--;
                        return cursor;
                    }
                }
            }
            _depth--;
            return Even(cursor);
        }
        // unknown type: what follows cannot be placed
        return -1 << 20;
    }

    private int PlaceArray(string type, List<DeclaredVariable> members, int cursor, string path)
    {
        int open = type.IndexOf('['), close = type.IndexOf(']');
        var of = type.IndexOf(" OF", StringComparison.Ordinal);
        if (open < 0 || close < open || of < close)
            return -1 << 20;
        var element = type[(of + 3)..].Trim();
        var dimensions = new List<(int Low, int High)>();
        foreach (var range in type[(open + 1)..close].Split(','))
        {
            var dots = range.IndexOf("..", StringComparison.Ordinal);
            if (dots < 0
                || !int.TryParse(range.AsSpan(0, dots), NumberStyles.Integer, CultureInfo.InvariantCulture, out var low)
                || !int.TryParse(range.AsSpan(dots + 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var high)
                || high < low)
                return -1 << 20;
            dimensions.Add((low, high));
        }
        var elementBits = SimpleBits(element);
        var index = dimensions.Select(d => d.Low).ToArray();
        while (true)
        {
            // every row of the last dimension starts anew: bits at a byte, bytes at an even byte
            if (index[^1] == dimensions[^1].Low && dimensions.Count > 1)
                cursor = elementBits == 1 ? Byte(cursor) : Even(cursor);
            var name = $"{path}[{string.Join(",", index.Select(i => i.ToString(CultureInfo.InvariantCulture)))}]";
            // the initial values and the comment of an array belong to the array, not to its elements
            _current = null;
            cursor = Place(element, members, cursor, name, false);
            if (cursor < 0)
                return cursor;
            var d = dimensions.Count - 1;
            while (d >= 0 && ++index[d] > dimensions[d].High)
            {
                index[d] = dimensions[d].Low;
                d--;
            }
            if (d < 0)
                break;
        }
        return Even(cursor);
    }
}
