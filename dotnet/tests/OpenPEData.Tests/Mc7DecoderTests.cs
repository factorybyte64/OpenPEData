using System.Text.RegularExpressions;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Tests;

/// <summary>Statements from compiled code. In samples\step7\stl300 the functions FC 100 and above hold one statement
/// per network, and the title of the network is the statement as it was written in the source.</summary>
public static partial class Mc7DecoderTests
{
    static string Sample(params string[] parts) =>
        Path.Combine([Program.Root, "samples", "step7", "stl300", .. parts]);

    [GeneratedRegex(@"\b(?:[a-g]\d{3}|M\d{3})\b")]
    private static partial Regex LabelName();

    [GeneratedRegex(@"^(\S+) DB(\d+)\.(DB[XBWD]) (.*)$")]
    private static partial Regex QualifiedAccess();

    /// <summary>What the source says in another way than the code keeps it.</summary>
    static readonly Dictionary<string, string> Written = new()
    {
        ["L 32768"] = "L L#32768",
        ["L 65535"] = "L L#65535",
        ["L TOD#0:0:0.0"] = "L TOD#0:0:0.000",
        ["L TOD#1:2:3.4"] = "L TOD#1:2:3.400",
        // the pointer to a temporary variable is a pointer into the local data
        ["L P##PAR5"] = "L P#L 0.0",
        ["LAR1 P##PAR5"] = "LAR1 P#L 0.0",
        ["LAR2 P##PAR5"] = "LAR2 P#L 0.0",
    };

    /// <summary>Label names are not kept in the code: numbers them in the order they occur.</summary>
    static string Labels(string text)
    {
        var names = new List<string>();
        return LabelName().Replace(text, m =>
        {
            if (!names.Contains(m.Value))
                names.Add(m.Value);
            return "@" + names.IndexOf(m.Value);
        });
    }

    static string Text(Step7Network n) =>
        string.Join(" ; ", n.Statements.Select(s => (s.Label.Length > 0 ? s.Label + ": " : "") + s));

    [Test]
    public static void StatementsOfTheSource()
    {
        var c = new Check("MC7 statements of the source");
        using var p = Step7Project.Open(Sample());
        var blocks = p.GetContent().Programs[0].Blocks.Where(b => b.Type == "FC" && b.Number is >= 100 and <= 121).ToList();
        c.Eq(8, blocks.Count, "functions with statements");
        int networks = 0, calls = 0;
        foreach (var n in blocks.SelectMany(b => b.Networks))
        {
            networks++;
            var title = n.Title;
            if (title.StartsWith("CALL "))
            {
                // a call is kept as the statements that pass the parameters
                calls++;
                c.True(n.Statements.All(s => s.IsKnown), $"{title}: all statements known");
                c.True(n.Statements[0].ToString().StartsWith("BLD ") && n.Statements[^1].ToString().StartsWith("BLD "), $"{title}: framed by BLD");
                continue;
            }
            var expected = Written.GetValueOrDefault(title, title);
            expected = QualifiedAccess().Replace(expected, "OPN DB $2 ; $1 $3 $4");
            var actual = Labels(Text(n));
            if (title.Length == 60)
                expected = expected[..expected.LastIndexOf(' ')];
            expected = Labels(expected);
            // a title holds 60 characters at most
            if (title.Length == 60 && actual.Length > expected.Length)
                actual = actual[..expected.Length];
            if (actual != expected)
                c.Fail($"network '{title}': decoded '{Text(n)}'");
            else
                c.True(true, title);
        }
        c.Eq(1279, networks, "networks");
        c.Eq(6, calls, "calls");
        c.Done();
    }

