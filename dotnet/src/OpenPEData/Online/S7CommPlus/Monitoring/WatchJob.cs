using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

// Program status (TIA "Monitoring on") — the TIS watch job (class 2709), decoded from TIA Portal V21.
//
// Job definition (attribute 2693), a sequence of fields. Every field byte is a 6-bit tag plus, in the
// low 2 bits, the number of following value bytes minus one (big-endian value):
//   40 <result size>  32 06 24 44 0A 48 14          header (the 7 bytes are constant)
//   90 <stamp slot> 60 <code point>                  trigger: record at this code point
//   80 <value slot> 84 <status slot> [88 <slot 2>]   operand recorded at the preceding trigger …
//      04 <size code> [6C <length>] 05 <address>      … size and address (see OperandAddress)
// Result (attribute 2695, delivered per sample): bytes 0..7 echo the block reference's bytes 1..8,
// then the slots: a 32-bit stamp per trigger (0 = not reached, bit 31 = RLO/condition, low bits =
// sample counter), each operand's raw value and a status byte (0x0F = valid, 0 = not recorded).

/// <summary>Address of one operand inside a watch job (bytes after the 05 tag).</summary>
internal sealed record OperandAddress(byte[] Bytes, string Text)
{
    /// <summary>
    /// Canonical location "area:bitOffset" (M, I, Q, DB&lt;n&gt;, DI = own instance), independent of the job encoding.
    /// Used to compare the measuring points with the compiler's debug information (<see cref="CodePointReference"/>).
    /// </summary>
    public string? Key { get; init; }

    /// <summary>Encode a tag field: tag | (length-1), then the value big-endian in the minimal length.</summary>
    internal static void Field(List<byte> o, byte tag, uint value)
    {
        int len = value <= 0xFF ? 1 : value <= 0xFFFF ? 2 : value <= 0xFFFFFF ? 3 : 4;
        o.Add((byte)(tag | (len - 1)));
        for (int i = len - 1; i >= 0; i--) o.Add((byte)(value >> (8 * i)));
    }

    private static OperandAddress Simple(byte bitTag, byte byteTag, string area, int bitOffset, bool isBool)
    {
        var b = new List<byte>();
        if (isBool) Field(b, bitTag, (uint)bitOffset);
        else Field(b, byteTag, (uint)(bitOffset / 8));
        return new OperandAddress(b.ToArray(),
            isBool ? $"%{area}{bitOffset / 8}.{bitOffset % 8}" : $"%{area}B{bitOffset / 8}") { Key = $"{area}:{bitOffset}" };
    }

    /// <summary>Process image input (%I). <paramref name="bitOffset"/> = byte*8+bit.</summary>
    public static OperandAddress Input(int bitOffset, bool isBool) => Simple(0x64, 0x84, "I", bitOffset, isBool);
    /// <summary>Process image output (%Q).</summary>
    public static OperandAddress Output(int bitOffset, bool isBool) => Simple(0x68, 0x88, "Q", bitOffset, isBool);
    /// <summary>Bit memory (%M).</summary>
    public static OperandAddress Memory(int bitOffset, bool isBool) => Simple(0x6C, 0x8C, "M", bitOffset, isBool);

    /// <summary>
    /// Global DB by number and byte offset: <c>D0|(dbLen-1)&lt;&lt;2|(offLen-1)</c>, DB field (n&lt;&lt;2|2), offset.
    /// Bit-granular addresses (Bool not at bit 0, standard-access DBs) are not supported (null).
    /// </summary>
    public static OperandAddress? Db(int dbNumber, int bitOffset)
    {
        if (bitOffset % 8 != 0) return null;
        uint dbField = ((uint)dbNumber << 2) | 2;
        uint off = (uint)(bitOffset / 8);
        int dl = Len(dbField), ol = Len(off);
        var b = new List<byte> { (byte)(0xD0 | ((dl - 1) << 2) | (ol - 1)) };
        Put(b, dbField, dl);
        Put(b, off, ol);
        return new OperandAddress(b.ToArray(), $"DB{dbNumber}.DBB{bitOffset / 8}") { Key = $"DB{dbNumber}:{bitOffset}" };
    }

