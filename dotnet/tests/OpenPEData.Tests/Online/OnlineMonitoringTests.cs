using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Monitoring;

namespace OpenPEData.Tests.Online;

/// <summary>Encoders of the program status jobs and the safety gates in front of them.</summary>
public static class OnlineMonitoringTests
{
    static string Hex(byte[] b) => Convert.ToHexString(b);

    [Test]
    public static void JobEncoding()
    {
        var c = new Check("watch job");
        c.Eq("6C53", Hex(OperandAddress.Memory(10 * 8 + 3, true).Bytes), "M10.3");
        c.Eq("8C14", Hex(OperandAddress.Memory(20 * 8, false).Bytes), "MW20");
        c.Eq("D03604", Hex(OperandAddress.Db(13, 4 * 8)!.Bytes), "DB13.DBW4");
        c.Eq("D404B204", Hex(OperandAddress.Db(300, 4 * 8)!.Bytes), "DB300.DBW4");
        c.Eq("F8270A", Hex(OperandAddress.Instance(10 * 8)!.Bytes), "instance operand");
        c.Eq("8800", Hex(OperandAddress.Output(0, false).Bytes), "QB0");
        c.True(OperandAddress.Db(13, 4 * 8 + 1) is null, "bit-granular DB operand is not supported");

        var r = new WatchBlockRef(WatchBlockRef.Fb, 4, 0x18ECBC98F9D3BA90);
        c.Eq("1006000007" + "01020304" + "310603" + "03" + "5C04" + "37" + "18ECBC98F9D3BA90", Hex(r.Encode(7, 0x01020304)), "block reference");
        c.True(Hex((r with { Condition = [0xAA, 0xBB] }).Encode(7, 0x01020304)).EndsWith("AABB", StringComparison.Ordinal), "condition appended");

        var b = new WatchJobBuilder();
        var t = b.AddTrigger(0x1D5);
        b.AddOperand(t, OperandAddress.Memory(20 * 8, false), OperandSize.OfBytes(2));
        var l = b.Build();
        c.Eq(0x6F, l.ResultSize, "result size");
        var d = Hex(l.Definition);
        c.True(d.StartsWith("406F" + "3206244" + "40A4814", StringComparison.Ordinal), "definition header");
        c.True(d.Contains("9068" + "6101D5", StringComparison.Ordinal), "trigger");
        c.True(d.Contains("806C" + "846E", StringComparison.Ordinal), "operand slots");
        c.True(d.EndsWith("05" + "8C14", StringComparison.Ordinal), "operand address");
        c.True(l.Triggers[0].CodePoint == 0x1D5u, "code point");

        // a result read before the job recorded is no sample; one of a block whose points were not reached is
        var result = new byte[l.ResultSize];
        Convert.FromHexString("1000000701020304").CopyTo(result, 0);
        c.True(!WatchSample.IsRecorded(result), "result before the first recording");
        result[0x13] = 1;
        c.True(WatchSample.IsRecorded(result) && !WatchSample.Parse(l, result).Triggers[0].Executed, "recorded, point not reached");

        var g = new WatchJobBuilder { HeaderDb = (22, 0x0102030405060708) };
        g.AddTrigger(0);
        c.True(Hex(g.Build().Definition).StartsWith("406C" + "32060B06" + "5C16" + "37" + "0102030405060708" + "24440A4814", StringComparison.Ordinal),
            "instance DB in the header");

        c.Eq("0100000100000000" + "3805" + "03065C12" + "37" + "1122334455667788" + "680E" + "8E48015812F8700001480120120F",
            Hex(CallCondition.InstanceDb(18, 0x1122334455667788)), "instance DB condition");

        var fb8 = new WatchBlockRef(WatchBlockRef.Fb, 8, 0xA);
        var ob1 = new WatchBlockRef(WatchBlockRef.Ob, 1, 0xB);
        const string program =
            "FA28044401F8700404440120040F" +
            "FA40440148014C010402" + "F870000044012003" + "0F" + "F8700001480120080F" + "F87000024C0120520F" +
            "FA40440148014C01042003" + "F87000004401010F" + "F87000014801010F" + "F87000024C012101B20F";
        c.Eq("0100010101000000" + "03035C0837000000000000000A" + "03015C0137000000000000000B" + "6858" + program,
            Hex(CallCondition.CallPath([new CallFrame(fb8, 0x52), new CallFrame(ob1, 0x1B2)])), "call path condition");

        // a path too long for the CPU: the callers that tell it from the other paths, then the nearest ones
        CallFrame Fc(int number, uint cp) => new(new WatchBlockRef(WatchBlockRef.Fc, number, 0xC), cp);
        CallFrame[] path = [.. Enumerable.Range(1, 60).Select(k => Fc(k, 9)), new CallFrame(ob1, 24)];
        CallFrame[] With(int k, CallFrame f) => [.. path[..k], f, .. path[(k + 1)..]];
        c.True(CallCondition.CallPath(path).Length > CallCondition.MaxLength, "whole path too long");
        var cut = Hex(CallCondition.ShortCallPath(path, [path, With(22, Fc(23, 30)), path[..40]]) ?? []);
        c.True(cut.Length / 2 is > 800 and <= CallCondition.MaxLength, $"length {cut.Length / 2}");
        c.True(cut.Contains("03025C1737") && cut.Contains("03025C0137") && !cut.Contains("03025C1637") && !cut.Contains("03015C0137"), "callers in the condition");
        c.True(cut.Contains("44" + "01" + "203F" + "0F"), "number of callers");
        c.True(CallCondition.ShortCallPath(path, [path, With(23, Fc(24, 30))]) is null, "difference beyond the callers the CPU tests");
        c.True(CallCondition.ShortCallPath(path, [path, [.. path[..60], Fc(61, 9), path[60]]]) is null, "a longer path with the same nearest callers");
        c.True(CallCondition.ShortCallPath(path, Enumerable.Range(0, 23).Select(k => With(k, Fc(k + 1, 30)))) is null, "too many differences for one condition");
        c.Done();
    }

