using OpenPEData.Blocks.Mc7;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Reads the statements of a network back as logic: bit operands combined with AND, OR and exclusive OR,
/// comparisons, timers, and the assignments at the end. A network with other statements has no such logic.</summary>
internal static class LogicNetwork
{
    private static readonly Dictionary<string, string> Timers = new(StringComparer.Ordinal)
    {
        ["SP"] = "S_PULSE", ["SE"] = "S_PEXT", ["SD"] = "S_ODT", ["SS"] = "S_ODTS", ["SF"] = "S_OFFDT",
    };

    private static readonly Dictionary<string, string> Arithmetic = new(StringComparer.Ordinal)
    {
        ["+I"] = "ADD_I", ["-I"] = "SUB_I", ["*I"] = "MUL_I", ["/I"] = "DIV_I",
        ["+D"] = "ADD_DI", ["-D"] = "SUB_DI", ["*D"] = "MUL_DI", ["/D"] = "DIV_DI", ["MOD"] = "MOD_DI",
        ["+R"] = "ADD_R", ["-R"] = "SUB_R", ["*R"] = "MUL_R", ["/R"] = "DIV_R",
        ["AW"] = "WAND_W", ["OW"] = "WOR_W", ["XOW"] = "WXOR_W", ["AD"] = "WAND_DW", ["OD"] = "WOR_DW", ["XOD"] = "WXOR_DW",
    };

    /// <summary>Boxes with one input: conversions and functions of one value.</summary>
    private static readonly Dictionary<string, string> Functions = new(StringComparer.Ordinal)
    {
        ["ITD"] = "I_DI", ["DTR"] = "DI_R", ["BTI"] = "BCD_I", ["ITB"] = "I_BCD", ["BTD"] = "BCD_DI", ["DTB"] = "DI_BCD",
        ["RND"] = "ROUND", ["TRUNC"] = "TRUNC", ["RND+"] = "CEIL", ["RND-"] = "FLOOR",
        ["INVI"] = "INV_I", ["INVD"] = "INV_DI", ["NEGI"] = "NEG_I", ["NEGD"] = "NEG_DI", ["NEGR"] = "NEG_R",
        ["ABS"] = "ABS", ["SQR"] = "SQR", ["SQRT"] = "SQRT", ["EXP"] = "EXP", ["LN"] = "LN",
        ["SIN"] = "SIN", ["COS"] = "COS", ["TAN"] = "TAN", ["ASIN"] = "ASIN", ["ACOS"] = "ACOS", ["ATAN"] = "ATAN",
    };

    /// <summary>Shift and rotate boxes: the number of bits is loaded first, then the value.</summary>
    private static readonly Dictionary<string, string> Shifts = new(StringComparer.Ordinal)
    {
        ["SLW"] = "SHL_W", ["SRW"] = "SHR_W", ["SLD"] = "SHL_DW", ["SRD"] = "SHR_DW", ["SSI"] = "SHR_I", ["SSD"] = "SHR_DI",
        ["RLD"] = "ROL_DW", ["RRD"] = "ROR_DW",
    };

    /// <summary>The rungs of the network; empty when the statements are not such a logic.</summary>
    public static IReadOnlyList<Step7Rung> Read(IReadOnlyList<Mc7Statement> lines, Func<string, List<DeclaredSection>?> declarationOf)
    {
        var statements = lines.Where(s => s.Operation.Length > 0 || s.Operand.Contains(" := ", StringComparison.Ordinal)).ToList();
        if (statements.Count == 0)
            return [];
        try
        {
            return new Reader(statements, declarationOf).Rungs();
        }
        catch (NotLogicException)
        {
            return [];
        }
    }

    private sealed class NotLogicException : Exception;

    private sealed class Level
    {
        public Step7LogicElement? Current;
        public readonly List<Step7LogicElement> Alternatives = [];
        public string Open = "";
    }

    private sealed class Reader(List<Mc7Statement> statements, Func<string, List<DeclaredSection>?> declarationOf)
    {
        private int _at;
        private readonly Stack<Level> _outer = new();
        private Level _level = new();
        private readonly List<string> _loaded = [];
        /// <summary>Logic the compiler kept in a bit of the local data for a parameter of a call.</summary>
        private readonly Dictionary<string, Step7LogicElement> _kept = [];
        /// <summary>Reading a branch: a box may be connected to the branch directly.</summary>
        private bool _branch;
        /// <summary>A box outside of brackets passed its output ENO on: no further box may follow.</summary>
        private bool _chained;
        /// <summary>The box read last has an open output ENO: nothing follows it in its branch.</summary>
        private bool _closed;
        /// <summary>The depth of the brackets a branch begins in; -1 when it begins without brackets.</summary>
        private int _bracket = -1;

