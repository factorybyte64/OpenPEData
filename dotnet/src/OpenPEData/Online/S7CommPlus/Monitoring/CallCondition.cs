using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>One caller in a call path: the calling block and the code point right after the call instruction.</summary>
internal sealed record CallFrame(WatchBlockRef Caller, uint ReturnCodePoint);

/// <summary>
/// Call environment of a watch job (TIA "Call environment": instance data block or call path), appended to the
/// block reference (attribute 2694) after the code timestamp. Reverse engineered from TIA V21 captures
///: a header, the referenced blocks with their timestamps and a small condition program
/// evaluated by the CPU against its call stack.
/// </summary>
internal static class CallCondition
{
    /// <summary>Only record when the block runs with this instance DB (single instance FB).</summary>
    public static byte[] InstanceDb(int dbNumber, ulong dbTimestamp)
    {
        var o = new List<byte> { 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x38, 0x05 };
        Ref(o, 6, dbNumber, dbTimestamp);
        // "58 12" is constant, the DB number is the literal of the compare
        var prog = new List<byte> { 0x8E, 0x48, 0x01, 0x58, 0x12, 0xF8, 0x70, 0x00, 0x01, 0x48, 0x01 };
        Lit(prog, (uint)dbNumber);
        prog.Add(0x0F);
        Program(o, prog);
        return o.ToArray();
    }

    /// <summary>Only record when the block is called along this path. <paramref name="callers"/>: the direct caller first, the OB last.</summary>
    public static byte[] CallPath(IReadOnlyList<CallFrame> callers, byte[]? header = null)
    {
        var o = new List<byte>(header ?? new byte[] { 0x01, 0x00, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00 });
        foreach (var c in callers.GroupBy(c => (c.Caller.BlockType, c.Caller.Number)).Select(g => g.First()))
            Ref(o, c.Caller.BlockType, c.Caller.Number, c.Caller.CodeTimestamp);
        var prog = new List<byte> { 0xFA, 0x28, 0x04, 0x44, 0x01, 0xF8, 0x70, 0x04, 0x04, 0x44, 0x01 };
        Lit(prog, (uint)callers.Count + 2);
        prog.Add(0x0F);
        for (int k = 0; k < callers.Count; k++)
        {
            var c = callers[k];
            prog.AddRange(new byte[] { 0xFA, 0x40, 0x44, 0x01, 0x48, 0x01, 0x4C, 0x01, 0x04 });
            Lit(prog, (uint)k + 2);
            prog.AddRange(new byte[] { 0xF8, 0x70, 0x00, 0x00, 0x44, 0x01 }); Lit(prog, (uint)c.Caller.BlockType); prog.Add(0x0F);
            prog.AddRange(new byte[] { 0xF8, 0x70, 0x00, 0x01, 0x48, 0x01 }); Lit(prog, (uint)c.Caller.Number); prog.Add(0x0F);
            prog.AddRange(new byte[] { 0xF8, 0x70, 0x00, 0x02, 0x4C, 0x01 }); Lit(prog, c.ReturnCodePoint); prog.Add(0x0F);
        }
        Program(o, prog);
        return o.ToArray();
    }

    private static void Ref(List<byte> o, int type, int number, ulong ts)
    {
        o.Add(0x03); o.Add((byte)type);
        OperandAddress.Field(o, 0x5C, (uint)number);
        o.Add(0x37);
        for (int i = 7; i >= 0; i--) o.Add((byte)(ts >> (8 * i)));
    }

    private static void Program(List<byte> o, List<byte> prog)
    {
        OperandAddress.Field(o, 0x68, (uint)prog.Count);
        o.AddRange(prog);
    }

    /// <summary>Literal: 1 and 2 as a single byte, otherwise a 0x20 field.</summary>
    private static void Lit(List<byte> o, uint v)
    {
        if (v is 1 or 2) o.Add((byte)v);
        else OperandAddress.Field(o, 0x20, v);
    }
}