    /// <summary>Call environments of a deep program, of blocks no OB calls, and of more paths than are listed.</summary>
    [Test]
    public static void CallEnvironmentPaths()
    {
        var c = new Check("call environments");

        // OB1 -> FC1 -> FC2 ... : a CPU 1518 with firmware V4.2 nests 200 blocks
        var (count, truncated, steps) = List(200, Chain(200));
        c.Eq((1, false, 200), (count, truncated, steps), "nesting depth 200");
        (count, truncated, _) = List(202, Chain(202));
        c.Eq((0, true), (count, truncated), "a path deeper than any CPU allows is reported as cut");

        // 40 levels with two calls each that no OB reaches: 2^40 ways up, none of them an environment
        var dead = Enumerable.Range(1, 40).ToDictionary(n => n, n => n < 40 ? new[] { n + 1, n + 1 } : []);
        dead[0] = [];
        (count, truncated, _) = List(40, dead);
        c.Eq((0, false), (count, truncated), "not called from an OB");

        // the same program called from OB1
        dead[0] = [1];
        (count, truncated, _) = List(40, dead);
        c.Eq((CallEnvironments.MaxPaths, true), (count, truncated), "more paths than are listed");
        c.Done();

        static Dictionary<int, int[]> Chain(int depth) => Enumerable.Range(0, depth + 1).ToDictionary(n => n, n => n < depth ? new[] { n + 1 } : []);

        // calls: number of the FC (0 = OB1) -> numbers of the FCs it calls
        static (int Count, bool Truncated, int Steps) List(int target, Dictionary<int, int[]> calls)
        {
            var blocks = calls.Keys.Order().Select(n => new BlockInfo(n == 0 ? "OB" : "FC", n == 0 ? 1 : n, "Block_" + n, 0, 0, null)).ToList();
            var environments = new CallEnvironments(blocks, (b, _) => Task.FromResult(new CallEnvironments.CallerInfo(
                new WatchBlockRef(WatchBlockRef.TypeCode(b.Type), b.Number, 0),
                [.. calls[b.Type == "OB" ? 0 : b.Number].Select((n, i) => new DebugInfoCalls.SiteInUnit(new CallSite(null, false, "Block_" + n, n, (uint)(16 * (i + 1))), 1))],
                new Dictionary<int, int> { [1] = 1 })));
            var list = environments.ListAsync(blocks.First(b => b.Type == "FC" && b.Number == target)).GetAwaiter().GetResult();
            return (list.Count, environments.Truncated, list.Count > 0 ? list[0].Steps.Count : 0);
        }
    }

