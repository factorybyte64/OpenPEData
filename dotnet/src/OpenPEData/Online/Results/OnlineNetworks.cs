namespace OpenPEData.Online;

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
}

/// <summary>The networks of a code block and the operands they use.</summary>
/// <param name="Block">The block.</param>
/// <param name="Networks">Networks in the order of the block.</param>
/// <param name="Operands">Operands by their reference in the network descriptions.</param>
public sealed record OnlineBlockNetworks(OnlineBlock Block, IReadOnlyList<OnlineNetwork> Networks,
    IReadOnlyDictionary<string, NetworkOperand> Operands);

/// <summary>Value at one pin of a network element.</summary>
/// <param name="Pin">Pin name, e.g. <c>operand</c>, <c>in1</c>, <c>out</c>.</param>
/// <param name="Name">Operand name.</param>
/// <param name="Value">Value as text.</param>
public sealed record NetworkPinValue(string Pin, string Name, string Value);

/// <summary>Program status of one element (contact, coil, box) of a LAD or FBD network.</summary>
/// <param name="Id">Id of the part in the network description.</param>
/// <param name="Kind">Kind of the part, e.g. Contact, Coil, Add.</param>
/// <param name="Text">The element as one line of text.</param>
/// <param name="PowerIn">Signal state at the input; null when unknown.</param>
/// <param name="PowerOut">Signal state at the output; null when unknown.</param>
/// <param name="Pins">Operands with their values.</param>
public sealed record NetworkElementStatus(string Id, string Kind, string Text, bool? PowerIn, bool? PowerOut,
    IReadOnlyList<NetworkPinValue> Pins);

/// <summary>Program status of one network.</summary>
/// <param name="Number">Network number, from 1.</param>
/// <param name="Language">Programming language of the network as the CPU names it.</param>
/// <param name="Executed">The network was executed in this sample; null when unknown.</param>
/// <param name="Elements">Elements of a LAD or FBD network; empty for other languages.</param>
public sealed record MonitoredNetwork(int Number, string Language, bool? Executed, IReadOnlyList<NetworkElementStatus> Elements);
