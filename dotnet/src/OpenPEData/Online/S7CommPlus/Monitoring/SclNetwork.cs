using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus.Blocks;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>One debug code point of SCL code as predicted from the statement structure.</summary>
/// <param name="Statement">The statement this point belongs to.</param>
/// <param name="Role">start (statement / condition), cond (ELSIF), jump (end of a branch), end (loop end).</param>
/// <remarks>A class (reference identity): a statement has several points with the same role (e.g. the jumps of an IF).</remarks>
internal sealed class SclPoint(SclStatement statement, string role)
{
    public SclStatement Statement { get; } = statement;
    public string Role { get; } = role;
    /// <summary>For the "return" point of a block call: the IntRefData RefId of the instance / instance DB (if known).</summary>
    public string? CallRefId { get; init; }
    /// <summary>For the "return" point of a block call: the called instance or block as written (ODN).</summary>
    public string? CallName { get; init; }
}

/// <summary>Layout item: the deferred branches queued so far are placed here (see <see cref="SclNetwork.Layout"/>).</summary>
internal sealed record SclFlush;

/// <summary>Layout item: branch code the compiler places later in the block (items: points, flushes, deferred groups).</summary>
internal sealed record SclDeferred(List<object> Items);

/// <summary>An SCL statement with the operands it reads and writes (IntRefData RefIds).</summary>
internal sealed class SclStatement
{
    /// <summary>The statement in the network description.</summary>
    public XElement? Element { get; init; }
    public required string Kind { get; init; }           // SI: STAss, IF, IFEI, STCAS, STFOR, …
    public required string Text { get; init; }           // first line of the statement as SCL
    public required int Depth { get; init; }
    public required List<string> Reads { get; init; }
    public string? Target { get; init; }                  // assignment target
    /// <summary>UIds of the statement's own tokens (not of nested statements); the compiler's debug information refers to them.</summary>
    public HashSet<string> UIds { get; init; } = new();
    /// <summary>
    /// Operands TIA records at a later point of the statement than its start: the operands of an
    /// ELSIF condition at its "elsif" point, of a WHILE condition at the loop's second point, the arguments of a
    /// block call at the before-call point, and the operands loaded after a nested conversion at its point.
    /// This model records them at the statement start (same values; call and conversion points are never triggers).
    /// </summary>
    public Dictionary<string, SclPoint> TiaReadPoint { get; } = new();
    /// <summary>Operands TIA records a second time at a later point of the statement (an operand of the IF condition
    /// that an ELSIF condition reads again). This model records them once, at the statement start.</summary>
    public List<(string RefId, SclPoint Point)> TiaAlsoReadAt { get; } = new();
    /// <summary>
    /// For a statement without a start point of its own (<c>#x := FALSE;</c> at the end of an IF branch
    /// of an SCL block): the point after its store, where its target is recorded.
    /// </summary>
    public SclPoint? StorePoint { get; set; }
    /// <summary>Token UId → operand RefId for the variables of the statement.</summary>
    public Dictionary<string, string> UIdRefs { get; init; } = new();
    /// <summary>Right side of an assignment (used to compute temps that cannot be read, see <see cref="SclExpression"/>).</summary>
    public System.Xml.Linq.XElement? Rhs { get; init; }
}

/// <summary>
/// SCL code (SCL block or SCL network) prepared for monitoring. The debug code points follow the
/// statement structure: one point per simple statement,
/// IF/CASE differ between FC (temps in registers) and FB (statics in the instance, every branch ends with
/// a store/jump point), see the comments in <see cref="Walk"/>. FOR: head + body + loop end,
/// WHILE: head + body + jump + end, REPEAT: head + body + UNTIL + end.
/// The compiler sometimes emits further points (e.g. an IF whose condition variable is assigned in the
/// body); then the mapping is reported as estimated.
/// </summary>
internal sealed class SclNetwork
{
    private readonly Dictionary<string, string> _symToRef = new();   // SyId -> IntRefData RefId