    /// <summary>Values of the lines of an STL network, and a call with more parameters than a CPU records at one code point.</summary>
    [Test]
    public static void StatementListStatus()
    {
        var c = new Check("STL program status");
        static string Address(int bit) => $"<Indirect typeSafe=\"true\" pointerScope=\"NativeBlock\" pointerNumber=\"4\" bitOffset=\"{bit}\"/>";
        static string Read(int id, int sac, int bits, int bit) =>
            $"<DebugValue id=\"{id}\" bitSize=\"{bits}\" type=\"IsSimple\"><Addr sac=\"{sac}\">{Address(bit)}</Addr></DebugValue>";
        static string Line(int uid, int rlo, int operand, string type) =>
            $"<LanguageElement cuId=\"1\" elementId=\"{uid}\"><MonitoringElement key=\"RLO_INFO\" type=\"{{Scalar&quot;1&quot;Bool}}\" debugValueRef=\"{rlo}\"/>" +
            $"<MonitoringElement key=\"OPERAND_INFO\" type=\"{{Scalar&quot;1&quot;{type}}}\" debugValueRef=\"{operand}\"/></LanguageElement>";
        var watch = DebugInfoWatch.Parse("<DebugInfo>" +
            Line(1, 1, 1, "Bool") + Line(3, 2, 3, "Bool") + Line(5, 2, 6, "Int").Replace("</LanguageElement>",
                "<MonitoringElement key=\"EXTRA_INFO:STW(OS,OV,A0,A1)\" type=\"{Scalar&quot;1&quot;Word}\" debugValueRef=\"5\"/></LanguageElement>") +
            Read(1, 0, 1, 80) + Read(3, 0, 1, 88) + Read(6, 0, 16, 96) +
            "<DebugValue id=\"2\"><CalculatorRef name=\"dest\" id=\"1\"/></DebugValue><DebugValue id=\"5\"><CalculatorRef name=\"STW\" id=\"2\"/></DebugValue>" +
            "<Calculator name=\"IAnd\" id=\"1\" src1=\"1\" src2=\"3\" type=\"Bool\" negated=\"NegateSrc2\"/><Calculator name=\"IAdd\" id=\"2\" src1=\"6\" src2=\"6\" type=\"Int\"/>" +
            "</DebugInfo>");
        var source = new BlockSource
        {
            Info = new BlockInfo("FB", 1, "Block", 0, 0, null), CodeTimestamp = 0, CodeSize = 1, IntRefData = null,
            Networks = [System.Xml.Linq.XElement.Parse("<Network Lang=\"STL\" RefID=\"1\"><Statements>" +
                "<Statement UId=\"1\"><Token DispName=\"A\"/><OpdAccess NumBLs=\"1\" RefId=\"7\" UId=\"2\"/></Statement>" +
                "<Statement UId=\"3\"><Token DispName=\"AN\"/><OpdAccess NumBLs=\"1\" RefId=\"8\" UId=\"4\"/><LC DispName=\" text\"/></Statement>" +
                "<Statement UId=\"5\"><Token DispName=\"+I\"/></Statement></Statements></Network>")],
            Operands = [],
        };
        string Status(bool a, bool an, short sum)
        {
            var job = watch.BuildJobs().Single();
            var values = job.Operands.Select(o => new OperandValue(o, ((DebugWatchValue)o.Tag!).Id switch
            {
                "1" => [(byte)(a ? 1 : 0)], "3" => [(byte)(an ? 1 : 0)], _ => [(byte)(sum >> 8), (byte)sum],
            }, 0x0F)).ToList();
            var status = DebugInfoStatus.Build(source, watch.Evaluate([(job, new WatchSample([], [new TriggerState(true, a, 1)], values))]));
            return string.Join("|", status[0].Elements.Select(e => $"{e.Text} {e.PowerOut} {string.Join(",", e.Operands.Select(o => o.Name + "=" + o.Value))}"));
        }
        foreach (bool a in new[] { false, true })
            foreach (bool an in new[] { false, true })
            {
                string text = Status(a, an, -50);
                c.True(text.EndsWith($"+I {a && !an} =-50,=OV=0 CC0=1 CC1=0", StringComparison.Ordinal), $"A {a}, AN {an}: {text}");
            }

        var call = DebugInfoWatch.Parse("<DebugInfo>" + string.Concat(Enumerable.Range(0, 63).Select(i => Read(i, 9, 16, 800 + 16 * i))) + "</DebugInfo>").BuildJobs();
        c.Eq("50,13", string.Join(",", call.Select(j => j.Operands.Count)), "values of one code point in several jobs");
        c.True(call.All(j => j.Triggers.Count == 1 && j.Triggers[0].CodePoint == 9), "same code point in every job");
        c.Done();
    }

