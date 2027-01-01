using System.Xml.Linq;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Blocks.Export;
using OpenPEData.Online.S7CommPlus.Monitoring;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Tests.Online;

/// <summary>Readable source, SIMATIC SD and external source of small hand-written networks and interfaces. The SD notation
/// is that of the TIA Portal V21 exports in the sample projects.</summary>
public static class OnlineBlockExportTests
{
    // ------------------------------------------------------------------ block data

    static readonly string[] Names = ["start", "edge", "lamp", "valueIn", "valueOut", "done"];

    static readonly string Idents = "<IdentContainer>" + string.Concat(Names.Select((n, i) => $"<Ident Name=\"{n}\" Scope=\"Local\" RefId=\"{i + 1}\"/>"))
        + "<Ident Name=\"FC_Pump\" Scope=\"Global\" RefId=\"9\"/><Ident Name=\"SCALE\" Scope=\"Global\" RefId=\"10\"/><Ident Name=\"MIN\" Scope=\"Global\" RefId=\"11\"/></IdentContainer>";

    static string Network(string parts, string wires, string lang = "LAD_CLASSIC", string position = "NetPos=\"1\"", int id = 2) =>
        $"<Network Lang=\"{lang}\" RefID=\"{id}\" {position}><FlgNet xmlns=\"http://www.siemens.com/automation/2015/FunctionLadderDiagram\">"
        + $"<Parts>{parts}</Parts><Wires>{wires}</Wires></FlgNet></Network>";

    /// <summary>Operand box: UId 30 + reference id.</summary>
    static string Operands(params int[] ids) => string.Concat(ids.Select(i => $"<ORef UId=\"{30 + i}\" RefId=\"{i}\"/>"));

    /// <summary>"P" is the power rail, "21.en" a pin, "33" an operand.</summary>
    static string Wire(params string[] ends) => "<Wire>" + string.Concat(ends.Select(e => e == "P" ? "<Powerrail/>"
        : e.Split('.') is [var uid, var pin] ? $"<PCon UId=\"{uid}\" PinName=\"{pin}\"/>" : $"<OCon UId=\"{e}\"/>")) + "</Wire>";

    /// <summary>start -> box 21 -> lamp.</summary>
    static string Between(string box, string pinIn, string pinOut, string wires, string lang = "LAD_CLASSIC") => Network(
        "<Part UId=\"20\" Gate=\"Contact\"/>" + box + "<Part UId=\"22\" Gate=\"Coil\"/>" + Operands(1, 2, 3, 4, 5),
        Wire("P", "20.in") + Wire("31", "20.operand") + Wire("20.out", "21." + pinIn) + Wire("21." + pinOut, "22.in") + Wire("33", "22.operand") + wires, lang);

    static string Move(string attributes) => Between($"<Part UId=\"21\" Gate=\"Move\"{attributes}><TemplateValue Name=\"Card\" Type=\"Cardinality\">1</TemplateValue></Part>",
        "en", "eno", Wire("34", "21.in") + Wire("21.out1", "35"));

    static string Readable(string type, string? intf, params string[] bodies) =>
        SclRenderer.RenderBlock(type, 1, "Block", intf, null, bodies.ToList(), null, Idents, null).Replace("\r", "");

    static BlockModel Model(string type, string? intf, int language, params string[] bodies)
    {
        static BlockAttribute At(uint id, string suffix, string? xml, object? value = null) => new(id, suffix, new PValue { Scalar = value }, null, null, xml, null);
        var l = new List<BlockAttribute> { At(2523, "", null, language), At(2583, "", Idents) };
        if (intf is not null) l.Add(At(2544, "", intf));
        l.AddRange(bodies.Select((b, i) => b.StartsWith("<Compiler", StringComparison.Ordinal) ? At(2545, "", b) : At(2533, "_" + (i + 2), b)));
        return BlockModel.From(new OpenPEData.Online.S7CommPlus.Blocks.BlockSource(new BlockInfo(type, 1, "Block", 1, 1, null), 1, l, null, null));
    }

