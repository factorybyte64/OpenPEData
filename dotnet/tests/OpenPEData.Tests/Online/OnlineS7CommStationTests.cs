using OpenPEData.Online.S7Comm;

namespace OpenPEData.Tests.Online;

/// <summary>The station read from an S7-300/400 CPU without a project, against PDUs recorded from S7-PLCSIM V5.4 with a
/// CPU 315-2 PN/DP, central I/O, a DP slave (ET 200M, address 3) and an IO device; the values are those of the hardware
/// configuration that was loaded.</summary>
public static class OnlineS7CommStationTests
{
    static string Fixture => Path.Combine(AppContext.BaseDirectory, "Online", "Fixtures", "S7Comm", "plcsim300-station.txt");

    static S7CommStation Read()
    {
        using var plc = S7CommConnection.ConnectAsync(new ReplayChannel(Fixture), "plcsim", 0, 2).GetAwaiter().GetResult();
        return plc.GetStationAsync().GetAwaiter().GetResult();
    }

    [Test]
    public static void Hardware()
    {
        var c = new Check("S7comm station: racks, modules and addresses from the system status lists and SDB 1");
        var s = Read();
        c.Eq("6ES7 841-0CC05-0YA5", s.Status.OrderNumber, "CPU order number");
        c.Eq(1, s.Racks.Count, "one rack");
        var m = s.Racks[0].Modules;
        c.Eq("1|2|X1|X2|X2 P1|X2 P2|4|5|6", string.Join("|", m.Select(x => x.Position)), "slots in order, interfaces and ports");
        c.Eq("Power supply", m[0].Kind, "slot 1 from the module records of SDB 1");
        c.Eq("CPU", m[1].Kind, "slot 2 is the CPU");
        c.Eq(2047, m[2].DiagnosticAddress, "X1 diagnostic address");
        c.Eq("Interface (PROFIBUS DP)", m[2].Kind, "X1 is PROFIBUS DP");
        c.Eq("Interface (Industrial Ethernet)", m[3].Kind, "X2 is Ethernet");
        c.Eq("Port", m[4].Kind, "X2 P1 is a port");
        c.Eq("0..1", m[6].Inputs?.ToString(), "DI16 in slot 4 at IB0, 2 bytes");
        c.Eq("4..5", m[7].Outputs?.ToString(), "DO16 in slot 5 at QB4, 2 bytes");
        c.Eq("256..271", m[8].Inputs?.ToString(), "AI8 in slot 6 at PIB256, 16 bytes");
        c.Eq(0x9FC2, m[6].TypeCode, "type code of the DI16");
        c.True(m.Where(x => x.Kind != "Power supply").All(x => x.State == "OK"), "all modules OK");
        c.Eq("SZL 16#0D91, SDB 1", m[6].Source, "source of an I/O module");
    }

    [Test]
    public static void Distributed()
    {
        var c = new Check("S7comm station: DP master system with station state, PROFINET IO system from the SDBs");
        var s = Read();
        c.Eq(2, s.Subsystems.Count, "one DP master system, one IO system");
        var dp = s.Subsystems[0];
        c.Eq("DP master system (1)", dp.Name, "DP master system 1");
        c.Eq("2 X1", dp.Master, "master interface");
        c.Eq(1, dp.Stations.Count, "one DP slave");
        var slave = dp.Stations[0];
        c.Eq(3, slave.Number, "PROFIBUS address 3");
        c.Eq(2041, slave.DiagnosticAddress, "diagnostic address of the slave");
        c.Eq("OK", slave.State, "slave present and without fault");
        c.Eq("2|4|5", string.Join("|", slave.Modules.Select(x => x.Position)), "modules of the slave");
        c.Eq("Interface module", slave.Modules[0].Kind, "IM in slot 2");
        c.Eq("10", slave.Modules[1].Inputs?.ToString(), "DI at IB10");
        c.Eq("10", slave.Modules[2].Outputs?.ToString(), "DO at QB10");
        var pn = s.Subsystems[1];
        c.Eq("PROFINET IO system (100)", pn.Name, "IO system 100");
        c.Eq("2 X2", pn.Master, "IO controller interface");
        c.Eq(1, pn.Stations.Count, "one IO device");
        c.Eq("io-s1", pn.Stations[0].Name, "device name");
        c.Eq("192.168.0.1", pn.Stations[0].IpAddress, "device IP address");
        c.Eq(1, pn.Stations[0].Number, "device number");
    }

