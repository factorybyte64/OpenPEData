using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Step7;

/// <summary>The sequencer of a function block written in S7-GRAPH: steps with their actions, and transitions with
/// their conditions and the steps they lead from and to.</summary>
public sealed class Step7Sequence
{
    internal Step7Sequence() { }

    public IReadOnlyList<Step7SequenceStep> Steps { get; internal init; } = [];
    public IReadOnlyList<Step7SequenceTransition> Transitions { get; internal init; } = [];

    /// <summary>The sequencer as text: one line per step, its actions indented, and one line per transition.</summary>
    public string ToText()
    {
        var text = new System.Text.StringBuilder();
        foreach (var step in Steps)
        {
            text.Append("Step ").Append(step.Number).Append(' ').Append(step.Name);
            if (step.IsInitial)
                text.Append(" (initial)");
            if (step.Comment.Length > 0)
                text.Append("  // ").Append(step.Comment.Replace("\r\n", " ").Replace('\n', ' '));
            text.Append('\n');
            foreach (var action in step.Actions)
                text.Append("    ").Append(action).Append('\n');
            if (step.Interlock is not null)
                text.Append("    interlock: ").Append(step.Interlock).Append('\n');
            if (step.Supervision is not null)
                text.Append("    supervision: ").Append(step.Supervision).Append('\n');
        }
        foreach (var transition in Transitions)
            text.Append(transition).Append('\n');
        return text.ToString();
    }

    /// <summary>The state of the sequencer from the values of its instance data block, e.g. the
    /// <see cref="Step7Block.ValuesOf"/> of the instance data block with the data read from the CPU.</summary>
    public Step7SequenceState StateOf(IReadOnlyList<Step7DataValue> instanceValues)
    {
        ArgumentNullException.ThrowIfNull(instanceValues);
        return Step7SequenceState.Read(this, instanceValues);
    }

    public JsonObject ToJson() => new()
    {
        ["steps"] = new JsonArray([.. Steps.Select(s => s.ToJson())]),
        ["transitions"] = new JsonArray([.. Transitions.Select(t => t.ToJson())]),
    };
}

/// <summary>A step of a sequencer.</summary>
public sealed class Step7SequenceStep
{
    internal Step7SequenceStep() { }

    public int Number { get; internal init; }
    public string Name { get; internal init; } = "";
    public string Comment { get; internal init; } = "";
    /// <summary>The step is active when the sequencer starts.</summary>
    public bool IsInitial { get; internal init; }
    public IReadOnlyList<Step7SequenceAction> Actions { get; internal init; } = [];
    /// <summary>The interlock of the step; null when it has none or it is no such logic.</summary>
    public Step7LogicElement? Interlock { get; internal init; }
    /// <summary>The supervision of the step; null when it has none or it is no such logic.</summary>
    public Step7LogicElement? Supervision { get; internal init; }

    public override string ToString() => $"S{Number} {Name}";

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["number"] = Number,
            ["name"] = Name,
            ["comment"] = Comment,
            ["initial"] = IsInitial,
            ["actions"] = new JsonArray([.. Actions.Select(a => a.ToJson())]),
        };
        if (Interlock is not null)
            json["interlock"] = Interlock.ToJson();
        if (Supervision is not null)
            json["supervision"] = Supervision.ToJson();
        return json;
    }
}

/// <summary>An action of a step.</summary>
public sealed class Step7SequenceAction
{
    internal Step7SequenceAction() { }

    /// <summary>The event of the step the action is bound to: S1 the step becomes active, S0 inactive, V1 and V0 a
    /// supervision error comes and goes, L1 and L0 the interlock, A1 an acknowledgement, R1 a registration; empty
    /// when the action applies while the step is active.</summary>
    public string Event { get; internal init; } = "";
    /// <summary>What the action does: N assigns, S sets, R resets, D assigns after a time, L assigns for a time,
    /// CALL calls a block; with a C behind only while the interlock of the step is satisfied. Empty when the action
    /// is none of these.</summary>
    public string Qualifier { get; internal init; } = "";
    /// <summary>The operand of the action, a block for CALL, an assignment as target := source.</summary>
    public string Operand { get; internal init; } = "";
    /// <summary>The time of the qualifiers D and L, e.g. T#500MS; else empty.</summary>
    public string Time { get; internal init; } = "";
    /// <summary>What the action depends on beside the step, as an expression; empty when on nothing.</summary>
    public string Condition { get; internal init; } = "";
    /// <summary>The statements of the action.</summary>
    public IReadOnlyList<string> Statements { get; internal init; } = [];

    public override string ToString() =>
        (Event.Length > 0 ? Event + " " : "") + (Qualifier.Length > 0 ? Qualifier.PadRight(4) + " " : "") + Operand + (Time.Length > 0 ? "  " + Time : "") + (Condition.Length > 0 ? "  if " + Condition : "");

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["qualifier"] = Qualifier, ["operand"] = Operand };
        if (Event.Length > 0)
            json["event"] = Event;
        if (Time.Length > 0)
            json["time"] = Time;
        if (Condition.Length > 0)
            json["condition"] = Condition;
        json["statements"] = new JsonArray([.. Statements.Select(s => (JsonNode?)JsonValue.Create(s))]);
        return json;
    }
}

/// <summary>A transition of a sequencer.</summary>
public sealed class Step7SequenceTransition
{
    internal Step7SequenceTransition() { }

    public int Number { get; internal init; }
    public string Name { get; internal init; } = "";
    /// <summary>The condition; null when the transition has none or it is no such logic.</summary>
    public Step7LogicElement? Condition { get; internal init; }
    /// <summary>The numbers of the steps that must be active: one, or the steps of a simultaneous branch that ends
    /// here.</summary>
    public IReadOnlyList<int> From { get; internal init; } = [];
    /// <summary>The numbers of the steps the transition activates: one, the steps of a simultaneous branch that begins
    /// here, or none at the end of the sequencer.</summary>
    public IReadOnlyList<int> To { get; internal init; } = [];
    /// <summary>The transition leads to its step by a jump.</summary>
    public bool IsJump { get; internal init; }

    public override string ToString() =>
        $"Transition {Number} {Name}: {string.Join(" + ", From.Select(s => "S" + s))} -> {(To.Count > 0 ? string.Join(" + ", To.Select(s => "S" + s)) : "end")}"
        + (Condition is null ? "" : "  when " + Condition);

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["number"] = Number,
            ["name"] = Name,
            ["from"] = new JsonArray([.. From.Select(s => (JsonNode?)JsonValue.Create(s))]),
            ["to"] = new JsonArray([.. To.Select(s => (JsonNode?)JsonValue.Create(s))]),
            ["jump"] = IsJump,
        };
        if (Condition is not null)
            json["condition"] = Condition.ToJson();
        return json;
    }
}
