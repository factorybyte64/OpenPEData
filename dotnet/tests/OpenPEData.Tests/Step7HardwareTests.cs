using OpenPEData.Projects.Step7;

namespace OpenPEData.Tests;

/// <summary>Hardware and networks of a STEP 7 V5 project (samples\step7\hw300: station A with a CPU 315-2 PN/DP, an
/// ET 200M on PROFIBUS and an ET 200S on PROFINET IO; station B with a CPU 315-2 DP and a CP 342-5 as DP master).</summary>
public static class Step7HardwareTests
{
    static string Sample(params string[] parts) =>
        Path.Combine([Program.Root, "samples", "step7", .. parts]);

    [Test]
    public static void StationsAndModules()
    {
        var c = new Check("STEP 7 hardware: stations and modules");
        using var p = Step7Project.Open(Sample("hw300"));
        var hw = p.GetHardware();
        c.Eq("Station A, Station B, Station C, Station H", string.Join(", ", hw.Stations.Select(s => s.Name)), "stations");
        var a = hw.Stations[0];
        c.Eq("SIMATIC 300", a.Type, "station type");
        c.Eq(1, a.Racks.Count, "racks");
        c.Eq("UR", a.Racks[0].Name, "rack name");
        c.Eq("6ES7 390-1???0-0AA0", a.Racks[0].OrderNumber, "rack order number");
        c.Eq("1 2 4 5 6", string.Join(" ", a.Racks[0].Modules.Select(m => m.Slot)), "slots");
        var cpu = a.Racks[0].Modules.Single(m => m.Slot == 2);
        c.Eq("CPU 315-2 PN/DP", cpu.Name, "CPU name");
        c.Eq("6ES7 315-2EH14-0AB0", cpu.OrderNumber, "CPU order number");
        c.Eq("V3.2", cpu.Firmware, "CPU firmware");
        c.Eq("S7 Program(1)", cpu.Program, "program of the CPU");
        c.Eq("X1 X2 X3 X4", string.Join(" ", cpu.Submodules.Select(m => m.Position)), "interfaces of the CPU");
        var pn = cpu.Submodules.Single(m => m.Position == "X2");
        c.Eq("plc-a", pn.Name, "PROFINET interface named by its device name");
        c.Eq(2046, pn.DiagnosticAddress, "diagnostic address of the interface");
        c.Eq("192.168.0.10", pn.Interfaces.Single().IpAddress, "IP address");
        c.Eq("255.255.255.0", pn.Interfaces.Single().SubnetMask, "subnet mask");
        c.Eq("Ethernet(1)", pn.Interfaces.Single().Subnet, "subnet of the PROFINET interface");
        var dp = cpu.Submodules.Single(m => m.Position == "X1").Interfaces.Single();
        c.Eq("2 PROFIBUS(1)", $"{dp.Address} {dp.Subnet}", "PROFIBUS address and subnet");
        var di = a.Racks[0].Modules.Single(m => m.Slot == 4);
        c.Eq("6ES7 321-1BH02-0AA0", di.OrderNumber, "DI order number");
        c.Eq("0..1", string.Join(" ", di.Inputs), "DI inputs");
        c.Eq("4..5", string.Join(" ", a.Racks[0].Modules.Single(m => m.Slot == 5).Outputs), "DO outputs");
        c.Eq("256..271", string.Join(" ", a.Racks[0].Modules.Single(m => m.Slot == 6).Inputs), "AI inputs");
        c.Eq(0, di.Interfaces.Count, "a signal module has no interface");
        c.Eq(false, cpu.FailSafe, "a standard CPU is not fail-safe");
        var fcpu = hw.Stations[2].Racks[0].Modules.Single(m => m.Slot == 2);
        c.Eq("CPU 315F-2 DP 6ES7 315-6FF01-0AB0", $"{fcpu.Name} {fcpu.OrderNumber}", "F-CPU");
        c.Eq(true, fcpu.FailSafe, "F-CPU marked fail-safe");
        c.Done();
    }

    [Test]
    public static void Topology()
    {
        var c = new Check("STEP 7 hardware: port interconnections of the Topology tab");
        using var p = Step7Project.Open(Sample("hw300"));
        var a = p.GetHardware().Stations.Single(s => s.Name == "Station A");
        var wired = a.AllModules().Where(m => m.PartnerPorts.Count > 0).Select(m => $"{m.Name} -> {string.Join(", ", m.PartnerPorts)}").ToList();
        c.Eq("Port 1 -> Station A / io-s1 / Port 1|Port 1 -> Station A / CPU 315-2 PN/DP / Port 1", string.Join("|", wired), "both ends of the cable");
        c.Eq(2, a.AllModules().Count(m => m.Name == "Port 2" && m.PartnerPorts.Count == 0), "ports with any partner");
        c.Done();
    }