        private Mc7Statement? Peek => _at < statements.Count ? statements[_at] : null;

        public IReadOnlyList<Step7Rung> Rungs()
        {
            var rungs = new List<Step7Rung>();
            var coils = new List<Step7Coil>();
            Step7LogicElement? logic = null;
            var assigned = false;
            void Close()
            {
                if (assigned || logic is not null)
                    rungs.Add(new Step7Rung { Logic = logic, Coils = [.. coils] });
                coils.Clear();
                logic = null;
                assigned = false;
            }
            string? root = null;
            while (Peek is { } s)
            {
                if (!assigned && (Keep(s) || Connector(s)))
                    continue;
                if (root is not null && _outer.Count == 0 && _level.Current is null && _level.Alternatives.Count == 0
                    && (s is { Operation: "A", Label: "" } && s.Operand == root
                        || s is { Operation: "A(", Label: "" } && _at + 1 < statements.Count
                            && statements[_at + 1] is { Operation: "A", Label: "" } inside && inside.Operand == root))
                {
                    // the branches behind the logic kept at the start of the network
                    assigned = true;
                    Branches(root, coils);
                    root = null;
                    continue;
                }
                if (s.Operation is "=" or "S" or "R" && IsBit(s.Operand) && _outer.Count == 0)
                {
                    if (!assigned && root is null && s is { Operation: "=", Label: "" } && s.Operand.StartsWith("L ", StringComparison.Ordinal)
                        && !(_at + 1 < statements.Count && statements[_at + 1] is { Operation: "A", Label: "" } next && next.Operand == s.Operand)
                        && statements.Skip(_at + 1).Any(x => x is { Operation: "A", Label: "" } && x.Operand == s.Operand))
                    {
                        // the logic is kept for the branches; the logic for the parameters of a call comes first
                        logic = Finish(_level) ?? throw new NotLogicException();
                        _level = new Level();
                        root = s.Operand;
                        _at++;
                        continue;
                    }
                    if (!assigned && s.Operation != "=" && FlipFlop(s))
                    {
                        if (Nop())
                        {
                            logic = _level.Current;
                            _level = new Level();
                            assigned = true;
                            Close();
                        }
                        continue;
                    }
                    if (!assigned && s.Operation == "=" && s.Operand.StartsWith("L ", StringComparison.Ordinal) && _at + 2 < statements.Count
                        && statements[_at + 1] is { Operation: "A", Label: "" } tap && tap.Operand == s.Operand)
                    {
                        logic = Finish(_level) ?? throw new NotLogicException();
                        _level = new Level();
                        assigned = true;
                        _at++;
                        Branches(s.Operand, coils);
                        continue;
                    }
                    if (!assigned)
                        logic = Finish(_level);
                    _level = new Level();
                    assigned = true;
                    coils.Add(new Step7Coil { Kind = s.Operation, Operand = s.Operand, Address = s.Offset });
                    _at++;
                    continue;
                }
                if (s is { Operation: "SAVE", Label: "" } && _outer.Count == 0 && _loaded.Count == 0 && !assigned)
                {
                    logic = Finish(_level) ?? throw new NotLogicException();
                    _level = new Level();
                    assigned = true;
                    coils.Add(new Step7Coil { Kind = "SAVE" });
                    _at++;
                    continue;
                }
                // the editors show one rung per network; statements behind the coils are no such logic
                if (assigned)
                    throw new NotLogicException();
                Step(s);
            }
            if (_outer.Count > 0 || _loaded.Count > 0 || _kept.Count > 0 || root is not null)
                throw new NotLogicException();
            if (!assigned)
                logic = Finish(_level);
            Close();
            return rungs;
        }

        /// <summary>Logic the compiler keeps in a bit of the local data for a parameter of a call: the assignment is
        /// followed by BLD 103.</summary>
        private bool Keep(Mc7Statement s)
        {
            if (s is not { Operation: "=", Label: "" } || !s.Operand.StartsWith("L ", StringComparison.Ordinal) || _loaded.Count > 0
                || _at + 1 >= statements.Count || statements[_at + 1] is not { Operation: "BLD", Operand: "103" })
                return false;
            _kept[s.Operand] = Finish(_level) ?? throw new NotLogicException();
            _level = new Level { Open = _level.Open };
            _at += 2;
            return true;
        }

