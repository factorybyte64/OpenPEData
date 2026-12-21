using System.Globalization;
using OpenPEData.Blocks.Mc7;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>What is known about the block whose calls are read: the declarations of the blocks it calls and where its
/// own variables lie.</summary>
internal sealed class CallContext
{
    /// <summary>The declaration of a block by its name, e.g. FC 1, FB 5, SFC 20.</summary>
    public required Func<string, List<DeclaredSection>?> DeclarationOf { get; init; }
    /// <summary>The temporary variables of the calling block.</summary>
    public IReadOnlyList<PlacedVariable> Locals { get; init; } = [];
    /// <summary>The variables of the instance of the calling function block.</summary>
    public IReadOnlyList<PlacedVariable> Instance { get; init; } = [];
    /// <summary>The declaration of the calling block.</summary>
    public IReadOnlyList<DeclaredSection> Own { get; init; } = [];
}

/// <summary>Reads a block call back from the statements the compiler made of it. The compiler frames the statements of a
/// call with BLD statements: in between it copies actual parameters to and from the local data or the instance, and for
/// a function it lists a pointer per parameter behind the call.</summary>
internal static class BlockCalls
{
    /// <summary>The statements with every call that could be read written as CALL and one line per parameter; the
    /// other statements stay as they are.</summary>
    /// <param name="named">The statements with the names of the variables.</param>
    /// <param name="plain">The same statements with addresses only.</param>
    public static List<Mc7Statement> Fold(IReadOnlyList<Mc7Statement> named, IReadOnlyList<Mc7Statement> plain, CallContext context)
    {
        var result = new List<Mc7Statement>(named.Count);
        for (var i = 0; i < named.Count; i++)
        {
            if (plain.Count == named.Count && plain[i].Operation == "BLD" && int.TryParse(plain[i].Operand, out var kind))
            {
                // BLD 11 stands inside a call, in front of the pointers the compiler builds for a copy
                var end = i + 1;
                while (end < plain.Count && !(plain[end].Operation == "BLD" && plain[end].Operand != "11"))
                    end++;
                if (end < plain.Count && plain[end].Operand == (kind + 1).ToString(CultureInfo.InvariantCulture)
                    && new Frame(named, plain, i, end, context).Read() is { } call)
                {
                    result.AddRange(call);
                    i = end;
                    continue;
                }
            }
            result.Add(named[i]);
        }
        return result;
    }

    /// <summary>An address as the statements write it: I 0.0, MW 10, LD 4, DIW [AR2,P#2.0].</summary>
    private readonly record struct Address(string Area, int Bits, int Bit, bool Relative);

    private static readonly HashSet<string> Areas = new(StringComparer.Ordinal)
    {
        "I", "Q", "M", "L", "DBX", "DIX",
        "IB", "IW", "ID", "QB", "QW", "QD", "MB", "MW", "MD", "LB", "LW", "LD",
        "DBB", "DBW", "DBD", "DIB", "DIW", "DID", "PIB", "PIW", "PID", "PQB", "PQW", "PQD",
    };

    private static Address? Parse(string operand)
    {
        var space = operand.IndexOf(' ');
        if (space < 1 || !Areas.Contains(operand[..space]))
            return null;
        var name = operand[..space];
        var rest = operand[(space + 1)..];
        var relative = rest.StartsWith("[AR2,P#", StringComparison.Ordinal) && rest.EndsWith(']');
        if (relative)
            rest = rest[7..^1];
        var bits = name is "I" or "Q" or "M" or "L" or "DBX" or "DIX" ? 1 : name[^1] switch { 'B' => 8, 'W' => 16, _ => 32 };
        var area = bits == 1 ? name.TrimEnd('X') : name[..^1];
        var dot = rest.IndexOf('.');
        if (dot < 0)
            return !relative && bits > 1 && int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                ? new Address(area, bits, at * 8, false)
                : null;
        if (bits > 1 && !relative
            || !int.TryParse(rest.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var @byte)
            || !int.TryParse(rest.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var bit) || bit > 7)
            return null;
        return new Address(area, bits, @byte * 8 + bit, relative);
    }