    /// <summary>IntRefData RefId of a symbol of this network (SymVa SyId).</summary>
    public string? RefOfSym(string syId) => _symToRef.TryGetValue(syId, out var r) ? r : null;
    public int Number { get; }
    public List<SclStatement> Statements { get; } = new();
    public List<SclPoint> Points { get; } = new();

    private readonly bool _fb;
    private readonly bool _graphic;
    private readonly bool _memory;
    private readonly Func<string, bool> _isTemp;
    private readonly Func<string, bool> _isConstant;
    private List<object> _sink;

    /// <summary>
    /// The points in code address order: <see cref="SclPoint"/>, <see cref="SclFlush"/> and <see cref="SclDeferred"/>.
    /// In SCL networks of a LAD/FBD FB the compiler moves CASE branches out of line: they are
    /// emitted after the ELSE branch of the next such CASE or after the end of the block.
    /// </summary>
    public List<object> Layout { get; } = new();

    private void Add(SclPoint p) { Points.Add(p); _sink.Add(p); }

    /// <param name="inFb">Code of an FB: assignments in IF/CASE branches end with a store point.</param>
    /// <param name="lastUnit">Last network of the block: a final branch jump coincides with the block end.</param>
    /// <param name="inGraphicBlock">SCL network inside a LAD/FBD block (compiled differently from an SCL block).</param>
    /// <param name="memoryOnly">Every operand of the block is in memory (<see cref="PositionCoverage"/>): the rules
    /// follow the store mechanism directly instead of the FB/FC special cases.</param>
    public SclNetwork(int number, XElement network, bool inFb = false, bool lastUnit = false, bool inGraphicBlock = false,
        Func<string, bool>? isTemp = null, Func<string, bool>? isConstant = null, bool memoryOnly = false)
    {
        _memory = memoryOnly;
        _isTemp = isTemp ?? (_ => false);
        _isConstant = isConstant ?? (_ => false);
        Number = number;
        _fb = inFb;
        _graphic = inGraphicBlock;
        _sink = Layout;
        var src = network.Descendants().FirstOrDefault(e => e.Name.LocalName == "SCLSource");
        var syms = src?.Elements().FirstOrDefault(e => e.Name.LocalName == "Symbols");
        foreach (var s in syms?.Elements() ?? Enumerable.Empty<XElement>())
            if ((string?)s.Attribute("SymID") is { } id && (string?)s.Attribute("RefId") is { } r) _symToRef[id] = r;
        var root = src?.Elements().FirstOrDefault(e => e.Name.LocalName == "RootStatements");
        if (root is not null) Walk(root.Elements().Where(e => e.Name.LocalName == "Statement"), 0);
        if (lastUnit)
        {
            // The block end coincides with a final point that lies after the code of the last statement:
            // a branch jump, a loop end, the return point of a call or a store.
            while (Layout.Count > 0 && Layout[^1] is SclPoint e && e.Role == "end")
            {
                Layout.RemoveAt(Layout.Count - 1);
                MergedWithEnd.Add(e);
            }
            if (Layout.Count > 0 && Layout[^1] is SclPoint q &&
                (q.Role is "return" or "store" || q.Role == "jump" && q.Statement.Depth == 0))
            {
                Layout.RemoveAt(Layout.Count - 1);
                MergedWithEnd.Add(q);
            }
        }
    }

    /// <summary>The expression is one operand without any operator (#x, "DB".member, #s.member, and an array element
    /// with a constant index, "DB".a[3] / #a[3]: a fixed address like a member).</summary>
    private static bool PlainOperand(XElement expr) =>
        (string?)expr.Attribute("SI") is "ExprPrimD" or "ExprDot" or "ExprInd" &&
        expr.DescendantsAndSelf().Where(e => e.Name.LocalName == "Expression").All(e => (string?)e.Attribute("SI") switch
        {
            "ExprPrimD" or "ExprDot" or "ExprInd" => true,
            "ExprPrimC" => (string?)e.Parent?.Attribute("SI") == "ExprInd",   // only as an index
            _ => false,
        }) &&
        !expr.Descendants().Any(e => e.Name.LocalName.StartsWith("Op", StringComparison.Ordinal));

