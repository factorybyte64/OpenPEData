namespace OpenPEData.Online.S7CommPlus;

/// <summary>An operand used in the networks of a code block.</summary>
/// <param name="Name">Name as in the block editor, e.g. <c>"Motor".start</c> or <c>#level</c>.</param>
/// <param name="Address">Absolute address (<c>%M10.3</c>, <c>%MB20</c>); null for members of data blocks and of the interface.</param>
/// <param name="Bytes">Size in bytes; 0 when unknown.</param>
/// <param name="IsBool">The operand is a Bool.</param>
/// <param name="Constant">Value of a constant; null for a variable.</param>
public sealed record NetworkOperand(string Name, string? Address, int Bytes, bool IsBool, string? Constant);

/// <summary>One network of a code block as the CPU stores it.</summary>
/// <param name="Number">Network number, from 1.</param>
/// <param name="Language">Programming language of the network as the CPU names it, e.g. LAD_CLASSIC, FBD_CLASSIC, STL, SCL.</param>
/// <param name="Xml">Description of the network; for LAD and FBD the parts and wires. Operands are named by the keys of
/// <see cref="OnlineBlockNetworks.Operands"/>.</param>
public sealed record OnlineNetwork(int Number, string Language, string Xml)
{
    /// <summary>Network title; null when the network has none.</summary>
    public string? Title { get; init; }

    /// <summary>Network comment; null when the network has none.</summary>
    public string? Comment { get; init; }

    /// <summary>The lines of an STL or SCL network; null for other languages.</summary>
    internal IReadOnlyList<string>? Lines { get; init; }

    /// <summary>The line of every statement: of <see cref="MonitoredNetwork.Elements"/> for STL, of
    /// <see cref="MonitoredNetwork.Statements"/> for SCL; -1 when unknown.</summary>
    internal IReadOnlyList<int> StatementLines { get; init; } = [];
}

/// <summary>The networks of a code block and the operands they use.</summary>
/// <param name="Block">The block.</param>
/// <param name="Networks">Networks in the order of the block.</param>
/// <param name="Operands">Operands by their reference in the network descriptions.</param>
public sealed record OnlineBlockNetworks(OnlineBlock Block, IReadOnlyList<OnlineNetwork> Networks,
    IReadOnlyDictionary<string, NetworkOperand> Operands)
{
    /// <summary>Steps of a GRAPH block without a status; empty for other blocks.</summary>
    internal IReadOnlyList<MonitoredStep> Steps { get; init; } = [];

    /// <summary>Transitions of a GRAPH block without a status; empty for other blocks.</summary>
    internal IReadOnlyList<MonitoredTransition> Transitions { get; init; } = [];
}

/// <summary>Value at one pin of a network element.</summary>
/// <param name="Pin">Pin name, e.g. <c>operand</c>, <c>in1</c>, <c>out</c>.</param>
/// <param name="Name">Operand name.</param>
/// <param name="Value">Value as text.</param>
public sealed record NetworkPinValue(string Pin, string Name, string Value);

/// <summary>Program status of one element (contact, coil, box) of a LAD or FBD network or of one instruction of an STL network.</summary>
/// <param name="Id">Id of the part in the network description.</param>
/// <param name="Kind">Kind of the part, e.g. Contact, Coil, Add.</param>
/// <param name="Text">The element as one line of text.</param>
/// <param name="PowerIn">Signal state at the input; null when unknown.</param>
/// <param name="PowerOut">Signal state at the output, for STL the result of logic operation; null when unknown.</param>
/// <param name="Pins">Operands with their values.</param>
public sealed record NetworkElementStatus(string Id, string Kind, string Text, bool? PowerIn, bool? PowerOut,
    IReadOnlyList<NetworkPinValue> Pins);

/// <summary>Program status of one network.</summary>
/// <param name="Number">Network number, from 1.</param>
/// <param name="Language">Programming language of the network as the CPU names it.</param>
/// <param name="Executed">The network was executed in this sample; null when unknown.</param>
/// <param name="Elements">Elements of a LAD or FBD network, instructions of an STL network; empty for other languages.</param>
public sealed record MonitoredNetwork(int Number, string Language, bool? Executed, IReadOnlyList<NetworkElementStatus> Elements)
{
    /// <summary>Statements of an SCL network; empty for other languages.</summary>
    public IReadOnlyList<MonitoredStatement> Statements { get; init; } = [];
}

/// <summary>A name with its value as text.</summary>
public sealed record NamedValue(string Name, string Value);

/// <summary>Program status of one SCL statement.</summary>
/// <param name="Text">The statement.</param>
/// <param name="Depth">Nesting depth, from 0.</param>
/// <param name="Executed">The statement was executed in this sample.</param>
/// <param name="Result">Result of a condition; null for other statements.</param>
/// <param name="Reads">Operands the statement reads.</param>
/// <param name="Target">Operand the statement assigns, with its new value; null when it assigns none.</param>
public sealed record MonitoredStatement(string Text, int Depth, bool Executed, bool? Result, IReadOnlyList<NamedValue> Reads,
    NamedValue? Target);

