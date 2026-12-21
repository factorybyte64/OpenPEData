using OpenPEData.Projects.Step7;

namespace OpenPEData.Tests;

/// <summary>STEP 7 V5 project as typed results (samples\step7\basic300: one S7 program, blocks from an STL source, one
/// block saved in LAD and one in FBD).</summary>
public static class Step7ProjectTests
{
    static string Sample(params string[] parts) =>
        Path.Combine([Program.Root, "samples", "step7", "basic300", .. parts]);

    [Test]
    public static void ProjectInfo()
    {
        var c = new Check("STEP 7 project info");
        using var byFolder = Step7Project.Open(Sample());
        using var byFile = Step7Project.Open(Sample("Basic300.s7p"));
        foreach (var p in new[] { byFolder, byFile })
        {
            c.Eq("Basic300", p.Info.Name, "name");
            c.Eq(Step7ProjectKind.Project, p.Info.Kind, "kind");
            c.Eq(Guid.Parse("14DC1603-31DE-47A6-8089-69F5ED730363"), p.Info.Id, "id");
            c.Eq(new DateTime(2026, 12, 19), p.Info.Created?.Date, "created");
            c.True(p.Info.Modified >= p.Info.Created, "modified after created");
            c.Eq(Path.GetFullPath(Sample()), p.Info.Folder, "folder");
            c.Eq(0, p.GetIssues().Count, "issues");
        }
        c.True(Throws<NotAStep7ProjectException>(() => Step7Project.Open(Sample("hrs"))), "a folder without project file");
        c.True(Throws<NotAStep7ProjectException>(() => Step7Project.Open(Sample("hrs", "S7RESOFF.DBF"))), "a file that is no project file");
        c.True(Throws<NotAStep7ProjectException>(() => Step7Project.Open(Sample("nothing-here"))), "a path that does not exist");
        c.Done();
    }

    [Test]
    public static void ProgramAndBlocks()
    {
        var c = new Check("STEP 7 program and blocks");
        using var p = Step7Project.Open(Sample());
        var content = p.GetContent();
        c.Eq(1, content.Programs.Count, "programs");
        var program = content.Programs[0];
        c.Eq("S7 Program(1)", program.Name, "program name");
        c.Eq("OB1,FB1,FC1,FC2,FC3,DB1,DB2,UDT1", string.Join(",", program.Blocks.Select(b => b.Name)), "blocks in order");
        c.Eq("STL,STL,STL,LAD,FBD,DB,DB,", string.Join(",", program.Blocks.Select(b => b.Language)), "languages");

        var ob1 = program.Blocks[0];
        c.Eq("Main cycle", ob1.Title, "block title");
        c.Eq("0.1", ob1.Version, "version");
        c.Eq(132, ob1.CodeLength, "code length");
        c.Eq(false, ob1.IsKnowHowProtected, "not protected");
        c.Eq(new DateTime(2026, 12, 19), ob1.Modified?.Date, "code time stamp");
        c.Eq(new DateTime(1996, 2, 15), ob1.InterfaceModified?.Date, "interface time stamp of the organization block");
        c.Eq("Cycle counter|Motor|Timer and counter", string.Join("|", ob1.Networks.Select(n => n.Title)), "network titles");
        c.Eq("32,74,24", string.Join(",", ob1.Networks.Select(n => n.CodeLength)), "network code lengths");
        c.Eq(ob1.CodeLength - 2, ob1.Networks.Sum(n => n.CodeLength), "networks and the block end make up the code");
        c.True(ob1.Declaration.Contains("OB1_EV_CLASS : BYTE"), "declaration text");

        var fc2 = program.Blocks.Single(b => b.Name == "FC2");
        c.Eq("Ladder logic", fc2.Title, "title of the LAD block");
        c.Eq(6, fc2.Networks.Count, "networks of the LAD block");
        c.Eq("On delay", fc2.Networks[5].Title, "last network title");

        var db1 = program.Blocks.Single(b => b.Name == "DB1");
        c.Eq("Plant data", db1.Title, "title of the data block");
        c.Eq(0, db1.Networks.Count, "a data block has no networks");
        c.True(db1.Declaration.Contains("Cycles : INT"), "declaration of the data block");

        var udt = program.Blocks.Single(b => b.Type == "UDT");
        c.Eq("Motor data", udt.Title, "title of the data type");
        c.Eq(0, udt.CodeLength, "a data type has no code");
        c.True(udt.Declaration.Contains("Label : STRING  [8 ]"), "declaration of the data type");
        c.Eq(0, p.GetIssues().Count, "issues");
        c.Done();
    }

    [Test]
    public static void SourcesAndJson()
    {
        var c = new Check("STEP 7 sources and JSON");
        using var p = Step7Project.Open(Sample());
        var program = p.GetContent().Programs[0];
        c.Eq("basic_en,graphic_en", string.Join(",", program.Sources.Select(s => s.Name)), "sources");
        c.True(program.Sources.All(s => s.Language == "STL"), "source language");
        c.True(program.Sources[0].Text.StartsWith("TYPE UDT 1"), "source text");
        c.True(program.Sources[1].Text.Contains("FUNCTION FC 3 : VOID"), "second source text");

        var json = p.GetStructure();
        c.Eq("Basic300", json["name"]!.GetValue<string>(), "json name");
        c.Eq(8, json["programs"]![0]!["blocks"]!.AsArray().Count, "json blocks");
        c.Eq("FBD", json["programs"]![0]!["blocks"]![4]!["language"]!.GetValue<string>(), "json language");
        c.True(p.ToJson().Contains("\"title\": \"Main cycle\""), "json text");
        c.Done();
    }