    /// <summary>A condition that is just one variable needs no separate compare point.</summary>
    private static bool PlainCondition(XElement stmt)
    {
        var expr = stmt.Descendants().FirstOrDefault(e => e.Name.LocalName == "Expression");
        if (expr is null) return false;
        return !expr.Descendants().Any(e => e.Name.LocalName == "Expression" ||
                                            e.Name.LocalName.StartsWith("Op", StringComparison.Ordinal));
    }

    public int PredictedCodePoints => Points.Count - MergedWithEnd.Count;

    /// <summary>Points of the last network that coincide with the block end code point.</summary>
    public List<SclPoint> MergedWithEnd { get; } = new();

    private static IEnumerable<XElement> OwnDescendants(XElement e)
    {
        foreach (var c in e.Elements())
        {
            if (c.Name.LocalName is "Statements") continue;
            yield return c;
            foreach (var d in OwnDescendants(c)) yield return d;
        }
    }

    private static string Render(XElement stmt)
    {
        try
        {
            var wrapper = new XElement("RootStatements", new XElement(stmt));
            string s = SclRenderer.RenderStatements(wrapper).Trim();
            int nl = s.IndexOf('\n');
            return nl > 0 ? s[..nl].Trim() : s;
        }
        catch { return (string?)stmt.Attribute("SI") ?? "?"; }
    }