        /// <summary>The branches behind a logic the compiler kept in a bit of the local data: each takes the bit, may
        /// add a logic of its own and ends in coils or in a box.</summary>
        private void Branches(string kept, List<Step7Coil> coils, bool nested = false)
        {
            while (true)
            {
                // the logic for the parameters of a call in the next branch stands before the branch
                var next = statements.FindIndex(_at, x => x is { Operation: "A", Label: "" } && x.Operand == kept);
                if (next > _at + 1 && statements[next - 1] is { Operation: "A(", Label: "" })
                    next--;
                if (next > _at && statements[next - 1] is { Operation: "BLD", Operand: "103" })
                {
                    while (_at < next)
                        if (!Keep(statements[_at]) && !Connector(statements[_at]))
                            Step(statements[_at]);
                    if (_at != next || _loaded.Count > 0 || _level.Current is not null)
                        throw new NotLogicException();
                }
                if (Peek is { Operation: "A(", Label: "" } bracket && _at + 1 < statements.Count
                    && statements[_at + 1] is { Operation: "A", Label: "" } inside && inside.Operand == kept)
                {
                    // the branch begins in brackets
                    Step(bracket);
                    _at++;
                    _bracket = _outer.Count;
                }
                else if (Peek is { Operation: "A", Label: "" } tap && tap.Operand == kept)
                {
                    _at++;
                    _bracket = -1;
                }
                else
                    break;
                if (Peek is { Operation: "BLD", Operand: "102" })
                    _at++;
                _branch = true;
                _closed = false;
                while (Peek is { } s)
                {
                    if (Keep(s) || Connector(s))
                        continue;
                    if (_outer.Count == 0)
                    {
                        // a box with an open output ENO ends the branch
                        if (_closed)
                            break;
                        if ((s.Operation is "=" or "S" or "R" && IsBit(s.Operand)) || (s.Operation == "A" && s.Operand == kept))
                            break;
                    }
                    Step(s);
                }
                _branch = false;
                _bracket = -1;
                if (_outer.Count > 0 || _loaded.Count > 0)
                    throw new NotLogicException();
                var condition = Finish(_level);
                _level = new Level();
                var count = coils.Count;
                while (Peek is { Operation: "=" or "S" or "R", Label: "" } c && IsBit(c.Operand) && !c.Operand.StartsWith("L ", StringComparison.Ordinal))
                {
                    coils.Add(new Step7Coil { Kind = c.Operation, Operand = c.Operand, Condition = condition, Address = c.Offset });
                    _at++;
                }
                if (coils.Count > count)
                    continue;
                if (Peek is { Operation: "=", Label: "" } keep && keep.Operand.StartsWith("L ", StringComparison.Ordinal) && keep.Operand != kept
                    && _at + 1 < statements.Count && statements[_at + 1] is { Operation: "A", Label: "" } again && again.Operand == keep.Operand)
                {
                    // the branch branches again: its logic stands before each of the inner branches
                    _at++;
                    var inner = new List<Step7Coil>();
                    Branches(keep.Operand, inner, nested: true);
                    coils.AddRange(inner.Select(c => Behind(condition, c)));
                    continue;
                }
                // a branch that ends in a box
                if (condition is not { Kind: Step7LogicKind.Box, Name: not ("P" or "N" or "#") })
                    throw new NotLogicException();
                coils.Add(new Step7Coil { Condition = condition });
            }
            if (Peek is not null && !nested)
                throw new NotLogicException();
        }

        /// <summary>A coil of an inner branch with the logic of the branch around it in front.</summary>
        private static Step7Coil Behind(Step7LogicElement? logic, Step7Coil coil)
        {
            if (logic is null)
                return coil;
            if (coil.Kind.Length > 0)
                return new Step7Coil { Kind = coil.Kind, Operand = coil.Operand, Address = coil.Address, Condition = coil.Condition is null ? logic : Join(Step7LogicKind.And, logic, coil.Condition) };
            var box = coil.Condition!;
            var enable = box.Inputs.FirstOrDefault(p => p.Name == "EN");
            var pin = new Step7LogicPin { Name = "EN", Element = enable?.Element is null ? logic : Join(Step7LogicKind.And, logic, enable.Element) };
            return new Step7Coil
            {
                Condition = new Step7LogicElement
                {
                    Kind = box.Kind, Name = box.Name, Operand = box.Operand, IsNegated = box.IsNegated, Address = box.Address,
                    Inputs = [pin, .. box.Inputs.Where(p => p.Name != "EN")], Outputs = box.Outputs,
                },
            };
        }