    [Test]
    public static void HighAvailability()
    {
        var c = new Check("STEP 7 hardware: H station with two racks and sync modules");
        using var p = Step7Project.Open(Sample("hw300"));
        var h = p.GetHardware().Stations.Single(s => s.Name == "Station H");
        c.Eq("SIMATIC400H", h.Type, "station type");
        c.Eq("0 1", string.Join(" ", h.Racks.Select(r => r.Number)), "two racks");
        var cpus = h.Racks.Select(r => r.Modules.Single(m => m.Slot == 3)).ToList();
        c.Eq("CPU 417-4 H|CPU 417-4 H(1)", string.Join("|", cpus.Select(m => m.Name)), "one CPU in each rack");
        c.Eq("6ES7 417-4HL01-0AB0 V3.1", $"{cpus[1].OrderNumber} {cpus[1].Firmware}", "order number and firmware of the second CPU");
        c.Eq(true, cpus.All(m => m.Program.Length > 0), "each CPU has its program");
        c.Eq("X3 6ES7 960-1AA00-0XA0|X4 6ES7 960-1AA00-0XA0", string.Join("|", cpus[0].Submodules.Where(m => m.Position is "X3" or "X4").Select(m => $"{m.Position} {m.OrderNumber}")), "sync modules");
        c.Done();
    }

    [Test]
    public static void ConnectionUses()
    {
        var c = new Check("STEP 7 networks: calls of the communication blocks and their connections");
        static OpenPEData.Blocks.Mc7.Mc7Statement Line(string operation, string operand) => new() { Operation = operation, Operand = operand };
        static Step7Block Caller(string name, int number, params OpenPEData.Blocks.Mc7.Mc7Statement[] lines) => new()
        {
            Type = "FC", Number = number, Language = "STL",
            Networks = [new Step7Network { Number = 1, Lines = lines }],
        };
        var program = new Step7Program
        {
            Name = "S7 Program(1)", Id = 7,
            Blocks =
            [
                new Step7Block { Type = "FC", Number = 5, HeaderName = "AG_SEND" },
                Caller("send", 30, Line("CALL", "FC 5"), Line("", "ACT := M 50.0"), Line("", "ID := 1"), Line("", "LADDR := W#16#110")),
                Caller("put", 31, Line("CALL", "SFB 15 , DB15"), Line("", "REQ := M 1.0"), Line("", "ID := W#16#2")),
                Caller("get", 32, Line("CALL", "SFB 14 , DB14"), Line("", "ID := MW 10")),
                Caller("other", 33, Line("CALL", "FC 6"), Line("", "ID := 1")),
            ],
        };
        var cpu = new Step7Module { Name = "CPU 314(1)", Program = program.Name, ProgramId = 7 };
        var hardware = new Step7Hardware { Stations = [new Step7Station { Name = "Station 1", Racks = [new Step7Rack { Modules = [cpu] }] }] };
        var networks = new Step7Networks
        {
            Connections =
            [
                new Step7Connection { Type = "FDL connection", Station = "Station 1", Module = "CPU 314(1)", LocalId = 0x1A000 },
                new Step7Connection { Type = "S7 connection", Station = "Station 1", Module = "CPU 314(1)", LocalId = 2 },
                new Step7Connection { Type = "S7 connection", Station = "Station 2", Module = "CPU 314(1)", LocalId = 1 },
            ],
        };
        var uses = OpenPEData.Projects.Step7.Structure.ConnectionUses.Find(new Step7ProjectContent { Programs = [program] }, hardware, networks);
        c.Eq(3, uses.Count, "calls of communication blocks (FC 6 without a name is none)");
        c.Eq("FC30 FC 5 (AG_SEND) 1 W#16#110 FDL connection", $"{uses[0].Block} {uses[0].Call} {uses[0].Id} {uses[0].Address} {uses[0].Connection?.Type}", "AG_SEND: ID 1 is the upper word of 1A000");
        c.Eq("FC31 SFB 15 (PUT) W#16#2 S7 connection 2", $"{uses[1].Block} {uses[1].Call} {uses[1].Id} {uses[1].Connection?.Type} {uses[1].Connection?.LocalId}", "PUT: ID W#16#2 is the S7 connection 2");
        c.Eq(true, uses[2].Connection is null, "ID from a memory word: no connection");
        c.Done();
    }

    [Test]
    public static void NetworkView()
    {
        var c = new Check("STEP 7 networks: network view as NetPro draws it");
        using var p = Step7Project.Open(Sample("hw300"));
        var drawing = Step7Diagram.Draw(p.GetNetworks());
        c.Eq(true, drawing is { Width: > 300, Height: > 100 }, "drawing of the networks");
        var svg = drawing?.ToSvg() ?? "";
        foreach (var text in new[] { "Station A", "Station B", "PROFIBUS(1)", "Ethernet(1)", "192.168.0.10", ">5<" })
            c.Eq(true, svg.Contains(text, StringComparison.Ordinal), "network view shows " + text);
        c.Done();
    }