    private void Walk(IEnumerable<XElement> stmts, int depth)
    {
        foreach (var st in stmts)
        {
            string si = (string?)st.Attribute("SI") ?? "?";
            var own = OwnDescendants(st).Where(e => e.Name.LocalName == "SymVa")
                .Select(e => (string?)e.Attribute("SyId")).Where(x => x is not null && _symToRef.ContainsKey(x!))
                .Select(x => _symToRef[x!]).ToList();
            string? target = null;
            if (si == "STAss" && own.Count > 0)
            {
                // the target is the last variable of the left side ("DB".member, #struct.member); array indices are reads
                var lhs = st.Elements().FirstOrDefault(e => e.Name.LocalName == "Expression");
                var lhsRefs = lhs?.DescendantsAndSelf().Where(e => e.Name.LocalName == "SymVa")
                    .Select(e => (string?)e.Attribute("SyId")).Where(x => x is not null && _symToRef.ContainsKey(x!)).Select(x => _symToRef[x!]).ToList()
                    ?? new List<string>();
                // "DB".member: the DB symbol and the member; anything else on the left (array index) stays a read
                bool dotted = lhs is not null && (string?)lhs.Attribute("SI") == "ExprDot";
                // "DB".a[i] / #a[i]: the element (VarElem) is the target; the array's own symbols are neither read nor
                // written, the index operand is read
                string? elem = lhs is not null && (string?)lhs.Attribute("SI") == "ExprInd" &&
                               lhs.Elements().FirstOrDefault(e => e.Name.LocalName == "SymVa" && (string?)e.Attribute("SI") == "VarElem") is { } ve &&
                               (string?)ve.Attribute("SyId") is { } vs && _symToRef.TryGetValue(vs, out var vr) ? vr : null;
                target = elem ?? (dotted && lhsRefs.Count > 0 ? lhsRefs[^1] : own[0]);
                int ti = own.IndexOf(target);
                own = own.Where((_, i) => i != ti).ToList();
                if (dotted) foreach (var r in lhsRefs.Take(lhsRefs.Count - 1)) own.Remove(r);
                if (elem is not null)
                    foreach (var r in lhs!.Elements().First(e => e.Name.LocalName == "Expression").DescendantsAndSelf()
                                 .Where(e => e.Name.LocalName == "SymVa").Select(e => (string?)e.Attribute("SyId"))
                                 .Where(x => x is not null && _symToRef.ContainsKey(x!)).Select(x => _symToRef[x!]))
                        own.Remove(r);
            }
            var uids = OwnDescendants(st).Append(st).Select(e => (string?)e.Attribute("UId")).Where(x => x is not null).Cast<string>().ToHashSet();
            var uidRefs = new Dictionary<string, string>();
            foreach (var e in OwnDescendants(st).Where(e => e.Name.LocalName == "SymVa"))
                if ((string?)e.Attribute("UId") is { } u && (string?)e.Attribute("SyId") is { } sy && _symToRef.TryGetValue(sy, out var rr)) uidRefs[u] = rr;
            var rhs = si == "STAss" ? st.Elements().Where(e => e.Name.LocalName == "Expression").Skip(1).FirstOrDefault() : null;
            var s = new SclStatement { Element = st, Kind = si, Text = Render(st), Depth = depth, Reads = own.Distinct().ToList(), Target = target, UIds = uids, UIdRefs = uidRefs, Rhs = rhs };
            Statements.Add(s);
            var bodies = st.Descendants().Where(e => e.Name.LocalName == "Statements" &&
                                                     e.Ancestors().TakeWhile(a => a != st).All(a => a.Name.LocalName != "Statement"))
                           .ToList();
            switch (si)
            {
                case "STRegion":
                    foreach (var b in bodies) Walk(Kids(b), depth + 1);
                    break;
                case "IF" or "IFE" or "IFEI" or "IFEE" or "IFEIE":
                {
                    // FC: start, cond, body; ELSIF: start, cond, body … (no jump points)
                    // FB: start, [cond unless the condition is a plain Bool], body, jump; ELSIF: start, cond, body, jump; ELSE: body, jump
                    int elsifs = st.Descendants().Count(e => e.Name.LocalName == "KwELSIF" &&
                                                            e.Ancestors().TakeWhile(a => a != st).All(a => a.Name.LocalName != "Statement"));
                    Add(new SclPoint(s, "start"));
                    // memory-only code: no compare point for a condition that is one Bool operand
                    // ("DB".member included), in an FB and an FC alike
                    var conds = st.Descendants().Where(e => e.Name.LocalName == "Expression" &&
                        e.Ancestors().TakeWhile(a => a != st).All(a => a.Name.LocalName is not ("Expression" or "Statements" or "Statement"))).ToList();
                    if (_memory ? !(conds.Count > 0 && PlainOperand(conds[0])) : !_fb || !PlainCondition(st)) Add(new SclPoint(s, "cond"));
                    for (int i = 0; i < bodies.Count; i++)
                    {
                        if (i > 0 && i <= elsifs)
                        {
                            var ep = new SclPoint(s, "elsif");
                            Add(ep);
                            if (!_memory || !(i < conds.Count && PlainOperand(conds[i]))) Add(new SclPoint(s, "cond"));
                            // operands of the i-th ELSIF condition: recorded by TIA at this point
                            // an operand that the IF condition already reads stays recorded at the statement start
                            int seen = 0;
                            var earlier = new HashSet<string>();
                            foreach (var e in OwnDescendants(st))
                            {
                                if (e.Name.LocalName == "KwELSIF") seen++;
                                else if (e.Name.LocalName == "SymVa" && (string?)e.Attribute("SyId") is { } esy &&
                                         _symToRef.TryGetValue(esy, out var rr))
                                {
                                    if (seen < i) earlier.Add(rr);
                                    else if (seen == i && !earlier.Contains(rr)) s.TiaReadPoint[rr] = ep;
                                    else if (seen == i && !s.TiaAlsoReadAt.Contains((rr, ep))) s.TiaAlsoReadAt.Add((rr, ep));
                                }
                            }
                        }
                        // SCL block: a Bool constant assigned at the end of a branch has no start
                        // point; the point after its store is the branch end
                        bool silentLast = !_memory && _fb && !_graphic && EndsWithStore(bodies[i]) && EndsWithBoolConstant(bodies[i]);
                        int stmtCount = Statements.Count, pointCount = Points.Count;
                        Walk(Kids(bodies[i]), depth + 1);
                        if (silentLast && Statements.Count > stmtCount && Statements[^1].Depth == depth + 1 &&
                            Points.Count > pointCount && Points[^1].Statement == Statements[^1] && Points[^1].Role == "start")
                        {
                            var dropped = Points[^1];
                            Points.RemoveAt(Points.Count - 1);
                            _sink.Remove(dropped);
                            var end = new SclPoint(s, "jump");
                            Add(end);
                            Statements[^1].StorePoint = end;
                            continue;
                        }
                        // the point at the end of a branch is the store of its last assignment before the jump:
                        // missing when the branch ends with a nested IF/CASE/loop/call or a temp
                        // no point after a branch that ends with a temp
                        // store or RETURN, in SCL blocks as well as in SCL networks of graphic FBs; in an SCL block none
                        // after a Bool constant either (`#x := FALSE`)
                        if (_fb && EndsWithStore(bodies[i]) && (_memory || _graphic || !EndsWithBoolConstant(bodies[i])))
                            Add(new SclPoint(s, "jump"));
                    }
                    break;
                }
                case "STCAS":
                {
                    // FC: selector; each labelled branch body + jump; the ELSE branch has no point
                    // FB: selector + selector value (not for an expression selector in an SCL block,
                    // not for a CASE with 3+ labels in an SCL network), then ELSE first and the labelled branches,
                    // every branch body + jump. SCL network in a LAD/FBD FB: ELSE, queued branches of
                    // earlier CASEs, label 1, the other labels are placed out of line (with 3+ labels all of them).
                    bool hasElse = st.Descendants().Any(e => e.Name.LocalName == "KwELSE" &&
                                                            e.Ancestors().TakeWhile(a => a != st).All(a => a.Name.LocalName != "Statement"));
                    int labels = bodies.Count - (hasElse ? 1 : 0);
                    Add(new SclPoint(s, "start"));
                    if (_fb && (_graphic ? labels < 3 : PlainSelector(st))) Add(new SclPoint(s, "cond"));
                    var order = Enumerable.Range(0, bodies.Count).ToList();
                    if (_fb && hasElse && bodies.Count > 1) order = order.Skip(bodies.Count - 1).Concat(order.Take(bodies.Count - 1)).ToList();
                    // without ELSE the branches stay in line; FC SCL network: one point, branches in line
                    bool deferral = _fb && _graphic && hasElse;
                    bool fcNetwork = !_fb && _graphic;
                    if (!_fb && !_graphic)
                    {
                        // SCL FC block: ELSE first, then the labels in order; a branch has an
                        // end point only when its last assignment computes a value (not for a constant)
                        if (hasElse) order = order.Skip(bodies.Count - 1).Concat(order.Take(bodies.Count - 1)).ToList();
                        foreach (int i in order)
                        {
                            Walk(Kids(bodies[i]), depth + 1);
                            if (EndsWithComputedValue(bodies[i])) Add(new SclPoint(s, "jump"));
                        }
                        break;
                    }
                    foreach (int i in order)
                    {
                        bool isElse = hasElse && i == bodies.Count - 1;
                        if (isElse && !_fb) { WalkWithoutPoints(Kids(bodies[i]), depth + 1); continue; }
                        if (fcNetwork)
                        {
                            // SCL network of a LAD/FBD FC: every labelled branch is placed out
                            // of line, after the next unconditional jump of the code that follows (the end of a loop,
                            // the end of an enclosing branch) or at the end of the network
                            var saved = _sink;
                            var body = new List<object>();
                            _sink = body;
                            Walk(Kids(bodies[i]), depth + 1);
                            if (EndsWithStore(bodies[i])) Add(new SclPoint(s, "jump"));
                            body.Add(new SclFlush());   // the branch ends with a jump: branches queued inside it follow
                            _sink = saved;
                            _sink.Add(new SclDeferred(body));
                            continue;
                        }
                        bool defer = deferral && !isElse && (labels >= 3 || i > 0);
                        var outer = _sink;
                        List<object>? group = defer ? new List<object>() : null;
                        if (group is not null) _sink = group;
                        Walk(Kids(bodies[i]), depth + 1);
                        if (EndsWithStore(bodies[i])) Add(new SclPoint(s, "jump"));
                        _sink = outer;
                        if (group is not null) _sink.Add(new SclDeferred(group));
                        if (deferral && isElse && labels < 3) _sink.Add(new SclFlush());
                    }
                    break;
                }
                case "STFOR" when !_fb && !_graphic:
                    // SCL FC block: the loop variable lives in a register, the FOR line has no
                    // point of its own; after the body a point (result of its last statement) and the loop end
                    foreach (var b in bodies) Walk(Kids(b), depth + 1);
                    Add(new SclPoint(s, "jump"));
                    Add(new SclPoint(s, "end"));
                    break;
                case "STFOR":
                    Add(new SclPoint(s, "start"));
                    // FB: a block call in the body forces the loop variable into memory: a point after its
                    // initialisation (FOR #k … #ia[#k](…)); without a call in the body there is none
                    if (_fb && bodies.Any(b => b.Descendants().Any(e => e.Name.LocalName == "Sub" &&
                            (string?)e.Attribute("SI") is "FB" or "DB" or "FC" &&
                            !((string?)e.Attribute("Deco") ?? "").StartsWith("Instruction", StringComparison.Ordinal))))
                        Add(new SclPoint(s, "init"));
                    foreach (var b in bodies) Walk(Kids(b), depth + 1);
                    Add(new SclPoint(s, "end"));
                    break;
                case "STWHI":
                    // start, two condition points, body, loop end
                    Add(new SclPoint(s, "start"));
                    var load = new SclPoint(s, "jump");
                    Add(load);
                    foreach (var r in s.Reads) s.TiaReadPoint[r] = load;   // the condition is loaded at the second point
                    Add(new SclPoint(s, "cond"));
                    foreach (var b in bodies) Walk(Kids(b), depth + 1);
                    Add(new SclPoint(s, "end"));
                    if (!_fb && _graphic) _sink.Add(new SclFlush());   // loop back jump: queued CASE branches follow
                    break;
                case "STREP":
                    // no point of its own; body, UNTIL condition, loop end
                    foreach (var b in bodies) Walk(Kids(b), depth + 1);
                    Add(new SclPoint(s, "cond"));
                    Add(new SclPoint(s, "end"));
                    break;
                default:
                {
                    Add(new SclPoint(s, "start"));
                    // FC call: start, after the call, after the parameter copy-back; + store of the Ret_Val
                    // when the call is the right side of an assignment. FB code: a conversion used as an operand of a
                    // further operation (INT_TO_DINT(x) + …, INT_TO_REAL(x) / …) adds a point; a conversion
                    // that is the whole right side (LREAL_TO_INT(…)), math functions and FC code do not.
                    var subs = OwnDescendants(st).Where(e => e.Name.LocalName == "Sub").ToList();
                    foreach (var sub in subs)
                    {
                        string ssi = (string?)sub.Attribute("SI") ?? "";
                        string? callRef = (string?)sub.Attribute("SyId") is { } sy && _symToRef.TryGetValue(sy, out var cr) ? cr : null;
                        string callName = ((string?)sub.Attribute("ODN") ?? "").Trim('"');
                        bool instruction = ((string?)sub.Attribute("Deco") ?? "").StartsWith("Instruction", StringComparison.Ordinal);
                        IEnumerable<string> ArgRefs() => (sub.Parent ?? sub).Descendants().Where(e => e.Name.LocalName == "SymVa")
                            .Select(e => (string?)e.Attribute("SyId")).Where(x => x is not null && _symToRef.ContainsKey(x!)).Select(x => _symToRef[x!]);
                        // input arguments loaded from a variable (not the targets of => outputs)
                        bool VariableInput() => (sub.Parent ?? sub).Descendants().Where(e => e.Name.LocalName == "Param" &&
                                (string?)e.Attribute("SI") is "ParaIn" or "ParaInOut")
                            .SelectMany(pa => pa.Descendants().Where(e => e.Name.LocalName == "SymVa"))
                            .Any(e => (string?)e.Attribute("SyId") is { } psy && _symToRef.TryGetValue(psy, out var pr) && !_isConstant(pr));
                        if (ssi == "FC" && _memory)
                        {
                            // memory-only code: a before-call point only when an argument is
                            // loaded from a variable (constants are passed without one); the return point right
                            // after the call; the Ret_Val and output copies need no point (the next statement starts)
                            if (VariableInput())
                            {
                                var fcp = new SclPoint(s, "call");
                                Add(fcp);
                                foreach (var r in ArgRefs().Where(s.Reads.Contains)) s.TiaReadPoint[r] = fcp;
                            }
                            Add(new SclPoint(s, "return") { CallRefId = callRef, CallName = callName });
                        }
                        else if (ssi == "FC")
                        {
                            var fcp = new SclPoint(s, "call");
                            Add(fcp);
                            foreach (var r in ArgRefs().Where(s.Reads.Contains)) s.TiaReadPoint[r] = fcp;
                            Add(new SclPoint(s, "return") { CallRefId = callRef, CallName = callName });
                            if (si == "STAss") Add(new SclPoint(s, "store"));
                        }
                        else if (ssi is "FB" or "DB" && !instruction && _memory && !((string?)sub.Attribute("Deco") ?? "").StartsWith("ArrayElement", StringComparison.Ordinal))
                        {
                            // memory-only code: before-call point only for an input loaded from a
                            // variable, the return point, one point after all output copies
                            if (VariableInput())
                            {
                                var bcp = new SclPoint(s, "call");
                                Add(bcp);
                                foreach (var r in ArgRefs().Where(s.Reads.Contains)) s.TiaReadPoint[r] = bcp;
                            }
                            Add(new SclPoint(s, "return") { CallRefId = callRef, CallName = callName });
                            if (sub.Parent?.Descendants().Any(e => e.Name.LocalName == "Param" && (string?)e.Attribute("SI") == "ParaOut") == true)
                                Add(new SclPoint(s, "store"));
                        }
                        else if (ssi is "FB" or "DB" && !instruction)
                        {
                            // FB call: start, parameters passed, right after the call, + one store per output
                            // assignment (=>). System FBs such as TON have no extra points.
                            var bcp = new SclPoint(s, "call");
                            Add(bcp);
                            foreach (var r in ArgRefs().Where(s.Reads.Contains)) s.TiaReadPoint[r] = bcp;
                            Add(new SclPoint(s, "return") { CallRefId = callRef, CallName = callName });
                            var call = sub.Parent;
                            int outs = call?.Descendants().Count(e => e.Name.LocalName == "Param" && (string?)e.Attribute("SI") == "ParaOut") ?? 0;
                            for (int k = 0; k < outs; k++) Add(new SclPoint(s, "store"));
                        }
                        else if (ssi == "DB" && instruction && _memory)
                        {
                            // IEC timer call (#t1(IN := …, PT := …, Q => …)): no point of its own except one after
                            // the output copies, when outputs are assigned
                            if (sub.Parent?.Descendants().Any(e => e.Name.LocalName == "Param" && (string?)e.Attribute("SI") == "ParaOut") == true)
                                Add(new SclPoint(s, "store"));
                        }
                        else if (ssi == "Instruction" && _fb && NestedConversion(sub))
                        {
                            // operands outside the conversion are loaded after it (#acc in #acc + INT_TO_DINT(#num))
                            var ccp = new SclPoint(s, "call");
                            Add(ccp);
                            var inside = ArgRefs().ToHashSet();
                            foreach (var r in s.Reads.Where(r => !inside.Contains(r))) s.TiaReadPoint[r] = ccp;
                        }
                    }
                    break;
                }
            }
        }
    }