    private static string N(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The name of the variable at an address; bits 0 looks for a variable that is more than one value, a
    /// negative number for any variable, the outermost first.</summary>
    private static string? NameAt(IReadOnlyList<PlacedVariable> variables, int bit, int bits)
    {
        foreach (var v in variables)
            if (v.BitAddress == bit && (v.Bits == bits || bits < 0))
                return v.Path;
        return null;
    }

    /// <summary>A constant starts with a digit, a sign, a quote or a prefix that ends with #: W#16#FF, P#M 10.0.</summary>
    private static bool IsConstant(string operand)
    {
        if (operand.Length == 0)
            return false;
        if (char.IsAsciiDigit(operand[0]) || operand[0] is '-' or '\'')
            return true;
        var hash = operand.IndexOf('#');
        var space = operand.IndexOf(' ');
        return hash > 0 && (space < 0 || hash < space);
    }

    private static readonly string[] AnyTypes =
    [
        "NIL", "BOOL", "BYTE", "CHAR", "WORD", "INT", "DWORD", "DINT", "REAL", "DATE", "TIME_OF_DAY", "TIME", "S5TIME",
        "", "DATE_AND_TIME", "", "", "", "", "STRING",
    ];

    /// <summary>The statements of one call, between its two BLD statements.</summary>
    private sealed class Frame(IReadOnlyList<Mc7Statement> named, IReadOnlyList<Mc7Statement> plain, int begin, int end, CallContext context)
    {
        private readonly bool[] _used = new bool[plain.Count];
        /// <summary>The statement that opens the instance data block; in front of an access to another data block the
        /// compiler opens that block with the same register and the instance again behind it.</summary>
        private string _instance = "";

        /// <summary>DB5.DBW 2 for an access the compiler wrote as DIW 2 with data block 5 opened as instance.</summary>
        private string? Other(int open, int access) =>
            _instance.Length > 0 && Is(open, "OPN") && plain[open].Operand.StartsWith("DI ", StringComparison.Ordinal) && plain[open].Operand != _instance
            && Parse(plain[access].Operand) is { Area: "DI", Relative: false }
                ? "DB" + plain[open].Operand[3..] + ".DB" + plain[access].Operand[2..]
                : null;

        private bool Is(int i, string operation, string? operand = null) =>
            i > begin && i < end && !_used[i] && plain[i].Operation == operation && (operand is null || plain[i].Operand == operand);

        private bool Take(int i, string operation, string? operand = null)
        {
            if (!Is(i, operation, operand))
                return false;
            _used[i] = true;
            return true;
        }

        public List<Mc7Statement>? Read()
        {
            // a jump into the statements of the call: they are no call any more
            for (var i = begin + 1; i <= end; i++)
                if (named[i].Label.Length > 0)
                    return null;
            var calls = Enumerable.Range(begin + 1, end - begin - 1).Where(i => plain[i].Operation is "UC" or "CC").ToList();
            // a structure is handed to a function block as a copy: SFC 20 copies it into the instance and out of it
            var copies = calls.Count > 1 ? calls.Where(i => plain[i].Operand == "SFC 20").ToList() : [];
            if (calls.Count - copies.Count != 1)
                return null;
            var call = calls.Single(i => !copies.Contains(i));
            _used[call] = true;
            for (var i = begin + 1; i < end; i++)
                if (plain[i] is { Operation: "BLD", Operand: "11" })
                    _used[i] = true;
            var from = begin + 1;
            foreach (var copy in copies)
            {
                if (!Copy(from, copy))
                    return null;
                from = copy + 1;
            }
            var callee = plain[call].Operand;
            if (context.DeclarationOf(callee) is not { } declaration)
                return null;
            // the result of logic operation is kept in a bit of the local data
            if (Is(begin + 1, "=") && Parse(plain[begin + 1].Operand) is { Area: "L", Bits: 1 })
                _used[begin + 1] = true;

            string head;
            List<(string Name, string Actual)>? parameters;
            if (callee.StartsWith("FC ", StringComparison.Ordinal) || callee.StartsWith("SFC ", StringComparison.Ordinal))
            {
                head = callee;
                parameters = Function(call, declaration);
            }
            else if (callee.StartsWith("FB ", StringComparison.Ordinal) || callee.StartsWith("SFB ", StringComparison.Ordinal))
                parameters = FunctionBlock(call, callee, declaration, out head);
            else
                return null;
            if (parameters is null)
                return null;
            for (var i = begin + 1; i < end; i++)
                if (!_used[i])
                    return null;

            var offset = plain[begin].Offset;
            var lines = new List<Mc7Statement>(parameters.Count + 1)
            {
                new()
                {
                    Offset = offset,
                    Length = plain[end].Offset + plain[end].Length - offset,
                    Label = named[begin].Label,
                    Operation = "CALL",
                    Operand = head,
                },
            };
            foreach (var (name, actual) in parameters)
                lines.Add(new Mc7Statement { Offset = offset, Operand = $"{name} := {actual}" });
            return lines;
        }

        // ---- what is loaded and where it is stored ----------------------------------------------------------------------

        /// <summary>The address or constant a statement loads or checks, as the editor writes it. A statement that opens
        /// a data block in front of it belongs to it: DB1.DBW 0.</summary>
        private string? Source(int i, string type, out int first)
        {
            first = i;
            if (i <= begin || _used[i])
                return null;
            var s = plain[i];
            if (s.Operation == "SET" || s.Operation == "CLR")
                return type == "BOOL" ? (s.Operation == "SET" ? "TRUE" : "FALSE") : null;
            if (s.Operation != (type == "BOOL" ? "A" : "L"))
                return null;
            if (IsConstant(s.Operand))
                return Mc7Decoder.TryNumber(s.Operand, out var value) && Mc7Decoder.Constant(type, value) is { } constant ? constant : s.Operand;
            var text = Variable(i);
            if (text is null)
                return null;
            if (Parse(s.Operand) is { Area: "DB", Relative: false } && Is(i - 1, "OPN") && plain[i - 1].Operand.StartsWith("DB ", StringComparison.Ordinal))
            {
                first = i - 1;
                return "DB" + plain[i - 1].Operand[3..] + "." + text;
            }
            return text;
        }

        /// <summary>The operand of a statement with the name of the variable. Between the statements of the call of a
        /// function block the instance of the calling block is reached by the data block register.</summary>
        private string? Variable(int i)
        {
            if (Parse(plain[i].Operand) is { Area: "DB", Relative: true } own)
                return NameAt(context.Instance, own.Bit, own.Bits) is { } name ? "#" + name : null;
            return named[i].Operand.Length > 0 ? named[i].Operand : null;
        }

        /// <summary>Marks the statements that load a value and store it at an address; returns what is loaded.</summary>
        private string? Stored(int store, string type)
        {
            if (Is(store - 1, "OPN", _instance) && _instance.Length > 0 && Is(store - 2, type == "BOOL" ? "A" : "L") && Other(store - 3, store - 2) is { } other)
            {
                for (var i = store - 3; i <= store; i++)
                    _used[i] = true;
                return other;
            }
            if (Source(store - 1, type, out var first) is not { } source)
                return null;
            for (var i = first; i <= store; i++)
                _used[i] = true;
            return source;
        }

        /// <summary>Marks the statements that load from an address and store the value; returns where it is stored.</summary>
        private string? Fetched(int load, string type)
        {
            if (_instance.Length > 0 && Is(load + 2, type == "BOOL" ? "=" : "T") && Is(load + 3, "OPN", _instance) && Other(load + 1, load + 2) is { } other)
            {
                for (var i = load; i <= load + 3; i++)
                    _used[i] = true;
                return other;
            }
            var store = load + 1;
            var opened = Is(store, "OPN") && plain[store].Operand.StartsWith("DB ", StringComparison.Ordinal);
            if (opened)
                store++;
            if (!Is(store, type == "BOOL" ? "=" : "T") || Variable(store) is not { } target)
                return null;
            if (opened)
            {
                if (Parse(plain[store].Operand) is not { Area: "DB", Relative: false })
                    return null;
                target = "DB" + plain[store - 1].Operand[3..] + "." + target;
            }
            for (var i = load; i <= store; i++)
                _used[i] = true;
            return target;
        }

        private int Find(int from, int to, Func<Mc7Statement, bool> match)
        {
            for (var i = from; i < to; i++)
                if (!_used[i] && match(plain[i]))
                    return i;
            return -1;
        }

        /// <summary>The value a statement stores at an address of the area: the constant of the statement in front of it.</summary>
        private string? ConstantAt(int from, int to, string area, int bit, int bits, bool relative)
        {
            var store = Find(from, to, s => s.Operation == "T" && Parse(s.Operand) is { } a && a.Area == area && a.Bit == bit && a.Bits == bits && a.Relative == relative);
            if (store < 0 || !Is(store - 1, "L") || !IsConstant(plain[store - 1].Operand))
                return null;
            _used[store] = _used[store - 1] = true;
            return plain[store - 1].Operand;
        }

        /// <summary>A pointer the compiler builds: the number of a data block and the address in it. A pointer into the
        /// local data is the variable that lies there.</summary>
        private string? PointerAt(int from, int to, string area, int bit, bool relative, out string pointer, out int block)
        {
            pointer = "";
            block = 0;
            if (OwnInstanceAt(from, to, area, bit, relative) is { } own)
                return own;
            if (ConstantAt(from, to, area, bit, 16, relative) is not { } number || !Mc7Decoder.TryNumber(number, out var db)
                || ConstantAt(from, to, area, bit + 16, 32, relative) is not { } address || !address.StartsWith("P#", StringComparison.Ordinal))
                return null;
            pointer = address;
            block = (int)db;
            if (address.StartsWith("P#V ", StringComparison.Ordinal) || address.StartsWith("P#L ", StringComparison.Ordinal))
                return PointerBit(address[4..]) is { } local && NameAt(context.Locals, local, -1) is { } name ? "#" + name : null;
            return block > 0 && address.StartsWith("P#DBX ", StringComparison.Ordinal) ? $"P#DB{N(block)}.{address[2..]}" : address;
        }

        private int StoreAt(int from, int to, string area, int bit, int bits, bool relative) =>
            Find(from, to, s => s.Operation == "T" && Parse(s.Operand) is { } a && a.Area == area && a.Bit == bit && a.Bits == bits && a.Relative == relative);

        /// <summary>A pointer to a variable of the instance of the calling function block: the number of the instance
        /// data block and the address register, moved to the variable.</summary>
        private string? OwnInstanceAt(int from, int to, string area, int bit, bool relative)
        {
            var number = StoreAt(from, to, area, bit, 16, relative);
            var pointer = StoreAt(from, to, area, bit + 16, 32, relative);
            // behind the exchange of the data block registers the instance is open with both of them
            if (number < 0 || pointer < 0 || !(Is(number - 1, "L", "DINO") || Is(number - 1, "L", "DBNO")))
                return null;
            int first, offset = 0;
            if (Is(pointer - 1, "LAR2") && Is(pointer - 2, "TAR2", "") && Is(pointer - 3, "+AR2") && plain[pointer - 3].Operand.StartsWith("P#", StringComparison.Ordinal)
                && PointerBit(plain[pointer - 3].Operand[2..]) is { } moved)
            {
                first = pointer - 3;
                offset = moved;
            }
            else if (Is(pointer - 1, "TAR2", ""))
                first = pointer - 1;
            else
                return null;
            if (NameAt(context.Instance, offset, -1) is not { } name)
                return null;
            for (var i = first; i <= pointer; i++)
                _used[i] = true;
            _used[number] = _used[number - 1] = true;
            return "#" + name;
        }

        /// <summary>An ANY pointer copied from a temporary variable of the calling block: two double words and a word.</summary>
        private string? CopiedAt(int from, int to, int bit, bool relative)
        {
            int[] stores = [StoreAt(from, to, "DI", bit, 32, relative), StoreAt(from, to, "DI", bit + 32, 32, relative), StoreAt(from, to, "DI", bit + 64, 16, relative)];
            if (stores.Any(s => s < 0 || !Is(s - 1, "L")) || Parse(plain[stores[0] - 1].Operand) is not { Area: "L", Bits: 32, Relative: false } source
                || Parse(plain[stores[1] - 1].Operand) != source with { Bit = source.Bit + 32 }
                || Parse(plain[stores[2] - 1].Operand) != source with { Bit = source.Bit + 64, Bits = 16 }
                || NameAt(context.Locals, source.Bit, 0) is not { } name)
                return null;
            foreach (var s in stores)
                _used[s] = _used[s - 1] = true;
            return "#" + name;
        }

        private static int? PointerBit(string text)
        {
            var dot = text.IndexOf('.');
            return dot > 0 && int.TryParse(text.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var @byte)
                && int.TryParse(text.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var bit)
                ? @byte * 8 + bit
                : null;
        }

        /// <summary>An ANY pointer the compiler builds: type, number of elements, data block, address.</summary>
        private string? AnyAt(int from, int to, string area, int bit, bool relative)
        {
            if (ConstantAt(from, to, area, bit, 16, relative) is not { } head || !Mc7Decoder.TryNumber(head, out var syntax) || syntax >> 8 != 0x10
                || ConstantAt(from, to, area, bit + 16, 16, relative) is not { } repeat || !Mc7Decoder.TryNumber(repeat, out var count)
                || PointerAt(from, to, area, bit + 32, relative, out var pointer, out var block) is not { } address)
                return null;
            if (address.StartsWith('#'))
                return address;
            var type = (int)(syntax & 0xFF);
            var typeName = type < AnyTypes.Length ? AnyTypes[type] : "";
            if (typeName.Length == 0)
                return null;
            // one bit, byte, word or double word is written as its address; the type is the one of its symbol
            var space = pointer.IndexOf(' ');
            if (count == 1 && type is >= 1 and <= 0xC && space > 2 && PointerBit(pointer[(space + 1)..]) is { } at && (type == 1 || at % 8 == 0))
            {
                var areaName = pointer[2..space] is "DBX" ? "DB" : pointer[2..space];
                if (areaName is "I" or "Q" or "M" or "DB" && (areaName != "DB" || block > 0))
                {
                    var size = type switch { 1 => areaName == "DB" ? "X" : "", 2 or 3 => "B", 4 or 5 or 9 or 0xC => "W", _ => "D" };
                    return (areaName == "DB" ? $"DB{N(block)}.DB" : areaName) + size + " " + (type == 1 ? $"{N(at / 8)}.{at % 8}" : N(at / 8));
                }
            }
            return $"{address} {typeName} {N(count)}";
        }

        // ---- copies of structures ----------------------------------------------------------------------------------------

        /// <summary>What is copied into the instance of the called block, by the address in the instance of the calling
        /// block, and what is copied out of it.</summary>
        private readonly Dictionary<int, string> _copiedIn = [], _copiedOut = [];

        /// <summary>One call of SFC 20: source and destination are ANY pointers the compiler built in the local data.</summary>
        private bool Copy(int from, int copy)
        {
            var pointers = named[copy].Pointers;
            if (pointers.Count != 3 || pointers[0] >> 24 != 0x87 || pointers[2] >> 24 != 0x87)
                return false;
            _used[copy] = true;
            if (!Block(from, copy, (int)(pointers[0] & 0xFFFFFF), out var sourceAt, out var source)
                || !Block(from, copy, (int)(pointers[2] & 0xFFFFFF), out var targetAt, out var target))
                return false;
            if (targetAt >= 0 && source is not null)
                return _copiedIn.TryAdd(targetAt, source);
            return sourceAt >= 0 && target is not null && _copiedOut.TryAdd(sourceAt, target);
        }

        /// <summary>An ANY pointer in the local data: to a place in the instance of the calling block (at), or to
        /// something else (text).</summary>
        private bool Block(int from, int to, int bit, out int at, out string? text)
        {
            at = -1;
            text = null;
            var number = StoreAt(from, to, "L", bit + 32, 16, false);
            var pointer = StoreAt(from, to, "L", bit + 48, 32, false);
            if (number < 0 || pointer < 0 || !Is(number - 1, "L", "DINO"))
            {
                text = AnyAt(from, to, "L", bit, false) is { } any ? Symbolic(any) : null;
                return text is not null;
            }
            if (ConstantAt(from, to, "L", bit, 16, false) is null || ConstantAt(from, to, "L", bit + 16, 16, false) is null)
                return false;
            int first;
            if (Is(pointer - 1, "LAR2") && Is(pointer - 2, "TAR2", "") && Is(pointer - 3, "+AR2") && plain[pointer - 3].Operand.StartsWith("P#", StringComparison.Ordinal)
                && PointerBit(plain[pointer - 3].Operand[2..]) is { } moved)
            {
                first = pointer - 3;
                at = moved;
            }
            else if (Is(pointer - 1, "TAR2", ""))
            {
                first = pointer - 1;
                at = 0;
            }
            else
                return false;
            for (var i = first; i <= pointer; i++)
                _used[i] = true;
            _used[number] = _used[number - 1] = true;
            return true;
        }

        /// <summary>P#DB5.DBX 8.0 as the variable of the data block that lies there and has this type.</summary>
        private string Symbolic(string pointer, string type)
        {
            var parts = pointer.Split(' ');
            if (parts.Length != 2 || !parts[0].StartsWith("P#DB", StringComparison.Ordinal) || !parts[0].EndsWith(".DBX", StringComparison.Ordinal)
                || !int.TryParse(parts[0].AsSpan(4, parts[0].Length - 8), NumberStyles.None, CultureInfo.InvariantCulture, out var db)
                || PointerBit(parts[1]) is not { } bit || context.DeclarationOf("DB " + N(db)) is not { } declaration)
                return pointer;
            var layout = new DeclarationLayout(context.DeclarationOf);
            layout.Place(declaration.Where(s => s.Name != "TEMP"));
            var found = layout.Placed.Where(v => v.BitAddress == bit && v.Bits == 0 && v.Type == type).Select(v => v.Path).ToList();
            return found.Count == 1 ? $"DB{N(db)}.{found[0]}" : pointer;
        }

        /// <summary>P#DB5.DBX 8.0 BYTE 6 as the variable of the data block that lies there and has this size.</summary>
        private string Symbolic(string any)
        {
            var parts = any.Split(' ');
            if (parts.Length != 4 || parts[2] != "BYTE" || !parts[0].StartsWith("P#DB", StringComparison.Ordinal) || !parts[0].EndsWith(".DBX", StringComparison.Ordinal)
                || !int.TryParse(parts[0].AsSpan(4, parts[0].Length - 8), NumberStyles.None, CultureInfo.InvariantCulture, out var db)
                || PointerBit(parts[1]) is not { } bit || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
                || context.DeclarationOf("DB " + N(db)) is not { } declaration)
                return any;
            var layout = new DeclarationLayout(context.DeclarationOf);
            var size = layout.Place(declaration.Where(s => s.Name != "TEMP"));
            var placed = layout.Placed;
            for (var i = 0; i < placed.Count; i++)
            {
                if (placed[i].BitAddress != bit || placed[i].Bits != 0)
                    continue;
                // the variable ends where the next one begins that is no part of it
                var next = size;
                for (var k = i + 1; k < placed.Count; k++)
                    if (!placed[k].Path.StartsWith(placed[i].Path + ".", StringComparison.Ordinal) && !placed[k].Path.StartsWith(placed[i].Path + "[", StringComparison.Ordinal))
                    {
                        next = placed[k].BitAddress;
                        break;
                    }
                if (next - bit == bytes * 8 || next < 0)
                    return $"DB{N(db)}.{placed[i].Path}";
            }
            return any;
        }

        // ---- function ----------------------------------------------------------------------------------------------------

        /// <summary>A function gets a pointer per parameter. A pointer into the local data leads to a temporary variable
        /// of the calling block or to a copy the compiler made of the actual parameter.</summary>
        private List<(string, string)>? Function(int call, List<DeclaredSection> declaration)
        {
            var formal = declaration.Where(s => s.Name is "IN" or "OUT" or "IN_OUT")
                .OrderBy(s => s.Name switch { "IN" => 0, "OUT" => 1, _ => 2 })
                .SelectMany(s => s.Variables.Select(v => (Section: s.Name, v.Name, v.Type))).ToList();
            var pointers = named[call].Pointers;
            if (pointers.Count != formal.Count)
                return null;
            // a function block keeps its address register over the call
            if (Take(call + 1, "LAR2") != Find(begin + 1, call, s => s.Operation == "TAR2") >= 0)
                return null;
            if (Find(begin + 1, call, s => s.Operation == "TAR2") is >= 0 and var saved)
                _used[saved] = true;

            var result = new List<(string, string)>(formal.Count);
            for (var p = 0; p < formal.Count; p++)
            {
                var (section, name, type) = formal[p];
                var area = (int)(pointers[p] >> 24);
                var bit = (int)(pointers[p] & 0xFFFFFF);
                var bits = DeclarationLayout.SimpleBits(type);
                string? actual;
                if (type is "TIMER" or "COUNTER" or "BLOCK_FB" or "BLOCK_FC" or "BLOCK_DB" or "BLOCK_SDB")
                    actual = type switch { "TIMER" => "T ", "COUNTER" => "C ", _ => type[6..] + " " } + N(pointers[p] >> 16);
                else if (area == 0x87)
                    actual = Local(call, type, bits, bit);
                else
                {
                    var areaName = area switch { 0x80 => section == "IN" ? "PI" : "PQ", 0x81 => "I", 0x82 => "Q", 0x83 => "M", 0x84 => "DB", 0x85 => "DI", _ => null };
                    actual = areaName is null || bits == 0 || bits > 1 && bit % 8 != 0 || bits == 1 && area == 0x80 ? null
                        : bits == 1 ? $"{(areaName.Length == 2 ? areaName + "X" : areaName)} {N(bit / 8)}.{bit % 8}"
                        : $"{areaName}{(bits == 8 ? "B" : bits == 16 ? "W" : "D")} {N(bit / 8)}";
                }
                if (actual is null)
                    return null;
                result.Add((name, actual));
            }
            return result;
        }

        private string? Local(int call, string type, int bits, int bit)
        {
            if (bits == 0)
            {
                // without a pointer the compiler built: a temporary variable of the calling block, passed as it is
                var built = Find(begin + 1, call, s => s.Operation == "T" && Parse(s.Operand) is { Area: "L", Relative: false, Bits: 16 } a && a.Bit == bit) >= 0;
                if (!built)
                    return NameAt(context.Locals, bit, 0) is { } variable ? "#" + variable : null;
                return type == "ANY" ? AnyAt(begin + 1, call, "L", bit, false) is { } any ? Symbolic(any) : null : PointerAt(begin + 1, call, "L", bit, false, out _, out _);
            }
            bool At(Mc7Statement s, string operation) => s.Operation == operation && Parse(s.Operand) is { Area: "L", Relative: false } a && a.Bit == bit && a.Bits == bits;
            var store = Find(begin + 1, call, s => At(s, bits == 1 ? "=" : "T"));
            var load = Find(call + 1, end, s => At(s, bits == 1 ? "A" : "L"));
            string? before = null, after = null;
            if (store >= 0 && (before = Stored(store, type)) is null)
                return null;
            if (load >= 0 && (after = Fetched(load, type)) is null)
                return null;
            if (before is not null || after is not null)
                return before ?? after;
            // no copy: a temporary variable of the calling block
            if (NameAt(context.Locals, bit, bits) is { } name)
                return "#" + name;
            return bits == 1 ? $"L {N(bit / 8)}.{bit % 8}" : $"L{(bits == 8 ? "B" : bits == 16 ? "W" : "D")} {N(bit / 8)}";
        }

        // ---- function block ----------------------------------------------------------------------------------------------

        /// <summary>The actual parameters of a function block are copied into its instance in front of the call and out
        /// of it behind the call. The instance is a data block or lies in the instance of the calling block.</summary>
        private List<(string, string)>? FunctionBlock(int call, string callee, List<DeclaredSection> declaration, out string head)
        {
            head = "";
            var i = begin + 1;
            while (i < call && _used[i])
                i++;
            int offset;
            bool relative;
            if (Is(i, "L", "DINO") && Is(i + 1, "T") && Is(i + 2, "CDB") && Is(i + 3, "OPN", $"DI [{plain[i + 1].Operand}]") && Is(i + 4, "TAR2"))
            {
                // an instance in the instance of the calling block: the address register is moved to it
                for (var k = i; k <= i + 4; k++)
                    _used[k] = true;
                _instance = plain[i + 3].Operand;
                offset = 0;
                if (Is(call - 1, "+AR2") && plain[call - 1].Operand.StartsWith("P#", StringComparison.Ordinal))
                {
                    if (PointerBit(plain[call - 1].Operand[2..]) is not { } moved)
                        return null;
                    offset = moved;
                    _used[call - 1] = true;
                }
                relative = true;
                if (context.Instance.FirstOrDefault(v => v.BitAddress == offset && v.Bits == 0 && v.Type == callee).Path is not { } instance)
                    return null;
                head = "#" + instance;
            }
            else if (Is(i, "CDB") && Is(i + 1, "OPN") && plain[i + 1].Operand.StartsWith("DI ", StringComparison.Ordinal)
                && int.TryParse(plain[i + 1].Operand.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var db)
                && Is(i + 2, "TAR2") && Is(call - 1, "LAR2", "P#DBX 0.0"))
            {
                _used[i] = _used[i + 1] = _used[i + 2] = _used[call - 1] = true;
                offset = 0;
                relative = false;
                head = $"{callee}, DB {N(db)}";
                _instance = plain[i + 1].Operand;
            }
            else
                return null;
            if (!Take(call + 1, "LAR2") || !Take(end - 1, "CDB"))
                return null;

            var layout = new DeclarationLayout(context.DeclarationOf);
            if (layout.Place(declaration.Where(s => s.Name != "TEMP")) < 0)
                return null;
            var formals = declaration.Where(s => s.Name is "IN" or "OUT" or "IN_OUT").SelectMany(s => s.Variables.Select(v => (Section: s.Name, v.Name))).ToList();
            var sections = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (section, name) in formals)
                sections.TryAdd(name, section);
            var actual = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var formal in layout.Placed.Where(v => sections.ContainsKey(v.Path)))
            {
                var section = sections[formal.Path];
                var bit = formal.BitAddress + offset;
                if (formal.Bits == 0 && (_copiedIn.Remove(bit, out var copied) || _copiedOut.Remove(bit, out copied)))
                {
                    actual[formal.Path] = copied;
                    continue;
                }
                if (formal.Bits == 0)
                {
                    // a pointer in the instance: written piece by piece
                    var pointer = formal.Type == "ANY"
                        ? CopiedAt(begin + 1, call, bit, relative) ?? AnyAt(begin + 1, call, "DI", bit, relative)
                        : PointerAt(begin + 1, call, "DI", bit, relative, out _, out _);
                    if (pointer is not null)
                        actual[formal.Path] = formal.Type == "ANY" ? Symbolic(pointer) : formal.Type == "POINTER" ? pointer : Symbolic(pointer, formal.Type);
                    continue;
                }
                bool At(Mc7Statement s, string operation) =>
                    s.Operation == operation && Parse(s.Operand) is { Area: "DI" } a && a.Bit == bit && a.Bits == formal.Bits && a.Relative == relative;
                if (section != "OUT" && Find(begin + 1, call, s => At(s, formal.Bits == 1 ? "=" : "T")) is >= 0 and var store)
                {
                    if (Stored(store, formal.Type) is not { } source)
                        return null;
                    actual[formal.Path] = source;
                }
                if (section != "IN" && Find(call + 1, end, s => At(s, formal.Bits == 1 ? "A" : "L")) is >= 0 and var load)
                {
                    if (Fetched(load, formal.Type) is not { } target)
                        return null;
                    actual.TryAdd(formal.Path, target);
                }
            }
            if (_copiedIn.Count > 0 || _copiedOut.Count > 0)
                return null;
            return [.. formals.Where(f => actual.ContainsKey(f.Name)).Select(f => (f.Name, actual[f.Name]))];
        }
    }
}