    [Test]
    public static void Interfaces()
    {
        var c = new Check("S7comm station: interfaces, properties and system data blocks");
        var s = Read();
        c.Eq(2, s.Interfaces.Count, "X1 and X2");
        var dp = s.Interfaces[0];
        c.Eq("PROFIBUS", dp.Kind, "X1 PROFIBUS");
        c.Eq(2, dp.Address, "PROFIBUS address 2");
        c.Eq("1.5 Mbit/s", dp.BaudRate, "transmission rate");
        c.Eq(126, dp.HighestAddress, "highest address");
        c.Eq("SZL 16#0591, SDB 2000", dp.Source, "source of X1");
        var ie = s.Interfaces[1];
        c.Eq("192.168.0.10", ie.IpAddress, "IP address");
        c.Eq("255.255.255.0", ie.SubnetMask, "subnet mask");
        c.Eq("192.168.0.1", ie.Router, "router");
        c.Eq("plc-a", ie.DeviceName, "device name");
        c.Eq("SZL 16#0591, SDB 1000", ie.Source, "source of X2");

        c.Eq("2048", s.Properties.FirstOrDefault(p => p.Name == "Timers")?.Value, "timers from SZL 16#0014");
        c.Eq("2048 (8 retentive)", s.Properties.FirstOrDefault(p => p.Name == "Counters")?.Value, "counters with retentive part");
        c.Eq("OB, DB, SDB, FC, FB", s.Properties.FirstOrDefault(p => p.Name == "Block types")?.Value, "block types");
        c.True(s.Properties.Any(p => p.Name == "Last change" && p.Value.StartsWith("Mode change STARTUP to RUN", StringComparison.Ordinal)),
            "last change of the operating state");
        c.Eq("0|1|2|3|4|7|22|122|999|1000|1001|1002|2000|3000", string.Join("|", s.SystemData.Select(b => b.Number)), "SDB list");
        c.Eq(1066, s.SystemData.First(b => b.Number == 1000).Length, "SDB 1000 length");
        c.Eq(0, s.NotDelivered.Count, "everything asked was delivered");

        var json = s.ToJson().ToJsonString();
        c.True(json.Contains("\"ipAddress\":\"192.168.0.10\"", StringComparison.Ordinal), "JSON has the IP address");
        var text = s.ToText();
        c.True(text.Contains("DP master system (1)  master 2 X1", StringComparison.Ordinal), "text has the DP master system");
    }

    [Test]
    public static void Drawings()
    {
        var c = new Check("S7comm station: hardware and network drawings");
        var s = Read();
        var hw = S7CommDiagram.DrawHardware(s);
        c.True(hw.Width > 600 && hw.Height > 300, "hardware drawing has a size");
        var svg = hw.ToSvg();
        c.True(svg.Contains("Input module", StringComparison.Ordinal) && svg.Contains("DP master system (1)", StringComparison.Ordinal),
            "hardware drawing shows modules and the DP master system");
        c.True(hw.HitTest(20, 50) is { Name: "slot 1" }, "rows can be hit");
        var net = S7CommDiagram.DrawNetwork(s);
        c.True(net is not null, "network drawing");
        c.True(net!.ToSvg().Contains("io-s1", StringComparison.Ordinal), "network drawing shows the IO device");
        c.True(S7CommDiagram.DrawNetwork(new S7CommStation()) is null, "no network drawing without interface addresses");
    }
}