    /// <summary>Static/in/out member of the FB's own instance (also in multi-instances): F8 27 + byte offset.</summary>
    public static OperandAddress? Instance(int bitOffset)
    {
        if (bitOffset % 8 != 0) return null;
        uint off = (uint)(bitOffset / 8);
        int ol = Len(off);
        var b = new List<byte> { (byte)(0xF8 | (ol - 1)), 0x27 };
        Put(b, off, ol);
        return new OperandAddress(b.ToArray(), $"DI.DBB{bitOffset / 8}") { Key = $"DI:{bitOffset}" };
    }

    /// <summary>
    /// Operand address for one location of the compiler debug information,
    /// encoded exactly as TIA Portal V21 encodes it. Returns null for every form or variant not seen in TIA traffic
    /// (fail closed): NativeGlobal (the RLO comes with the trigger stamp), Immediate, Bools not at bit 0 of a byte in a
    /// DB or behind a pointer, Local/TsL bits, POutput, sizes other than 1/8/16/32/64/96 bits.
    /// </summary>
    /// <param name="valueType">The DebugValue's <c>type</c> (IsSimple, IsString, IsComplex). TIA requests a string's
    /// first 32 bytes at most (String[40]: <c>01 6C 20</c>) and a 96-bit complex value (DTL) whole (<c>01 6C 0C</c>);
    /// it does not watch larger complex values (structs, arrays), so they are not watched here either.</param>
    public static (OperandAddress Address, OperandSize Size)? FromDebugLocation(System.Xml.Linq.XElement loc, int bitSize,
                                                                                string? valueType = null)
    {
        string A(string n) => (string?)loc.Attribute(n) ?? "";
        int I(string n) => int.TryParse(A(n), out int v) ? v : -1;
        bool nativePointer = loc.Name.LocalName == "Native" && A("location") == "Pointer";
        OperandSize? size = (bitSize, valueType) switch
        {
            (96, _) when nativePointer => OperandSize.Pointer,
            (_, "IsString") when bitSize % 8 == 0 && bitSize >= 24 => OperandSize.OfBytes(Math.Min(bitSize / 8, 32)),
            (96, "IsComplex") => OperandSize.OfBytes(12),
            (_, "IsComplex" or "IsString") => null,
            (1, _) => OperandSize.Bool, (8, _) => OperandSize.OfBytes(1), (16, _) => OperandSize.OfBytes(2),
            (32, _) => OperandSize.OfBytes(4), (64, _) => OperandSize.LWord,
            _ => null,
        };
        if (nativePointer && bitSize != 96) return null;
        // a Bool held in an 8-bit register is requested as one byte
        if (bitSize == 1 && loc.Name.LocalName == "Native" && A("location") == "Slot8") size = OperandSize.OfBytes(1);
        if (size is not { } sz) return null;
        bool isBool = sz.IsBool;
        int bo = loc.Attribute("bitOffset") is null ? 0 : I("bitOffset");
        if (bo < 0) return null;
        var b = new List<byte>();
        string text, key;
        switch (loc.Name.LocalName)
        {
            case "Native":
            {
                int kind = A("location") switch
                {
                    "SlotBit" => 0x40, "Slot8" => 0x44, "Slot16" => 0x48, "Slot32" => 0x4C, "Slot64" => 0x50,
                    "SlotReal" => 0x54, "Pointer" => 0x58, _ => -1,
                };
                int scope = NativeScope(A("scope")), n = I("locationNumber");
                if (kind < 0 || scope < 0 || n < 0) return null;
                Field(b, (byte)kind, (uint)(4 * n + scope));
                text = $"{A("location")} {A("scope")} {n}";
                key = $"R:{A("scope")}:{A("location")}:{n}";
                break;
            }
            case "Indirect":
            {
                int ps = A("pointerScope") switch { "NativeLocal" => 2, "NativeBlock" => 3, _ => -1 };
                int p = I("pointerNumber");
                if (ps < 0 || p < 0) return null;
                int ptr = 8 * p + (A("typeSafe") == "true" ? 4 : 0) + ps;
                if (ptr > 0xFF) return null;
                if (loc.Attribute("slotNumber") is not null)
                {
                    int ss = NativeScope(A("slotScope")), sn = I("slotNumber");
                    if (ss < 0 || sn < 0 || bo != 0 || 4 * sn + ss > 0xFF) return null;
                    b.AddRange(new[] { (byte)0xE0, (byte)ptr, (byte)(4 * sn + ss) });
                    text = $"P{p} {A("pointerScope")}[slot {A("slotScope")} {sn}]";
                    key = $"P:{A("pointerScope")}:{p}:S{A("slotScope")}:{sn}";
                    break;
                }
                if (bo % 8 != 0)
                {
                    // Bool not at bit 0 (packed instance bits, e.g. CTU.Q): F0 <ptr> <bit address>
                    if (!isBool) return null;
                    int bl = Len((uint)bo);
                    b.AddRange(new[] { (byte)(0xF0 | (bl - 1)), (byte)ptr });
                    Put(b, (uint)bo, bl);
                    text = $"P{p} {A("pointerScope")}+{bo / 8}.{bo % 8}";
                    key = A("pointerScope") == "NativeBlock" && p == 4 ? $"DI:{bo}" : $"P:{A("pointerScope")}:{p}:{bo}";
                    break;
                }
                if (bo == 0) b.AddRange(new[] { (byte)0xE8, (byte)ptr });
                else
                {
                    uint off = (uint)(bo / 8);
                    int ol = Len(off);
                    b.AddRange(new[] { (byte)(0xF8 | (ol - 1)), (byte)ptr });
                    Put(b, off, ol);
                }
                text = $"P{p} {A("pointerScope")}+{bo / 8}";
                key = A("pointerScope") == "NativeBlock" && p == 4 ? $"DI:{bo}" : $"P:{A("pointerScope")}:{p}:{bo}";
                break;
            }
            case "DataBlock":
            {
                int area = A("blockArea") switch { "DB_volatile" => 2, "DB_retain" => 1, "DB_classic" => 0, _ => -1 };
                int db = I("blockNumber");
                if (area < 0 || db < 0 || (bo % 8 != 0 && !isBool)) return null;
                uint dbField = ((uint)db << 2) | (uint)area;
                int dl = Len(dbField);
                if (bo % 8 != 0)
                {
                    // Bool not at bit 0 (standard DB): C0|(dbLen-1)<<2|(bitLen-1) <db field> <bit address>
                    //
                    int bl = Len((uint)bo);
                    b.Add((byte)(0xC0 | ((dl - 1) << 2) | (bl - 1)));
                    Put(b, dbField, dl);
                    Put(b, (uint)bo, bl);
                    text = $"DB{db}.DBX{bo / 8}.{bo % 8} ({A("blockArea")})";
                    key = $"DB{db}:{bo}";
                    break;
                }
                if (bo == 0) { b.Add((byte)(0xA8 | (dl - 1))); Put(b, dbField, dl); }
                else
                {
                    uint off = (uint)(bo / 8);
                    int ol = Len(off);
                    b.Add((byte)(0xD0 | ((dl - 1) << 2) | (ol - 1)));
                    Put(b, dbField, dl);
                    Put(b, off, ol);
                }
                text = $"DB{db}.{(isBool ? "DBX" : "DBB")}{bo / 8}{(isBool ? ".0" : "")} ({A("blockArea")})";
                key = $"DB{db}:{bo}";
                break;
            }
            case "Direct":
            {
                (int bitTag, int byteTag, string name) = A("area") switch
                {
                    "Input" => (0x64, 0x84, "I"), "Output" => (0x68, 0x88, "Q"), "Memory" => (0x6C, 0x8C, "M"),
                    "PInput" => (0x70, 0x90, "PI"), "Local" => (-1, 0x98, "L"), "TsL" => (-1, 0x9C, "TsL"), _ => (-1, -1, ""),
                };
                // Local / TsL Bools: TIA uses the byte tag with the byte address when the Bool is at bit 0
                //; other bits are not seen
                bool byteBool = isBool && bitTag < 0 && byteTag >= 0 && bo % 8 == 0;
                if (!byteBool && (isBool ? bitTag < 0 : byteTag < 0 || bo % 8 != 0)) return null;
                if (isBool && !byteBool) Field(b, (byte)bitTag, (uint)bo); else Field(b, (byte)byteTag, (uint)(bo / 8));
                text = isBool ? $"%{name}{bo / 8}.{bo % 8}" : $"%{name}B{bo / 8}";
                key = $"{name}:{bo}";
                break;
            }
            case "Tis":
            {
                int t = A("area") switch { "Timer" => 0x1E, "Counter" => 0x1F, _ => -1 };
                var imm = loc.Elements().FirstOrDefault(e => e.Name.LocalName == "Immediate");
                if (t < 0 || imm is null || !uint.TryParse((string?)imm.Attribute("value"), out uint nr) || bitSize != 16) return null;
                b.Add((byte)t);
                Field(b, 0x20, nr);
                text = $"%{(t == 0x1E ? "T" : "C")}{nr}";
                key = text.TrimStart('%');
                break;
            }
            default:
                return null;
        }
        return (new OperandAddress(b.ToArray(), text) { Key = key }, sz);
    }