        /// <summary>A connector: the logic so far is assigned to a bit and the bit is read again at once.</summary>
        private bool Connector(Mc7Statement s)
        {
            if (s is not { Operation: "=", Label: "" } || _loaded.Count > 0 || !IsBit(s.Operand) || s.Operand.StartsWith("L ", StringComparison.Ordinal)
                || _at + 1 >= statements.Count || statements[_at + 1] is not { Operation: "A", Label: "" } read || read.Operand != s.Operand)
                return false;
            if (Finish(_level) is not { } input)
                return false;
            _level = new Level
            {
                Open = _level.Open,
                Current = new Step7LogicElement { Kind = Step7LogicKind.Box, Name = "#", Operand = s.Operand, Address = s.Offset, Inputs = [new Step7LogicPin { Element = input }] },
            };
            _at += 2;
            return true;
        }

        private void Step(Mc7Statement s)
        {
            if (s.Label.Length > 0)
                throw new NotLogicException();
            _at++;
            switch (s.Operation)
            {
                case "FP" or "FN":
                    if (!IsBit(s.Operand) || _level.Current is null)
                        throw new NotLogicException();
                    _level.Current = new Step7LogicElement
                    {
                        Kind = Step7LogicKind.Box, Name = s.Operation[1..], Operand = s.Operand, Address = s.Offset,
                        Inputs = [new Step7LogicPin { Element = _level.Current }],
                    };
                    break;
                case "JNB":
                    Enabled(s.Operand);
                    break;
                case "CU" or "CD":
                    _at--;
                    Counter();
                    break;
                case "A" or "AN" or "O" or "ON" or "X" or "XN" when s.Operand.Length > 0:
                    if (!IsBit(s.Operand))
                        throw new NotLogicException();
                    Combine(s.Operation[..1], new Step7LogicElement { Kind = Step7LogicKind.Operand, Operand = s.Operand, IsNegated = s.Operation.Length == 2, Address = s.Offset });
                    break;
                case "O":
                    // OR of ANDs: what follows is the next alternative
                    if (_level.Current is null)
                        throw new NotLogicException();
                    _level.Alternatives.Add(_level.Current);
                    _level.Current = null;
                    break;
                case "A(" or "AN(" or "O(" or "ON(" or "X(" or "XN(":
                    _outer.Push(_level);
                    _level = new Level { Open = s.Operation[..^1] };
                    break;
                case ")":
                {
                    if (_outer.Count == 0)
                        throw new NotLogicException();
                    var open = _level.Open;
                    var inner = Finish(_level) ?? throw new NotLogicException();
                    _level = _outer.Pop();
                    Combine(open[..1], open.Length == 2 ? Negated(inner) : inner);
                    break;
                }
                case "NOT":
                {
                    // an inverted operand is its own element: a contact followed by NOT, not a normally closed contact
                    var current = _level.Current ?? throw new NotLogicException();
                    _level.Current = current.Kind == Step7LogicKind.Operand
                        ? new Step7LogicElement { Kind = Step7LogicKind.And, IsNegated = true, Inputs = [new Step7LogicPin { Element = current }] }
                        : Negated(current);
                    break;
                }
                case "L":
                    if (s.Operand.Length == 0)
                        throw new NotLogicException();
                    _at--;
                    if (Unconditional())
                        break;
                    _at++;
                    _loaded.Add(s.Operand);
                    if (Peek is { } start && Timers.ContainsKey(start.Operation))
                        Timer();
                    break;
                case "CALL":
                    Call(s);
                    break;
                case "S" or "R" when _outer.Count > 0 && IsBit(s.Operand):
                    // a flip-flop in brackets: its output is used
                    _at--;
                    if (!FlipFlop(s) || statements[_at - 1].Operation != "A")
                        throw new NotLogicException();
                    break;
                case var compare when Comparison(compare):
                    if (_loaded.Count != 2 || _level.Current is not null)
                        throw new NotLogicException();
                    _level.Current = new Step7LogicElement
                    {
                        Kind = Step7LogicKind.Box,
                        Name = "CMP " + compare,
                        Address = s.Offset,
                        Inputs = [new Step7LogicPin { Name = "IN1", Operand = _loaded[0] }, new Step7LogicPin { Name = "IN2", Operand = _loaded[1] }],
                    };
                    _loaded.Clear();
                    break;
                default:
                    throw new NotLogicException();
            }
        }

