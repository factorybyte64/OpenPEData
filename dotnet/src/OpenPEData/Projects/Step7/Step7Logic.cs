using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Step7;

/// <summary>What an element of the logic of a network is.</summary>
public enum Step7LogicKind
{
    /// <summary>A bit operand: a contact in LAD, an input of a box in FBD.</summary>
    Operand,
    /// <summary>All inputs: contacts in series in LAD.</summary>
    And,
    /// <summary>One of the inputs: parallel branches in LAD.</summary>
    Or,
    /// <summary>Exactly one of two inputs.</summary>
    ExclusiveOr,
    /// <summary>A box: a comparison, a timer, a counter, a flip-flop, an edge detection, a move, an arithmetic
    /// operation, a block call.</summary>
    Box,
}

/// <summary>An element of the logic of a network: an operand, a combination of elements or a box.</summary>
public sealed class Step7LogicElement
{
    internal Step7LogicElement() { }

    public Step7LogicKind Kind { get; internal init; }
    /// <summary>MC7 address of the statement whose status shows the state of the element (the statement of an operand,
    /// the last statement of a box); -1 when none.</summary>
    internal int Address { get; init; } = -1;
    /// <summary>The name of a box, e.g. CMP &gt;I or S_ODT; empty otherwise.</summary>
    public string Name { get; internal init; } = "";
    /// <summary>The operand of an Operand, the timer of a timer box; empty otherwise.</summary>
    public string Operand { get; internal init; } = "";
    /// <summary>The result is inverted: a normally closed contact, a negated input or output.</summary>
    public bool IsNegated { get; internal init; }
    /// <summary>The inputs: the elements combined, the inputs of a box in its order.</summary>
    public IReadOnlyList<Step7LogicPin> Inputs { get; internal init; } = [];
    /// <summary>The outputs of a box besides its binary result, e.g. BI and BCD of a timer.</summary>
    public IReadOnlyList<Step7LogicPin> Outputs { get; internal init; } = [];

    /// <summary>The element as an expression, e.g. (I 1.2 OR Q 1.1) AND NOT I 1.3.</summary>
    public override string ToString()
    {
        var text = Kind switch
        {
            Step7LogicKind.Operand => Operand,
            Step7LogicKind.Box => $"{Name}{(Operand.Length > 0 ? " " + Operand : "")}({string.Join(", ", Inputs.Concat(Outputs).Select(p => p.ToString()))})",
            _ => string.Join(Kind switch { Step7LogicKind.And => " AND ", Step7LogicKind.Or => " OR ", _ => " XOR " },
                Inputs.Select(p => p.Element is { Kind: Step7LogicKind.And or Step7LogicKind.Or or Step7LogicKind.ExclusiveOr, IsNegated: false } e && e.Kind != Kind
                    ? $"({e})" : p.Element?.ToString() ?? p.Operand)),
        };
        if (!IsNegated)
            return text;
        return Kind is Step7LogicKind.Operand or Step7LogicKind.Box ? "NOT " + text : $"NOT ({text})";
    }

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["kind"] = Kind.ToString() };
        if (Name.Length > 0)
            json["name"] = Name;
        if (Operand.Length > 0)
            json["operand"] = Operand;
        if (IsNegated)
            json["negated"] = true;
        if (Inputs.Count > 0)
            json["inputs"] = new JsonArray([.. Inputs.Select(p => p.ToJson())]);
        if (Outputs.Count > 0)
            json["outputs"] = new JsonArray([.. Outputs.Select(p => p.ToJson())]);
        return json;
    }
}

/// <summary>An input or output of an element: connected to another element or to an operand; neither when it is open.</summary>
public sealed class Step7LogicPin
{
    internal Step7LogicPin() { }

    /// <summary>The name of the pin of a box, e.g. IN1, TV; empty for the inputs of a combination.</summary>
    public string Name { get; internal init; } = "";
    public Step7LogicElement? Element { get; internal init; }
    /// <summary>An operand or a constant at the pin; empty when an element is connected or the pin is open.</summary>
    public string Operand { get; internal init; } = "";

    public override string ToString() => (Name.Length > 0 ? Name + " := " : "") + (Element?.ToString() ?? Operand);

    public JsonObject ToJson()
    {
        var json = new JsonObject();
        if (Name.Length > 0)
            json["name"] = Name;
        if (Element is not null)
            json["element"] = Element.ToJson();
        else if (Operand.Length > 0)
            json["operand"] = Operand;
        return json;
    }
}

/// <summary>An assignment at the end of a rung: a coil in LAD, an assignment box in FBD.</summary>
public sealed class Step7Coil
{
    internal Step7Coil() { }

    /// <summary>MC7 address of the assignment statement; -1 when none.</summary>
    internal int Address { get; init; } = -1;
    /// <summary>= for an assignment, S for set, R for reset; empty for a branch of the rung that ends in a box
    /// (<see cref="Condition"/>) without a coil.</summary>
    public string Kind { get; internal init; } = "";
    public string Operand { get; internal init; } = "";
    /// <summary>A logic between a branch of the rung and this coil; null when the coil follows the logic of the rung
    /// directly.</summary>
    public Step7LogicElement? Condition { get; internal init; }

    public override string ToString() => Condition is null ? $"{Kind} {Operand}" : Kind.Length == 0 ? $"[{Condition}]" : $"[{Condition}] {Kind} {Operand}";

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["kind"] = Kind, ["operand"] = Operand };
        if (Condition is not null)
            json["condition"] = Condition.ToJson();
        return json;
    }
}

/// <summary>A rung of a network: a logic and what it is assigned to.</summary>
public sealed class Step7Rung
{
    internal Step7Rung() { }

    /// <summary>The logic; null when the coils are connected to the power rail directly.</summary>
    public Step7LogicElement? Logic { get; internal init; }
    public IReadOnlyList<Step7Coil> Coils { get; internal init; } = [];

    public override string ToString() => string.Join("; ", Coils.Select(c => c.ToString()).DefaultIfEmpty("")) is var coils && Logic is null
        ? coils : coils.Length > 0 ? $"{Logic} -> {coils}" : Logic.ToString();

    public JsonObject ToJson()
    {
        var json = new JsonObject();
        if (Logic is not null)
            json["logic"] = Logic.ToJson();
        json["coils"] = new JsonArray([.. Coils.Select(c => c.ToJson())]);
        return json;
    }
}