    static string Sd(string body, int language = 2) => SdWriter.Write(Model("FC", null, language, body)).document.Replace("\r", "");

    // ------------------------------------------------------------------ networks

    [Test]
    public static void NetworkOrder()
    {
        var c = new Check("network order");
        string Net(string name, int id, string position) => Network($"<Part UId=\"20\" Gate=\"Contact\"/><Part UId=\"22\" Gate=\"Coil\"/><ORef UId=\"31\" RefId=\"1\"/><ORef UId=\"33\" RefId=\"{Array.IndexOf(Names, name) + 1}\"/>",
            Wire("P", "20.in") + Wire("31", "20.operand") + Wire("20.out", "22.in") + Wire("33", "22.operand"), position: position, id: id);
        // the network inserted last stands second in the program
        string[] bodies = [Net("lamp", 2, "NetPos=\"1\""), Net("done", 3, "NetPos=\"3\""), Net("edge", 4, "NetPos=\"2\"")];
        var src = Readable("FC", null, bodies);
        int lamp = src.IndexOf("lamp := ", StringComparison.Ordinal), edge = src.IndexOf("edge := ", StringComparison.Ordinal), done = src.IndexOf("done := ", StringComparison.Ordinal);
        c.True(lamp > 0 && lamp < edge && edge < done, "readable source follows NetPos");
        c.Eq("2 4 3", string.Join(" ", Model("FC", null, 2, bodies).Networks.Select(n => (string?)n.Attribute("RefID"))), "export follows NetPos");
        c.Eq("2 3 4", string.Join(" ", BlockNetworks.Parse([Net("lamp", 2, ""), Net("done", 3, ""), Net("edge", 4, "")]).Select(n => (string?)n.Attribute("RefID"))), "no NetPos: order kept");
        c.Done();
    }

    [Test]
    public static void EnableOutput()
    {
        var c = new Check("enable output");
        var on = Readable("FC", null, Move(""));
        H.Contains(c, on, "IF start THEN valueOut := MOVE(in := valueIn, ENO => eno_21); END_IF;");
        H.Contains(c, on, "lamp := start AND eno_21;");
        var off = Readable("FC", null, Move(" DisableENO=\"true\""));
        H.Contains(c, off, "IF start THEN valueOut := valueIn; END_IF;");
        H.Contains(c, off, "lamp := start;");
        // the called block sets ENO; the coil stands before the call in the block data
        var call = Readable("FC", null, Network("<Part UId=\"22\" Gate=\"Coil\"/><CRef UId=\"21\" RefId=\"9\"/>" + Operands(3),
            Wire("P", "21.en") + Wire("21.eno", "22.in") + Wire("33", "22.operand")));
        H.Contains(c, call, "(ENO => eno_21);");
        H.Contains(c, call, "lamp := eno_21;");
        c.True(call.IndexOf("ENO => eno_21", StringComparison.Ordinal) < call.IndexOf("lamp := eno_21", StringComparison.Ordinal), "call before its ENO is read");
        H.Contains(c, Readable("FC", null, Network("<CRef UId=\"21\" RefId=\"9\"/>" + Operands(6), Wire("P", "21.en") + Wire("21.eno", "36"))), "(ENO => done);");
        c.Done();
    }