    [Test]
    public static void BlocksOfTheSample()
    {
        var c = new Check("MC7 blocks of the sample");
        using var p = Step7Project.Open(Sample());
        var blocks = p.GetContent().Programs[0].Blocks;
        foreach (var b in blocks.Where(b => b.Type is "OB" or "FB" or "FC"))
        {
            var all = Mc7Decoder.Decode(b.Code.Span);
            c.True(all.All(s => s.IsKnown), $"{b.Name}: all statements known");
            c.Eq(b.CodeLength, all.Sum(s => s.Length), $"{b.Name}: the statements cover the code");
            c.Eq("BE", all[^1].ToString(), $"{b.Name}: ends with the block end");
            c.Eq(all.Count - (b.Language == "SCL" ? 0 : 1), b.Networks.Sum(n => n.Statements.Count), $"{b.Name}: every statement but the block end is in a network (SCL: the one network holds the block end)");
        }

        // jumps and their labels
        var fb1 = blocks.Single(b => b.Name == "FB1");
        var jumps = Mc7Decoder.Decode(fb1.Code.Span).Where(s => s.JumpTarget >= 0).ToList();
        c.Eq(2, jumps.Count, "jumps of FB1");

        // the parameters of a function, with and without names
        var fc1 = blocks.Single(b => b.Name == "FC1");
        c.Eq("L #Raw ; ITD ; L #Factor ; ITD ; *D ; T #Product", Text(fc1.Networks[0]), "names of the declaration");
        var plain = Mc7Decoder.Decode(fc1.Code.Span).Take(6);
        c.Eq("L #PAR1 ; ITD ; L #PAR2 ; ITD ; *D ; T LD 0", string.Join(" ; ", plain), "without names");
        var named = Mc7Decoder.Decode(fc1.Code.Span, new Mc7Names { Parameters = ["Raw", "Factor"], Local = (address, bits) => address == 0 && bits == 32 ? "P" : null });
        c.Eq("L #Raw|L #Factor|T #P|L #P|= #PAR4|T #PAR3", string.Join("|", named.Where(s => s.Operand.StartsWith('#')).Select(s => s.ToString()).Distinct()), "names given");
        c.True(jumps.All(j => j.Operand.StartsWith('M')), "every jump names its label");

        // a call of a function: the pointers to the parameters belong to the call
        var call = blocks.SelectMany(b => b.Networks).Single(n => n.Title.StartsWith("CALL FC 1 ")).Statements.Single(s => s.Operation == "UC");
        c.Eq("UC FC 1", call.ToString(), "call");
        c.Eq("P#M 30.0|P#V 13.0|P#M 32.0|P#M 30.0", string.Join("|", call.Parameters), "parameters of the call");
        c.Done();
    }

