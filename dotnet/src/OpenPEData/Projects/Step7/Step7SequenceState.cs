using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenPEData.Projects.Step7;

/// <summary>The state of a sequencer written in S7-GRAPH, read from the values of its instance data block: which steps
/// are active, for how long, which have an interlock or supervision error, which transitions are valid and satisfied,
/// and the operating mode.</summary>
public sealed class Step7SequenceState
{
    internal Step7SequenceState() { }

    public IReadOnlyList<Step7SequenceStepState> Steps { get; internal init; } = [];
    public IReadOnlyList<Step7SequenceTransitionState> Transitions { get; internal init; } = [];
    /// <summary>The operating mode: Automatic, Manual, Tap (automatic or step by step), or empty when none is on.</summary>
    public string Mode { get; internal init; } = "";
    /// <summary>The sequencer reports an error (interlock or supervision).</summary>
    public bool HasError { get; internal init; }
    /// <summary>The numbers of the active steps.</summary>
    public IReadOnlyList<int> ActiveSteps => [.. Steps.Where(s => s.IsActive).Select(s => s.Number)];

    /// <summary>The state as text: the mode, then one line per active step, step with an error and transition that
    /// is valid.</summary>
    public string ToText()
    {
        var text = new System.Text.StringBuilder();
        text.Append("Mode ").Append(Mode.Length > 0 ? Mode : "-");
        if (HasError)
            text.Append(", error");
        text.Append('\n');
        foreach (var step in Steps.Where(s => s.IsActive || s.InterlockError || s.SupervisionError))
            text.Append(step).Append('\n');
        foreach (var transition in Transitions.Where(t => t.IsValid))
            text.Append(transition).Append('\n');
        return text.ToString();
    }

    public JsonObject ToJson() => new()
    {
        ["mode"] = Mode,
        ["error"] = HasError,
        ["steps"] = new JsonArray([.. Steps.Select(s => s.ToJson())]),
        ["transitions"] = new JsonArray([.. Transitions.Select(t => t.ToJson())]),
    };

    /// <summary>Reads the state from the values of the instance data block (<see cref="Step7Block.ValuesOf"/> of the
    /// instance data block); the names of the steps and transitions come from the sequencer.</summary>
    internal static Step7SequenceState Read(Step7Sequence sequence, IReadOnlyList<Step7DataValue> values)
    {
        var byName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in values)
            byName.TryAdd(v.Name, v.ActualValue);
        bool Bit(string name) => byName.TryGetValue(name, out var value) && value == "TRUE";
        string Text(string name) => byName.TryGetValue(name, out var value) ? value : "";

        var steps = sequence.Steps.Select(s =>
        {
            var at = "G7S[" + s.Number.ToString(CultureInfo.InvariantCulture) + "].";
            return new Step7SequenceStepState
            {
                Number = s.Number, Name = s.Name, IsActive = Bit(at + "X"),
                Time = Text(at + "T"), UndisturbedTime = Text(at + "U"),
                InterlockError = Bit(at + "LA"), SupervisionError = Bit(at + "VA"),
            };
        }).ToList();
        var transitions = sequence.Transitions.Select(t =>
        {
            var at = "G7T[" + t.Number.ToString(CultureInfo.InvariantCulture) + "].";
            return new Step7SequenceTransitionState { Number = t.Number, Name = t.Name, IsValid = Bit(at + "TV"), IsSatisfied = Bit(at + "TT") };
        }).ToList();
        var mode = Bit("AUTO_ON") ? "Automatic" : Bit("MAN_ON") ? "Manual" : Bit("TAP_ON") ? "Tap" : "";
        return new Step7SequenceState { Steps = steps, Transitions = transitions, Mode = mode, HasError = Bit("ERR_FLT") };
    }
}

/// <summary>The state of a step: the S7-GRAPH bits X (active), LA (interlock error), VA (supervision error), and the
/// times T (active, or last active) and U (active without error).</summary>
public sealed class Step7SequenceStepState
{
    internal Step7SequenceStepState() { }

    public int Number { get; internal init; }
    public string Name { get; internal init; } = "";
    public bool IsActive { get; internal init; }
    /// <summary>How long the step is active, or was active the last time, e.g. T#1S200MS; empty when unknown.</summary>
    public string Time { get; internal init; } = "";
    /// <summary>How long the step is active without an error; empty when unknown.</summary>
    public string UndisturbedTime { get; internal init; } = "";
    public bool InterlockError { get; internal init; }
    public bool SupervisionError { get; internal init; }

    public override string ToString() =>
        $"S{Number} {Name}: " + (IsActive ? "active" : "inactive") + (Time.Length > 0 ? " " + Time : "")
        + (InterlockError ? ", interlock error" : "") + (SupervisionError ? ", supervision error" : "");

    public JsonObject ToJson() => new()
    {
        ["number"] = Number, ["name"] = Name, ["active"] = IsActive, ["time"] = Time, ["undisturbedTime"] = UndisturbedTime,
        ["interlockError"] = InterlockError, ["supervisionError"] = SupervisionError,
    };
}

/// <summary>The state of a transition: the S7-GRAPH bits TV (valid: the steps before it are active) and TT
/// (satisfied: its condition is true).</summary>
public sealed class Step7SequenceTransitionState
{
    internal Step7SequenceTransitionState() { }

    public int Number { get; internal init; }
    public string Name { get; internal init; } = "";
    public bool IsValid { get; internal init; }
    public bool IsSatisfied { get; internal init; }

    public override string ToString() => $"T{Number} {Name}: " + (IsValid ? "valid" : "not valid") + (IsSatisfied ? ", satisfied" : ", not satisfied");

    public JsonObject ToJson() => new() { ["number"] = Number, ["name"] = Name, ["valid"] = IsValid, ["satisfied"] = IsSatisfied };
}