    [Test]
    public static void EnableOutputSd()
    {
        var c = new Check("enable output, SD");
        H.Contains(c, Sd(Move("")), "{ S7_GenerateENO := \"TRUE\" }\n            Move(");
        c.True(!Sd(Move(" DisableENO=\"true\"")).Contains("S7_GenerateENO", StringComparison.Ordinal), "ENO off: no attribute");
        string Add(string lang) => Between("<Part UId=\"21\" Gate=\"Add\"><TemplateValue Name=\"Card\" Type=\"Cardinality\">2</TemplateValue><TemplateValue Name=\"SrcType\" Type=\"Type\">Int</TemplateValue></Part>",
            "en", "eno", Wire("34", "21.in1", "21.in2") + Wire("21.out", "35"), lang);
        H.Contains(c, Sd(Add("LAD_CLASSIC")), "{\n                S7_GenerateENO := \"TRUE\";  S7_Templates := \"SrcType := Int\" }\n            Add(");
        var fbd = Sd(Add("FBD_CLASSIC"), 3);
        c.True(System.Text.RegularExpressions.Regex.IsMatch(fbd, "\\{\\n +S7_Templates := \"SrcType := Int\"; \\n +S7_GenerateENO := \"TRUE\"\\n +\\}\\n +Add\\("), "FBD layout");
        // no switch: called blocks and the library's SCALE; with switch: MIN
        XElement Library(int refId) => new("LRef", new XAttribute("RefId", refId));
        c.True(!EnoSwitch.IsOn(new XElement("CRef"), "FC_Pump"), "called block");
        c.True(!EnoSwitch.IsOn(Library(10), "SCALE"), "library instruction SCALE");
        c.True(EnoSwitch.IsOn(new XElement("Part", new XAttribute("Gate", "Scale")), ""), "gate Scale");
        c.True(EnoSwitch.IsOn(Library(11), "MIN"), "library instruction MIN");
        c.Done();
    }

    [Test]
    public static void EnableOutputStatus()
    {
        var c = new Check("enable output, program status");
        bool? Lamp(string attributes)
        {
            var net = XElement.Parse(Network($"<Part UId=\"21\" Gate=\"Move\"{attributes}/><Part UId=\"22\" Gate=\"Coil\"/>" + Operands(3, 4, 5),
                Wire("P", "21.en") + Wire("34", "21.in") + Wire("21.out1", "35") + Wire("21.eno", "22.in") + Wire("33", "22.operand")));
            Func<string, OperandValue?> none = _ => null;
            return new LadNetwork(1, net, new Dictionary<string, BlockOperand>()).Evaluate(none, none).Single(e => e.Uid == "22").PowerIn;
        }
        c.Eq((bool?)true, Lamp(" DisableENO=\"true\""), "ENO off: signal of EN");
        c.Eq((bool?)null, Lamp(""), "ENO on: not known");
        c.Done();
    }

    [Test]
    public static void EdgeBoxes()
    {
        var c = new Check("edge boxes");
        foreach (var (gate, scl, sd) in new[] { ("PBox", "P_TRIG", "P_Trig"), ("NBox", "N_TRIG", "N_Trig") })
        {
            var net = Between($"<Part UId=\"21\" Gate=\"{gate}\"/>", "in", "out", Wire("32", "21.bit"));
            H.Contains(c, Readable("FC", null, net), $"lamp := {scl}(start, edge);");
            H.Contains(c, Sd(net), sd + "( ");
            c.True(!Sd(net).Contains("bit", StringComparison.Ordinal), gate + ": no pin name");
        }
        c.Done();
    }

    [Test]
    public static void RotateSd()
    {
        var c = new Check("rotate, SD");
        foreach (var (gate, sd) in new[] { ("Rl", "Rol"), ("Rr", "Ror") })
            H.Contains(c, Sd(Between($"<Part UId=\"21\" Gate=\"{gate}\" DisableENO=\"true\"><TemplateValue Name=\"SrcType\" Type=\"Type\">Word</TemplateValue></Part>",
                "en", "eno", Wire("34", "21.in") + Wire("21.out", "35"))), $"{{ S7_Templates := \"SrcType := Word\" }}\n            {sd}(");
        c.Done();
    }

    // ------------------------------------------------------------------ interfaces

    const string TypeRecipe = "<Part Kind=\"DataTypeSource\" Block=\"Recipe\"><Payload><Root><Member ID=\"51\" Name=\"count\" RID=\"0x02000005\"/>"
        + "<Member ID=\"52\" Name=\"limits\" RID=\"0x02010005\" Type=\"Array[0..1] of Int\"/></Root></Payload><SubParts><Part Kind=\"Values\"><Payload><Values>"
        + "<V p=\"51\" v=\"7\"/><V p=\"52[0]\" v=\"41\"/><V p=\"52[1]\" v=\"42\"/></Values></Payload></Part></SubParts></Part>";