    private static int NativeScope(string scope) => scope switch { "NativeLocal" => 1, "NativeBlock" => 2, "NativeCall" => 3, _ => -1 };

    private static int Len(uint v) => v <= 0xFF ? 1 : v <= 0xFFFF ? 2 : v <= 0xFFFFFF ? 3 : 4;
    private static void Put(List<byte> o, uint v, int len)
    {
        for (int i = len - 1; i >= 0; i--) o.Add((byte)(v >> (8 * i)));
    }
}

/// <summary>Size of an operand value: Bool (bit 0 of the addressed byte) or n bytes.</summary>
internal readonly record struct OperandSize(int Bytes, bool IsBool)
{
    public static readonly OperandSize Bool = new(1, true);
    public static OperandSize OfBytes(int n) => new(n, false);
    /// <summary>8 bytes with TIA's size code 04 (<see cref="OfBytes"/>(8) keeps the older 01 6C 08 form).</summary>
    public static readonly OperandSize LWord = new(8, false) { Code = 0x04 };
    /// <summary>96-bit Native Pointer register, size code 05.</summary>
    public static readonly OperandSize Pointer = new(12, false) { Code = 0x05 };

    /// <summary>Size code as TIA sends it for 64/96-bit values; null = the code derived from <see cref="Bytes"/>.</summary>
    public byte? Code { get; init; }

    internal void Encode(List<byte> o)
    {
        o.Add(0x04);
        if (Code is { } c) { o.Add(c); return; }
        if (IsBool) { o.Add(0x00); return; }
        switch (Bytes)
        {
            case 1: o.Add(0x01); break;
            case 2: o.Add(0x02); break;
            case 4: o.Add(0x03); break;
            default: o.Add(0x01); OperandAddress.Field(o, 0x6C, (uint)Bytes); break;   // n bytes (strings, 64-bit)
        }
    }

    internal bool NeedsSlot2 => Code is null && !IsBool && Bytes is not (1 or 2 or 4);
}