        /// <summary>A box with the enable input EN: the logic so far, a jump over the box when it is off, the box, and
        /// at the label NOP 0 when the output ENO is open, else A BR.</summary>
        private void Enabled(string label)
        {
            // a box behind the output ENO of another one stands in brackets together with that box
            if (_loaded.Count > 0 || (_outer.Count == 0 && _chained))
                throw new NotLogicException();
            var open = _level.Open;
            var power = Finish(_level);
            if (power is null && !(_branch && (_outer.Count == 0 || _outer.Count == _bracket)))
                throw new NotLogicException();
            // without a logic of its own the box takes the power of the branch
            Step7LogicPin[] enable = power is null ? [] : [new Step7LogicPin { Name = "EN", Element = power }];
            _level = new Level();
            Step7LogicElement box;
            if (Peek is { Operation: "CALL" } call)
            {
                _at++;
                Call(call, closed: false);
                var inner = _level.Current!;
                box = new Step7LogicElement { Kind = Step7LogicKind.Box, Name = inner.Name, Inputs = [.. enable, .. inner.Inputs], Outputs = inner.Outputs };
            }
            else
                box = Operation(enable);
            // the result of the operation for ENO
            if ((Peek is { Operation: "AN", Operand: "OV", Label: "" } || Peek is { Operation: "SET", Label: "" }) && _at + 2 < statements.Count
                && statements[_at + 1] is { Operation: "SAVE", Label: "" } && statements[_at + 2] is { Operation: "CLR", Label: "" })
                _at += 3;
            if (Peek is not { } end || end.Label != label)
                throw new NotLogicException();
            if (!(end is { Operation: "NOP", Operand: "0" } || end is { Operation: "A", Operand: "BR" }))
                throw new NotLogicException();
            _at++;
            _chained = _outer.Count == 0 && end.Operation == "A";
            _closed = end.Operation == "NOP";
            _level = new Level { Open = open, Current = box };
        }

        /// <summary>A box without a logic at its enable input: the operation alone, then NOP 0 for the open output ENO,
        /// or in brackets SET, SAVE, CLR and A BR when a box follows.</summary>
        private bool Unconditional()
        {
            if (_level.Current is not null || _level.Alternatives.Count > 0 || _loaded.Count > 0 || _chained)
                return false;
            var start = _at;
            try
            {
                var box = Operation([]);
                if (_outer.Count == 0)
                {
                    if (Peek is not { Operation: "NOP", Operand: "0", Label: "" } || _at + 1 != statements.Count)
                        throw new NotLogicException();
                    _at++;
                    _closed = true;
                }
                else
                {
                    if (!((Peek is { Operation: "AN", Operand: "OV", Label: "" } || Peek is { Operation: "SET", Label: "" }) && _at + 3 < statements.Count
                        && statements[_at + 1] is { Operation: "SAVE", Label: "" } && statements[_at + 2] is { Operation: "CLR", Label: "" }
                        && statements[_at + 3] is { Operation: "A", Operand: "BR", Label: "" }))
                        throw new NotLogicException();
                    _at += 4;
                }
                _level.Current = box;
                return true;
            }
            catch (NotLogicException)
            {
                _at = start;
                return false;
            }
        }

        /// <summary>The operation of a box: the values loaded, the operation, the transfer of the result.</summary>
        private Step7LogicElement Operation(Step7LogicPin[] enable)
        {
            {
                Step7LogicElement box;
                var loads = new List<string>();
                while (Peek is { Operation: "L", Label: "" } l)
                {
                    loads.Add(l.Operand);
                    _at++;
                }
                var name = "MOVE";
                string[] pins = ["IN"];
                if (loads.Count == 2 && Peek is { Label: "", Operand: "" } operation && Arithmetic.TryGetValue(operation.Operation, out var arithmetic))
                {
                    name = arithmetic;
                    pins = ["IN1", "IN2"];
                    _at++;
                }
                else if (loads.Count == 2 && Peek is { Label: "", Operand: "" } shift && Shifts.TryGetValue(shift.Operation, out var shifted))
                {
                    name = shifted;
                    pins = ["N", "IN"];
                    _at++;
                }
                else if (loads.Count == 1 && Peek is { Label: "", Operand: "" } function && Functions.TryGetValue(function.Operation, out var converted))
                {
                    name = converted;
                    _at++;
                }
                else if (loads.Count != 1)
                    throw new NotLogicException();
                if (Peek is not { Operation: "T", Label: "" } transfer)
                    throw new NotLogicException();
                _at++;
                var inputs = new List<Step7LogicPin>(enable);
                inputs.AddRange(loads.Select((operand, i) => new Step7LogicPin { Name = pins[i], Operand = operand }).OrderBy(p => p.Name == "N"));
                box = new Step7LogicElement { Kind = Step7LogicKind.Box, Name = name, Inputs = inputs, Outputs = [new Step7LogicPin { Name = "OUT", Operand = transfer.Operand }] };
                return box;
            }
        }