    /// <summary>An FB with input and static members, or an FC with inputs and without return value.</summary>
    static string Interface(string type, string values)
    {
        string result = type == "FC" ? "<Member ID=\"7\" Name=\"Return\"><Member ID=\"60\" Name=\"Ret_Val\" RID=\"0x02000000\"/></Member>" : "";
        string group = type == "FB" ? "<Member ID=\"5\" Name=\"Static\" SubPartIndex=\"1\"/>" : "";
        string structs = type == "FB"
            ? "<Part Kind=\"StaticSection\"><Payload><Member><Member ID=\"53\" Name=\"group\" RID=\"0x93010000\" SubPartIndex=\"0\"/>"
              + "<Member ID=\"54\" Name=\"list\" RID=\"0x02010005\" Type=\"Array[1..3] of Int\"/></Member></Payload><SubParts>"
              + "<Part Kind=\"Structure\"><Payload><Member><Member ID=\"51\" Name=\"inner\" RID=\"0x02000001\"/></Member></Payload></Part></SubParts></Part>" : "";
        return "<BlockInterface><Part Kind=\"BlockSource\"><Payload><Root><Member ID=\"2\" Name=\"Input\" SubPartIndex=\"0\"/>" + group + result + "</Root></Payload><SubParts>"
            + "<Part Kind=\"InputSection\"><Payload><Member><Member ID=\"51\" Name=\"enable\" RID=\"0x02000001\"/>"
            + "<Member ID=\"52\" Name=\"recipe\" RID=\"0x91000001\" Type=\"&quot;Recipe&quot;\" SubPartIndex=\"0\"/></Member></Payload><SubParts>" + TypeRecipe + "</SubParts></Part>"
            + structs + $"<Part Kind=\"Values\"><Payload><Values>{values}</Values></Payload></Part></SubParts></Part></BlockInterface>";
    }

    [Test]
    public static void InterfaceValues()
    {
        var c = new Check("interface values");
        var src = Readable("FB", Interface("FB", "<V p=\"52:51\" v=\"9\"/><V p=\"54[1]\" v=\"1\"/><V p=\"54[3]\" v=\"3\"/>"));
        c.True(!src.Contains("enable : Bool := ", StringComparison.Ordinal), "value of a data type member is not the block's own");
        c.True(!src.Contains("/*RID", StringComparison.Ordinal), "structure of an FB is resolved");
        H.Contains(c, src, "group : Struct");
        H.Contains(c, src, "inner : Bool;");
        H.Contains(c, src, "list : Array[1..3] of Int := [1, 0, 3];");
        H.Contains(c, src, "// start value: recipe.count := 9");
        H.Contains(c, Readable("FC", Interface("FC", "")), "FUNCTION \"Block\" : Void");
        c.Done();
    }

    [Test]
    public static void ArrayValues()
    {
        var c = new Check("array start values");
        string? List(string type, params (string, string)[] values) => BlockInterface.ArrayValues(type, values.ToList()) is { } l ? string.Join(", ", l) : null;
        c.Eq("1, 2, 3", List("Array[0..2] of Int", ("0", "1"), ("1", "2"), ("2", "3")), "complete");
        c.Eq("0, 0, 5", List("Array[-1..4] of Int", ("1", "5")), "left out elements get the default");
        c.Eq("FALSE, FALSE, FALSE, TRUE", List("Array[0..1, 0..1] of Bool", ("1,1", "TRUE")), "two dimensions");
        c.Eq("'', 'abc'", List("Array[0..1] of String[8]", ("1", "'abc'")), "strings");
        c.Eq((string?)null, List("Array[0..1] of \"Recipe\"", ("1", "9")), "default not known");
        c.Eq((string?)null, List("Array[0..1] of Int", ("7", "9")), "index out of range");
        c.Done();
    }

    [Test]
    public static void TypeDefaultsInExternalSource()
    {
        var c = new Check("external source, defaults of data types");
        c.True(ExternalSourceWriter.Write(Model("FB", Interface("FB", ""), 4)).Contains("recipe : \"Recipe\" := ", StringComparison.Ordinal), "FB: written");
        c.True(!ExternalSourceWriter.Write(Model("FC", Interface("FC", ""), 4)).Contains(":= (", StringComparison.Ordinal), "FC: a parameter has no start value");
        c.Done();
    }