    [Test]
    public static void StlStatus()
    {
        var c = new Check("status of STL statements");
        static string St(int uid, string token, int? reference, string label = "") => $"<Statement UId=\"{uid}\">{label}<Token DispName=\"{token}\" NumBLs=\"6\"/>" + (reference is { } r ? $"<OpdAccess RefId=\"{r}\" NumBLs=\"5\"/>" : "") + "</Statement>";
        var net = System.Xml.Linq.XElement.Parse("<Network Lang=\"STL\" RefID=\"7\"><Statements>" + St(21, "A", 1) + St(23, "JCN", 3) + St(25, "L", 2) + St(27, "T", 4)
            + St(29, "NOP", null, "<Label><OpdAccess RefId=\"3\"/><Token Kw=\":\"/></Label>") + "</Statements></Network>");
        var names = System.Xml.Linq.XElement.Parse("<IdentContainer><Ident RefId=\"1\" Name=\"tag\" Scope=\"Global\"/><Ident RefId=\"2\" Name=\"5\"/><Ident RefId=\"3\" Name=\"m1\"/><Ident RefId=\"4\" Name=\"#cnt\"/></IdentContainer>");
        var source = new BlockSource { Info = new BlockInfo("FB", 1, "Block", 0x8A120001, 0, null), CodeTimestamp = 0, CodeSize = 0, Networks = [net], Operands = [], IntRefData = names };
        List<NetworkStatus> Status(bool ran) => DebugInfoStatus.Build(source,
        [
            new(7, "21", "RLO_INFO", "Bool", true, ran, "", "read"), new(7, "21", "OPERAND_INFO", "Bool", true, ran, "", "read"),
            new(7, "23", "RLO_INFO", "Bool", true, true, "", "IConstant"),
            new(7, "25", "RLO_INFO", "Bool", true, true, "", "const"), new(7, "25", "OPERAND_INFO", "Int", true, true, "5", "const"),
            new(7, "27", "EXTRA_INFO:STW(OS,OV,A0,A1)", "Word", ran, null, "OV=0", "IAdd"),
            new(7, "27", "RLO_INFO", "Bool", true, true, "", "const"), new(7, "27", "OPERAND_INFO", "Int", ran, null, ran ? "5" : "-", "read"),
        ]);
        static string Row(ElementStatus e) => $"{e.Text}|{e.PowerOut}|" + string.Join(",", e.Operands.Select(o => $"{o.Name}={o.Value}"));
        c.Eq("      A     \"tag\"|True|\"tag\"=TRUE;      JCN   m1|True|;      L     5|True|5=5;      T     #cnt|True|#cnt=5,=OV=0;m1:   NOP||",
            string.Join(";", Status(true)[0].Elements.Select(Row)), "all statements executed");
        c.Eq("      A     \"tag\"|False|\"tag\"=FALSE;      JCN   m1|True|;      L     5||;      T     #cnt||;m1:   NOP||",
            string.Join(";", Status(false)[0].Elements.Select(Row)), "no values for the statements jumped over");
        c.Done();
    }

    [Test]
    public static void StlCalculatedValues()
    {
        var c = new Check("calculated values of STL statements");
        static string Dv(int id, int calc) => $"<DebugValue id=\"{id}\"><CalculatorRef name=\"x\" id=\"{calc}\"/></DebugValue>";
        static string Const(int id, string value) => $"<Calculator name=\"IConstant\" id=\"{id}\" value=\"{value}\" type=\"Bool\"/>";
        List<ElementValue> Values(string key, string calculator, string a, string b) => DebugInfoWatch.Parse(
            $"<DebugInfo><Monitoring><LanguageElement cuId=\"1\" elementId=\"21\"><MonitoringElement key=\"{key}\" type=\"{{Scalar&quot;1&quot;Bool}}\" debugValueRef=\"3\"/></LanguageElement>"
            + Dv(1, 1) + Dv(2, 2) + Dv(3, 3) + "<Calculators>" + Const(1, a) + Const(2, b) + $"<Calculator id=\"3\" src1=\"1\" src2=\"2\" {calculator}/></Calculators></Monitoring></DebugInfo>").Evaluate([]);
        // AN: the operand is negated
        foreach (var (a, b, and, andNot) in new[] { ("True", "False", "FALSE", "TRUE"), ("True", "True", "TRUE", "FALSE"), ("False", "False", "FALSE", "FALSE") })
        {
            c.Eq(and, Values("RLO_INFO", "name=\"IAnd\" type=\"Bool\"", a, b)[0].Text, $"{a} A {b}");
            c.Eq(andNot, Values("RLO_INFO", "name=\"IAnd\" type=\"Bool\" negated=\"NegateSrc2\"", a, b)[0].Text, $"{a} AN {b}");
        }
        c.Eq("TRUE", Values("RLO_INFO", "name=\"IOr\" type=\"Bool\" negated=\"NegateSrc2\"", "False", "False")[0].Text, "ON");
        c.Eq(false, Values("RLO_INFO", "name=\"IAnd\" type=\"Bool\" negated=\"Other\"", "True", "True")[0].Valid, "unknown negation");
        c.Eq("OV=0 CC0=0 CC1=1", Values("EXTRA_INFO:STW(OS,OV,A0,A1)", "name=\"IAdd\" type=\"Int\"", "3", "4")[0].Text, "status bits of a sum");
        foreach (var (op, type, a, b, bits) in new[] { ("IAdd", "Int", 32767L, 1L, "OS=1 OV=1 CC0=1 CC1=0"), ("IAdd", "Int", -32768, -1, "OS=1 OV=1 CC0=0 CC1=1"), ("ISub", "Int", 5, 5, "OV=0 CC0=0 CC1=0"),
            ("ISub", "DInt", 1, 2, "OV=0 CC0=1 CC1=0"), ("IMul", "Int", 300, 300, "OS=1 OV=1 CC0=0 CC1=1"), ("IAdd", "Int", -32768, -32768, "OS=1 OV=1 CC0=0 CC1=0") })
            c.Eq(bits, DebugInfoWatch.StatusBits(op, type, a, b), $"status bits {op} {a} {b}");
        c.Done();
    }

