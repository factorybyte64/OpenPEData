using System.Globalization;
using OpenPEData.Blocks.Mc7;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Reads the sequencer of a function block written in S7-GRAPH. The compiled block holds one network per
/// transition (label T and its number), supervision (V), interlock (L) and step (S); the name follows as the comment
/// of its first line. The static data hold the tables that chain them: PSTT and NSTT name the step before and behind
/// a transition, ASSJ and ASSB the further steps of a simultaneous branch that ends or begins there, SINI the initial
/// steps and LSTT the transitions that jump.</summary>
internal static class GraphSequence
{
    public static Step7Sequence? Read(IReadOnlyList<Step7Network> networks, List<DeclaredSection> declaration, Func<string, List<DeclaredSection>?> typeOf)
    {
        var variables = declaration.Where(s => s.Name != "TEMP").SelectMany(s => s.Variables).ToList();
        int[]? Table(string name) => variables.FirstOrDefault(v => v.Name == name) is { } v ? Numbers(v) : null;
        if (Table("PSTT") is not { } before || Table("NSTT") is not { } behind)
            return null;
        int[] joined = Table("ASSJ") ?? [], branched = Table("ASSB") ?? [], initial = Table("SINI") ?? [], jumps = Table("LSTT") ?? [];

        var parts = new Dictionary<(char Kind, int Number), (Step7Network Network, List<Mc7Statement> Body, string Name)>();
        foreach (var network in networks)
        {
            if (network.Lines.Count == 0 || network.Lines[0].Label is not { Length: > 1 } label || "TVLS".IndexOf(label[0]) < 0
                || !int.TryParse(label.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0)
                continue;
            // a transition, supervision or interlock begins with an empty statement that carries the label
            var body = network.Lines.Skip(label[0] == 'S' ? 0 : 1)
                .TakeWhile(s => !(s.Operation == "JU" && s.Operand.EndsWith("RET", StringComparison.Ordinal)))
                .Where(s => s.Operation.Length > 0)
                .Select(s => new Mc7Statement { Operation = s.Operation, Operand = s.Operand }).ToList();
            parts.TryAdd((label[0], number), (network, body, NameOf(network.Lines[0].Comment)));
        }
        if (!parts.Keys.Any(k => k.Kind == 'S'))
            return null;

        var stepNames = parts.Where(p => p.Key.Kind == 'S').ToDictionary(p => p.Key.Number, p => p.Value.Name.Length > 0 ? p.Value.Name : "S" + p.Key.Number);
        var transitionNames = parts.Where(p => p.Key.Kind == 'T').ToDictionary(p => p.Key.Number, p => p.Value.Name.Length > 0 ? p.Value.Name : "T" + p.Key.Number);

        // the variables of the steps and transitions by their address
        var layout = new DeclarationLayout(typeOf);
        layout.Place(declaration.Where(s => s.Name != "TEMP"));
        var placed = new Dictionary<(int Address, int Bits), string>();
        foreach (var v in layout.Placed)
        {
            if (v.Bits == 0)
                continue;
            var named = Member(v.Path, "G7S[", stepNames) ?? Member(v.Path, "G7T[", transitionNames);
            if (named is not null)
                placed.TryAdd((v.BitAddress, v.Bits), named);
        }
        var names = new Names(placed);
        Func<string, List<DeclaredSection>?> declarationOf = typeOf;

        var initialSteps = initial.Length > 1 ? initial.Skip(1).Take(Math.Max(0, initial[0] - 1)).ToHashSet() : [];
        var steps = new List<Step7SequenceStep>();
        foreach (var ((_, number), (network, body, _)) in parts.Where(p => p.Key.Kind == 'S').OrderBy(p => p.Key.Number))
        {
            var own = stepNames[number] + ".X";
            steps.Add(new Step7SequenceStep
            {
                Number = number,
                Name = stepNames[number],
                Comment = network.Comment,
                IsInitial = initialSteps.Contains(number),
                Actions = Actions(body, names, own),
                Interlock = parts.TryGetValue(('L', number), out var interlock) ? Condition(interlock.Body, names, declarationOf) : null,
                Supervision = parts.TryGetValue(('V', number), out var supervision) ? Condition(supervision.Body, names, declarationOf) : null,
            });
        }
        var transitions = new List<Step7SequenceTransition>();
        foreach (var ((_, number), (_, body, _)) in parts.Where(p => p.Key.Kind == 'T').OrderBy(p => p.Key.Number))
        {
            transitions.Add(new Step7SequenceTransition
            {
                Number = number,
                Name = transitionNames[number],
                Condition = Condition(body, names, declarationOf),
                From = Chain(number < before.Length ? before[number] : 0, joined),
                To = Chain(number < behind.Length ? behind[number] : 0, branched),
                IsJump = number < jumps.Length && jumps[number] != 0,
            });
        }
        return new Step7Sequence { Steps = steps, Transitions = transitions };
    }

    /// <summary>The name in the comment of the first line: the name, then the number in four digits.</summary>
    private static string NameOf(string comment)
    {
        var text = comment.Trim().TrimStart('(').Trim();
        var space = text.LastIndexOf(' ');
        return space > 0 && text.Length - space == 5 && text.AsSpan(space + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? text[..space].Trim() : text;
    }

    /// <summary>The numbers a byte or an array of bytes starts with: B#16#2, B#16#1 or 3 (B#16#0).</summary>
    private static int[] Numbers(DeclaredVariable v)
    {
        var numbers = new List<int>();
        foreach (var token in v.Initial.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var value = token;
            var repeat = 1;
            if (token.IndexOf('(') is > 0 and var open && token.EndsWith(')')
                && int.TryParse(token.AsSpan(0, open).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                repeat = Math.Min(count, 4096);
                value = token[(open + 1)..^1].Trim();
            }
            var digits = value[(value.LastIndexOf('#') + 1)..];
            if (!int.TryParse(digits, value.Contains("16#", StringComparison.Ordinal) ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                break;
            for (var i = 0; i < repeat; i++)
                numbers.Add(number);
        }
        return [.. numbers];
    }

    /// <summary>The steps of a group: the first one and those the table chains to it in a ring.</summary>
    private static List<int> Chain(int first, int[] ring)
    {
        var chain = new List<int>();
        for (var step = first; step > 0 && !chain.Contains(step) && chain.Count < 256; step = step < ring.Length ? ring[step] : first)
            chain.Add(step);
        return chain;
    }

    /// <summary>G7S[2].X as Clamp_on.X.</summary>
    private static string? Member(string path, string array, Dictionary<int, string> names)
    {
        if (!path.StartsWith(array, StringComparison.Ordinal) || path.IndexOf(']') is not (> 0 and var close) || close + 1 >= path.Length
            || !int.TryParse(path.AsSpan(array.Length, close - array.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            return null;
        return (names.TryGetValue(index, out var name) ? name : array[2] + index.ToString(CultureInfo.InvariantCulture)) + path[(close + 1)..];
    }

    private sealed class Names(Dictionary<(int Address, int Bits), string> placed)
    {
        /// <summary>The operand with the name of the variable of a step or transition it addresses.</summary>
        public string Of(string operand)
        {
            if (!operand.StartsWith("DI", StringComparison.Ordinal) || operand.Length < 5 || operand[3] != ' ')
                return operand;
            var bits = operand[2] switch { 'X' => 1, 'B' => 8, 'W' => 16, 'D' => 32, _ => 0 };
            var address = operand.AsSpan(4);
            var dot = address.IndexOf('.');
            if (bits == 0 || (bits == 1) != (dot > 0)
                || !int.TryParse(dot > 0 ? address[..dot] : address, NumberStyles.None, CultureInfo.InvariantCulture, out var at))
                return operand;
            var bit = 0;
            if (dot > 0 && !int.TryParse(address[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out bit))
                return operand;
            return placed.TryGetValue((at * 8 + bit, bits), out var name) ? name : operand;
        }
    }

    private static Step7LogicElement? Logic(List<Mc7Statement> statements, Func<string, List<DeclaredSection>?> declarationOf)
    {
        if (statements.Count == 0)
            return null;
        var rungs = LogicNetwork.Read(statements, declarationOf);
        return rungs.Count == 1 && rungs[0].Coils.Count == 0 ? rungs[0].Logic : null;
    }

    /// <summary>A condition: each of its parts is kept in a bit, then an empty statement NOP 1, then the logic of
    /// these bits.</summary>
    private static Step7LogicElement? Condition(List<Mc7Statement> body, Names names, Func<string, List<DeclaredSection>?> declarationOf)
    {
        var kept = new Dictionary<string, Step7LogicElement>(StringComparer.Ordinal);
        var split = body.FindIndex(s => s is { Operation: "NOP", Operand: "1" });
        var segment = new List<Mc7Statement>();
        for (var i = 0; i < split; i++)
        {
            if (body[i].Operation != "=")
            {
                segment.Add(body[i]);
                continue;
            }
            if (Logic(segment, declarationOf) is not { } part)
                return null;
            kept[body[i].Operand] = part;
            segment = [];
        }
        if (segment.Count > 0)
            return null;
        return Logic([.. body.Skip(split + 1)], declarationOf) is { } logic ? Resolved(logic, kept, names) : null;
    }

    private static Step7LogicElement Resolved(Step7LogicElement e, Dictionary<string, Step7LogicElement> kept, Names names)
    {
        if (e.Kind == Step7LogicKind.Operand && kept.TryGetValue(e.Operand, out var part))
        {
            var inner = Resolved(part, [], names);
            return e.IsNegated ? Copy(inner, !inner.IsNegated) : inner;
        }
        Step7LogicPin Pin(Step7LogicPin p) => new() { Name = p.Name, Operand = names.Of(p.Operand), Element = p.Element is null ? null : Resolved(p.Element, kept, names) };
        return new Step7LogicElement
        {
            Kind = e.Kind, Name = e.Name, Operand = names.Of(e.Operand), IsNegated = e.IsNegated,
            Inputs = [.. e.Inputs.Select(Pin)], Outputs = [.. e.Outputs.Select(Pin)],
        };
    }

    private static Step7LogicElement Copy(Step7LogicElement e, bool negated) =>
        new() { Kind = e.Kind, Name = e.Name, Operand = e.Operand, IsNegated = negated, Inputs = e.Inputs, Outputs = e.Outputs };

    /// <summary>The actions of a step: each ends where a bit is assigned, set or reset, a value is transferred or a
    /// block is called.</summary>
    private static List<Step7SequenceAction> Actions(List<Mc7Statement> body, Names names, string own)
    {
        var actions = new List<Step7SequenceAction>();
        var group = new List<Mc7Statement>();
        foreach (var s in body)
        {
            group.Add(s);
            if (s.Operation is not ("=" or "S" or "R" or "T" or "CALL" or "UC" or "CC" or "CU" or "CD" or "SP" or "SE" or "SD" or "SS" or "SF"))
                continue;
            actions.Add(Action(group, names, own));
            group = [];
        }
        if (group.Count > 0 && group.Any(s => s.Operation is not ("NOP" or "CLR" or "SET")))
            actions.Add(new Step7SequenceAction { Statements = [.. group.Select(s => Text(s, names))] });
        return actions;
    }

    private static string Text(Mc7Statement s, Names names) => (s.Operation + " " + names.Of(s.Operand)).TrimEnd();

    private static Step7SequenceAction Action(List<Mc7Statement> group, Names names, string own)
    {
        var last = group[^1];
        var statements = group.Select(s => Text(s, names)).ToList();
        var operand = names.Of(last.Operand);
        var loads = group.Where(s => s.Operation == "L").Select(s => names.Of(s.Operand)).ToList();
        if (last.Operation == "T")
            return new Step7SequenceAction { Qualifier = "N", Operand = operand + " := " + (loads.Count > 0 ? loads[^1] : "?"), Statements = statements };
        if (last.Operation is "CALL" or "UC" or "CC")
            return new Step7SequenceAction { Qualifier = "CALL", Operand = operand, Statements = statements };

        var qualifier = last.Operation == "=" ? "N" : last.Operation;
        var time = "";
        // the time of the step against a constant: assigned while it is below (L) or from when it is reached (D)
        var compare = group.FirstOrDefault(s => s.Operation is "<D" or "<=D" or ">D" or ">=D");
        if (compare is not null && loads.Count == 2 && loads.Count(l => l.Contains("T#", StringComparison.Ordinal)) == 1)
        {
            var constantFirst = loads[0].Contains("T#", StringComparison.Ordinal);
            time = constantFirst ? loads[0] : loads[1];
            // the comparison takes the value loaded first as its left side
            var reached = compare.Operation[0] == '<' ? constantFirst : !constantFirst;
            if (qualifier == "N")
                qualifier = reached ? "D" : "L";
        }
        var others = group.Where(s => s.Operation is "A" or "AN" or "O" or "ON" && s.Operand.Length > 0)
            .Select(s => (s.Operation.EndsWith('N') ? "NOT " : "") + names.Of(s.Operand)).Where(o => o != own).ToList();
        // not while the interlock of the step is not satisfied
        var step = own[..^1];
        if (others.Remove("NOT " + step + "LA"))
            qualifier += "C";
        // on an event of the step instead of while it is active
        var happened = others.FirstOrDefault(o => o.StartsWith(step, StringComparison.Ordinal) && o[step.Length..] is "S1" or "S0" or "V1" or "V0" or "L1" or "L0" or "A1" or "R1");
        if (happened is not null)
            others.Remove(happened);
        return new Step7SequenceAction
        {
            Event = happened?[step.Length..] ?? "", Qualifier = qualifier, Operand = operand, Time = time, Condition = string.Join(" AND ", others), Statements = statements,
        };
    }
}