    // ------------------------------------------------------------------ STL and GRAPH: formats TIA imports

    static BlockModel Fixture(string block, string type, int number, string name, int language)
    {
        var l = new List<BlockAttribute> { new(2523, "", new PValue { Scalar = language }, null, null, null, null) };
        foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", block), "*.xml"))
        {
            var part = Path.GetFileName(file).Split('_');
            uint id = uint.Parse(part[0]);
            l.Add(new(id, id == 2544 ? "" : "_" + part[1], new PValue(), null, null, File.ReadAllText(file), null));
        }
        return BlockModel.From(new OpenPEData.Online.S7CommPlus.Blocks.BlockSource(new BlockInfo(type, number, name, 1, 1, null), 1, l, null, null));
    }

    static string Stl(string statements, int id = 2) =>
        $"<Network Lang=\"STL\" Mnemonic=\"International\" RefID=\"{id}\" NetPos=\"{id}\"><Statements>{statements}</Statements></Network>";

    [Test]
    public static void DocumentFormat()
    {
        var c = new Check("document format");
        string Kinds(BlockModel m) => string.Join(" ", BlockDocument.Write(m).Select(d => d.extension));
        string lad = Move("");
        c.Eq(".awl", Kinds(Fixture("FC7", "FC", 7, "FC_StlLab", 1)), "STL");
        c.Eq(".xml", Kinds(Fixture("FB13", "FB", 13, "FbGraph2", 310)), "GRAPH");
        c.True(Kinds(Model("FC", null, 2, lad)).StartsWith(".s7dcl", StringComparison.Ordinal), "LAD");
        bool refused = false;
        try { BlockDocument.Write(Model("FC", null, 2, lad, Stl("<Statement UId=\"21\"><Token DispName=\"NOP\"/><UserToken DispName=\"0\"/></Statement>", 3))); }
        catch (NotSupportedException) { refused = true; }
        c.True(refused, "STL next to LAD is refused");
        c.Done();
    }

