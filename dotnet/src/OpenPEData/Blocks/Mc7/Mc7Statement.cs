namespace OpenPEData.Blocks.Mc7;

/// <summary>The mnemonics of statements and addresses: international (A, I, Q) or German (U, E, A).</summary>
public enum Mc7Mnemonics
{
    International,
    German,
}

/// <summary>One statement of the compiled code of a block (statement list).</summary>
public sealed class Mc7Statement
{
    internal Mc7Statement() { }

    /// <summary>Byte offset in the code of the block.</summary>
    public int Offset { get; internal init; }
    /// <summary>Length in bytes.</summary>
    public int Length { get; internal init; }
    /// <summary>The jump label in front of the statement when a jump of the block leads here, e.g. M001. The compiled code
    /// holds no label names; without given names they are numbered in the order of the code.</summary>
    public string Label { get; internal set; } = "";
    /// <summary>The operation with international mnemonics, e.g. A, L, JC, CALL. Empty for a line that is only a comment
    /// and for the parameter of a block call, whose operand reads Name := actual parameter.</summary>
    public string Operation { get; internal init; } = "";
    /// <summary>The address or constant with international mnemonics, e.g. I 0.0, MW 10, W#16#FF, M001; may be empty.</summary>
    public string Operand { get; internal set; } = "";
    /// <summary>The actual parameters that follow a block call in the code, as pointers; mostly empty.</summary>
    public IReadOnlyList<string> Parameters { get; internal init; } = [];
    /// <summary>The actual parameters that follow a block call in the code, as they are: four bytes each.</summary>
    internal IReadOnlyList<uint> Pointers { get; init; } = [];
    /// <summary>False when the bytes are no known statement; Operand then holds the bytes.</summary>
    public bool IsKnown { get; internal init; } = true;
    /// <summary>Offset of the statement a jump leads to; -1 for other statements.</summary>
    public int JumpTarget { get; internal init; } = -1;

    /// <summary>The comment behind the statement. The compiled code holds no comments; a project adds them. A line
    /// that is only a comment has an empty operation.</summary>
    public string Comment { get; internal init; } = "";

    /// <summary>Operation and operand with international mnemonics, without the label.</summary>
    public override string ToString() => ToString(Mc7Mnemonics.International);

    /// <summary>Operation and operand, without the label.</summary>
    public string ToString(Mc7Mnemonics mnemonics)
    {
        var operation = mnemonics == Mc7Mnemonics.German ? GermanOperation(Operation) : Operation;
        var operand = mnemonics == Mc7Mnemonics.German && JumpTarget < 0 ? GermanOperand(Operand) : Operand;
        if (operation.Length == 0)
        {
            // the parameter of a block call: name := actual parameter
            var assign = Operand.IndexOf(" := ", StringComparison.Ordinal);
            return assign > 0 && mnemonics == Mc7Mnemonics.German ? Operand[..(assign + 4)] + GermanOperand(Operand[(assign + 4)..]) : Operand;
        }
        return operand.Length == 0 ? operation : operation + " " + operand;
    }

    private static readonly Dictionary<string, string> German = new(StringComparer.Ordinal)
    {
        ["A"] = "U", ["AN"] = "UN", ["A("] = "U(", ["AN("] = "UN(",
        ["AW"] = "UW", ["AD"] = "UD",
        ["JU"] = "SPA", ["JC"] = "SPB", ["JCN"] = "SPBN", ["JCB"] = "SPBB", ["JNB"] = "SPBNB", ["JBI"] = "SPBI",
        ["JNBI"] = "SPBIN", ["JO"] = "SPO", ["JOS"] = "SPS", ["JZ"] = "SPZ", ["JN"] = "SPN", ["JP"] = "SPP",
        ["JM"] = "SPM", ["JPZ"] = "SPPZ", ["JMZ"] = "SPMZ", ["JUO"] = "SPU", ["JL"] = "SPL",
        ["OPN"] = "AUF", ["CDB"] = "TDB", ["BEC"] = "BEB", ["BEU"] = "BEA",
        ["CU"] = "ZV", ["CD"] = "ZR", ["SP"] = "SI", ["SE"] = "SV", ["SD"] = "SE", ["SF"] = "SA",
        ["CAW"] = "TAW", ["CAD"] = "TAD", ["CAR"] = "TAR",
    };

    private static string GermanOperation(string operation) => German.GetValueOrDefault(operation, operation);

    private static string GermanOperand(string operand)
    {
        if (operand.Length == 0)
            return operand;
        if (operand == "BR")
            return "BIE";
        if (operand.StartsWith("C ", StringComparison.Ordinal))
            return "Z" + operand[1..];
        if (operand.StartsWith("C#", StringComparison.Ordinal))
            return "Z" + operand[1..];
        if (operand.StartsWith("P#I ", StringComparison.Ordinal))
            return "P#E" + operand[3..];
        if (operand.StartsWith("P#Q ", StringComparison.Ordinal))
            return "P#A" + operand[3..];
        // the area of inputs and outputs: I, IB, IW, ID, Q, ..., PIB, ..., PQB, ...
        var space = operand.IndexOf(' ');
        if (space is < 1 or > 3)
            return operand;
        var area = operand.AsSpan(0, space);
        var peripheral = area[0] == 'P' && area.Length == 3;
        var letter = peripheral ? 1 : 0;
        if (area[letter] is not ('I' or 'Q') || area.Length > letter + 2)
            return operand;
        if (area.Length == letter + 2 && area[letter + 1] is not ('B' or 'W' or 'D'))
            return operand;
        if (peripheral == false && area.Length == 1 || area.Length >= 2)
            return (peripheral ? "P" : "") + (area[letter] == 'I' ? "E" : "A") + operand[(letter + 1)..];
        return operand;
    }
}