    [Test]
    public static void SclLines()
    {
        var c = new Check("lines of an SCL network");
        // IF #a THEN / #b := 1; / END_IF; / #a := 2;  the first line without the indentation of the others
        var root = System.Xml.Linq.XElement.Parse("<RootStatements><Statement SI=\"IF\" TE=\"IF\"><BL/><SymVa ODN=\"#a\"/><BL/><KwTHEN/><Statements><Statement SI=\"STAss\"><NL/><BL NumBLs=\"12\"/><SymVa ODN=\"#b\"/><BL/><OpAs/><BL/><Const TE=\"1\"/><FiSt/></Statement></Statements>"
            + "<NL/><BL NumBLs=\"8\"/><KwENDIF/><FiSt/></Statement><Statement SI=\"STAss\"><NL/><NL/><BL NumBLs=\"8\"/><SymVa ODN=\"#a\"/><BL/><OpAs/><BL/><Const TE=\"2\"/><FiSt/><NL/></Statement></RootStatements>");
        var (lines, at) = OpenPEData.Online.S7CommPlus.Blocks.SclRenderer.EditorLines(root, root.Descendants("Statement"));
        c.Eq("IF #a THEN|    #b := 1;|END_IF;||#a := 2;", string.Join("|", lines), "text with one indentation");
        c.Eq("0 1 4", string.Join(" ", at), "line of every statement");
        c.Done();
    }

    static bool Refused(Action a) => H.Fails<MonitorSafetyException>(a);

