using System.Diagnostics;
using System.Text.Json;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Tests;

/// <summary>The compiled hardware configuration of TIA Portal projects (TiaProject.GetHardwareLoadData, HardwareConfiguration.FromLoadData,
/// command line --hw).</summary>
public static class HardwareLoadDataTests
{
    static string Sample(string name) => Path.Combine(Program.Root, "samples", name + ".zap21");

    /// <summary>Sample 063: the load data of each of the four CPUs belongs to its station, and the interfaces in it have the
    /// addresses, subnets and device names of the network node attributes of Openness.</summary>
    [Test]
    public static void InterfacesAgainstOpenness()
    {
        var c = new Check("063 load data = Openness node attributes");
        using var p = TiaProject.Open(Sample("063_multi_plc"));
        var data = p.GetHardwareLoadData();
        c.Eq("PLC_A|PLC_B|PLC_C|PLC_D", string.Join("|", data.Select(d => d.Cpu).Order(StringComparer.Ordinal)), "CPUs");
        c.True(data.All(d => d.IsCompiled && d.CompiledUtc is { Year: 2026 }), "all are compiled");
        c.True(data.All(d => d.ChangedModules.Count == 0), "no module was changed later");
        var stations = data.ToDictionary(d => d.Station, d => HardwareConfiguration.FromLoadData(d));
        var count = 0;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Root, "samples", "063_multi_plc_truth", "network.json")));
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var station = e.GetProperty("device").GetString()!;
            var path = e.GetProperty("deviceItemPath").GetString()!;
            var at = e.GetProperty("attributes");
            string A(string k) => at.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            var name = path[(path.LastIndexOf('/') + 1)..];
            var found = stations[station].Modules.SelectMany(m => m.WithSubmodules()).Where(m => m.Name == name && m.Network is not null).ToList();
            if (found.Count != 1)
            {
                c.Fail($"{station}/{path}: {found.Count} interfaces");
                continue;
            }
            count++;
            var n = found[0].Network!;
            var w = $"{station}/{path}";
            if (e.TryGetProperty("connectedSubnetName", out var s) && s.GetString() is { } subnet) c.Eq(subnet, n.Subnet, w + " subnet");
            if (A("NodeType") == "Profibus") c.Eq(int.Parse(A("Address")), n.ProfibusAddress, w + " PROFIBUS address");
            else if (A("IpProtocolSelection") == "Project")
            {
                c.Eq(A("Address"), n.IpAddress, w + " IP address");
                c.Eq(A("SubnetMask"), n.SubnetMask, w + " subnet mask");
                c.Eq(A("UseRouter") == "True" ? A("RouterAddress") : "", n.Router ?? "", w + " router");
                c.Eq(A("PnDeviceNameConverted"), n.DeviceName, w + " PROFINET device name");
            }
        }
        c.Eq(7, count, "interfaces compared");
        // an S7-1200 does not hold the setting: no value instead of a wrong one
        string Errors(string station) => stations[station].Modules.SelectMany(m => m.WithSubmodules()).First(m => m.Name == "PROFINET interface_1").Parameters.FirstOrDefault(p => p.Id == "DiagnosticsCommunicationError")?.RawValue ?? "-";
        c.Eq("False - False False", $"{Errors("PLC_A")} {Errors("PLC_B")} {Errors("PLC_C")} {Errors("PLC_D")}", "diagnostics of communication errors");
        c.Done();
    }

    /// <summary>A CPU whose hardware is not compiled is listed without load data; CPUs of other families are not listed.</summary>
    [Test]
    public static void NotCompiled()
    {
        using (var p = TiaProject.Open(Sample("205_hw_di_module")))
        {
            var data = p.GetHardwareLoadData();
            Assert.Eq(1, data.Count, "CPUs");
            Assert.Eq(false, data[0].IsCompiled, "compiled");
            Assert.Eq(null, data[0].CompiledUtc, "time");
            Assert.Throws<InvalidOperationException>(() => HardwareConfiguration.FromLoadData(data[0]), "decoding without load data");
        }
        using (var p = TiaProject.Open(Sample("300_classic_rack")))
            Assert.Eq(0, p.GetHardwareLoadData().Count, "S7-300 CPUs");
    }

    /// <summary>Technology objects: type, start values of the type and of the object, and the objects that belong together.</summary>
    [Test]
    public static void TechnologyBlocks()
    {
        using var p = TiaProject.Open(Sample("072_motion_tcpu"));
        var blocks = p.GetHardwareLoadData().Single().TechnologyBlocks;
        Assert.Eq("1 TO_PositioningAxis|2 TO_SynchronousAxis|3 TO_Cam|4 TO_Cam_10k|5 TO_LeadingAxisProxy|6 TO_Kinematics|7 TO_SpeedAxis|8 TO_ExternalEncoder|9 TO_Interpreter|"
            + "10 TO_InterpreterMapping|11 TO_InterpreterProgram|12 TO_OutputCam|13 TO_CamTrack|14 TO_MeasuringInput",
            string.Join("|", blocks.OrderBy(b => b.Number).Select(b => $"{b.Number} {b.TypeName}")), "types");
        var axis = blocks.Single(b => b.Number == 1);
        Assert.Eq("mTO_Kinematics|OutputCam_1|CamTrack_1|MeasuringInput_1", string.Join("|", axis.AssignedObjects), "objects of the axis");
        Assert.Eq("mTO_PositioningAxis", string.Join("|", blocks.Single(b => b.Number == 12).AssignedObjects), "axis of the output cam");
        Assert.Eq("Velocity|Acceleration|ActualSpeed|VelocitySetpoint|Actor.Type", string.Join("|", axis.Variables.Take(5).Select(v => v.Name)), "order of the variables");
        string Units(int number) => string.Join("|", blocks.Single(b => b.Number == number).Variables.Where(v => v.Name.StartsWith("Units.", StringComparison.Ordinal) && v.Value != "0").Select(v => $"{v.Name[6..]}={v.Value}"));
        Assert.Eq("LengthUnit=1013|VelocityUnit=1062|TimeUnit=1054|TorqueUnit=1126|ForceUnit=1120", Units(1), "units of the axis: mm, mm/s, s, Nm, N");
        Assert.Eq("VelocityUnit=1083|TimeUnit=1054|TorqueUnit=1126", Units(7), "units of the speed axis: 1/min, s, Nm");
        Assert.Eq("LengthUnit=1013|TimeUnit=1056", Units(12), "units of the output cam: mm as its axis, ms");
        var track = blocks.Single(b => b.Number == 13).Variables.ToDictionary(v => v.Name, v => v.Value);
        Assert.Eq("1000", track["Parameter.CamTrackLength"], "start value of the type");
        Assert.Eq("16#FFFFFFFF", track["Parameter.CamMasking"], "bit string");
        Assert.Eq(blocks.Sum(b => b.Variables.Count), blocks.Sum(b => b.Variables.DistinctBy(v => v.Name).Count()), "names are unique");
    }

    /// <summary>Command line: every CPU as text and as JSON, one CPU, exit codes.</summary>
    [Test]
    public static void CommandLine()
    {
        var all = Run(Sample("063_multi_plc"), "--hw", "--noparameters");
        Assert.Eq(0, all.Code, "exit code");
        foreach (var name in new[] { "PLC_A", "PLC_B", "PLC_C", "PLC_D" }) Assert.True(all.Out.Contains($"{name}, compiled 2026-"), name);
        var one = Run(Sample("063_multi_plc"), "--hw", "--json", "--plc=PLC_B");
        using var json = JsonDocument.Parse(one.Out);
        Assert.Eq("PLC_B", string.Join("|", json.RootElement.EnumerateArray().Select(e => e.GetProperty("cpu").GetString())), "one CPU as JSON");
        Assert.True(json.RootElement[0].GetProperty("configuration").GetProperty("modules").GetArrayLength() > 0, "modules");
        var none = Run(Sample("205_hw_di_module"), "--hw");
        Assert.Eq(1, none.Code, "exit code without load data");
        Assert.True(none.Error.Contains("not compiled"), "message without load data");
    }

    static (int Code, string Out, string Error) Run(params string[] args)
    {
        var exe = Path.Combine(Program.Root, "dotnet", "src", "OpenPEData.Cli", "bin", "Release", "net10.0", "OpenPEData.Cli.exe");
        if (!File.Exists(exe)) throw new TestFailure("CLI not built: " + exe);
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }
}
