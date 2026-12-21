using System.Globalization;
using System.Text.RegularExpressions;
using OpenPEData.Blocks.Mc7;

namespace OpenPEData.Projects.Step7.Structure;

/// <summary>Reads the access to a member of a parameter back from the statements the compiler made of it. A parameter
/// that is a structure or a data type is handed over as a pointer: the compiler saves the accumulators, opens the data
/// block of the pointer, loads its address into the address register and restores the accumulators, then the statement
/// itself follows with an address relative to the register. BLD 5 (function) or BLD 18 (function block) stands in
/// front of these statements.</summary>
internal static class ParameterAccess
{
    private static readonly Regex Relative = new(@"^(?:(B|W|D) )?\[AR1,P#(\d+)\.([0-7])\]$", RegexOptions.CultureInvariant);
    private static readonly Regex InstanceWord = new(@"^DIW (?:\[AR2,P#(\d+)\.0\]|(\d+))$", RegexOptions.CultureInvariant);

    /// <summary>The statements with every such access written as one statement with the name of the member; the other
    /// statements stay as they are. Both lists stay in step.</summary>
    public static (IReadOnlyList<Mc7Statement> Named, IReadOnlyList<Mc7Statement> Plain) Fold(
        IReadOnlyList<Mc7Statement> named, IReadOnlyList<Mc7Statement> plain, CallContext context)
    {
        if (plain.Count != named.Count || !plain.Any(s => s is { Operation: "BLD", Operand: "5" or "18" }))
            return (named, plain);
        var resultNamed = new List<Mc7Statement>(named.Count);
        var resultPlain = new List<Mc7Statement>(plain.Count);
        for (var i = 0; i < plain.Count; i++)
        {
            if (plain[i] is { Operation: "BLD", Operand: "5" or "18" } && Read(named, plain, i, context) is var (statement, last))
            {
                resultNamed.Add(statement);
                resultPlain.Add(statement);
                i = last;
                continue;
            }
            resultNamed.Add(named[i]);
            resultPlain.Add(plain[i]);
        }
        return (resultNamed, resultPlain);
    }

    private static (Mc7Statement Statement, int Last)? Read(IReadOnlyList<Mc7Statement> named, IReadOnlyList<Mc7Statement> plain, int begin, CallContext context)
    {
        bool Is(int i, string operation, string? operand = null) =>
            i < plain.Count && named[i].Label.Length == 0 && plain[i].Operation == operation && (operand is null || plain[i].Operand == operand);

        // the accumulators are saved
        var i = begin + 1;
        if (!Is(i, "T") || !Is(i + 1, "TAK", "") || !Is(i + 2, "T"))
            return null;
        string first = plain[i].Operand, second = plain[i + 2].Operand;
        i += 3;

        DeclaredVariable? parameter;
        if (Is(i, "L") && InstanceWord.Match(plain[i].Operand) is { Success: true } word)
        {
            // function block: the pointer lies in the instance
            var at = int.Parse(word.Groups[1].Success ? word.Groups[1].ValueSpan : word.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
            var relative = word.Groups[1].Success;
            var address = relative ? $"DID [AR2,P#{at + 2}.0]" : $"DID {at + 2}";
            if (!Is(i + 1, "T") || !Is(i + 2, "OPN", $"DB [{plain[i + 1].Operand}]") || !Is(i + 3, "L", address) || !Is(i + 4, "LAR1", ""))
                return null;
            var name = context.Instance.FirstOrDefault(v => v.BitAddress == at * 8 && v.Bits == 0).Path;
            parameter = name is null ? null : Declared(context, name);
            i += 5;
        }
        else if (Is(i, "L") && named[i].Operand.StartsWith("P##", StringComparison.Ordinal))
        {
            // function: the parameter is a pointer to the pointer
            if (!Is(i + 1, "LAR1", "") || !Is(i + 2, "L", "W [AR1,P#0.0]") || !Is(i + 3, "T") || !Is(i + 4, "OPN", $"DB [{plain[i + 3].Operand}]")
                || !Is(i + 5, "L", "D [AR1,P#2.0]") || !Is(i + 6, "LAR1", ""))
                return null;
            parameter = Declared(context, named[i].Operand[3..]);
            i += 7;
        }
        else
            return null;

        // the accumulators are restored, then the access follows
        if (parameter is null || !Is(i, "L", second) || !Is(i + 1, "L", first) || i + 2 >= plain.Count || named[i + 2].Label.Length > 0
            || Relative.Match(plain[i + 2].Operand) is not { Success: true } access)
            return null;
        var bits = access.Groups[1].Value switch { "B" => 8, "W" => 16, "D" => 32, _ => 1 };
        var bit = int.Parse(access.Groups[2].ValueSpan, CultureInfo.InvariantCulture) * 8 + (access.Groups[3].ValueSpan[0] - '0');
        var layout = new DeclarationLayout(context.DeclarationOf);
        layout.PlaceType(parameter.Type, parameter.Members);
        if (layout.Placed.FirstOrDefault(v => v.BitAddress == bit && v.Bits == bits && v.Path.Length > 0).Path is not { } member)
            return null;
        var offset = plain[begin].Offset;
        return (new Mc7Statement
        {
            Offset = offset,
            Length = plain[i + 2].Offset + plain[i + 2].Length - offset,
            Label = named[begin].Label,
            Operation = plain[i + 2].Operation,
            Operand = "#" + parameter.Name + member,
        }, i + 2);
    }

    private static DeclaredVariable? Declared(CallContext context, string name) =>
        context.Own.Where(s => s.Name != "TEMP").SelectMany(s => s.Variables).FirstOrDefault(v => v.Name == name);
}