    [Test]
    public static void SafetyGates()
    {
        var c = new Check("monitor safety");
        c.True(!MonitorSafety.AllowUnverifiedFirmware, "unverified firmware is off by default");
        foreach (var (fw, ok) in new (string?, bool)[] { ("V2.5.0", true), ("V2.9.9", true), ("V4.1.0", true), ("V3.1.2", true), ("V2.4.9", false), ("V2.0.5", false), ("V1.8.0", false), (null, false) })
            c.Eq(ok, !Refused(() => MonitorSafety.CheckFirmware(fw)), "firmware " + fw);
        c.Eq("Bool", DebugInfoWatch.TypeNameOf("{Scalar\"33554433\"Bool}"), "type name of a debug value");
        c.Eq("String", DebugInfoWatch.TypeNameOf("{Scalar\"34209812\"String[20]}"), "type name without the length");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Memory(83, true).Bytes), "memory bit form");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Db(300, 32)!.Bytes), "DB form");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Instance(80)!.Bytes), "instance form");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Input(0, false).Bytes), "input form");
        c.True(!MonitorSafety.IsKnownOperandForm([0x0A, 0x28]), "unknown area");
        c.True(!MonitorSafety.IsKnownOperandForm([0xF8, 0x26, 0x01]), "not the instance form");
        c.True(!MonitorSafety.IsKnownOperandForm([0x6C]), "truncated");

        // line and kind of a CPU from its order number; the SIPLUS types belong to the line of their standard type
        foreach (var (order, line, failSafe) in new (string?, string?, bool)[]
        {
            ("6ES7 511-1AL03-0AB0", "A", false), ("6ES7511-1CK01-0AB0", "C", false), ("6ES7 514-2DN03-0AB0", "D", false),
            ("6ES7 513-2PM03-0AB0", "P", false), ("6ES7 518-3TT10-0AB0", "T", false), ("6ES7 514-2VN03-0AB0", "V", false),
            ("6AG1 511-1AK02-7AB0", "A", false), ("6AG2 512-1DM03-1AB0", "D", false), ("6ES7 518-4AX00-1AB0", "A", false),
            ("6ES7 511-1FL03-0AB0", "F", true), ("6ES7 514-2SN03-0AB0", "S", true), ("6ES7 516-2GP03-0AB0", "G", true),
            ("6ES7 515-2UN03-0AB0", "U", true), ("6ES7 514-2WN03-0AB0", "W", true), ("6ES7 518-4JT10-0AB0", "J", true),
            ("6AG1 511-1FL03-2AB0", "F", true), ("6AG2 512-1SM03-1AB0", "S", true), ("6ES7 518-4FX00-1AB0", "F", true),
            ("6ES7 581-1AP00-0AB0", "VA", false), ("6ES7 587-1FQ00-0AB0", "VF", true),
            ("6ES7 615-4DF10-0AB0", "DF", true), ("6ES7 615-7DF11-0AB0", "DF", true),
            ("6ES7 672-7AC04-0YA0", "PC", false), ("6ES7 672-7FC04-0YA0", "PCF", true), ("6ES7 672-5SC14-0YA0", "PCF", true),
            ("6ES7 672-5WC14-0YA0", "PCU", true), ("6ES7 672-8UC04-0YA0", "PCU", true), ("6ES7 677-2SB42-0GB0", "PCF", true),
            ("6ES7 515-2RM00-0AB0", "R", false), ("6ES7 517-3HP00-0AB0", "H", false),
            // S7-1200: no line of their own, fail-safe by the second letter
            ("6ES7 212-1AF40-0XB0", null, true), ("6ES7 212-1HF50-0XB0", null, true), ("6ES7 214-1AF40-0XB0", null, true),
            ("6ES7214-1HF50-0XB0", null, true), ("6ES7 215-1HF40-0XB0 ", null, true), ("6AG1 214-1AF50-2XB0", null, true),
            ("6AG2 214-1HF50-2XB0", null, true), ("6ES7 214-1AG40-0XB0", null, false), ("6ES7 214-1AH50-0XB0", null, false),
            ("6ES7 217-1AG40-0XB0", null, false), ("6AG1 215-1AG40-2XB0", null, false),
            ("6ES7 211-1AE40-0XB0", null, false), ("6ES7 315-2FJ14-0AB0", null, false), ("", null, false), (null, null, false),
        })
        {
            c.Eq(line, MonitorSafety.CpuLine(order), "line of " + order);
            c.Eq(failSafe, MonitorSafety.IsFailSafeCpu(order), "fail-safe " + order);
            if (order?.StartsWith("6ES7 3") != true)
                c.Eq(failSafe, OpenPEData.Online.S7Comm.S7CommConnection.IsFailSafeOrder(order), "fail-safe over S7comm " + order);
        }

        foreach (var (order, fw, allowed) in new (string?, string?, bool)[]
        {
            ("6ES7 511-1AK02-0AB0", "V2.9.9", true),
            ("6ES7 512-1DM03-0AB0", "V4.1.0", true),
            ("6ES7 516-3AN02-0AB0", "V2.9.4", true),
            ("6ES7 513-1AL02-0AB0", "V2.9.0", true),
            ("6ES7 513-1AM03-0AB0", "V4.1.0", true),
            ("6ES7 515-2AM02-0AB0", "V2.9.0", true),
            ("6ES7 515-2AN03-0AB0", "V4.1.0", true),
            ("6ES7 516-3AP03-0AB0", "V4.1.0", true),
            ("6ES7 516-3AP03-0AB0", "V4.2.0", true),
            ("6ES7 517-3AP00-0AB0", "V2.9.0", true),
            ("6ES7 517-3AQ10-0AB0", "V4.1.0", true),
            ("6ES7 518-4AP00-0AB0", "V2.9.0", true),
            ("6ES7 518-3AT10-0AB0", "V4.1.0", true),
            ("6ES7 518-4AP00-0AB0", "V2.8.0", true),
            ("6ES7 518-4AP00-0AB0", "V2.4.0", false),
            ("6ES7511-1CK01-0AB0", "V2.9.0", true),
            ("6ES7 511-1FK02-0AB0", "V2.9.9", true),
            ("6ES7 512-1SK01-0AB0", "V4.1.0", true),
            ("6ES7 518-4FP00-0AB0", "V4.1.0", true),
            ("6ES7 513-2GL00-0AB0", "V4.1.0", true),
            ("6ES7 511-1TK01-0AB0", "V4.1.0", true),
            ("6ES7 515-2UM01-0AB0", "V4.1.0", true),
            ("6ES7 514-2VN03-0AB0", "V3.0.0", true),
            ("6AG1 511-1AK02-2AB0", "V2.9.0", true),
            ("6AG2 516-3AP03-4AB0", "V4.2.0", true),
            ("6ES7 581-1AP00-0AB0", "V4.2.0", false),
            ("6ES7 517-3HP00-0AB0", "V4.2.0", false),
            ("6ES7 515-2RM00-0AB0", "V4.1.0", false),
            ("6ES7 51x-1AK02-0AB0", "V4.1.0", false),
            ("6ES7 211-1AE40-0XB0", "V4.1.3", false),
            ("6ES7 211-1AE40-0XB0", "V4.7.0", false),
            ("6ES7 672-5DC01-0YA0", "V2.9.0", false),
            (null, "V4.1.0", false),
            ("", "V4.1.0", false),
            ("6ES7 511-1AK02-0AB0", "V3.1.0", true),
            ("6ES7 511-1AK02-0AB0", "V2.5.0", true),
            ("6ES7 511-1AK02-0AB0", "V2.4.0", false),
            ("6ES7 511-1AK02-0AB0", "build 7 of 12.4.1", false),
            ("6ES7 511-1AK02-0AB0", null, false),
        })
            c.Eq(allowed, !Refused(() => MonitorSafety.CheckCpu(order, fw)), $"CPU {order} {fw}");
        c.Done();
    }

    const string RealMac = "00-1B-1B-12-34-56";
    const string SimMac = "02-A9-FE-00-00-10";

    [Test]
    public static void SimulationEvidence()
    {
        var c = new Check("simulation evidence");
        foreach (var (host, hw, load, mac, simulated) in new (string, int?, long?, string?, bool)[]
        {
            ("169.254.0.72", 0, 0L, SimMac, true),
            ("192.168.0.10", 3, 12593152L, RealMac, false),
            ("169.254.10.1", 3, 12593152L, RealMac, false),
            ("169.254.10.1", 0, 0L, RealMac, false),             // burnt-in MAC
            ("169.254.10.1", 0, 12593152L, SimMac, false),       // memory card present
            ("169.254.10.1", 2, 0L, SimMac, false),              // hardware version of a real CPU
            ("192.168.0.10", 0, 0L, SimMac, false),              // not in the address range of the simulation adapter
            ("169.254.10.1", null, 0L, SimMac, false),           // marker not read
            ("169.254.10.1", 0, null, SimMac, false),
            ("169.254.10.1", 0, 0L, null, false),
            ("169.254.10.1", 0, 0L, "02-A9-FE", false),
        })
            c.Eq(simulated, new SimulatorEvidence(host, hw, load, mac).IsSimulated, $"{host} {hw} {load} {mac}");

        foreach (var (host, expected) in new (string?, bool)[]
        {
            ("169.254.0.29", true), ("169.254.0.1", true), ("192.168.0.10", false), ("10.169.254.1", false), ("localhost", false),
            ("plc.local", false), ("fe80::1", false), ("", false), (null, false),
        })
            c.Eq(expected, MonitorSafety.IsSimulatorHost(host), "simulation host " + host);

        // program status of fail-safe CPUs: lines and firmware tested in the simulation, on real CPUs too; nothing else
        var real = new SimulatorEvidence("192.168.0.10", 3, 12593152, RealMac);
        var sim = new SimulatorEvidence("169.254.0.82", 0, 0, SimMac);
        foreach (var (order, fw, allowed) in new (string, string?, bool)[]
        {
            ("6ES7 511-1FK02-0AB0", "V4.1.0", true),
            ("6ES7 511-1FL03-0AB0", "V4.2.0", true),
            ("6ES7 518-4FP00-0AB0", "V4.1.0", true),
            ("6ES7 511-1UL03-0AB0", "V4.1.0", true),
            ("6ES7 511-1UL03-0AB0", "V4.2.0", true),
            ("6ES7 511-1FK02-0AB0", "V3.1.0", true),
            ("6ES7 511-1FK02-0AB0", "V2.9.9", true),
            ("6ES7 511-1FL03-0AB0", null, false),
            ("6ES7 512-1SK01-0AB0", "V4.1.0", true),
            ("6ES7 512-1SM03-0AB0", "V4.2.0", true),
            ("6ES7 512-1SK01-0AB0", "V2.9.9", true),
            ("6ES7 513-2GL00-0AB0", "V4.1.0", true),
            ("6ES7 513-2GM03-0AB0", "V4.2.0", true),
            ("6ES7 513-2GL00-0AB0", "V2.9.9", true),
            ("6ES7 518-4JT10-0AB0", "V4.1.0", true),
            ("6ES7 518-4JT10-0AB0", "V4.2.0", true),
            ("6ES7 518-4JP00-0AB0", "V3.1.0", true),
            ("6ES7 511-1FK01-0AB0", "V2.5.0", true),
            ("6ES7 511-1FL03-0AB0", "V4.0.0", true),
            ("6ES7 511-1UK01-0AB0", "V2.5.0", true),
            ("6ES7 511-1UL03-0AB0", "V3.0.0", true),
            ("6ES7 512-1SK01-0AB0", "V2.6.0", true),
            ("6ES7 512-1SM03-0AB0", "V3.1.0", true),
            ("6ES7 516-2GN00-0AB0", "V2.5.0", true),
            ("6ES7 513-2GM03-0AB0", "V4.0.0", true),
            ("6ES7 518-4JP00-0AB0", "V2.9.0", true),
            ("6ES7 511-1FK01-0AB0", "V2.1.0", false),
            ("6ES7 511-1UK01-0AB0", "V2.4.0", false),
            ("6ES7 512-1SK01-0AB0", "V2.1.0", false),
            ("6ES7 516-2GN00-0AB0", "V2.1.0", false),
            ("6ES7 513-2GL00-0AB0", "V3.0.0", false),
            ("6ES7 518-4JP00-0AB0", "V2.8.0", false),
            ("6ES7 511-1FL03-0AB0", "V4.3.0", false),
            ("6AG1 511-1FL03-2AB0", "V4.2.0", true),
            ("6AG2 512-1SM03-1AB0", "V3.1.0", true),
            ("6ES7 514-2WN03-0AB0", "V3.0.0", true),
            ("6ES7 514-2WN03-0AB0", "V4.2.0", true),
            ("6ES7 615-4DF10-0AB0", "V2.8.0", true),
            ("6ES7 615-7DF11-0AB0", "V4.2.0", true),
            ("6ES7 615-4DF10-0AB0", "V2.6.0", false),
            ("6ES7 672-7AC02-0YA0", "V30.1.0", true),
            ("6ES7 672-7AC04-0YA0", "V40.2.0", true),
            ("6ES7 677-2DB42-0GB0", "V30.0.0", true),
            ("6ES7 672-7AC04-0YA0", "V41.0.0", false),
            ("6ES7 672-7FC04-0YA0", "V40.2.0", true),
            ("6ES7 672-5SC14-0YA0", "V40.1.0", true),
            ("6ES7 672-7FC01-0YA0", "V21.9.0", false), ("6ES7 672-7AC01-0YA0", "V21.9.0", false),
            ("6ES7 672-8UC04-0YA0", "V40.1.0", true), ("6ES7 672-8UC04-0YA0", "V40.0.0", false),
            ("6ES7 587-1FQ00-0AB0", "V4.2.0", false),
        })
        {
            foreach (var evidence in new[] { null, real, sim })
                c.Eq(allowed, !Refused(() => MonitorSafety.CheckCpu(order, fw, evidence)), $"{order} {fw} {evidence?.Describe() ?? "without evidence"}");
            var state = MonitorPipeline.AssessCpu("192.168.0.10", new CpuStatus(0, "RUN", null, null, null, null, null, order, null, fw, null, null));
            c.Eq(allowed, state.Refusal is null && state.FamilyVerified && state.Evidence is not null, $"{order} {fw} assessment");
        }
        MonitorSafety.AllowUnverifiedFirmware = true;
        try
        {
            c.True(!Refused(() => MonitorSafety.CheckCpu("6ES7 511-1FK01-0AB0", "V2.1.0", sim)), "unverified fail-safe CPU in simulation");
            c.True(Refused(() => MonitorSafety.CheckCpu("6ES7 511-1FK01-0AB0", "V2.1.0", real)), "unverified fail-safe CPU, real");
            c.True(Refused(() => MonitorSafety.CheckCpu("6ES7 511-1FK01-0AB0", "V2.1.0")), "unverified fail-safe CPU without evidence");
        }
        finally { MonitorSafety.AllowUnverifiedFirmware = false; }
        c.Done();
    }
}
