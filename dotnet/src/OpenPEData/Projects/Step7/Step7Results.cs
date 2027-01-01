using System.Text.Json.Nodes;
using OpenPEData.Blocks.Mc7;

namespace OpenPEData.Projects.Step7;

/// <summary>Project or library.</summary>
public enum Step7ProjectKind
{
    Project,
    Library,
}

/// <summary>What the project file in the root of the project folder says.</summary>
public sealed class Step7ProjectInfo
{
    internal Step7ProjectInfo() { }

    public string Name { get; internal init; } = "";
    public Step7ProjectKind Kind { get; internal init; }
    public Guid? Id { get; internal init; }
    /// <summary>Local time of the computer that created the project.</summary>
    public DateTime? Created { get; internal init; }
    public DateTime? Modified { get; internal init; }
    /// <summary>The project folder.</summary>
    public string Folder { get; internal init; } = "";

    public override string ToString() => Name;
}

/// <summary>The content of a project as typed results.</summary>
public sealed class Step7ProjectContent
{
    internal Step7ProjectContent() { }

    public Step7ProjectInfo Info { get; internal init; } = new();
    /// <summary>The S7 programs, in the order of the project.</summary>
    public IReadOnlyList<Step7Program> Programs { get; internal init; } = [];

    public JsonObject ToJson() => new()
    {
        ["name"] = Info.Name,
        ["kind"] = Info.Kind.ToString(),
        ["id"] = Info.Id?.ToString(),
        ["created"] = Step7Json.Time(Info.Created),
        ["modified"] = Step7Json.Time(Info.Modified),
        ["programs"] = new JsonArray([.. Programs.Select(p => p.ToJson())]),
    };
}

/// <summary>An S7 program with its block folder and its source folder.</summary>
public sealed class Step7Program
{
    internal Step7Program() { }

    public string Name { get; internal init; } = "";
    /// <summary>The id of the program in the project; 0 for a block folder no program points to.</summary>
    internal int Id { get; init; }
    public DateTime? Created { get; internal init; }
    public DateTime? Modified { get; internal init; }
    /// <summary>Blocks and data types, ordered by type and number.</summary>
    public IReadOnlyList<Step7Block> Blocks { get; internal init; } = [];
    public IReadOnlyList<Step7Source> Sources { get; internal init; } = [];
    /// <summary>The symbol table of the program.</summary>
    public IReadOnlyList<Step7Symbol> Symbols { get; internal init; } = [];

    public override string ToString() => Name;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["created"] = Step7Json.Time(Created),
        ["modified"] = Step7Json.Time(Modified),
        ["blocks"] = new JsonArray([.. Blocks.Select(b => b.ToJson())]),
        ["sources"] = new JsonArray([.. Sources.Select(s => s.ToJson())]),
        ["symbols"] = new JsonArray([.. Symbols.Select(s => s.ToJson())]),
    };
}

/// <summary>An entry of the symbol table of a program.</summary>
public sealed class Step7Symbol
{
    internal Step7Symbol() { }

    public string Name { get; internal init; } = "";
    /// <summary>The address with international mnemonics, e.g. I 0.0, MW 10, FB 1.</summary>
    public string Address { get; internal init; } = "";
    public string DataType { get; internal init; } = "";
    public string Comment { get; internal init; } = "";

    public override string ToString() => $"{Name} = {Address}";

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["address"] = Address,
        ["dataType"] = DataType,
        ["comment"] = Comment,
    };
}

/// <summary>A block or data type of a block folder.</summary>
public sealed class Step7Block
{
    internal Step7Block() { }