    /// <summary>The networks of a block of an STL source: the statements with single spaces.</summary>
    static List<string> SourceNetworks(string source, string blockLine)
    {
        var lines = source.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(l => l.StartsWith(blockLine));
        var networks = new List<string>();
        List<string>? current = null;
        for (var i = lines.FindIndex(start, l => l == "BEGIN") + 1; i < lines.Count && !lines[i].StartsWith("END_"); i++)
        {
            var line = lines[i].Trim();
            if (line == "NETWORK")
            {
                if (current is not null)
                    networks.Add(string.Join(" ; ", current));
                current = [];
            }
            else if (line.Length > 0 && !line.StartsWith("TITLE") && current is not null)
                current.Add(string.Join(' ', line.TrimEnd(';').Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        }
        if (current is not null)
            networks.Add(string.Join(" ; ", current));

        return networks;
    }

    /// <summary>The source closes a call with brackets and commas.</summary>
    static string Call(string statement) =>
        statement.Contains("CALL ") || statement.Contains(" := ") ? statement.TrimEnd('(', ',', ')', ' ').Replace(" , ", ", ") : statement;

    static string LineText(Step7Network n) =>
        string.Join(" ; ", n.Lines.Select(s => (s.Label.Length > 0 ? s.Label + ": " : "") + s));

    [Test]
    public static void LikeTheSource()
    {
        var c = new Check("MC7 like the source");
        using var p = Step7Project.Open(Sample());
        var program = p.GetContent().Programs[0];
        var source = program.Sources.Single(s => s.Name == "basic_en").Text;
        foreach (var (name, line) in new[] { ("FC1", "FUNCTION FC 1 "), ("FB1", "FUNCTION_BLOCK FB 1"), ("OB1", "ORGANIZATION_BLOCK OB 1") })
        {
            var block = program.Blocks.Single(b => b.Name == name);
            var written = SourceNetworks(source, line);
            c.Eq(written.Count, block.Networks.Count, $"{name}: networks");
            for (var i = 0; i < written.Count && i < block.Networks.Count; i++)
            {
                // the source closes a call with brackets and commas
                var expected = string.Join(" ; ", written[i].Split(" ; ").Select(Call));
                c.Eq(expected, LineText(block.Networks[i]), $"{name} network {i + 1}");
            }
        }
        var fb1 = program.Blocks.Single(b => b.Name == "FB1");
        c.Eq("IN,OUT,IN_OUT,STAT,TEMP", string.Join(",", fb1.Interface.Select(s => s.Name)), "sections of the function block");
        c.Eq("Start : BOOL|Stop : BOOL|Setpoint : INT", string.Join("|", fb1.Interface[0].Variables), "inputs");
        c.Eq("100", fb1.Interface[0].Variables[2].InitialValue, "initial value");
        c.Eq("Speed setpoint", fb1.Interface[0].Variables[2].Comment, "comment of a variable");
        var db1 = program.Blocks.Single(b => b.Name == "DB1");
        c.Eq("STAT", string.Join(",", db1.Interface.Select(s => s.Name)), "section of the data block");
        c.Eq("Cycles : INT|Limit : INT|Enable : BOOL|Done : BOOL|Level : REAL|Stamp : DATE_AND_TIME|Motor : UDT 1|Values : ARRAY [1..4] OF WORD|Delay : S5TIME|Total : DINT",
            string.Join("|", db1.Interface[0].Variables), "variables of the data block");
        var udt = program.Blocks.Single(b => b.Type == "UDT");
        c.Eq("Label : STRING[8]", udt.Interface[0].Variables[^1].ToString(), "string");
        c.Eq("'M1'", udt.Interface[0].Variables[^1].InitialValue, "initial value of the string");
        c.Done();
    }

    [Test]
    public static void CallsOfTheSource()
    {
        var c = new Check("MC7 calls of the source");
        using var p = Step7Project.Open(Sample());
        var program = p.GetContent().Programs[0];
        var source = program.Sources.Single(s => s.Name == "opcodes_en").Text;
        var calls = 0;
        foreach (var (name, line) in new[] { ("FC123", "FUNCTION FC 123 "), ("FB2", "FUNCTION_BLOCK FB 2"), ("FB4", "FUNCTION_BLOCK FB 4") })
        {
            var block = program.Blocks.Single(b => b.Name == name);
            // the source closes a call with brackets and commas; a bit as a pointer is written as a pointer
            var written = SourceNetworks(source, line).Select(n => string.Join(" ; ", n.Split(" ; ")
                .Select(s => Call(s).Replace("PAR2 := M 12.0", "PAR2 := P#M 12.0")))).ToList();
            c.Eq(written.Count, block.Networks.Count, $"{name}: networks");
            for (var i = 0; i < written.Count && i < block.Networks.Count; i++)
            {
                c.Eq(written[i], LineText(block.Networks[i]), $"{name} network {i + 1}: {block.Networks[i].Title}");
                calls += block.Networks[i].Lines.Count(s => s.Operation == "CALL");
            }
        }
        c.Eq(23, calls, "calls");

        var fc = program.Blocks.Single(b => b.Name == "FC122").Networks[3];
        c.Eq("CALL FC 1 // Scale | Raw := MW 10 // The raw value | Factor := 2 | RET_VAL := MW 12 // The result | Overflow := M 1.0 | A M 1.0 // After the call | CALL FC 2 // Plain call | NOP 0 // Last",
            string.Join(" | ", fc.Lines.Select(s => s + (s.Comment.Length > 0 ? " //" + s.Comment : ""))), "comments of a call and its parameters");
        var call = fc.Lines[0];
        c.Eq((fc.CodeOffset, "CALL", "FC 1"), (call.Offset, call.Operation, call.Operand), "the call");
        c.Eq(fc.Statements.TakeWhile(s => s.ToString() != "BLD 2").Sum(s => s.Length) + 2, call.Length, "the call covers its statements");
        c.Eq(("", "Raw := MW 10"), (fc.Lines[1].Operation, fc.Lines[1].Operand), "a parameter");
        var german = program.Blocks.Single(b => b.Name == "FC123").Networks[2].Lines;
        c.Eq("CALL FC 1 | Raw := DB1.DBW 0 | Factor := EW 4 | RET_VAL := AW 4 | Overflow := A 1.0", string.Join(" | ", german.Select(s => s.ToString(Mc7Mnemonics.German))), "German mnemonics");
        c.True(p.ToText().Contains("              CALL FC 1\n                  Raw := MW 10\n"), "text");
        c.Done();
    }

    [Test]
    public static void LinesWithComments()
    {
        var c = new Check("MC7 lines with comments");
        using var p = Step7Project.Open(Sample());
        var fc = p.GetContent().Programs[0].Blocks.Single(b => b.Name == "FC122");
        static string Lines(Step7Network n) => string.Join(" | ", n.Lines.Select(s => (s.Label.Length > 0 ? s.Label + ": " : "") + s + (s.Comment.Length > 0 ? " //" + s.Comment : "")));
        c.Eq("Comments", fc.Title, "title");
        c.Eq("Block comment, first line\nsecond line\n", fc.Comment, "comment of the block");
        c.Eq("Network comment, first line\nsecond line", fc.Networks[0].Comment, "comment of the network");
        c.Eq("A I 0.0 // Start button | A I 0.1 | = Q 0.0 // Lamp", Lines(fc.Networks[0]), "comments behind statements");
        c.Eq("A I 0.2 | JC done // Leave |  // A line of its own | NOP 0 | done: NOP 0 // Target", Lines(fc.Networks[1]), "label and a line of comment");
        c.Eq("L DB1.DBW 0 // Combined access | OPN DB 1 | L DBW 0 // Two statements | T MW 100", Lines(fc.Networks[2]), "access with the data block");
        c.Eq("", fc.Networks[1].Lines[2].Operation, "a line of comment has no operation");
        c.Eq("OPN DB 1 ; L DBW 0 ; OPN DB 1 ; L DBW 0 ; T MW 100", Text(fc.Networks[2]), "the statements of the code");
        var access = fc.Networks[2].Lines[0];
        c.Eq((fc.Networks[2].CodeOffset, 6), (access.Offset, access.Length), "the line covers both statements");
        c.Eq("L DB1.DBW 0", access.ToString(Mc7Mnemonics.German), "German mnemonics of the access");
        c.Eq("L DB1.DBW 0 // Combined access", fc.Networks[2].ToJson()["lines"]![0]!.GetValue<string>(), "JSON");
        c.Eq("done: NOP 0 // Target", fc.Networks[1].ToJson()["lines"]![4]!.GetValue<string>(), "JSON with label");
        c.True(p.ToText().Contains("              JC done // Leave\n              // A line of its own\n"), "text");
        c.Done();
    }

    [Test]
    public static void GermanMnemonics()
    {
        var c = new Check("MC7 German mnemonics");
        string De(params byte[] code) => string.Join(" ; ", Mc7Decoder.Decode(code).Select(s => s.ToString(Mc7Mnemonics.German)));
        c.Eq("U E 0.0", De(0xC0, 0x00), "input bit");
        c.Eq("UN A 4.3", De(0xE3, 0x84), "output bit");
        c.Eq("= A 300.1", De(0x41, 0x21, 0x01, 0x2C), "output bit, long form");
        c.Eq("L EB 5 ; T AW 6", De(0x4A, 0x05, 0x53, 0x86), "load and transfer");
        c.Eq("L PEW 256 ; T PAW 256", De(0x7E, 0x02, 0x01, 0x00, 0x7E, 0x06, 0x01, 0x00), "peripheral words");
        c.Eq("U Z 9 ; ZV Z 9 ; L Z#10", De(0xB8, 0x09, 0x6C, 0x09, 0x30, 0x08, 0x00, 0x10), "counter");
        c.Eq("SE T 5 ; SV T 5 ; SI T 5 ; SA T 5", De(0x24, 0x05, 0x1C, 0x05, 0x34, 0x05, 0x14, 0x05), "timers");
        c.Eq("SPA M001 ; NOP 0", De(0x70, 0x0B, 0x00, 0x02, 0x00, 0x00), "jump");
        c.Eq("SPBN M001 ; NOP 0", De(0xFF, 0xB8, 0x00, 0x02, 0x00, 0x00), "conditional jump");
        c.Eq("AUF DB 1 ; U DBX 0.0 ; TDB", De(0x20, 0x01, 0x00, 0x40, 0x00, 0x00, 0xFB, 0x7C), "data block");
        c.Eq("L P#E 1.0 ; LAR1 P#A 2.0", De(0x38, 0x04, 0x81, 0x00, 0x00, 0x08, 0xFE, 0x03, 0x82, 0x00, 0x00, 0x10), "pointers");
        c.Eq("U E [AR1,P#0.0] ; U BIE ; UW ; BEA", De(0x79, 0x10, 0x00, 0x00, 0xFF, 0xE0, 0x41, 0x00, 0x65, 0x01), "others");
        c.Eq("L MW 10 ; U M 1.0", De(0x12, 0x0A, 0x80, 0x01), "memory is the same in both");
        c.Done();
    }

    [Test]
    public static void AnyBytes()
    {
        var c = new Check("MC7 any bytes");
        var random = new Random(7);
        var statements = 0;
        for (var i = 0; i < 20000; i++)
        {
            var code = new byte[random.Next(0, 40)];
            random.NextBytes(code);
            var list = Mc7Decoder.Decode(code);
            statements += list.Count;
            if (list.Sum(s => s.Length) != code.Length)
                c.Fail($"the statements do not cover {Convert.ToHexString(code)}");
        }
        c.True(statements > 0, "random bytes decode without an exception");
        var unknown = Mc7Decoder.Decode([0x03, 0x00, 0x12]);
        c.Eq(2, unknown.Count, "unknown bytes");
        c.True(!unknown[0].IsKnown && unknown[0].Operand == "0300", "unknown statement holds its bytes");
        c.True(!unknown[1].IsKnown && unknown[1].Length == 1, "a single byte at the end");
        c.Eq(0, Mc7Decoder.Decode([]).Count, "no code");
        c.Done();
    }
}