    [Test]
    public static void TextAndExport()
    {
        var c = new Check("STEP 7 text and export");
        c.True(Step7Project.Probe(Sample()), "probe: folder");
        c.True(Step7Project.Probe(Sample("Basic300.s7p")), "probe: project file");
        c.True(!Step7Project.Probe(Sample("hrs")), "probe: another folder");
        c.True(!Step7Project.Probe(Sample("hrs", "S7RESOFF.DBF")), "probe: another file");
        c.True(!Step7Project.Probe(null) && !Step7Project.Probe("") && !Step7Project.Probe("\0"), "probe: no path");

        using var p = Step7Project.Open(Sample());
        var text = p.ToText().Split('\n');
        c.Eq("Basic300 (project)", text[0], "first line");
        c.Eq("  S7 Program(1)", text[1], "program");
        c.Eq("    OB1  STL  Main cycle", text[2], "block");
        c.Eq("      Network 1: Cycle counter", text[3], "network");
        c.True(text.Contains("              A I 0.2"), "statement");
        c.True(text.Contains("        nocn: NOP 0"), "label");
        c.True(text.Contains("    basic_en  STL source"), "source");
        c.True(p.ToText(OpenPEData.Blocks.Mc7.Mc7Mnemonics.German).Contains("              U E 0.2\n"), "German mnemonics");

        var dir = Path.Combine(Path.GetTempPath(), "openpedata-step7-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = p.ExportSources(dir);
            c.Eq(2, files.Count, "source files");
            c.Eq(Path.Combine(dir, "S7 Program(1)", "basic_en.awl"), files[0], "path of the first source");
            c.True(File.ReadAllBytes(files[0]).AsSpan().SequenceEqual(File.ReadAllBytes(Sample("s7asrcom", "00000001", "00000002.AWL"))), "the file is the source of the project");
            c.Eq(2, p.ExportSources(dir).Count, "a second export overwrites");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        c.Done();
    }

    [Test]
    public static void ValuesOfDataBlocks()
    {
        var c = new Check("STEP 7 values of data blocks");
        using var p = Step7Project.Open(Sample());
        var blocks = p.GetContent().Programs[0].Blocks;
        static string Text(Step7DataValue v) => $"{v.Address} {v.Name} {v.DataType} {v.InitialValue}|{v.ActualValue}";
        var db1 = blocks.Single(b => b.Name == "DB1").Values;
        c.Eq(17, db1.Count, "variables of the data block");
        c.Eq("0.0 Cycles INT |0", Text(db1[0]), "integer");
        c.Eq("2.0 Limit INT 500|500", Text(db1[1]), "initial value");
        c.Eq("4.0 Enable BOOL TRUE|TRUE", Text(db1[2]), "bit");
        c.Eq("4.1 Done BOOL |FALSE", Text(db1[3]), "second bit of the byte");
        c.Eq("6.0 Level REAL 2.500000e+01|2.500000e+001", Text(db1[4]), "real");
        c.Eq("10.0 Stamp DATE_AND_TIME |DT#90-1-1-0:0:0.000", Text(db1[5]), "date and time");
        c.Eq("18.0 Motor.Speed INT 100|100", Text(db1[6]), "member of a data type");
        c.Eq("26.0 Motor.Label STRING[8] 'M1'|'M1'", Text(db1[10]), "string");
        c.Eq("38.0 Values[2] WORD |W#16#0", Text(db1[12]), "element of an array");
        c.Eq("44.0 Delay S5TIME S5T#2S|S5T#2S", Text(db1[15]), "S5 time");
        c.Eq("46.0 Total DINT L#100000|L#100000", Text(db1[16]), "double integer");
        c.Eq("Cycle counter", db1[0].Comment, "comment");

        var db2 = blocks.Single(b => b.Name == "DB2").Values;
        c.Eq("0.0 Start|0.1 Stop|2.0 Setpoint|4.0 Running|6.0 Speed|8.0 Starts|10.0 Edge|12.0 Data.Speed|14.0 Data.Run|14.1 Data.Fault|16.0 Data.Current|20.0 Data.Label",
            string.Join("|", db2.Select(v => v.Address + " " + v.Name)), "instance data block");
        c.Eq("100", db2[2].ActualValue, "value in the instance");
        c.Eq(0, blocks.Single(b => b.Name == "FB1").Values.Count, "a code block has no values");
        c.Eq("Limit", blocks.Single(b => b.Name == "DB1").ToJson()["values"]![1]!["name"]!.GetValue<string>(), "JSON");

        // current data from the CPU laid out along the declaration
        var block = blocks.Single(b => b.Name == "DB1");
        var data = block.Code.ToArray();
        data[0] = 0x00;
        data[1] = 0x2A;
        data[4] = 0x02;
        var online = block.ValuesOf(data);
        c.Eq("0.0 Cycles INT |42", Text(online[0]), "online value");
        c.Eq("4.0 Enable BOOL TRUE|FALSE", Text(online[2]), "online bit");
        c.Eq("4.1 Done BOOL |TRUE", Text(online[3]), "online second bit");
        c.Eq("", block.ValuesOf(data.AsSpan(0, 2))[1].ActualValue, "beyond the data");
        c.Eq(0, blocks.Single(b => b.Name == "FB1").ValuesOf(data).Count, "a code block lays out nothing");
        c.Eq("DB1", block.ToStamp().ToString(), "comparison stamp");
        c.Eq(block.Checksum, block.ToStamp().Checksum, "checksum from the project");

        // the state of an S7-GRAPH sequencer from its instance data block
        using var graph = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var graphBlocks = graph.GetContent().Programs[0].Blocks;
        var sequence = graphBlocks.Single(b => b.Type == "FB" && b.Number == 10).Sequence!;
        var instance = graphBlocks.Single(b => b.Type == "DB" && b.Number == 10);
        var idle = sequence.StateOf(instance.Values);
        c.Eq("", idle.Mode, "no mode before the first run");
        c.Eq(0, idle.ActiveSteps.Count, "no step active");
        c.Eq(sequence.Steps.Count, idle.Steps.Count, "a state per step");
        var running = instance.Code.ToArray();
        running[8] |= 0x08;                               // AUTO_ON
        running[187] |= 0x01;                             // G7S[2].X
        running[190] = 0x00; running[191] = 0x00; running[192] = 0x05; running[193] = 0xDC;   // G7S[2].T
        running[10] |= 0x03;                              // G7T[0].TV and TT, no transition
        var state = sequence.StateOf(instance.ValuesOf(running));
        c.Eq("Automatic", state.Mode, "mode");
        c.Eq("2", string.Join(" ", state.ActiveSteps), "active step");
        c.Eq("S2 Fill: active T#1S500MS", state.Steps.Single(s => s.IsActive).ToString(), "step with its time");
        c.Eq(0, state.Transitions.Count(t => t.IsValid), "bits of the unused element 0 belong to no transition");
        c.Eq("Mode Automatic\nS2 Fill: active T#1S500MS\n", state.ToText(), "text");
        c.Eq(true, state.ToJson()["steps"]![1]!["active"]!.GetValue<bool>(), "JSON");
        Assert.Throws<ArgumentNullException>(() => sequence.StateOf(null!), "state without values");
        c.Done();
    }

    [Test]
    public static void SymbolTable()
    {
        var c = new Check("STEP 7 symbol table");
        using var p = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var program = p.GetContent().Programs[0];
        var symbols = program.Symbols.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        c.Eq("Delay_Timer=T 1|Motor_Control=FB 1|Motor_On=Q 0.0|Part_Counter=C 1|Plant_Data=DB 1|SET_CLK=SFC 0|Scale=FC 1|Setpoint=MW 10|Start_Button=I 0.0|Stop_Button=I 0.1|TIME_TCK=SFC 64|WR_USMSG=SFC 52",
            string.Join("|", symbols.Select(s => s.ToString().Replace(" = ", "="))), "symbols");
        var start = symbols.Single(s => s.Name == "Start_Button");
        c.Eq(("BOOL", "Start button of the motor"), (start.DataType, start.Comment), "data type and comment");
        c.Eq("FB 1", symbols.Single(s => s.Name == "Motor_Control").DataType, "data type of a block");
        c.Eq("", symbols.Single(s => s.Name == "Delay_Timer").Comment, "no comment");
        c.Eq(12, program.ToJson()["symbols"]!.AsArray().Count, "JSON");
        c.True(p.ToText().Contains("    Symbols  12\n"), "text");
        c.Eq(0, p.GetIssues().Count, "nothing unreadable");
        using var empty = Step7Project.Open(Sample());
        c.Eq(0, empty.GetContent().Programs[0].Symbols.Count, "a table without symbols");
        c.Done();
    }

    [Test]
    public static void LogicOfNetworks()
    {
        var c = new Check("STEP 7 logic of networks");
        using var p = Step7Project.Open(Sample());
        var blocks = p.GetContent().Programs[0].Blocks;
        string[] expected =
        [
            "I 1.0 AND NOT I 1.1 -> = Q 1.0",
            "(I 1.2 OR Q 1.1) AND NOT I 1.3 -> = Q 1.1",
            "I 1.4 -> S Q 1.2",
            "I 1.5 -> R Q 1.2",
            "CMP >I(IN1 := MW 20, IN2 := MW 22) -> = Q 1.4",
            "S_ODT T 2(S := I 1.6, TV := S5T#3S, R := , BI := , BCD := ) -> = Q 1.3",
        ];
        foreach (var name in new[] { "FC2", "FC3" })
        {
            var networks = blocks.Single(b => b.Name == name).Networks;
            c.Eq(string.Join("\n", expected), string.Join("\n", networks.Select(n => string.Join(" | ", n.Rungs))), name);
        }
        var latch = blocks.Single(b => b.Name == "FC2").Networks[1].Rungs[0];
        c.Eq(Step7LogicKind.And, latch.Logic!.Kind, "series");
        c.Eq(Step7LogicKind.Or, latch.Logic.Inputs[0].Element!.Kind, "parallel branch first");
        c.True(latch.Logic.Inputs[1].Element!.IsNegated, "normally closed contact");
        var timer = blocks.Single(b => b.Name == "FC2").Networks[5].Rungs[0].Logic!;
        c.Eq(("S_ODT", "T 2", "TV", "S5T#3S"), (timer.Name, timer.Operand, timer.Inputs[1].Name, timer.Inputs[1].Operand), "timer box");
        c.Eq("Box", timer.ToJson()["kind"]!.GetValue<string>(), "JSON");
        c.Eq(6, blocks.Single(b => b.Name == "FC2").ToJson()["networks"]!.AsArray().Count(n => n!["rungs"]!.AsArray().Count == 1), "JSON of the networks");
        // statements that are no logic: a network with loads and transfers
        c.Eq(0, blocks.Single(b => b.Name == "FC1").Networks.Sum(n => n.Rungs.Count), "a network with arithmetic has no rungs");
        c.Done();
    }

    /// <summary>Statements as the compiler writes them for LAD and FBD networks, read back as logic.</summary>
    [Test]
    public static void LogicOfStatements()
    {
        var c = new Check("STEP 7 logic of statements");
        static string Logic(string statements, params string[] outputs)
        {
            var lines = statements.Split("; ").Select(text =>
            {
                if (text.Contains(" := ", StringComparison.Ordinal))
                    return new OpenPEData.Blocks.Mc7.Mc7Statement { Operand = text };
                var space = text.IndexOf(' ');
                return new OpenPEData.Blocks.Mc7.Mc7Statement { Operation = space < 0 ? text : text[..space], Operand = space < 0 ? "" : text[(space + 1)..] };
            }).ToList();
            var declaration = new List<OpenPEData.Projects.Step7.Structure.DeclaredSection>
            {
                new("OUT", [.. outputs.Select(o => new OpenPEData.Projects.Step7.Structure.DeclaredVariable { Name = o })]),
            };
            return string.Join(" | ", OpenPEData.Projects.Step7.Structure.LogicNetwork.Read(lines, name => name == "FB 1" ? declaration : null));
        }
        c.Eq("SR Q 4.2(S := I 0.5, R := I 0.6)", Logic("A I 0.5; S Q 4.2; A I 0.6; R Q 4.2; NOP 0"), "flip-flop, reset last");
        c.Eq("RS M 1.0(R := I 0.1, S := I 0.0 OR NOT I 0.2) -> = Q 1.0", Logic("A I 0.1; R M 1.0; A(; O I 0.0; ON I 0.2; ); S M 1.0; A M 1.0; = Q 1.0"), "flip-flop with output");
        c.Eq("", Logic("A I 0.0; S Q 0.0; A I 0.1; R Q 0.1"), "a second logic behind the coils is no rung of a diagram");
        c.Eq("(I 0.0 AND I 0.1) OR (I 0.2 AND I 0.3) -> = Q 0.0", Logic("A I 0.0; A I 0.1; O; A I 0.2; A I 0.3; = Q 0.0"), "OR of ANDs");
        c.Eq("NOT (I 0.0 AND I 0.1) -> = Q 0.0; = Q 0.1", Logic("A I 0.0; A I 0.1; NOT; = Q 0.0; = Q 0.1"), "negation, two coils");
        c.Eq("I 0.0 XOR I 0.1 -> = Q 0.0", Logic("X I 0.0; X I 0.1; = Q 0.0"), "exclusive OR");
        c.Eq("S_OFFDT #Timer(S := #On, TV := S5T#4S, R := I 0.1, BI := MW 2, BCD := ) -> = #Fan",
            Logic("A #On; L S5T#4S; SF #Timer; A I 0.1; R #Timer; L #Timer; T MW 2; NOP 0; A #Timer; = #Fan"), "timer with reset and time left");
        c.Eq("FB 1, DB 1(On := I 1.0, Off := I 1.1 AND I 1.2, Speed := MW 2, Runs := Q 5.0)",
            Logic("A I 1.0; = L 20.0; BLD 103; A I 1.1; A I 1.2; = L 20.1; BLD 103; CALL FB 1, DB 1; On := L 20.0; Off := L 20.1; Speed := MW 2; Runs := Q 5.0; NOP 0", "Runs"), "block call");
        c.Eq("", Logic("L MW 0; T MW 2"), "no logic");
        c.Eq("", Logic("A I 0.0; A(; O I 0.1"), "open bracket");
        c.Eq("", Logic("A I 0.0; = L 20.0; BLD 103; A I 0.1; = Q 0.0"), "kept logic without a call");
        c.Done();
    }

    [Test]
    public static void DiagramsOfNetworks()
    {
        var c = new Check("STEP 7 diagrams of networks");
        using var p = Step7Project.Open(Sample());
        var blocks = p.GetContent().Programs[0].Blocks;
        static List<string> Texts(OpenPEData.Graphics.SceneDrawing d) => [.. d.Root.Children.OfType<OpenPEData.Graphics.SceneText>().Select(t => t.Text)];
        var networks = blocks.Single(b => b.Name == "FC2").Networks;
        foreach (var kind in new[] { Step7DiagramKind.Ladder, Step7DiagramKind.FunctionBlock })
        {
            for (var i = 0; i < networks.Count; i++)
            {
                var drawing = Step7Diagram.Draw(networks[i], kind);
                c.True(drawing is { Width: > 100 and < 600, Height: > 40 and < 300 }, $"{kind}: network {i + 1} is drawn");
                c.True(drawing!.ToSvg().StartsWith("<svg", StringComparison.Ordinal), $"{kind}: network {i + 1} as SVG");
            }
        }
        var ladder = Texts(Step7Diagram.Draw(networks[1], Step7DiagramKind.Ladder)!);
        c.Eq("I 1.2|Q 1.1|I 1.3|Q 1.1", string.Join("|", ladder), "ladder: operands of the latch");
        var blocksOfLatch = Texts(Step7Diagram.Draw(networks[1], Step7DiagramKind.FunctionBlock)!);
        c.True(blocksOfLatch.Contains(">=1") && blocksOfLatch.Contains("&") && blocksOfLatch.Contains("="), "function blocks: OR, AND and assignment");
        var timer = Texts(Step7Diagram.Draw(networks[5], Step7DiagramKind.Ladder)!);
        c.True(new[] { "S_ODT", "T 2", "S", "TV", "S5T#3S", "R", "Q", "BI", "BCD", "Q 1.3" }.All(timer.Contains), "ladder: timer box with its pins");
        c.True(Step7Diagram.Draw(networks[2], Step7DiagramKind.Ladder)!.Root.Children.OfType<OpenPEData.Graphics.SceneText>().Any(t => t.Text == "S"), "ladder: set coil");
        c.True(Step7Diagram.Draw(blocks.Single(b => b.Name == "FC1").Networks[0], Step7DiagramKind.Ladder) is null, "a network without logic has no diagram");
        c.Done();
    }

    [Test]
    public static void LadderElements()
    {
        var c = new Check("STEP 7 ladder elements");
        using var p = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var networks = p.GetContent().Programs[0].Blocks.Single(b => b.Name == "FC4").Networks;
        string[] expected =
        [
            "P M 10.0(I 2.0) -> = Q 2.0",
            "N M 10.1(I 2.1) -> = Q 2.1",
            "I 2.2 -> = Q 2.2; [I 2.3] = Q 2.3",
            "MOVE(EN := I 2.4, IN := MW 30, OUT := MW 32)",
            "ADD_I(EN := I 2.5, IN1 := MW 30, IN2 := MW 32, OUT := MW 34) -> = Q 2.4",
            "S_CU C 1(CU := I 2.6, S := I 2.7, PV := C#5, R := I 3.0, CV := MW 36, CV_BCD := MW 38) -> = Q 2.5",
            "NOT (I 3.2) -> = Q 2.6",
            "",
            "M 11.0 -> [MOVE(EN := NOT I 4.0, IN := MW 40, OUT := MW 42)]; [MOVE(EN := I 4.1 AND I 4.2, IN := MW 44, OUT := MW 46)]",
            "M 11.1 -> [I 4.3] S Q 3.0; [NOT I 4.4] S Q 3.1",
            "M 11.2 -> [NOT I 4.5] = Q 3.2; [I 4.6 AND I 4.7] = Q 3.3; [I 5.0 OR I 5.1] = Q 3.4",
            "M 11.3 -> [MOVE(IN := MW 48, OUT := MW 50)]; R Q 3.5",
            "# M 11.4(I 3.5) AND I 3.6 -> = Q 3.6",
            "I_DI(EN := I 5.2, IN := MW 52, OUT := MD 54)",
            "WAND_W(EN := I 5.3, IN1 := MW 58, IN2 := MW 60, OUT := MW 62)",
            "SHL_W(EN := I 5.4, IN := MW 66, N := MW 64, OUT := MW 68)",
            "ROUND(EN := MOVE(EN := I 5.5, IN := MW 70, OUT := MW 72), IN := MD 74, OUT := MD 78)",
            "MOVE(EN := MOVE(EN := I 5.6 AND CMP >I(IN1 := MW 82, IN2 := MW 84), IN := MW 86, OUT := MW 88), IN := MW 90, OUT := MW 92)",
            "MOVE(IN := MW 94, OUT := MW 96)",
            "ADD_I(EN := MOVE(IN := MW 98, OUT := MW 100), IN1 := MW 102, IN2 := MW 104, OUT := MW 106)",
            "I 5.7 -> SAVE ",
            "NOT SR M 12.0(S := I 6.0, R := I 6.1) -> = Q 3.7",
            "SR M 12.1(S := I 6.2, R := I 6.3 OR I 6.4) AND I 6.5 -> = Q 4.0",
            "I 6.6 -> [MOVE(EN := MOVE(IN := MW 108, OUT := MW 110), IN := MW 112, OUT := MW 114)]; [MOVE(EN := MOVE(IN := MW 116, OUT := MW 118), IN := MW 120, OUT := MW 122)]",
        ];
        c.Eq(string.Join("\n", expected), string.Join("\n", networks.Select(n => string.Join(" | ", n.Rungs))), "rungs");
        var branch = networks[2].Rungs[0];
        c.True(branch.Coils[0].Condition is null && branch.Coils[1].Condition is { Operand: "I 2.3" }, "branch: the second coil has its own contact");
        c.Eq("condition", string.Join(",", branch.Coils[1].ToJson().Select(k => k.Key).Skip(2)), "branch as JSON");
        var move = networks[3].Rungs[0].Logic!;
        c.Eq(("MOVE", "EN", "IN", "MW 30", "OUT", "MW 32"),
            (move.Name, move.Inputs[0].Name, move.Inputs[1].Name, move.Inputs[1].Operand, move.Outputs[0].Name, move.Outputs[0].Operand), "move box");
        var counter = networks[5].Rungs[0].Logic!;
        c.Eq("CU,S,PV,R / CV,CV_BCD", string.Join(",", counter.Inputs.Select(i => i.Name)) + " / " + string.Join(",", counter.Outputs.Select(o => o.Name)), "counter pins");
        c.Eq(0, networks[7].Rungs.Count, "an assignment within the logic is shown as statements");
        static List<string> Texts(OpenPEData.Graphics.SceneDrawing d) => [.. d.Root.Children.OfType<OpenPEData.Graphics.SceneText>().Select(t => t.Text)];
        foreach (var kind in new[] { Step7DiagramKind.Ladder, Step7DiagramKind.FunctionBlock })
            for (var i = 0; i < networks.Count; i++)
                if (i != 7)
                    c.True(Step7Diagram.Draw(networks[i], kind) is { Width: > 100 and < 700, Height: > 40 and < 400 }, $"{kind}: network {i + 1} is drawn");
        c.True(networks[8].Rungs[0].Coils.All(x => x is { Kind: "", Operand: "", Condition.Name: "MOVE" }), "a branch that ends in a box has no coil");
        c.Eq("M 11.0|MOVE|I 4.0|EN|MW 40|IN|ENO|OUT|MW 42|MOVE|I 4.1|I 4.2|EN|MW 44|IN|ENO|OUT|MW 46",
            string.Join("|", Texts(Step7Diagram.Draw(networks[8], Step7DiagramKind.Ladder)!)), "ladder: branches with boxes");
        c.Eq(2, Texts(Step7Diagram.Draw(networks[8], Step7DiagramKind.FunctionBlock)!).Count(x => x == "MOVE"), "function blocks: one box per branch");
        c.Eq("&|M 11.0|MOVE|&|I 4.0|EN|MW 40|IN|OUT|MW 42|ENO|MOVE|&|I 4.1|I 4.2|EN|MW 44|IN|OUT|MW 46|ENO",
            string.Join("|", Texts(Step7Diagram.Draw(networks[8], Step7DiagramKind.FunctionBlock)!)), "function blocks: the logic of the rung is drawn once, the branches hang behind it");
        c.Eq("SR|M 12.0|I 6.0|S|I 6.1|R|Q|NOT|Q 3.7", string.Join("|", Texts(Step7Diagram.Draw(networks[21], Step7DiagramKind.Ladder)!)), "ladder: flip-flop and inverted result");
        c.Eq("=|Q 4.0|&|SR|M 12.1|I 6.2|S|>=1|I 6.3|I 6.4|R|Q|I 6.5",
            string.Join("|", Texts(Step7Diagram.Draw(networks[22], Step7DiagramKind.FunctionBlock)!)), "function blocks: flip-flop and a condition");
        c.Eq("&|I 6.6|MOVE|MOVE|EN|MW 108|IN|OUT|MW 110|ENO|EN|MW 112|IN|OUT|MW 114|ENO|MOVE|MOVE|EN|MW 116|IN|OUT|MW 118|ENO|EN|MW 120|IN|OUT|MW 122|ENO",
            string.Join("|", Texts(Step7Diagram.Draw(networks[23], Step7DiagramKind.FunctionBlock)!)), "function blocks: branches with boxes in a row");
        c.Eq("...|EN", string.Join("|", Texts(Step7Diagram.Draw(networks[18], Step7DiagramKind.FunctionBlock)!).Skip(1).Take(2)), "function blocks: an enable input without a condition is open");
        c.Eq("I 5.7|SAVE", string.Join("|", Texts(Step7Diagram.Draw(networks[20], Step7DiagramKind.Ladder)!)), "ladder: the result is saved");
        c.Eq("ADD_I|MOVE|EN|MW 98|IN|ENO|OUT|MW 100|EN|MW 102|IN1|MW 104|IN2|ENO|OUT|MW 106",
            string.Join("|", Texts(Step7Diagram.Draw(networks[19], Step7DiagramKind.Ladder)!)), "ladder: boxes without a condition");
        c.Eq("I 3.5|#|M 11.4|I 3.6|Q 3.6", string.Join("|", Texts(Step7Diagram.Draw(networks[12], Step7DiagramKind.Ladder)!)), "ladder: connector");
        c.Eq("I 2.0|P|M 10.0|Q 2.0", string.Join("|", Texts(Step7Diagram.Draw(networks[0], Step7DiagramKind.Ladder)!)), "ladder: edge");
        c.True(new[] { "ADD_I", "EN", "ENO", "IN1", "IN2", "OUT", "MW 34", "Q 2.4" }.All(Texts(Step7Diagram.Draw(networks[4], Step7DiagramKind.Ladder)!).Contains), "ladder: box with EN and ENO");
        c.True(Texts(Step7Diagram.Draw(networks[6], Step7DiagramKind.Ladder)!).Contains("NOT"), "ladder: inverted result");
        c.Eq(2, Texts(Step7Diagram.Draw(networks[2], Step7DiagramKind.FunctionBlock)!).Count(x => x == "="), "function blocks: one assignment per branch");
        c.Done();
    }

    [Test]
    public static void LadderWithProgramStatus()
    {
        var c = new Check("STEP 7 ladder and function blocks with program status");
        using var p = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var network = p.GetContent().Programs[0].Blocks.Single(b => b.Name == "FC4").Networks[2];
        var rung = network.Rungs[0];
        // I 2.2 on, the branch contact I 2.3 off: Q 2.2 gets a signal, Q 2.3 none (STA 0x04, RLO 0x02)
        var words = new Dictionary<int, int>
        {
            [rung.Logic!.Address] = 0x06,
            [rung.Coils[0].Address] = 0x06,
            [rung.Coils[1].Condition!.Address] = 0x00,
            [rung.Coils[1].Address] = 0x00,
        };
        c.True(words.Keys.All(a => a >= 0) && words.Count == 4, "every element knows its statement");
        static string Colors(OpenPEData.Graphics.SceneDrawing d) => d.ToSvg().ToUpperInvariant();
        foreach (var kind in new[] { Step7DiagramKind.Ladder, Step7DiagramKind.FunctionBlock })
        {
            var plain = Colors(Step7Diagram.Draw(network, kind)!);
            var status = Colors(Step7Diagram.Draw(network, kind, words)!);
            c.True(!plain.Contains("009933", StringComparison.Ordinal) && !plain.Contains("1F5FD0", StringComparison.Ordinal), $"{kind}: offline without colours");
            c.True(status.Contains("009933", StringComparison.Ordinal), $"{kind}: a signal is drawn green");
            c.True(status.Contains("1F5FD0", StringComparison.Ordinal), $"{kind}: no signal is drawn blue");
        }
        var open = Colors(Step7Diagram.Draw(network, Step7DiagramKind.Ladder, words.ToDictionary(w => w.Key, _ => 0))!);
        c.True(open.Contains("009933", StringComparison.Ordinal) && open.Contains("1F5FD0", StringComparison.Ordinal),
            "ladder: the rail feeds an open contact, the line behind it has no signal");
        var unknown = Colors(Step7Diagram.Draw(network, Step7DiagramKind.Ladder, new Dictionary<int, int>())!);
        c.True(!unknown.Contains("009933", StringComparison.Ordinal) && !unknown.Contains("1F5FD0", StringComparison.Ordinal), "a network that did not run stays black");
        c.Done();
    }

    [Test]
    public static void SequencerOfGraphBlock()
    {
        var c = new Check("STEP 7 sequencer");
        using var p = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var blocks = p.GetContent().Programs[0].Blocks;
        var block = blocks.Single(b => b.Name == "FB10");
        c.Eq("GRAPH", block.Language, "language");
        c.True(blocks.Where(b => b.Name != "FB10").All(b => b.Sequence is null), "other blocks have no sequencer");
        var sequence = block.Sequence!;
        string[] steps =
        [
            "1 Idle initial: R Q 8.0; S1 R M 20.0; S0 S M 20.1",
            "2 Fill: S Q 8.0; NC Q 8.1",
            "3 Heat: N Q 8.2; D Q 8.3 T#5S",
            "4 Stir: N Q 8.4; L Q 8.5 T#2S",
            "5 Drain: N Q 8.6",
            "6 Rinse: N Q 8.7",
        ];
        static string Action(Step7SequenceAction a) =>
            string.Join(" ", new[] { a.Event, a.Qualifier, a.Operand, a.Time }.Where(x => x.Length > 0));
        c.Eq(string.Join("\n", steps), string.Join("\n", sequence.Steps.Select(s =>
            $"{s.Number} {s.Name}{(s.IsInitial ? " initial" : "")}: {string.Join("; ", s.Actions.Select(Action))}")), "steps and actions");
        c.Eq("Opens the inlet|I 8.5|I 8.6 AND I 8.7", $"{sequence.Steps[1].Comment.Trim()}|{sequence.Steps[1].Interlock}|{sequence.Steps[1].Supervision}", "comment, interlock and supervision");
        c.True(sequence.Steps.Where(s => s.Number != 2).All(s => s.Interlock is null && s.Supervision is null), "steps without interlock and supervision");
        string[] transitions =
        [
            "Transition 1 Start: S1 -> S2  when I 8.0 AND NOT I 8.1",
            "Transition 2 Filled: S2 -> S3 + S4  when I 8.2",
            "Transition 3 Heated: S3 + S4 -> S5  when I 8.3 AND (I 8.4 OR I 9.3)",
            "Transition 4 Empty: S5 -> S1  when I 9.0 AND NOT I 9.1",
            "Transition 5 Dirty: S5 -> S6  when I 9.0 AND I 9.1",
            "Transition 6 Rinsed: S6 -> S1  when I 9.2",
        ];
        c.Eq(string.Join("\n", transitions), string.Join("\n", sequence.Transitions), "transitions");
        c.Eq("4,6", string.Join(",", sequence.Transitions.Where(t => t.IsJump).Select(t => t.Number)), "jumps");
        c.True(sequence.ToText().Contains("Step 2 Fill") && block.ToText().StartsWith(sequence.ToText(), StringComparison.Ordinal), "text of the block starts with the sequencer");
        var json = block.ToJson()["sequence"]!;
        c.Eq((6, 6), (json["steps"]!.AsArray().Count, json["transitions"]!.AsArray().Count), "JSON");

        var drawing = Step7Diagram.Draw(sequence);
        var texts = new List<string>();
        void Collect(OpenPEData.Graphics.SceneNode node)
        {
            if (node is OpenPEData.Graphics.SceneText t)
                texts.Add(t.Text);
            if (node is OpenPEData.Graphics.SceneGroup g)
                foreach (var child in g.Children)
                    Collect(child);
        }
        Collect(drawing.Root);
        c.True(drawing is { Width: > 300 and < 3000, Height: > 300 and < 3000 }, "the chart has a size");
        c.True(new[] { "S1", "S6", "Idle", "Rinse", "T1", "T6", "Q 8.3", "T#5S" }.All(x => texts.Any(t => t.Contains(x, StringComparison.Ordinal))), "the chart names steps, transitions and actions");
        c.True(texts.Contains("C: I 8.5") && texts.Contains("V: I 8.6 AND I 8.7"), "the chart shows interlock and supervision");
        c.Done();
    }

    [Test]
    public static void SourceOfSclBlocks()
    {
        var c = new Check("STEP 7 SCL blocks");
        using var p = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var program = p.GetContent().Programs[0];
        var fc = program.Blocks.Single(b => b.Name == "FC20");
        var fb = program.Blocks.Single(b => b.Name == "FB20");
        c.Eq(("SCL", "SCL", "Limit a value"), (fc.Language, fb.Language, fc.Title), "language and title");
        c.Eq("SCL source(1)", fc.SourceName, "name of the source");
        c.True(fc.Source.StartsWith("FUNCTION FC20 : INT", StringComparison.Ordinal) && fc.Source.EndsWith("END_FUNCTION", StringComparison.Ordinal), "section of the function");
        c.True(fb.Source.StartsWith("FUNCTION_BLOCK FB20", StringComparison.Ordinal) && fb.Source.EndsWith("END_FUNCTION_BLOCK", StringComparison.Ordinal)
            && fb.Source.Contains("CASE Count OF", StringComparison.Ordinal), "section of the function block");
        c.True(!fc.Source.Contains("FUNCTION_BLOCK", StringComparison.Ordinal), "the section ends with the block");
        c.True(program.Blocks.Where(b => b.Language != "SCL").All(b => b.Source.Length == 0 && b.SourceName.Length == 0), "other blocks have no source text");
        c.True(fc.Networks.Count == 1 && fc.Networks[0].Lines.Count > 10, "the compiled code is read as statements");
        c.Eq("SCL source(1)", (string?)fc.ToJson()["sourceName"], "JSON");
        c.True(program.Blocks.Single(b => b.Name == "FC1").ToJson()["source"] is null, "JSON of a block without source text");

        const string text = "(* FUNCTION FC 7 : VOID\r\nEND_FUNCTION *)\r\n// FUNCTION FC7 : VOID\r\nfunction \"Limit\" : INT\r\nBEGIN\r\nEND_FUNCTION\r\nFUNCTION FC 7 : VOID // seven\r\nBEGIN\r\nEND_FUNCTION\r\nDATA_BLOCK DB 7\r\nBEGIN\r\nEND_DATA_BLOCK\r\nFUNCTION FC70 : VOID\r\n";
        c.Eq("FUNCTION FC 7 : VOID // seven\r\nBEGIN\r\nEND_FUNCTION", OpenPEData.Projects.Step7.Structure.SourceSections.Find(text, "FC7", []), "number with a blank, comments are skipped");
        c.Eq("function \"Limit\" : INT\r\nBEGIN\r\nEND_FUNCTION", OpenPEData.Projects.Step7.Structure.SourceSections.Find(text, "FC9", ["Limit"]), "symbolic name");
        c.Eq("DATA_BLOCK DB 7\r\nBEGIN\r\nEND_DATA_BLOCK", OpenPEData.Projects.Step7.Structure.SourceSections.Find(text, "DB7", []), "data block");
        c.True(OpenPEData.Projects.Step7.Structure.SourceSections.Find(text, "FC70", []) is null && OpenPEData.Projects.Step7.Structure.SourceSections.Find(text, "FB7", []) is null, "a block without end or not in the source");
        c.Done();
    }

    [Test]
    public static void ArchivedProject()
    {
        var c = new Check("STEP 7 archived project");
        var work = Path.Combine(Path.GetTempPath(), "OpenPEData.Tests", "step7zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var zip = Path.Combine(work, "project.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(Sample(), zip, System.IO.Compression.CompressionLevel.Fastest, includeBaseDirectory: true);
            c.True(Step7Project.Probe(zip), "the archive is a project");
            string folder;
            using (var p = Step7Project.Open(zip))
            {
                folder = p.Info.Folder;
                c.Eq(zip, p.Path, "path of the archive");
                c.True(Directory.Exists(folder), "unpacked while open");
                using var plain = Step7Project.Open(Sample());
                c.Eq(plain.ToText(), p.ToText(), "same content as the folder");
                c.Eq(0, p.GetIssues().Count, "nothing unreadable");
            }
            c.True(!Directory.Exists(folder), "the unpacked folder is removed");

            var other = Path.Combine(work, "other.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(other, System.IO.Compression.ZipArchiveMode.Create))
                archive.CreateEntry("readme.txt");
            c.True(!Step7Project.Probe(other), "an archive without a project file is no project");
            try { Step7Project.Open(other).Dispose(); c.Fail("an archive without a project opened"); }
            catch (NotAStep7ProjectException) { c.True(true, "an archive without a project is refused"); }
            var broken = Path.Combine(work, "broken.zip");
            File.WriteAllText(broken, "no archive");
            c.True(!Step7Project.Probe(broken), "a damaged archive is no project");
            try { Step7Project.Open(broken).Dispose(); c.Fail("a damaged archive opened"); }
            catch (NotAStep7ProjectException) { c.True(true, "a damaged archive is refused"); }
        }
        finally
        {
            Directory.Delete(work, true);
        }
        c.Done();
    }

    [Test]
    public static void DamagedProject()
    {
        var c = new Check("STEP 7 damaged project");
        var dir = Path.Combine(Path.GetTempPath(), "openpedata-step7-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyFolder(Sample(), dir);
            // no link file, a block folder cut off, a source file missing, the project file emptied
            File.Delete(Path.Combine(dir, "hrs", "linkhrs.lnk"));
            File.Delete(Path.Combine(dir, "s7asrcom", "00000001", "00000003.AWL"));
            File.WriteAllBytes(Path.Combine(dir, "Basic300.s7p"), []);
            var dbt = Path.Combine(dir, "ombstx", "offline", "00000001", "SUBBLK.DBT");
            File.WriteAllBytes(dbt, File.ReadAllBytes(dbt)[..9000]);

            using var p = Step7Project.Open(dir);
            c.Eq("Basic300", p.Info.Name, "name from the file name");
            var content = p.GetContent();
            var blocks = content.Programs.SelectMany(x => x.Blocks).ToList();
            c.Eq(8, blocks.Count, "the blocks are found without the link file");
            c.True(blocks.Any(b => b.Name == "OB1" && b.CodeLength == 132), "a block whose memos are complete");
            c.True(blocks.Any(b => b.CodeLength == 0 && b.Type == "FC"), "a block whose memos are cut off has no code");
            c.True(p.GetIssues().Any(i => i.Key == "Basic300.s7p"), "issue for the project file");

            File.Delete(Path.Combine(dir, "ombstx", "offline", "00000001", "SUBBLK.DBF"));
            using var q = Step7Project.Open(dir);
            c.Eq(0, q.GetContent().Programs.SelectMany(x => x.Blocks).Count(), "no blocks without the block table");
            c.True(q.GetIssues().Any(i => i.Key.StartsWith(@"ombstx\offline\")), "issue for the block folder");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        c.Done();
    }

    /// <summary>Projects of a local STEP 7 installation (not in the repository): every project below the folders named
    /// in the environment variable OPENPEDATA_STEP7_PROJECTS (separated by ;) must open without an exception.</summary>
    [Test]
    public static void LocalProjects()
    {
        var c = new Check("STEP 7 local projects");
        var roots = (Environment.GetEnvironmentVariable("OPENPEDATA_STEP7_PROJECTS") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(Directory.Exists).ToList();
        if (roots.Count == 0)
        {
            c.True(true, "OPENPEDATA_STEP7_PROJECTS not set, nothing to do");
            c.Done();
            return;
        }
        int projects = 0, blocks = 0, issues = 0;
        var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var issueTexts = new List<string>();
        var statements = 0;
        var unknown = new Dictionary<string, int>();
        var unknownIn = new Dictionary<string, string>();
        foreach (var file in roots.SelectMany(r => Directory.EnumerateFiles(r, "*.s7?", SearchOption.AllDirectories))
                     .Where(f => f.EndsWith(".s7p", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".s7l", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var p = Step7Project.Open(file);
                var content = p.GetContent();
                projects++;
                blocks += content.Programs.Sum(x => x.Blocks.Count);
                issues += p.GetIssues().Count;
                foreach (var b in content.Programs.SelectMany(x => x.Blocks))
                    kinds[$"{b.Type}/{b.Language}"] = kinds.GetValueOrDefault($"{b.Type}/{b.Language}") + 1;
                issueTexts.AddRange(p.GetIssues().Select(i => $"{p.Info.Name}: {i.Key}: {i.Message}"));
                foreach (var b in content.Programs.SelectMany(x => x.Blocks))
                    foreach (var s in b.Networks.SelectMany(n => n.Statements))
                    {
                        statements++;
                        if (!s.IsKnown)
                        {
                            var key = s.Operand.Length >= 4 ? s.Operand[..4] : s.Operand;
                            unknown[key] = unknown.GetValueOrDefault(key) + 1;
                            unknownIn.TryAdd(key, $"{p.Info.Name.Trim()} {b.Name} ({b.Language})");
                        }
                    }
                c.True(p.Info.Name.Length > 0, $"{file}: name");
                p.ToJson();
                p.GetHardware().ToJson();
                p.GetNetworks().ToJson();
            }
            catch (Exception e)
            {
                c.Fail($"{file}: {e.GetType().Name}: {e.Message}");
            }
        }
        Console.WriteLine($"    {projects} projects, {blocks} blocks, {issues} issues");
        Console.WriteLine("    " + string.Join(" ", kinds.Select(k => $"{k.Key}={k.Value}")));
        Console.WriteLine($"    {statements} statements, {unknown.Values.Sum()} unknown");
        foreach (var u in unknown.OrderByDescending(u => u.Value).Take(40))
            Console.WriteLine($"    unknown {u.Key}: {u.Value}, first in {unknownIn[u.Key]}");
        foreach (var text in issueTexts.Take(10))
            Console.WriteLine("    issue: " + text);
        c.Done();
    }

    static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
            File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from))
            CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
    }

    static bool Throws<T>(Action a) where T : Exception
    {
        try
        {
            a();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }
}