/// <summary>Reference to the monitored block (attribute 2694): type, number and code timestamp (attr 2453).</summary>
internal sealed record WatchBlockRef(int BlockType, int Number, ulong CodeTimestamp)
{
    /// <summary>Optional call environment appended after the timestamp (see <see cref="CallCondition"/>).</summary>
    public byte[]? Condition { get; init; }

    /// <summary>S7-1200: TIA V21 sends the reference without the <c>37 &lt;timestamp&gt;</c> field (1211C
    /// V4.7: <c>10 06 00 00 &lt;job&gt; &lt;tag 4&gt; 31 06 03 &lt;type&gt; 5C &lt;nr&gt;</c>).</summary>
    public bool OmitTimestamp { get; init; }

    public const int Ob = 1, Fc = 2, Fb = 3;

    public static int TypeCode(string type) => type.ToUpperInvariant() switch
    {
        "OB" => Ob, "FC" => Fc, "FB" => Fb,
        _ => throw new ArgumentException($"Block type {type} cannot be monitored (only OB/FC/FB)."),
    };

    /// <summary>10 06 00 00 &lt;job&gt; &lt;tag 4&gt; 31 06 03 &lt;type&gt; 5C &lt;nr&gt; 37 &lt;timestamp 8&gt;</summary>
    public byte[] Encode(byte jobNumber, uint tag)
    {
        var o = new List<byte> { 0x10, 0x06, 0x00, 0x00, jobNumber,
            (byte)(tag >> 24), (byte)(tag >> 16), (byte)(tag >> 8), (byte)tag, 0x31, 0x06, 0x03, (byte)BlockType };
        OperandAddress.Field(o, 0x5C, (uint)Number);
        if (!OmitTimestamp)
        {
            o.Add(0x37);
            for (int i = 7; i >= 0; i--) o.Add((byte)(CodeTimestamp >> (8 * i)));
        }
        if (Condition is not null) o.AddRange(Condition);
        return o.ToArray();
    }
}

/// <summary>One operand placed in a job: where its value and status land in the result.</summary>
internal sealed record WatchOperandSlot(int Index, int TriggerIndex, OperandAddress Address, OperandSize Size,
    int ValueSlot, int StatusSlot, int Slot2, object? Tag);