    /// <summary>Statements that compile without debug points: listed, but without code points.</summary>
    private void WalkWithoutPoints(IEnumerable<XElement> stmts, int depth)
    {
        int n = Points.Count;
        var outer = _sink;
        _sink = new List<object>();
        Walk(stmts, depth);
        _sink = outer;
        Points.RemoveRange(n, Points.Count - n);
    }

    /// <summary>The branch ends with an assignment to a variable in memory (not a temp): a store point follows.</summary>
    private bool EndsWithStore(XElement statements)
    {
        var last = Kids(statements).LastOrDefault();
        if (last is null || (string?)last.Attribute("SI") != "STAss") return false;
        if (OwnDescendants(last).Any(e => e.Name.LocalName == "Sub" && (string?)e.Attribute("SI") is "FB" or "DB" or "FC")) return false;
        var target = OwnDescendants(last).FirstOrDefault(e => e.Name.LocalName == "SymVa");
        string? sy = (string?)target?.Attribute("SyId");
        return sy is null || !_symToRef.TryGetValue(sy, out var r) || !_isTemp(r);
    }

    /// <summary>The branch ends with an assignment whose right side is computed (not a literal or named constant).</summary>
    private bool EndsWithComputedValue(XElement statements)
    {
        var last = Kids(statements).LastOrDefault();
        if (last is null || (string?)last.Attribute("SI") != "STAss") return false;
        var rhs = last.Elements().LastOrDefault(e => e.Name.LocalName == "Expression");
        if (rhs is null) return false;
        return rhs.DescendantsAndSelf().Any(e => e.Name.LocalName == "SymVa" && (string?)e.Attribute("SyId") is { } sy &&
                                                 _symToRef.TryGetValue(sy, out var r) && !_isConstant(r));
    }