    /// <summary>OB, FB, FC, DB, UDT (data type), VAT (variable table), SFB, SFC or SDB.</summary>
    public string Type { get; internal init; } = "";
    public int Number { get; internal init; }
    /// <summary>Type and number, e.g. FC2.</summary>
    public string Name => Type + Number;
    /// <summary>The language the block was created in: STL, LAD, FBD, SCL, GRAPH, or DB for a data block; F-STL, F-LAD,
    /// F-FBD, F-DB and F-CALL for the blocks of a safety program.</summary>
    public string Language { get; internal init; } = "";
    public string Title { get; internal init; } = "";
    public string Comment { get; internal init; } = "";
    /// <summary>The name in the block header (NAME).</summary>
    public string HeaderName { get; internal init; } = "";
    public string Family { get; internal init; } = "";
    public string Author { get; internal init; } = "";
    /// <summary>Version of the block header, e.g. 0.1.</summary>
    public string Version { get; internal init; } = "";
    /// <summary>Last change of the code.</summary>
    public DateTime? Modified { get; internal init; }
    /// <summary>Last change of the interface.</summary>
    public DateTime? InterfaceModified { get; internal init; }
    public bool IsKnowHowProtected { get; internal init; }

    /// <summary>Checksum of the compiled block; 0 when the block is not compiled.</summary>
    public int Checksum { get; internal init; }

    internal Func<byte[], IReadOnlyList<Step7DataValue>>? ValueReader { get; init; }

    internal Func<Mc7Block, Step7Block>? OnlineReader { get; init; }

    /// <summary>The block as a CPU holds it: code, networks and head data of <paramref name="online"/> (e.g. uploaded
    /// with <c>S7CommConnection.ReadBlockAsync</c>), declaration, titles, comments and names from this block of the
    /// project. Its networks draw as statement list, ladder or function block diagram like those of the project.</summary>
    public Step7Block WithOnlineCode(Mc7Block online)
    {
        ArgumentNullException.ThrowIfNull(online);
        if (online.Type != Type || online.Number != Number)
            throw new ArgumentException($"{online} is not {Type}{Number}", nameof(online));
        return (OnlineReader ?? (b => FromMc7(b)))(online);
    }

    /// <summary>A block read from a CPU or a file without a project: networks without names, titles and comments.</summary>
    public static Step7Block FromMc7(Mc7Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var code = block.Type switch { "OB" => 8, "DB" => 10, "SDB" => 11, "FC" => 12, "SFC" => 13, "FB" => 14, "SFB" => 15, _ => -1 };
        return Step7Project.ToBlock(new Structure.RawBlock { TypeCode = code, Number = block.Number }, _ => null, block);
    }

    /// <summary>The values of a data block laid out along its declaration from other data, e.g. the current data read
    /// from the CPU; empty for other blocks. Values beyond the data stay empty.</summary>
    public IReadOnlyList<Step7DataValue> ValuesOf(ReadOnlySpan<byte> data) => ValueReader is { } read ? read(data.ToArray()) : [];

    /// <summary>What an online/offline comparison looks at (<see cref="Mc7Compare"/>).</summary>
    public Mc7BlockStamp ToStamp() => new(Type, Number, Modified, InterfaceModified, CodeLength, Checksum);
    /// <summary>The compiled code (MC7) of a code block, the current values of a data block; empty when the block is not
    /// compiled.</summary>
    public ReadOnlyMemory<byte> Code { get; internal init; }
    /// <summary>Length of the compiled code in bytes; 0 when the block is not compiled.</summary>
    public int CodeLength => Code.Length;
    /// <summary>The declaration as STEP 7 stores it as text; empty when the project holds none.</summary>
    public string Declaration { get; internal init; } = "";

    /// <summary>The sequencer of a block written in S7-GRAPH, then the networks as a statement list: per network its number and title, its comment, then one line per
    /// statement with label, operation, operand and line comment.</summary>
    public string ToText(Mc7Mnemonics mnemonics = Mc7Mnemonics.International)
    {
        var text = new System.Text.StringBuilder();
        if (Sequence is not null)
            text.Append(Sequence.ToText());
        foreach (var network in Networks)
        {
            if (text.Length > 0)
                text.Append('\n');
            text.Append("Network ").Append(network.Number);
            if (network.Title.Length > 0)
                text.Append(": ").Append(network.Title);
            text.Append('\n');
            foreach (var line in network.Comment.Replace("\r\n", "\n").Split('\n'))
                if (network.Comment.Length > 0)
                    text.Append("// ").Append(line).Append('\n');
            text.Append('\n');
            foreach (var s in network.Lines)
            {
                text.Append(Line(s, mnemonics)).Append('\n');
                foreach (var parameter in s.Parameters)
                    text.Append("            ").Append(parameter).Append('\n');
            }
        }
        return text.ToString();
    }

