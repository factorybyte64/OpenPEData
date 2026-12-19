using System.Text.RegularExpressions;
using OpenPEData.Online.S7CommPlus.Blocks;

namespace OpenPEData.Tests.Online;

/// <summary>Source text from the block data a CPU delivers (SCL, LAD, STL, GRAPH); the data is in Online\Fixtures.</summary>
public static class OnlineSourceTests
{
    static string Render(string block, string type, int number, string name)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", block);
        string? Read(string pattern) => Directory.GetFiles(dir, pattern).Select(File.ReadAllText).FirstOrDefault();
        var bodies = Directory.GetFiles(dir, "2533_*_BodyDescription.xml")
            .OrderBy(f => int.Parse(Path.GetFileName(f).Split('_')[1]))
            .Select(File.ReadAllText).ToList();
        var titles = string.Concat(Directory.GetFiles(dir, "2585_*_NetworkTitles.xml").Select(File.ReadAllText));
        return SclRenderer.RenderBlock(type, number, name, Read("2544_*.xml"), Read("2546_*.xml"), bodies, null, Read("2583_*.xml"), titles);
    }

    [Test]
    public static void Scl()
    {
        var c = new Check("scl source");
        var src = Render("FC1", "FC", 1, "FC_SclCalc");
        foreach (var part in new[]
        {
            "FUNCTION \"FC_SclCalc\" : Int", "LIMIT : Int := 100;", "#values[#i] := #i * 2;", "3..5:",
            "#FC_SclCalc := MIN(IN1 := #a, IN2 := #b);", "END_CASE;", "(* block comment *)", "END_REGION",
        })
            H.Contains(c, src, part);
        c.True(!src.Contains("/*?", StringComparison.Ordinal), "nothing unresolved");
        c.Done();
    }

    [Test]
    public static void Lad()
    {
        var c = new Check("lad source");
        var src = Render("FC2", "FC", 2, "FC_LadLogic");
        foreach (var part in new[]
        {
            "\"DB_LogicTest\".q2 := (\"DB_LogicTest\".a OR \"DB_LogicTest\".c) AND NOT \"DB_LogicTest\".d;",
            "IF P_TRIG(\"DB_LogicTest\".b, \"DB_LogicTest\".edgeMem) THEN \"DB_LogicTest\".q3 := TRUE; END_IF;",
            "IF \"DB_LogicTest\".x > 5 THEN \"DB_LogicTest\".y := \"DB_LogicTest\".x; END_IF;",
            "\"DB_LogicTest\".r := \"FC_SclCalc\"(",
            "\"DB_LogicTest\".r := \"DB_LogicTest\".x + \"DB_LogicTest\".y;",
        })
            H.Contains(c, src, part);
        c.True(!src.Contains("/*?", StringComparison.Ordinal), "nothing unresolved");
        c.Done();
    }

    [Test]
    public static void Stl()
    {
        var c = new Check("stl source");
        var src = Render("FC7", "FC", 7, "FC_StlLab");
        foreach (var part in new[] { "Network 1: Logic (STL)", "AN    #inB;", "O     \"DB_LogicTest\".c;", "big:  L     100;", "end:  NOP   0;" })
            H.Contains(c, src, part);
        c.Done();
    }

    [Test]
    public static void Graph()
    {
        var c = new Check("graph source");
        var src = Render("FB13", "FB", 13, "FbGraph2");
        foreach (var part in new[] { "INITIAL_STEP Step1 (*#1*):", "D   \"gq4\", T#5MS;", "INTERLOCK := \"cz_d\";", "TO Step1 (jump)" })
            H.Contains(c, src, part);
        // simultaneous branch after Trans1, alternative branch after Step4
        foreach (var pattern in new[]
        {
            @"TRANSITION Trans1 \(\*#1\*\)\s+FROM Step1\s+TO Step2, Step3",
            @"TRANSITION Trans2 \(\*#2\*\)\s+FROM Step2, Step3\s+TO Step4",
            @"TRANSITION Trans4 \(\*#4\*\)\s+FROM Step4\s+TO Step6",
        })
            c.True(Regex.IsMatch(src, pattern), pattern);
        c.Done();
    }
}