        /// <summary>A counter box: the logic for counting up and down, each followed by BLD 101, then the parts for
        /// setting with the value, the reset, the count as a number and as BCD, each NOP 0 when not connected; the
        /// output follows as an operand of the counter.</summary>
        private void Counter()
        {
            if (_outer.Count > 0 || _loaded.Count > 0)
                throw new NotLogicException();
            var inputs = new List<Step7LogicPin>();
            var counter = "";
            while (Peek is { Operation: "CU" or "CD", Label: "" } count)
            {
                if (counter.Length > 0 && count.Operand != counter)
                    throw new NotLogicException();
                counter = count.Operand;
                inputs.Add(new Step7LogicPin { Name = count.Operation, Element = Finish(_level) ?? throw new NotLogicException() });
                _level = new Level();
                _at++;
                if (Peek is not { Operation: "BLD", Operand: "101" })
                    throw new NotLogicException();
                _at++;
                // the logic of a second count input follows when the counter is counted once more
                if (statements.Skip(_at).FirstOrDefault(s => s.Operand == counter)?.Operation is not ("CU" or "CD"))
                    break;
                while (Peek is { } s && s.Operation is not ("CU" or "CD"))
                    Step(s);
            }
            if (!IsBit(counter) || inputs.Count is 0 or > 2)
                throw new NotLogicException();
            var name = inputs.Count == 2 ? "S_CUD" : inputs[0].Name == "CU" ? "S_CU" : "S_CD";

            if (Nop())
            {
                inputs.Add(new Step7LogicPin { Name = "S" });
                inputs.Add(new Step7LogicPin { Name = "PV" });
            }
            else
            {
                while (Peek is { } s && !(s.Operation == "S" && s.Operand == counter))
                    Step(s);
                if (Peek is null || _outer.Count > 0 || _loaded.Count != 1)
                    throw new NotLogicException();
                _at++;
                inputs.Add(new Step7LogicPin { Name = "S", Element = Finish(_level) ?? throw new NotLogicException() });
                inputs.Add(new Step7LogicPin { Name = "PV", Operand = _loaded[0] });
                _loaded.Clear();
                _level = new Level();
            }
            if (Nop())
                inputs.Add(new Step7LogicPin { Name = "R" });
            else
            {
                while (Peek is { } s && !(s.Operation == "R" && s.Operand == counter))
                    Step(s);
                if (Peek is null || _outer.Count > 0)
                    throw new NotLogicException();
                _at++;
                inputs.Add(new Step7LogicPin { Name = "R", Element = Finish(_level) ?? throw new NotLogicException() });
                _level = new Level();
            }
            var outputs = new List<Step7LogicPin>();
            foreach (var (pin, load) in new[] { ("CV", "L"), ("CV_BCD", "LC") })
            {
                if (Nop())
                    outputs.Add(new Step7LogicPin { Name = pin });
                else if (Peek is { } l && l.Operation == load && l.Operand == counter && _at + 1 < statements.Count && statements[_at + 1].Operation == "T")
                {
                    outputs.Add(new Step7LogicPin { Name = pin, Operand = statements[_at + 1].Operand });
                    _at += 2;
                }
                else
                    throw new NotLogicException();
            }
            if (Peek is { Operation: "A" } q && q.Operand == counter)
                _at++;
            else if (!Nop())
                throw new NotLogicException();
            _level.Current = new Step7LogicElement { Kind = Step7LogicKind.Box, Name = name, Operand = counter, Inputs = inputs, Outputs = outputs };
        }