/// <summary>One action of a GRAPH step.</summary>
/// <param name="Qualifier">Qualifier (N, S, R, D, L).</param>
/// <param name="Operand">Operand of the action.</param>
/// <param name="Value">Its value as text.</param>
/// <param name="Time">Time of a timed action; null otherwise.</param>
public sealed record MonitoredAction(string Qualifier, string Operand, string Value, string? Time);

/// <summary>Program status of one step of a GRAPH block.</summary>
/// <param name="Number">Step number.</param>
/// <param name="Name">Step name.</param>
/// <param name="Initial">The step is an initial step.</param>
/// <param name="Active">The step is active; null when unknown.</param>
/// <param name="TimeMs">Activation time in ms; null when unknown.</param>
/// <param name="UninterruptedMs">Activation time without disturbances in ms; null when unknown.</param>
/// <param name="Actions">Actions of the step.</param>
/// <param name="Interlock">Elements of the interlock condition.</param>
/// <param name="Supervision">Elements of the supervision condition.</param>
/// <param name="Successors">What follows the step.</param>
public sealed record MonitoredStep(int Number, string Name, bool Initial, bool? Active, long? TimeMs, long? UninterruptedMs,
    IReadOnlyList<MonitoredAction> Actions, IReadOnlyList<NetworkElementStatus> Interlock,
    IReadOnlyList<NetworkElementStatus> Supervision, string Successors);

/// <summary>Program status of one transition of a GRAPH block.</summary>
/// <param name="Number">Transition number.</param>
/// <param name="Name">Transition name.</param>
/// <param name="Valid">The preceding step is active; null when unknown.</param>
/// <param name="Fulfilled">The condition is fulfilled; null when unknown.</param>
/// <param name="Condition">Elements of the condition.</param>
/// <param name="Target">The step the transition leads to.</param>
public sealed record MonitoredTransition(int Number, string Name, bool? Valid, bool? Fulfilled,
    IReadOnlyList<NetworkElementStatus> Condition, string Target);

/// <summary>One way a block is called, from an organization block down to the block.</summary>
/// <param name="Label">The call path, readable: caller, network and instance of every call.</param>
/// <param name="Path">The same path as accepted by <see cref="BlockMonitorOptions.Instance"/>.</param>
/// <param name="InstancePath">Instance of a function block as a path from its global instance data block; null otherwise.</param>
public sealed record OnlineCallEnvironment(string Label, string Path, string? InstancePath);

/// <summary>Whether the program status of a block can be shown.</summary>
public enum BlockMonitorVerdict
{
    /// <summary>Not shown: the CPU holds no debug information for the block, or monitoring this CPU is refused.</summary>
    Refused,
    /// <summary>GRAPH sequence.</summary>
    Graph,
    /// <summary>The measuring points come from the debug information the CPU holds for the block.</summary>
    DebugInfo,
}

/// <summary>The assessment of one code block, made without setting a measuring point.</summary>
/// <param name="Block">The block.</param>
/// <param name="Verdict">The verdict.</param>
/// <param name="Reason">Why.</param>
/// <param name="Networks">Number of networks.</param>
/// <param name="HasDebugInfo">The CPU holds debug information for the block.</param>
/// <param name="KnowHowProtected">The block is know-how protected.</param>
public sealed record BlockMonitorAssessment(OnlineBlock Block, BlockMonitorVerdict Verdict, string Reason, int Networks,
    bool HasDebugInfo, bool KnowHowProtected)
{
    /// <summary>True when <see cref="S7CommPlusConnection.MonitorBlockAsync"/> accepts the block.</summary>
    public bool CanMonitor => Verdict is BlockMonitorVerdict.Graph or BlockMonitorVerdict.DebugInfo;
}

/// <summary>One rule that protects the CPU while blocks are monitored.</summary>
/// <param name="Name">What the rule is about.</param>
/// <param name="State">Its state for this CPU.</param>
/// <param name="Restricts">True when the rule restricts monitoring on this CPU.</param>
public sealed record MonitorRule(string Name, string State, bool Restricts);

/// <summary>The rules for monitoring blocks on the connected CPU.</summary>
/// <param name="MonitoringAllowed">False when the CPU is not monitored at all.</param>
/// <param name="Refusal">Why not; null when allowed.</param>
/// <param name="Simulation">The CPU is a simulation.</param>
/// <param name="Rules">The single rules.</param>
public sealed record MonitorSafetyInfo(bool MonitoringAllowed, string? Refusal, bool Simulation, IReadOnlyList<MonitorRule> Rules);