    /// <summary>A statement as a line of the editor: label, operation, operand and comment in columns.</summary>
    internal static string Line(Mc7Statement s, Mc7Mnemonics mnemonics)
    {
        var label = s.Label.Length > 0 ? (s.Label + ":").PadRight(6) : "      ";
        var statement = s.ToString(mnemonics);
        if (s.Operation.Length == 0)
            statement = statement.Length > 0 ? "      " + statement : "";
        else if (statement.IndexOf(' ') is > 0 and var space)
            statement = statement[..space].PadRight(6) + statement[(space + 1)..];
        return label + statement + (s.Comment.Length > 0 || statement.Length == 0 ? (statement.Length > 0 ? "  //" : "//") + s.Comment : "");
    }

    /// <summary>The declaration in sections: IN, OUT, IN_OUT, STAT, TEMP. A data block or data type has the one
    /// section STAT.</summary>
    public IReadOnlyList<Step7InterfaceSection> Interface { get; internal init; } = [];
    /// <summary>The variables of a data block with their addresses and values; empty for other blocks.</summary>
    public IReadOnlyList<Step7DataValue> Values { get; internal init; } = [];
    public IReadOnlyList<Step7Network> Networks { get; internal init; } = [];
    /// <summary>The sequencer of a block written in S7-GRAPH; null for other blocks.</summary>
    public Step7Sequence? Sequence { get; internal init; }
    /// <summary>The text of a block written in SCL: its section of a source of the S7 program, from the keyword of
    /// the block to its END_ keyword. Empty when the program holds no source with the block. The source is not
    /// necessarily the state the block was compiled from.</summary>
    public string Source { get; internal set; } = "";
    /// <summary>The name of the source <see cref="Source"/> comes from.</summary>
    public string SourceName { get; internal set; } = "";

    public override string ToString() => Name;

    public JsonObject ToJson()
    {
        var json = Json();
        if (Sequence is not null)
            json["sequence"] = Sequence.ToJson();
        if (Source.Length > 0)
        {
            json["sourceName"] = SourceName;
            json["source"] = Source;
        }
        return json;
    }

    private JsonObject Json() => new()
    {
        ["type"] = Type,
        ["number"] = Number,
        ["name"] = Name,
        ["language"] = Language,
        ["title"] = Title,
        ["comment"] = Comment,
        ["headerName"] = HeaderName,
        ["family"] = Family,
        ["author"] = Author,
        ["version"] = Version,
        ["modified"] = Step7Json.Time(Modified),
        ["interfaceModified"] = Step7Json.Time(InterfaceModified),
        ["knowHowProtected"] = IsKnowHowProtected,
        ["codeLength"] = CodeLength,
        ["declaration"] = Declaration,
        ["interface"] = new JsonArray([.. Interface.Select(s => s.ToJson())]),
        ["values"] = new JsonArray([.. Values.Select(v => v.ToJson())]),
        ["networks"] = new JsonArray([.. Networks.Select(n => n.ToJson())]),
    };
}

/// <summary>A variable of a data block with its value.</summary>
public sealed class Step7DataValue
{
    internal Step7DataValue() { }

    /// <summary>The name with the names of the structures it lies in and the index in an array: Motor.Speed, Values[2].</summary>
    public string Name { get; internal init; } = "";
    public string DataType { get; internal init; } = "";
    /// <summary>The address in the data block as byte and bit, e.g. 4.1.</summary>
    public string Address { get; internal init; } = "";
    /// <summary>The initial value as written in the declaration; empty when there is none or the variable is an
    /// element of an array.</summary>
    public string InitialValue { get; internal init; } = "";
    /// <summary>The value in the data of the block.</summary>
    public string ActualValue { get; internal init; } = "";
    public string Comment { get; internal init; } = "";

    public override string ToString() => $"{Address} {Name} : {DataType} = {ActualValue}";

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["dataType"] = DataType,
        ["address"] = Address,
        ["initialValue"] = InitialValue,
        ["actualValue"] = ActualValue,
        ["comment"] = Comment,
    };
}