    [Test]
    public static void MasterAndIoSystems()
    {
        var c = new Check("STEP 7 hardware: DP master and PROFINET IO systems");
        using var p = Step7Project.Open(Sample("hw300"));
        var hw = p.GetHardware();
        var a = hw.Stations[0];
        c.Eq("PROFIBUS(1): DP master system (1) | Ethernet(1): PROFINET IO system (100)",
            string.Join(" | ", a.Subsystems.Select(s => s.Name)), "subsystems of station A");
        var dp = a.Subsystems[0];
        c.Eq("1 PROFIBUS DP", $"{dp.Number} {dp.Kind}", "DP master system");
        var et200m = dp.Devices.Single();
        c.Eq("3 ET 200M 6ES7 153-1AA03-0XB0", $"{et200m.Address} {et200m.Name} {et200m.OrderNumber}", "ET 200M");
        c.Eq(2041, et200m.DiagnosticAddress, "diagnostic address of the ET 200M");
        c.Eq("2 4 5", string.Join(" ", et200m.Modules.Select(m => m.Slot)), "slots of the ET 200M");
        c.Eq("10..11", string.Join(" ", et200m.Modules.Single(m => m.Slot == 4).Inputs), "inputs in the ET 200M");
        c.Eq("10..11", string.Join(" ", et200m.Modules.Single(m => m.Slot == 5).Outputs), "outputs in the ET 200M");

        var io = a.Subsystems[1];
        c.Eq((100, "PROFINET IO"), (io.Number, io.Kind), "PROFINET IO system");
        var et200s = io.Devices.Single();
        c.Eq("1 io-s1", $"{et200s.Address} {et200s.Name}", "IO device number and name");
        c.Eq("IM151-3PN", et200s.TypeName, "IO device type from its head module");
        c.Eq("", et200s.OrderNumber, "the project keeps no order number for the IO device");
        c.Eq(2045, et200s.DiagnosticAddress, "diagnostic address of the IO device");
        c.Eq("0 1 2 3", string.Join(" ", et200s.Modules.Select(m => m.Slot)), "slots of the IO device");
        c.Eq("io-s1", et200s.Modules[0].Name, "head module named after the device");
        c.Eq("20", string.Join(" ", et200s.Modules.Single(m => m.Slot == 2).Inputs), "inputs of the 4DI");
        c.Eq("20", string.Join(" ", et200s.Modules.Single(m => m.Slot == 3).Outputs), "outputs of the 4DO");

        var b = hw.Stations[1];
        var cp = b.Racks[0].Modules.Single(m => m.Slot == 5);
        c.Eq("CP 342-5 6GK7 342-5DA02-0XE0 V5.0", $"{cp.Name} {cp.OrderNumber} {cp.Firmware}", "CP 342-5");
        c.Eq("PROFIBUS(1): DP master system (2)", b.Subsystems.Single().Name, "DP master system of the CP");
        c.Eq("5 512..527", $"{b.Subsystems[0].Devices.Single().Address} " +
            string.Join(" ", b.Subsystems[0].Devices[0].Modules.Single(m => m.Slot == 4).Inputs), "slave of the CP");
        c.True(p.GetIssues().Any(i => i.Message.Contains("2364836", StringComparison.Ordinal)), "unknown type reported");
        c.Done();
    }

    [Test]
    public static void Networks()
    {
        var c = new Check("STEP 7 networks: subnets and nodes");
        using var p = Step7Project.Open(Sample("hw300"));
        var net = p.GetNetworks();
        c.Eq("MPI(1) MPI | PROFIBUS(1) PROFIBUS | Ethernet(1) Industrial Ethernet",
            string.Join(" | ", net.Subnets.Select(s => $"{s.Name} {s.Kind}")), "subnets");
        c.Eq("31 126", $"{net.Subnets[0].HighestAddress} {net.Subnets[1].HighestAddress}", "highest addresses");
        c.Eq(0, net.Subnets[0].Nodes.Count, "no node on the MPI subnet");
        c.Eq("2 Station A / CPU 315-2 PN/DP | 3 Station A / ET 200M | 4 Station B / CP 342-5 | 5 Station B / ET 200M",
            string.Join(" | ", net.Subnets[1].Nodes), "PROFIBUS nodes");
        c.Eq("192.168.0.1 Station A / io-s1 | 192.168.0.10 Station A / CPU 315-2 PN/DP",
            string.Join(" | ", net.Subnets[2].Nodes), "Ethernet nodes");
        c.Eq(0, net.Connections.Count, "connections");
        c.True(net.ToJson().ToJsonString().Contains("\"Ethernet(1)\"", StringComparison.Ordinal), "JSON");
        c.True(net.ToText().Contains("192.168.0.10", StringComparison.Ordinal), "text");
        c.Done();
    }

    [Test]
    public static void ProjectWithoutHardware()
    {
        var c = new Check("STEP 7 hardware: project without stations");
        using var p = Step7Project.Open(Sample("basic300"));
        c.Eq(0, p.GetHardware().Stations.Count, "stations");
        c.Eq(0, p.GetNetworks().Connections.Count, "connections");
        c.Eq(0, p.GetIssues().Count, "issues");
        c.Done();
    }
}
