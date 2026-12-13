using OpenPEData.Online;
using OpenPEData.Online.Monitoring;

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
        c.Done();
    }

    static bool Refused(Action a) => H.Fails<MonitorSafetyException>(a);

    [Test]
    public static void SafetyGates()
    {
        var c = new Check("monitor safety");
        c.True(!MonitorSafety.AllowUnverifiedFirmware, "unverified firmware is off by default");
        c.True(MonitorSafety.RefuseProbing, "probing refused by default");
        c.True(MonitorSafety.RefuseParameterlessFcCalls, "parameterless FC calls refused by default");
        c.True(CodePointProber.SafeConnectionFactory is null, "no probe connection by default");
        c.True(!CodePointProber.AllowStartedProbeJobs, "no started probe jobs by default");
        // refused before anything is sent: the client is not connected
        c.True(Refused(() => CodePointProber.ProbeAsync(new S7CommPlusClient(), default!, 0x10).GetAwaiter().GetResult()), "probe refused");

        foreach (var (fw, ok) in new (string?, bool)[] { ("V2.5.0", true), ("V2.9.9", true), ("V4.1.0", true), ("V3.1.2", true), ("V2.4.9", false), ("V2.0.5", false), ("V1.8.0", false), (null, false) })
            c.Eq(ok, !Refused(() => MonitorSafety.CheckFirmware(fw)), "firmware " + fw);
        c.True(!MonitorSafety.FastProbeAllowed("V2.9.9"), "no fast probing on V2");
        foreach (var kind in new[] { "before-fc-call", "scl-call", "unknown" })
            c.True(!MonitorSafety.AllowedTriggerKinds.Contains(kind), "trigger kind " + kind);

        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Memory(83, true).Bytes), "memory bit form");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Db(300, 32)!.Bytes), "DB form");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Instance(80)!.Bytes), "instance form");
        c.True(MonitorSafety.IsKnownOperandForm(OperandAddress.Input(0, false).Bytes), "input form");
        c.True(!MonitorSafety.IsKnownOperandForm([0x0A, 0x28]), "unknown area");
        c.True(!MonitorSafety.IsKnownOperandForm([0xF8, 0x26, 0x01]), "not the instance form");
        c.True(!MonitorSafety.IsKnownOperandForm([0x6C]), "truncated");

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
            ("6ES7 517-3AP00-0AB0", "V2.9.0", true),
            ("6ES7 517-3AQ10-0AB0", "V4.1.0", true),
            ("6ES7 518-4AP00-0AB0", "V2.9.0", true),
            ("6ES7 518-3AT10-0AB0", "V4.1.0", true),
            ("6ES7 518-4AP00-0AB0", "V2.8.0", true),
            ("6ES7 518-4AP00-0AB0", "V2.4.0", false),
            ("6ES7511-1CK01-0AB0", "V2.9.0", true),
            ("6ES7 511-1FK02-0AB0", "V2.9.9", false),
            ("6ES7 512-1SK01-0AB0", "V4.1.0", false),
            ("6ES7 518-4FP00-0AB0", "V4.1.0", false),
            ("6ES7 513-2GL00-0AB0", "V4.1.0", false),
            ("6ES7 511-1TK01-0AB0", "V4.1.0", true),
            ("6ES7 515-2UM01-0AB0", "V4.1.0", false),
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
    const string SimMac = "02-A9-FE-9A-BE-10";

    [Test]
    public static void SimulationEvidence()
    {
        var c = new Check("simulation evidence");
        foreach (var (host, hw, load, mac, simulated) in new (string, int?, long?, string?, bool)[]
        {
            ("169.254.154.72", 0, 0L, SimMac, true),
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
            ("169.254.154.29", true), ("169.254.0.1", true), ("192.168.0.10", false), ("10.169.254.1", false), ("localhost", false),
            ("plc.local", false), ("fe80::1", false), ("", false), (null, false),
        })
            c.Eq(expected, MonitorSafety.IsSimulatorHost(host), "simulation host " + host);

        // a fail-safe CPU is refused unless the simulation is proven, whatever the lists say
        foreach (var order in new[] { "6ES7 511-1FK02-0AB0", "6ES7 511-1UK01-0AB0", "6ES7 512-1SK01-0AB0" })
        {
            c.True(Refused(() => MonitorSafety.CheckCpu(order, "V4.1.0")), order + " without evidence");
            c.True(Refused(() => MonitorSafety.CheckCpu(order, "V4.1.0", new SimulatorEvidence("192.168.0.10", 3, 12593152, RealMac))), order + " on a real address");
            c.True(Refused(() => MonitorSafety.CheckCpu(order, "V4.1.0", new SimulatorEvidence("169.254.10.1", 3, 12593152, RealMac))), order + " with real markers");
        }
        var sim = new SimulatorEvidence("169.254.154.82", 0, 0, SimMac);
        foreach (var (order, fw) in new[] { ("6ES7 511-1FK02-0AB0", "V4.1.0"), ("6ES7 511-1UK01-0AB0", "V4.1.0"), ("6ES7 511-1FK02-0AB0", "V3.1.0") })
        {
            var key = $"{MonitorSafety.CpuLine(order)}{MonitorSafety.FirmwareKey(fw)}";
            c.Eq(MonitorSafety.SimQualifiedFailSafe.ContainsKey(key), !Refused(() => MonitorSafety.CheckCpu(order, fw, sim)), $"{order} {fw} in simulation");
        }
        foreach (var order in new[] { "6ES7 511-1FL03-0AB0", "6ES7 511-1UL03-0AB0" })
        {
            c.True(!Refused(() => MonitorSafety.CheckCpu(order, "V4.1.0", sim)), order + " qualified in simulation");
            c.True(Refused(() => MonitorSafety.CheckCpu(order, "V4.1.0", null)), order + " without evidence");
            c.True(Refused(() => MonitorSafety.CheckCpu(order, "V4.1.0", sim with { HardwareVersion = 3 })), order + " with a real hardware version");
        }
        c.Done();
    }
}