        /// <summary>A flip-flop: the logic so far sets (or resets) a bit, a second logic resets (or sets) the same bit,
        /// and the bit follows as the output, or NOP 0 when the output is open.</summary>
        private bool FlipFlop(Mc7Statement first)
        {
            var other = first.Operation == "S" ? "R" : "S";
            var depth = 0;
            var end = -1;
            for (var i = _at + 1; i < statements.Count && end < 0; i++)
            {
                var s = statements[i];
                if (s.Operation.EndsWith('('))
                    depth++;
                else if (s.Operation == ")")
                    depth--;
                else if (depth == 0 && s.Operation == other && s.Operand == first.Operand)
                    end = i;
                else if (s.Operation is "=" or "S" or "R" or "CALL" or "NOP" || Timers.ContainsKey(s.Operation))
                    return false;
            }
            if (end < 0 || end + 1 >= statements.Count)
                return false;
            var after = statements[end + 1];
            if (!(after is { Operation: "NOP", Operand: "0" } || (after.Operation == "A" && after.Operand == first.Operand)))
                return false;
            var open = _level.Open;
            var depth0 = _outer.Count;
            var one = Finish(_level) ?? throw new NotLogicException();
            _level = new Level();
            _at++;
            while (_at < end)
                Step(statements[_at]);
            if (_outer.Count != depth0 || _loaded.Count > 0)
                throw new NotLogicException();
            var two = Finish(_level) ?? throw new NotLogicException();
            _level = new Level { Open = open };
            _at = end + 1;
            var box = new Step7LogicElement
            {
                Kind = Step7LogicKind.Box,
                // the input named last decides when both are on
                Name = first.Operation == "S" ? "SR" : "RS",
                Operand = first.Operand,
                Inputs = [new Step7LogicPin { Name = first.Operation, Element = one }, new Step7LogicPin { Name = other, Element = two }],
            };
            if (Peek is { Operation: "A" } q && q.Operand == first.Operand)
                _at++;
            _level.Current = box;
            return true;
        }

        /// <summary>A block call as a box: the parameters as pins, inputs with the logic the compiler kept for them,
        /// then NOP 0 for the open output ENO.</summary>
        private void Call(Mc7Statement call, bool closed = true)
        {
            if (_level.Current is not null || _loaded.Count > 0)
                throw new NotLogicException();
            var block = call.Operand.Split(',')[0].Trim();
            var declaration = declarationOf(block);
            var outputNames = declaration?.Where(s => s.Name == "OUT").SelectMany(s => s.Variables).Select(v => v.Name).ToHashSet(StringComparer.Ordinal) ?? [];
            var inputs = new List<Step7LogicPin>();
            var outputs = new List<Step7LogicPin>();
            while (Peek is { Operation: "" } p)
            {
                _at++;
                var split = p.Operand.IndexOf(" := ", StringComparison.Ordinal);
                var name = p.Operand[..split];
                var actual = p.Operand[(split + 4)..];
                var pin = _kept.Remove(actual, out var kept)
                    ? new Step7LogicPin { Name = name, Element = kept }
                    : new Step7LogicPin { Name = name, Operand = actual };
                (outputNames.Contains(name) ? outputs : inputs).Add(pin);
            }
            if (declaration is not null)
            {
                // the pins in the order of the declaration, with those that are not connected
                List<Step7LogicPin> Ordered(List<Step7LogicPin> connected, params string[] sections) =>
                    [.. declaration.Where(s => sections.Contains(s.Name)).SelectMany(s => s.Variables)
                        .Select(v => connected.FirstOrDefault(p => p.Name == v.Name) ?? new Step7LogicPin { Name = v.Name }),
                     .. connected.Where(p => !declaration.Where(s => sections.Contains(s.Name)).SelectMany(s => s.Variables).Any(v => v.Name == p.Name))];
                inputs = Ordered(inputs, "IN", "IN_OUT");
                outputs = Ordered(outputs, "OUT");
            }
            // a call in brackets passes its output ENO on
            if (closed && Peek is { Operation: "A", Operand: "BR", Label: "" })
                _at++;
            else if (closed && (_outer.Count > 0 || !Nop()))
                throw new NotLogicException();
            else if (closed)
                _closed = true;
            _level.Current = new Step7LogicElement { Kind = Step7LogicKind.Box, Name = call.Operand, Inputs = inputs, Outputs = outputs };
        }