/// <summary>A section of the declaration of a block.</summary>
public sealed class Step7InterfaceSection
{
    internal Step7InterfaceSection() { }

    /// <summary>IN, OUT, IN_OUT, STAT or TEMP.</summary>
    public string Name { get; internal init; } = "";
    public IReadOnlyList<Step7Variable> Variables { get; internal init; } = [];

    public override string ToString() => Name;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["variables"] = new JsonArray([.. Variables.Select(v => v.ToJson())]),
    };
}

/// <summary>A variable of the declaration of a block.</summary>
public sealed class Step7Variable
{
    internal Step7Variable() { }

    public string Name { get; internal init; } = "";
    /// <summary>E.g. INT, UDT 1, ARRAY [1..4] OF WORD, STRING[8], STRUCT.</summary>
    public string DataType { get; internal init; } = "";
    /// <summary>The initial value as written in the declaration; empty when there is none.</summary>
    public string InitialValue { get; internal init; } = "";
    public string Comment { get; internal init; } = "";
    /// <summary>The members of a structure.</summary>
    public IReadOnlyList<Step7Variable> Members { get; internal init; } = [];

    public override string ToString() => $"{Name} : {DataType}";

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["name"] = Name,
            ["dataType"] = DataType,
            ["initialValue"] = InitialValue,
            ["comment"] = Comment,
        };
        if (Members.Count > 0)
            json["members"] = new JsonArray([.. Members.Select(m => m.ToJson())]);
        return json;
    }
}

/// <summary>A network of a code block.</summary>
public sealed class Step7Network
{
    internal Step7Network() { }

    /// <summary>Counted from 1.</summary>
    public int Number { get; internal init; }
    public string Title { get; internal init; } = "";
    public string Comment { get; internal init; } = "";
    /// <summary>Byte offset of the network in the code of the block.</summary>
    public int CodeOffset { get; internal init; }
    /// <summary>Length of the compiled code of the network in bytes.</summary>
    public int CodeLength { get; internal init; }
    /// <summary>The statements of the network, decoded from the compiled code.</summary>
    public IReadOnlyList<Mc7Statement> Statements { get; internal init; } = [];
    /// <summary>The statements as the editor shows them: the access to a data block with its block as one statement
    /// (L DB1.DBW 0), with the comments of the lines and the lines that are only a comment.</summary>
    public IReadOnlyList<Mc7Statement> Lines { get; internal init; } = [];

    /// <summary>The network as logic, as LAD and FBD show it: bit operands combined with AND and OR, comparisons,
    /// timers, flip-flops, block calls, and the assignments. Empty when the network holds other statements.</summary>
    public IReadOnlyList<Step7Rung> Rungs { get; internal init; } = [];

    public override string ToString() => $"Network {Number}: {Title}";

    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["title"] = Title,
        ["comment"] = Comment,
        ["codeLength"] = CodeLength,
        ["statements"] = new JsonArray([.. Statements.Select(s => (JsonNode)((s.Label.Length > 0 ? s.Label + ": " : "") + s))]),
        ["lines"] = new JsonArray([.. Lines.Select(s => (JsonNode)Step7Project.Line(s, Mc7Mnemonics.International))]),
        ["rungs"] = new JsonArray([.. Rungs.Select(r => r.ToJson())]),
    };
}

/// <summary>A source of a source folder.</summary>
public sealed class Step7Source
{
    internal Step7Source() { }

    public string Name { get; internal init; } = "";
    /// <summary>STL, SCL or GRAPH.</summary>
    public string Language { get; internal init; } = "";
    public string Text { get; internal init; } = "";

    public override string ToString() => Name;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["language"] = Language,
        ["text"] = Text,
    };
}

/// <summary>Something of the project that could not be read; the rest of the project is still returned.</summary>
public sealed record Step7Issue(string Key, string Message);

internal static class Step7Json
{
    public static JsonNode? Time(DateTime? t) => t is null ? null : JsonValue.Create(t.Value.ToString("yyyy-MM-ddTHH:mm:ss.fff"));
}