/// <summary>One trigger (code point) placed in a job.</summary>
internal sealed record WatchTriggerSlot(int Index, uint CodePoint, int StampSlot, object? Tag);

/// <summary>Builds a watch job definition (attribute 2693) and its result layout.</summary>
internal sealed class WatchJobBuilder
{
    private const int FirstSlot = 0x68;
    private static readonly byte[] HeaderTail = { 0x32, 0x06, 0x24, 0x44, 0x0A, 0x48, 0x14 };

    private readonly List<(uint cp, object? tag, List<(OperandAddress a, OperandSize s, object? tag)> ops)> _triggers = new();

    public int TriggerCount => _triggers.Count;

    /// <summary>
    /// Optional data block named in the job header (TIA does this for GRAPH: <c>32 06 0B 06 5C &lt;db&gt; 37
    /// &lt;ts 8&gt; 24 44 0A 48 14</c>, ts = DB attribute 7733); without it a GRAPH job is rejected with 0x…8103.
    /// </summary>
    public (int Number, ulong Timestamp)? HeaderDb { get; set; }

    /// <summary>
    /// Lay the result out exactly like TIA V21: status bytes start on an even slot and the result size
    /// is even. Off by default so the jobs verified on real CPUs before keep their layout.
    /// </summary>
    public bool TiaLayout { get; set; }

    /// <summary>Add a trigger; operands added afterwards are recorded at this code point.</summary>
    public int AddTrigger(uint codePoint, object? tag = null)
    {
        _triggers.Add((codePoint, tag, new()));
        return _triggers.Count - 1;
    }

    public void AddOperand(int trigger, OperandAddress address, OperandSize size, object? tag = null) =>
        _triggers[trigger].ops.Add((address, size, tag));

    public WatchJobLayout Build()
    {
        // slots: stamps, then values (4-byte, 2-byte, n-byte, 1-byte), then slot-2 words, then status bytes
        var triggers = new List<WatchTriggerSlot>();
        int pos = FirstSlot;
        for (int i = 0; i < _triggers.Count; i++)
        {
            triggers.Add(new WatchTriggerSlot(i, _triggers[i].cp, pos, _triggers[i].tag));
            pos += 4;
        }
        var flat = new List<(int trig, OperandAddress a, OperandSize s, object? tag)>();
        for (int i = 0; i < _triggers.Count; i++)
            foreach (var (a, s, tag) in _triggers[i].ops) flat.Add((i, a, s, tag));

        var valueSlot = new int[flat.Count];
        // TIA: 64-bit values first on an 8-byte boundary, then 96-bit pointers, then 4/2/n/1 bytes.
        // Only the TIA size codes (OperandSize.Code) take the first ranks; jobs without them keep their verified layout.
        int Rank(OperandSize s) => s.Code == 0x04 ? -2 : s.Code == 0x05 ? -1 : s.IsBool || s.Bytes == 1 ? 3 : s.Bytes == 4 ? 0 : s.Bytes == 2 ? 1 : 2;
        if (flat.Any(f => f.s.Code is not null)) pos = (pos + 7) & ~7;
        var valueOrder = Enumerable.Range(0, flat.Count).OrderBy(i => Rank(flat[i].s)).ThenBy(i => i).ToList();
        foreach (int i in valueOrder)
        {
            valueSlot[i] = pos;
            pos += flat[i].s.Bytes;
        }
        var slot2 = new int[flat.Count];
        for (int i = 0; i < flat.Count; i++)
            if (flat[i].s.NeedsSlot2) { slot2[i] = pos; pos += 2; } else slot2[i] = -1;
        // TIA: status bytes start on a 4-byte boundary, in the order of the value slots
        if (TiaLayout) pos = (pos + 3) & ~3;
        var statusSlot = new int[flat.Count];
        foreach (int i in TiaLayout ? valueOrder : Enumerable.Range(0, flat.Count)) statusSlot[i] = pos++;
        int size = TiaLayout ? (pos + 1) & ~1 : pos;

        var o = new List<byte>();
        OperandAddress.Field(o, 0x40, (uint)size);
        if (HeaderDb is { } hd)
        {
            o.AddRange(new byte[] { 0x32, 0x06, 0x0B, 0x06 });
            OperandAddress.Field(o, 0x5C, (uint)hd.Number);
            o.Add(0x37);
            for (int i = 7; i >= 0; i--) o.Add((byte)(hd.Timestamp >> (8 * i)));
            o.AddRange(HeaderTail.Skip(2));
        }
        else o.AddRange(HeaderTail);
        var operands = new List<WatchOperandSlot>();
        int k = 0;
        for (int t = 0; t < _triggers.Count; t++)
        {
            OperandAddress.Field(o, 0x90, (uint)triggers[t].StampSlot);
            OperandAddress.Field(o, 0x60, _triggers[t].cp);
            foreach (var (a, s, tag) in _triggers[t].ops)
            {
                OperandAddress.Field(o, 0x80, (uint)valueSlot[k]);
                OperandAddress.Field(o, 0x84, (uint)statusSlot[k]);
                if (slot2[k] >= 0) OperandAddress.Field(o, 0x88, (uint)slot2[k]);
                s.Encode(o);
                o.Add(0x05);
                o.AddRange(a.Bytes);
                operands.Add(new WatchOperandSlot(k, t, a, s, valueSlot[k], statusSlot[k], slot2[k], tag));
                k++;
            }
        }
        return new WatchJobLayout(o.ToArray(), size, triggers, operands);
    }
}

