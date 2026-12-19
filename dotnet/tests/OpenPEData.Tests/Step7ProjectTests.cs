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
        c.Done();
    }

    [Test]
    public static void SymbolTable()
    {
        var c = new Check("STEP 7 symbol table");
        using var p = Step7Project.Open(Path.Combine(Program.Root, "samples", "step7", "stl300"));
        var program = p.GetContent().Programs[0];
        var symbols = program.Symbols.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        c.Eq("Delay_Timer=T 1|Motor_Control=FB 1|Motor_On=Q 0.0|Part_Counter=C 1|Plant_Data=DB 1|SET_CLK=SFC 0|Scale=FC 1|Setpoint=MW 10|Start_Button=I 0.0|Stop_Button=I 0.1|TIME_TCK=SFC 64",
            string.Join("|", symbols.Select(s => s.ToString().Replace(" = ", "="))), "symbols");
        var start = symbols.Single(s => s.Name == "Start_Button");
        c.Eq(("BOOL", "Start button of the motor"), (start.DataType, start.Comment), "data type and comment");
        c.Eq("FB 1", symbols.Single(s => s.Name == "Motor_Control").DataType, "data type of a block");
        c.Eq("", symbols.Single(s => s.Name == "Delay_Timer").Comment, "no comment");
        c.Eq(11, program.ToJson()["symbols"]!.AsArray().Count, "JSON");
        c.True(p.ToText().Contains("    Symbols  11\n"), "text");
        c.Eq(0, p.GetIssues().Count, "nothing unreadable");
        using var empty = Step7Project.Open(Sample());
        c.Eq(0, empty.GetContent().Programs[0].Symbols.Count, "a table without symbols");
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
