using OpenPEData.Projects.Tia;
using OpenPEData.Projects.Tia.Model;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Tests;

/// <summary>Named value data types of software units.</summary>
public static class NamedValueTests
{
    static string Described(string text)
    {
        var d = new PyDict();
        NamedValues.Describe(d, text);
        var values = d.Get("values") is List<object?> l ? string.Join(",", l.Cast<PyDict>().Select(v => $"{v["name"]}={v["value"]}")) : "-";
        return $"{d["namespace"]}|{d.Get("dataType")}|{values}|{d.Get("defaultValue")}";
    }

    [Test]
    public static void TextIsRead()
    {
        var c = new Check("text of a named value data type");
        c.Eq("|INT|RED=1,GREEN=2,BLUE=16#10|GREEN", Described("TYPE\n{ PUBLISHED := 'TRUE' }\n    Color : INT\n    (\n        RED := 1, // stop := 5\n        GREEN := 2,\n        BLUE := 16#10\n    ) := GREEN;\nEND_TYPE\n"), "values, comment and default");
        c.Eq("Plant.Types|DWORD|IDLE=16#0,RUN=16#1|", Described("NAMESPACE Plant.Types\n    TYPE\n    {S7_NVTCheck := \"[Mode = Strict, Level = Error]\"}\n        State : DWORD\n        (\n            IDLE := 16#0,\n            RUN := 16#1\n        );\n    END_TYPE\nEND_NAMESPACE\n"), "namespace");
        c.Eq("||-|", Described("TYPE\nEND_TYPE\n"), "nothing declared");
        c.Eq("Color|Plant.Color|Int", $"{NamedValues.WithoutRoot("_.Color")}|{NamedValues.WithoutRoot("_.Plant.Color")}|{NamedValues.WithoutRoot("Int")}", "names without the root");
        c.Done();
    }

    /// <summary>Types, start values and accesses in the samples 083 and 084; without them nothing is checked.</summary>
    [Test]
    public static void SamplesAreRead()
    {
        var c = new Check("named values in projects");
        var root = Path.Combine(Program.Root, "samples");
        var versions = Environment.GetEnvironmentVariable("OPENPEDATA_VERSION_SAMPLES") ?? Path.Combine(root, "versions");
        foreach (var file in new[] { Path.Combine(root, "083_plc_named_values.zap21"), Path.Combine(versions, "V21.1", "v21_1_083_plc_named_values.zap21_1") }.Where(File.Exists))
        {
            using var p = TiaProject.Open(file);
            var plc = p.GetContent().Devices.SelectMany(d => d.Plcs).Single();
            var name = Path.GetFileName(file);
            c.Eq(4, plc.NamedValueTypes.Count, name + ": types");
            var strict = plc.NamedValueTypes.Single(t => t.Name == "nvtStrict");
            c.Eq("Unit_1|Plant.Types|DWORD|IDLE,RUN", $"{strict.Unit}|{strict.Namespace}|{strict.DataType}|{string.Join(",", strict.Values.Select(v => v.Key))}", name + ": nvtStrict");
            c.Eq("Group A/Sub-1", plc.NamedValueTypes.Single(t => t.Name == "nvtGroup").Group, name + ": group");
            c.Eq("nvtColor#BLUE", plc.DataTypes.Single(t => t.Name == "UDT_Nvt").Members[0].StartValue, name + ": start value");
        }
        var lad = Path.Combine(versions, "V21.1", "v21_1_084_plc_namespace.zap21_1");
        if (File.Exists(lad))
        {
            using var p = TiaProject.Open(lad);
            var type = p.GetContent().Devices.SelectMany(d => d.Plcs).Single().DataTypes.Single(t => t.Name == "UDT_Ns");
            c.Eq("Plant.Udt", type.Namespace, "namespace of a PLC data type");
            var source = p.GetSources().Files.Single(f => f.Name == "FC_Lad").Content;
            foreach (var value in new[] { "nvtColor#BLUE", "Plant.Types.nvtStrict#RUN" })
                c.True(source.Contains($"<Constant Name=\"{value}\" />", StringComparison.Ordinal), value + " in the ladder network");
            c.True(source.Contains("Scope=\"NamedValueConstant\"", StringComparison.Ordinal), "scope of a named value");
        }
        c.Done();
    }
}
