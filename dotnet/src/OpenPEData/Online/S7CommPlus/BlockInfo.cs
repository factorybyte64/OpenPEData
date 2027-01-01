namespace OpenPEData.Online.S7CommPlus;

/// <summary>A program block in the CPU as reported by Explore of the PLC program.</summary>
/// <param name="Type">Block type (OB, FB, FC, DB, …) derived from the RelId area.</param>
/// <param name="Number">Block number.</param>
/// <param name="Name">Symbolic block name.</param>
/// <param name="RelationId">Object RelId (area in the high word, number in the low word).</param>
/// <param name="ClassId">Object class id (e.g. 2574 = DB).</param>
/// <param name="Comment">Block comment, if the CPU delivered one.</param>
internal sealed record BlockInfo(string Type, int Number, string Name, uint RelationId, uint ClassId, string? Comment)
{
    /// <summary>The comment by the culture of its language.</summary>
    public IReadOnlyDictionary<string, string> Comments { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Map the RelId area (high word) to the block type. Observed values:
    /// 0x8A0E DB (class 2574), 0x8A12 FB (class 2578), 0x8A32 OB (class 2647), 0x89FD UDT (class 3932).
    /// 0x8A13 FC (class 2579).
    /// </summary>
    public static string TypeFromRelId(uint relId) => (relId >> 16) switch
    {
        0x8A0E => "DB",
        0x8A12 => "FB",
        0x8A13 => "FC",
        0x8A32 => "OB",
        0x89FD => "UDT",
        0x8A11 => "EsInfo",
        0x8A20 => "SFB",   // system/library FB (Diag_Alarm, R_TRIG, …)
        0x8A21 => "SFC",   // system/library FC (G7_RT_Plus_* of GRAPH)
        0x8A24 => "SDT",   // system data type (G7_StepPlus_V6, …)
        _ when relId >> 16 == 0 => "System",
        _ => $"area 0x{relId >> 16:X4}",
    };

    /// <summary>True for program blocks (OB/FB/FC/DB/UDT), false for system objects.</summary>
    public bool IsProgramBlock => Type is "OB" or "FB" or "FC" or "DB" or "UDT";

    public override string ToString() => $"{Type,-6} {Number,5}  {Name}";
}
