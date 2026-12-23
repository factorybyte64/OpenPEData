namespace OpenPEData.Online.S7CommPlus.Protocol;

/// <summary>Answer to GetMultiVariables: values and error codes by item number (1-based, order of the request).</summary>
internal sealed record MultiVariablesResponse(ulong ReturnValue, Dictionary<uint, PValue> Values, Dictionary<uint, ulong> Errors)
{
    public static MultiVariablesResponse Parse(byte[] pdu)
    {
        var r = new S7Reader(pdu);
        r.ReadByte();                   // opcode
        r.ReadUInt16();                 // reserved1
        ushort func = r.ReadUInt16();
        r.ReadUInt16();                 // reserved2
        r.ReadUInt16();                 // sequence number, checked by the session
        r.ReadByte();                   // transport flags
        if (func != S7Func.GetMultiVariables)
            throw new IOException($"Unexpected GetMultiVariables response func=0x{func:X4}");
        ulong returnValue = r.ReadVlqU64();
        var values = new Dictionary<uint, PValue>();
        for (uint item = r.ReadVlqU32(); item > 0; item = r.ReadVlqU32())
            values[item] = PValue.Deserialize(r);
        var errors = new Dictionary<uint, ulong>();
        if (returnValue != 0)           // 0: every item was read
            for (uint item = r.ReadVlqU32(); item > 0; item = r.ReadVlqU32())
                errors[item] = r.ReadVlqU64();
        return new MultiVariablesResponse(returnValue, values, errors);
    }

    /// <summary>The error code of an item, or null if it was read. An item can be in both lists (a missing data block
    /// gives an empty value and an error), so the error counts.</summary>
    public ulong? ErrorOf(uint item) =>
        Errors.TryGetValue(item, out ulong error) ? error : Values.ContainsKey(item) ? null : ReturnValue;
}