        /// <summary>A timer box: the start with the time, then one part each for the reset, the time left as a number
        /// and as BCD, each NOP 0 when not connected; the output follows as an operand of the timer.</summary>
        private void Timer()
        {
            var start = statements[_at++];
            var timer = start.Operand;
            if (_loaded.Count != 1 || _outer.Count > 0 || !IsBit(timer))
                throw new NotLogicException();
            var set = Finish(_level) ?? throw new NotLogicException();
            _level = new Level();
            var inputs = new List<Step7LogicPin>
            {
                new() { Name = "S", Element = set },
                new() { Name = "TV", Operand = _loaded[0] },
            };
            _loaded.Clear();
            var outputs = new List<Step7LogicPin>();

            // reset
            if (Nop())
                inputs.Add(new Step7LogicPin { Name = "R" });
            else
            {
                while (Peek is { } s && !(s.Operation == "R" && s.Operand == timer))
                    Step(s);
                if (Peek is null || _outer.Count > 0)
                    throw new NotLogicException();
                _at++;
                inputs.Add(new Step7LogicPin { Name = "R", Element = Finish(_level) ?? throw new NotLogicException() });
                _level = new Level();
            }
            foreach (var (name, load) in new[] { ("BI", "L"), ("BCD", "LC") })
            {
                if (Nop())
                    outputs.Add(new Step7LogicPin { Name = name });
                else if (Peek is { } l && l.Operation == load && l.Operand == timer && _at + 1 < statements.Count && statements[_at + 1].Operation == "T")
                {
                    outputs.Add(new Step7LogicPin { Name = name, Operand = statements[_at + 1].Operand });
                    _at += 2;
                }
                else
                    throw new NotLogicException();
            }
            var box = new Step7LogicElement { Kind = Step7LogicKind.Box, Name = Timers[start.Operation], Operand = timer, Inputs = inputs, Outputs = outputs };
            if (Peek is { Operation: "A" } q && q.Operand == timer)
                _at++;
            else if (!Nop())
                throw new NotLogicException();
            _level.Current = box;
        }

        private bool Nop()
        {
            if (Peek is not { Operation: "NOP", Operand: "0" })
                return false;
            _at++;
            return true;
        }

        private void Combine(string operation, Step7LogicElement element)
        {
            var kind = operation switch { "A" => Step7LogicKind.And, "O" => Step7LogicKind.Or, _ => Step7LogicKind.ExclusiveOr };
            _level.Current = _level.Current is null ? element : Join(kind, _level.Current, element);
        }

        private static Step7LogicElement? Finish(Level level)
        {
            if (level.Alternatives.Count == 0)
                return level.Current;
            if (level.Current is null)
                throw new NotLogicException();
            return level.Alternatives.Append(level.Current).Aggregate((a, b) => Join(Step7LogicKind.Or, a, b));
        }

        /// <summary>Joins two elements; a chain of the same kind stays one element.</summary>
        private static Step7LogicElement Join(Step7LogicKind kind, Step7LogicElement left, Step7LogicElement right)
        {
            var inputs = left.Kind == kind && !left.IsNegated && kind != Step7LogicKind.ExclusiveOr
                ? left.Inputs.ToList()
                : [new Step7LogicPin { Element = left }];
            inputs.Add(new Step7LogicPin { Element = right });
            return new Step7LogicElement { Kind = kind, Inputs = inputs };
        }

        private static Step7LogicElement Negated(Step7LogicElement e) => new()
        {
            Kind = e.Kind, Name = e.Name, Operand = e.Operand, IsNegated = !e.IsNegated, Inputs = e.Inputs, Outputs = e.Outputs,
        };

        private static bool Comparison(string operation) =>
            operation.Length is 2 or 3 && (operation[^1] is 'I' or 'D' or 'R') && (operation[..^1] is "==" or "<>" or ">" or "<" or ">=" or "<=");

        /// <summary>A bit operand: an address with a bit (I 1.0, DB1.DBX 0.0, L 4.1), a timer, a counter or a name.</summary>
        private static bool IsBit(string operand)
        {
            if (operand.StartsWith('#') || operand.StartsWith('"'))
                return true;
            if (operand.StartsWith("T ", StringComparison.Ordinal) || operand.StartsWith("C ", StringComparison.Ordinal))
                return true;
            // a bit addressed by way of an address register, e.g. DIX [AR2,P#2.1]
            if (operand.EndsWith(']') && operand.IndexOf(" [AR", StringComparison.Ordinal) is > 0 and var register)
                return operand[..register] is "DIX" or "DBX" or "I" or "Q" or "M" or "L" && operand.Contains(",P#", StringComparison.Ordinal);
            var space = operand.LastIndexOf(' ');
            return space > 0 && operand.IndexOf('.', space) > 0 && !operand.Contains('[') && !operand.Contains('#');
        }
    }
}