    /// <summary>CASE selector that is a plain variable (no expression such as #x MOD 4).</summary>
    private static bool PlainSelector(XElement caseStmt)
    {
        var expr = caseStmt.Elements().FirstOrDefault(e => e.Name.LocalName == "Expression")
                   ?? caseStmt.Descendants().FirstOrDefault(e => e.Name.LocalName == "Expression");
        return expr is not null && !expr.Descendants().Any(e => e.Name.LocalName == "Expression");
    }

    /// <summary>The last statement of the branch assigns a Bool constant (<c>#firstCall := FALSE;</c>).</summary>
    private static bool EndsWithBoolConstant(XElement statements)
    {
        var last = Kids(statements).LastOrDefault();
        var rhs = last?.Elements().LastOrDefault(e => e.Name.LocalName == "Expression");
        return (string?)last?.Attribute("SI") == "STAss" && (string?)rhs?.Attribute("SI") == "ExprPrimC" &&
               rhs.Elements().Any(e => (string?)e.Attribute("SI") == "ConstBool");
    }

    /// <summary>
    /// A system instruction whose result is an operand of a further operation adds a point in FB code: conversions
    /// (<c>INT_TO_DINT(#num) + …</c>, <c>INT_TO_REAL(#cnt) / 10.0</c>) and math functions
    /// (<c>SIN(#angle) * #amp</c>, <c>2.0 * ABS(…)</c>). An instruction that is the whole right side does not.
    /// </summary>
    private static bool NestedConversion(XElement sub)
    {
        var expr = sub.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Expression");
        return expr?.Parent?.Name.LocalName == "Expression";
    }

    private static IEnumerable<XElement> Kids(XElement statements) => statements.Elements().Where(e => e.Name.LocalName == "Statement");
}