    [Test]
    public static void StlCall()
    {
        var c = new Check("stl call");
        const string idents = "<IdentContainer><Ident Name=\"start\" Scope=\"Local\" RefId=\"1\"/><Ident Name=\"lamp\" Scope=\"Local\" RefId=\"2\"/>"
            + "<Ident Name=\"FC_Pump\" Scope=\"Global\" RefId=\"9\"><Parameter Name=\"run\"/><Parameter Name=\"ready\"/></Ident></IdentContainer>";
        var body = XElement.Parse(Stl("<Statement UId=\"21\"><Token DispName=\"CALL\"/><OpdAccess RefId=\"9\" UId=\"22\"/><CallInfo RefId=\"9\">"
            + "<ParaExpression FPNum=\"1\"><OpdAccess RefId=\"1\"/></ParaExpression><ParaExpression FPNum=\"2\"><OpdAccess RefId=\"2\"/></ParaExpression></CallInfo></Statement>"
            + "<Statement UId=\"23\"><Token DispName=\"NOP\"/><UserToken DispName=\"0\"/></Statement>"));
        var names = new Dictionary<string, string> { ["1"] = "#start", ["2"] = "#lamp", ["9"] = "\"FC_Pump\"" };
        var lines = StlRenderer.Render(body.Elements().Single(), names, XElement.Parse(idents)).Select(l => string.Join(" ", l.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        c.Eq("CALL \"FC_Pump\"|( run := #start ,|ready := #lamp|);|NOP 0;", string.Join("|", lines), "parameter list");
        c.Done();
    }

    /// <summary>STL as the CPU serves it without the editor layout: absolute operands of an opened data block, brackets, an empty line.</summary>
    [Test]
    public static void StlSource()
    {
        var c = new Check("stl source");
        const string idents = "<IdentContainer>"
            + "<Ident Name=\"\" Scope=\"Global\" RefId=\"1\"><Access><AufDBBlock BlockNumber=\"100\" BlockType=\"DB\"/></Access></Ident>"
            + "<Ident Name=\"\" Scope=\"Global\" RefId=\"2\"><Access><SimpleAccess Type=\"Word\" Range=\"Data\" AbsOffset=\"16\"/></Access></Ident>"
            + "<Ident Name=\"\" Scope=\"Global\" RefId=\"3\"><Access><SimpleAccess Type=\"Bool\" Range=\"XData\" AbsOffset=\"13\"/></Access></Ident>"
            + "<Ident Name=\"Motor\" Scope=\"Global\" RefId=\"4\"/><Ident Name=\"_x0023_offset\" Scope=\"Local\" RefId=\"5\"/>"
            + "<Ident Name=\"cMax\" Scope=\"Local\" RefId=\"6\"><Access><Constant Type=\"Int\" ValueString=\"3\"/></Access></Ident></IdentContainer>";
        var names = ReferenceNames.Parse(XElement.Parse(idents));
        c.Eq("%DB100 %DBW2 %DIX1.5 \"Motor\" #offset #cMax", string.Join(" ", names.OrderBy(n => n.Key).Select(n => n.Value)), "operands");
        var body = XElement.Parse("<Statements><Statement><Token DispName=\"T\"/><Token DispName=\"W\"/><Token Kw=\"[\"/><Token DispName=\"AR1\"/><Token Kw=\",\"/>"
            + "<UserToken DispName=\"P#0.0\"/><Token Kw=\"]\"/></Statement></Statements>");
        c.Eq("T W[ AR1, P#0.0];", StlRenderer.Render(body, names).Single(), "brackets");

        const string settings = "<CompilerSettingsDocument><Language Key=\"STL\"><Struct Key=\"V12_0\"><Attribut Key=\"ImplicitRegisterPassing\" Value=\"True\"/></Struct></Language></CompilerSettingsDocument>";
        var model = Model("FC", null, 1, "<Network Lang=\"STL\" RefID=\"1\"><Statements><Statement><Token DispName=\"BE\"/></Statement><Statement/></Statements></Network>");
        c.True(ExternalSourceWriter.Write(model).Contains("      BE;\r\n\r\nEND_FUNCTION", StringComparison.Ordinal), "empty line");
        c.True(!ExternalSourceWriter.Write(model).Contains("S7_Pass_Registers", StringComparison.Ordinal), "registers not passed");
        c.True(ExternalSourceWriter.Write(Model("FC", null, 1, settings, Stl(""))).Contains("' ; S7_Pass_Registers := 'TRUE' }", StringComparison.Ordinal), "registers passed");
        c.Done();
    }

    [Test]
    public static void SystemTypes()
    {
        var c = new Check("system types");
        const string db = "<BlockInterface><Part Kind=\"DBSource\"><Payload><Root><Member ID=\"51\" Name=\"Header\" RID=\"0x02000067\" Type=\"ArrayDBHeader\" SubPartIndex=\"0\"/>"
            + "<Member ID=\"52\" Name=\"THIS\" RID=\"0x02010005\" Type=\"Array[0..9] of Int\"/></Root></Payload><SubParts><Part Block=\"ArrayDBHeader\"/>"
            + "<Part Kind=\"Values\"><Payload><Values><V p=\"51:54\" v=\"9\"/><V p=\"52[2]\" v=\"7\"/></Values></Payload></Part></SubParts></Part></BlockInterface>";
        c.True(ExternalSourceWriter.Write(Model("DB", db, 5)).EndsWith("\r\nArray[0..9] of Int;\r\nBEGIN\r\n    THIS[2] := 7;\r\nEND_DATA_BLOCK\r\n\r\n", StringComparison.Ordinal), "array data block: source");
        c.True(SdWriter.Write(Model("DB", db, 5)).document.EndsWith("DATA_BLOCK \"Block\" : Array[0..9] of Int\r\n    THIS[2] := 7;\r\n\r\nEND_DATA_BLOCK\r\n", StringComparison.Ordinal)
            || SdWriter.Write(Model("DB", db, 5)).document.EndsWith("DATA_BLOCK Block : Array[0..9] of Int\r\n    THIS[2] := 7;\r\n\r\nEND_DATA_BLOCK\r\n", StringComparison.Ordinal), "array data block: document");

        const string names = "<BlockInterface><Part Kind=\"DBSource\"><Payload><Root><Member ID=\"51\" Name=\"target\" RID=\"0x020000D0\"/><Member ID=\"52\" Name=\"io\" RID=\"0x02000095\"/>"
            + "<Member ID=\"53\" Name=\"mode\" RID=\"0x02000006\" Type=\"_.Mode\" NVT=\"1\"/><Member ID=\"54\" Name=\"modes\" RID=\"0x02010006\" Type=\"Array[0..1] of _.Mode\" NVT=\"1\"/>"
            + "<Member ID=\"55\" Name=\"list\" RID=\"0x0201012D\" Type=\"Array[0..3] of ML_Token\" SubPartIndex=\"0\"/></Root></Payload>"
            + "<ExternalReferences><External SubPartIndex=\"0\" LibElement=\"0:ML_Token:1.0.1\"/></ExternalReferences><SubParts><Part/>"
            + "<Part Kind=\"Values\"><Payload><Values><V p=\"53\" v=\"3\" CK=\"NamedValue\" Display=\"_.Mode#Skip\"/></Values></Payload></Part></SubParts></Part></BlockInterface>";
        string source = ExternalSourceWriter.Write(Model("DB", names, 5));
        foreach (string line in new[] { "target : DB_ANY;", "io : HW_IO;", "mode : Mode;", "modes : Array[0..1] of Mode;",
                     "list {InstructionName := 'ML_Token'; LibVersion := '1.0'} : Array[0..3] of ML_Token;", "mode := Mode#Skip;" })
            c.True(source.Contains(" " + line + "\r\n", StringComparison.Ordinal), line);
        c.Eq("IEC_TIMER", ReferenceNames.Parse(XElement.Parse("<I><Ident Name=\"IEC_TIMER\" Scope=\"Global\" RefId=\"1\"><Access><DataTypeBlock TypeRId=\"33554463\"/></Access></Ident></I>"))["1"], "type as a parameter");
        c.Done();
    }

    [Test]
    public static void MemberAttributes()
    {
        var c = new Check("member attributes");
        const string db = "<BlockInterface><Part Kind=\"DBSource\"><Payload><Root><Member ID=\"51\" Name=\"a\" RID=\"0x02000005\" MFlags=\"79\"/>"
            + "<Member ID=\"52\" Name=\"b\" RID=\"0x02000005\" MFlags=\"12\" Remanence=\"Retain\"/><Member ID=\"53\" Name=\"d1\" RID=\"0x02000005\" MFlags=\"13\"/>"
            + "<Member ID=\"54\" Name=\"set\" RID=\"0x02000005\" MFlags=\"527\"/><Member ID=\"55\" Name=\"list\" RID=\"0x9A010000\" Type=\"Array[-1..1] of Struct\" SubPartIndex=\"0\"/>"
            + "<Member ID=\"56\" Name=\"timers\" RID=\"0x0201001F\" Type=\"Array[0..1] of TON_TIME\"/><Member ID=\"57\" Name=\"count\" RID=\"0x0200001E\" Type=\"CTUD_DINT\"/></Root></Payload>"
            + "<SubParts><Part Kind=\"Structure\"><Payload><Member><Member ID=\"51\" Name=\"x\" RID=\"0x02000005\"/></Member></Payload></Part>"
            + "<Part Kind=\"Values\"><Payload><Values><V p=\"55[1]:51\" v=\"2\"/><V p=\"55[-1]:51\" v=\"1\"/><V p=\"56[1]:52\" v=\"T#3S\"/><V p=\"57:57\" v=\"4\"/><V p=\"57:58\" v=\"5\"/></Values></Payload></Part></SubParts></Part></BlockInterface>";
        string source = ExternalSourceWriter.Write(Model("DB", db, 5)).Replace("\r\n", "\n");
        foreach (string text in new[]
                 {
                     "   VAR \n      a { ExternalWritable := 'False'} : Int;\n   END_VAR\n   VAR RETAIN\n      b { ExternalAccessible := 'False'; ExternalVisible := 'False'; ExternalWritable := 'False'} : Int;\n   END_VAR\n   VAR \n",
                     "      d1 { ExternalVisible := 'False'} : Int;\n", " { S7_SetPoint := 'True'} : Int;\n",
                     "      list : Array[-1..1] of Struct\n         x : Int;\n      END_STRUCT;\n",
                     "   list[-1].x := 1;\n   list[1].x := 2;\n   timers[1].PT := T#3S;\n   count.PV := 4;\n   count.CV := 5;\n",
                 })
            c.True(source.Contains(text, StringComparison.Ordinal), "source: " + text);
        string sd = SdWriter.Write(Model("DB", db, 5)).document.Replace("\r\n", "\n");
        foreach (string text in new[]
                 {
                     "        { S7_Access := \"ReadOnly := External\" }\n",
                     "        {\n            S7_Access := \"ReadOnly := External\";\n            S7_Visibility := \"Hidden := External\"\n        }\n",
                     "        { S7_Visibility := \"Unlisted := External\" }\n        d1 : Int;\n", "        { S7_Setpoint := \"True\" }\n",
                     " : Array[-1..1] of STRUCT\n",
                 })
            c.True(sd.Contains(text, StringComparison.Ordinal), "document: " + text);
        c.Done();
    }

    [Test]
    public static void GraphDocument()
    {
        var c = new Check("graph document");
        var root = XDocument.Parse(BlockDocument.Write(Fixture("FB13", "FB", 13, "FbGraph2", 310))[0].content.TrimStart('\uFEFF')).Root!;
        List<XElement> All(string name) => root.Descendants().Where(e => e.Name.LocalName == name).ToList();
        c.Eq("Document", root.Name.LocalName, "root");
        c.Eq("GRAPH", All("ProgrammingLanguage").First().Value, "language");
        var steps = All("Step");
        var transitions = All("Transition");
        c.True(steps.Any(s => (string?)s.Attribute("Name") == "Step1" && (string?)s.Attribute("Init") == "true"), "initial step");
        c.True(transitions.Any(t => (string?)t.Attribute("Name") == "Trans4"), "transitions");
        c.True(All("Branch").Any(b => (string?)b.Attribute("Type") == "SimBegin") && All("Branch").Any(b => (string?)b.Attribute("Type") == "AltBegin"), "branches");
        c.True(All("LinkType").Any(l => l.Value == "Jump"), "jump");
        // TIA refuses the import without Namespace, with MemoryLayout, or with a comment at a member GRAPH predefines
        var attributes = All("AttributeList").First().Elements().Select(e => e.Name.LocalName).ToList();
        c.True(attributes.Contains("Namespace") && !attributes.Contains("MemoryLayout"), "block attributes");
        var predefined = All("Member").Where(m => (string?)m.Attribute("Name") is "OFF_SQ" or "RT_DATA" or "Step1").ToList();
        c.True(predefined.Count == 3 && predefined.All(m => m.Elements().All(e => e.Name.LocalName is not ("Comment" or "StartValue"))), "predefined members");
        // every end of a connection exists
        var ends = All("Connection").SelectMany(x => x.Descendants()).ToList();
        foreach (var (reference, target) in new[] { ("StepRef", steps), ("TransitionRef", transitions), ("BranchRef", All("Branch")) })
            c.True(ends.Where(e => e.Name.LocalName == reference).All(e => target.Any(t => (string?)t.Attribute("Number") == (string?)e.Attribute("Number"))), reference);
        // every wire ends at a part or operand of its network
        foreach (var net in All("FlgNet"))
        {
            var ids = net.Descendants().Where(e => e.Name.LocalName is "Access" or "Part" or "Call").Select(e => (string?)e.Attribute("UId")).ToHashSet();
            c.True(net.Descendants().Where(e => e.Name.LocalName is "IdentCon" or "NameCon").All(e => ids.Contains((string?)e.Attribute("UId"))), "wires");
        }
        c.Done();
    }
}