internal sealed record WatchJobLayout(byte[] Definition, int ResultSize,
    IReadOnlyList<WatchTriggerSlot> Triggers, IReadOnlyList<WatchOperandSlot> Operands);

/// <summary>State of a code point in one sample.</summary>
/// <param name="Executed">Reached in the sampled cycle.</param>
/// <param name="Rlo">Bit 31 of the stamp: RLO / condition result at this point.</param>
/// <param name="Counter">Global sequence number of the last pass (execution order); points not reached
/// in the sampled cycle keep the number of an earlier pass (0 = never reached since the job started).</param>
internal readonly record struct TriggerState(bool Executed, bool Rlo, uint Counter);

/// <summary>Value of an operand in one sample.</summary>
internal sealed record OperandValue(WatchOperandSlot Slot, byte[] Raw, byte Status)
{
    public bool IsValid => Status == 0x0F;
    public bool? AsBool => IsValid ? (Raw[0] & 1) != 0 : null;

    public long? AsSigned => !IsValid ? null : Raw.Length switch
    {
        1 => (sbyte)Raw[0],
        2 => (short)((Raw[0] << 8) | Raw[1]),
        4 => (int)((uint)Raw[0] << 24 | (uint)Raw[1] << 16 | (uint)Raw[2] << 8 | Raw[3]),
        8 => (long)BitConverter.ToUInt64(Raw),   // n-byte reads return memory order: little-endian (verified with LReal)
        _ => null,
    };
}

/// <summary>One decoded sample of a watch job.</summary>
internal sealed record WatchSample(byte[] Raw, IReadOnlyList<TriggerState> Triggers, IReadOnlyList<OperandValue> Operands)
{
    /// <summary>
    /// False for a result the CPU delivers before the job has recorded: everything after the echo is zero. It says
    /// nothing about the block. A recorded result without a point that was reached has a header that is not zero.
    /// </summary>
    public static bool IsRecorded(ReadOnlySpan<byte> blob) => blob.Length > 8 && blob[8..].ContainsAnyExcept((byte)0);

    public static WatchSample Parse(WatchJobLayout layout, byte[] blob)
    {
        if (blob.Length < layout.ResultSize)
            throw new InvalidDataException($"watch result has {blob.Length} bytes, expected {layout.ResultSize}");
        uint U32(int p) => (uint)blob[p] << 24 | (uint)blob[p + 1] << 16 | (uint)blob[p + 2] << 8 | blob[p + 3];
        // The stamps number the passes in execution order. Points reached in this sample form the newest
        // run; anything older than (newest - number of triggers) is from an earlier cycle.
        var raw = layout.Triggers.Select(s => U32(s.StampSlot)).ToList();
        uint newest = raw.Count == 0 ? 0 : raw.Max(r => r & 0x7FFFFFFFu);
        long oldest = (long)newest - raw.Count + 1;
        var t = raw.Select(r => new TriggerState((r & 0x7FFFFFFFu) != 0 && (r & 0x7FFFFFFFu) >= oldest,
                                                 (r & 0x80000000u) != 0, r & 0x7FFFFFFFu)).ToList();
        var v = layout.Operands.Select(s => new OperandValue(s, blob.AsSpan(s.ValueSlot, s.Size.Bytes).ToArray(),
            blob[s.StatusSlot])).ToList();
        return new WatchSample(blob, t, v);
    }
}
