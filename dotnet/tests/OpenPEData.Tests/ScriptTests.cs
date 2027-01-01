using System.Text.Json.Nodes;
using OpenPEData.Projects.Tia.Runtime;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Tests;

/// <summary>Scripts of screens, screen items and faceplate types: code in the form of the TIA script editor (full tag
/// member paths, link tokens of global modules resolved), screen-level events, dynamizations with triggers and global
/// definition areas, scripts of the faceplate content, and the names of faceplate types in the cross references.</summary>
public static class ScriptTests
{
    static string Sample(string name) => Path.Combine(Program.Root, "samples", name);

    /// <summary>174: events and script dynamizations of the screen and its items against the Openness screen export.</summary>
    [Test]
    public static void ScreenScriptsAgainstOpenness()
    {
        var c = new Check("174 screen and item scripts = Openness");
        var truth = JsonNode.Parse(File.ReadAllText(Path.Combine(Program.Root, "samples", "174_hmi_scripts_truth", "HMI_1", "screens_full.json")))!;
        using var p = TiaProject.Open(Sample("174_hmi_scripts.zap21"));
        var screens = new List<PyDict>();
        Find(p.Raw(TiaContent.Structure, default), d => d.ContainsKey("items") && d.ContainsKey("layers"), screens);
        foreach (var ts in truth["objects"]!.AsArray())
        {
            var name = ts!["name"]!.GetValue<string>();
            var screen = screens.FirstOrDefault(s => Py.Eq(s.Get("name"), name));
            c.True(screen is not null, $"screen {name}");
            if (screen is null)
                continue;
            var globals = (screen.Get("scriptModule") as PyDict)?.Get("globalDefinitions") as PyDict;
            Compare(c, name, ts, screen, globals);
            var items = ((List<object?>)screen["items"]!).Cast<PyDict>().ToList();
            foreach (var ti in (ts["items"] as JsonArray) ?? [])
            {
                var iname = ti!["name"]!.GetValue<string>();
                var item = items.FirstOrDefault(i => Py.Eq(i.Get("name"), iname));
                c.True(item is not null, $"item {iname}");
                if (item is not null)
                    Compare(c, $"{name}/{iname}", ti, item, globals);
            }
        }
        c.Done();
    }

    static void Compare(Check c, string what, JsonNode truth, PyDict got, PyDict? globals)
    {
        var events = ((got.Get("events") as List<object?>) ?? []).Cast<PyDict>().ToList();
        foreach (var te in (truth["events"] as JsonArray) ?? [])
        {
            var name = "On" + te!["eventType"]!.GetValue<string>();
            var ev = events.FirstOrDefault(e => Py.Eq(e.Get("name"), name));
            c.True(ev is not null, $"{what} event {name}");
            c.Eq(te["ScriptCode"]!.GetValue<string>(), ev?.Get("code"), $"{what} event {name} code");
            c.Eq(te["GlobalDefinitionAreaScriptCode"]!.GetValue<string>(), globals?.Get("events"), $"{what} event global definitions");
        }
        var dyns = ((got.Get("dynamizations") as List<object?>) ?? []).Cast<PyDict>().ToList();
        foreach (var td in (truth["dynamizations"] as JsonArray) ?? [])
        {
            if (td!["DynamizationType"]!.GetValue<string>() != "Script")
                continue;
            var prop = td["PropertyName"]!.GetValue<string>();
            var d = dyns.FirstOrDefault(x => Py.Eq(x.Get("property"), prop) && Py.Eq(x.Get("type"), "Script"));
            c.True(d is not null, $"{what} dynamization {prop}");
            c.Eq(td["ScriptCode"]!.GetValue<string>(), d?.Get("code"), $"{what} dynamization {prop} code");
            c.Eq(td["Trigger"]!["Type"]!.GetValue<string>(), (d?.Get("trigger") as PyDict)?.Get("type"), $"{what} dynamization {prop} trigger");
            c.Eq(td["GlobalDefinitionAreaScriptCode"]!.GetValue<string>(), globals?.Get("dynamizations"), $"{what} dynamization global definitions");
        }
    }

    /// <summary>F36: a script that opens a faceplate in a popup names the faceplate type as Openness does
    /// (Type_V_1_2_3), not by the number of its script link.</summary>
    [Test]
    public static void FaceplatePopupScriptAgainstOpenness()
    {
        var c = new Check("F36 popup script = Openness");
        var truth = JsonNode.Parse(File.ReadAllText(Path.Combine(Program.Root, "samples", "F36_popup_alwaysdownload_truth", "item_Main_Button_1.json")))!;
        using var p = TiaProject.Open(Sample("F36_popup_alwaysdownload.zap21"));
        var items = new List<PyDict>();
        Find(p.Raw(TiaContent.Structure, default), d => Py.Eq(d.Get("name"), "Button_1") && d.ContainsKey("events"), items);
        var events = items.SelectMany(i => ((List<object?>)i["events"]!).Cast<PyDict>()).ToList();
        c.Eq(truth["events"]![0]!["ScriptCode"]!.GetValue<string>(), events.FirstOrDefault(e => Py.Eq(e.Get("name"), "OnTapped"))?.Get("code"), "OnTapped code");
        c.Done();
    }

    /// <summary>F40: scripts of the faceplate content itself (events and a script dynamization with a cycle trigger); in
    /// every sample with faceplate types each embedded script of a version is listed or reported as skipped.</summary>
    [Test]
    public static void FaceplateTypeScripts()
    {
        var c = new Check("faceplate type scripts");
        using (var p = TiaProject.Open(Sample("F40_fp_type_scripts.zap21")))
        {
            var types = new List<PyDict>();
            Find(p.Raw(TiaContent.Structure, default), d => Py.Eq(d.Get("name"), "FP_Script") && d.ContainsKey("versions"), types);
            var v = types.SelectMany(t => ((List<object?>)t["versions"]!).Cast<PyDict>())
                .FirstOrDefault(x => Py.Eq(x.Get("version"), "0.0.1") && x.Get("content") is PyDict { Count: > 0 });
            c.True(v is not null, "FP_Script V0.0.1");
            var content = v?.Get("content") as PyDict;
            var events = ((content?.Get("events") as List<object?>) ?? []).Cast<PyDict>().ToList();
            c.Eq("\r\nHMIRuntime.Trace(\"FP_Script loaded\");", events.FirstOrDefault(e => Py.Eq(e.Get("name"), "OnLoaded"))?.Get("code"), "OnLoaded");
            c.Eq("\r\nHMIRuntime.Trace(\"FP_Script cleared\");", events.FirstOrDefault(e => Py.Eq(e.Get("name"), "OnUnloaded"))?.Get("code"), "OnUnloaded");
            var dyn = ((content?.Get("dynamizations") as List<object?>) ?? []).Cast<PyDict>().FirstOrDefault(d => Py.Eq(d.Get("property"), "BackColor"));
            c.Eq("\r\n    return 0xFF336699;", dyn?.Get("code"), "BackColor script");
            c.Eq("T2s", (dyn?.Get("trigger") as PyDict)?.Get("type"), "BackColor trigger");
            c.Eq(v?.Get("scripts"), v?.Get("scriptsListed"), "all scripts listed");
        }
        foreach (var sample in Directory.EnumerateFileSystemEntries(Path.Combine(Program.Root, "samples"), "F*").Where(f => char.IsAsciiDigit(Path.GetFileName(f)[1]) && !f.EndsWith("_truth")).Order())
        {
            using var p = TiaProject.Open(sample);
            var versions = new List<PyDict>();
            Find(p.Raw(TiaContent.Structure, default), d => d.ContainsKey("scriptsListed"), versions);
            foreach (var v in versions)
                c.Eq(v["scripts"], Py.Long(v["scriptsListed"]) + ((List<object?>)v["scriptsSkipped"]!).Count, $"{Path.GetFileName(sample)} V{Py.Str(v.Get("version"))} scripts = listed + skipped");
        }
        c.Done();
    }

    /// <summary>F40: cross references of objects in a faceplate type version name the type and version.</summary>
    [Test]
    public static void XrefFaceplateTypeNames()
    {
        var c = new Check("F40 cross references of faceplate types");
        using var p = TiaProject.Open(Sample("F40_fp_type_scripts.zap21"));
        var refs = ((List<object?>)((PyDict)p.Raw(TiaContent.CrossReferences, default)!)["references"]!).Cast<PyDict>().ToList();
        c.True(refs.All(r => !Py.Eq(r.Get("user"), "Faceplate type") && !Py.Eq(r.Get("used"), "Faceplate type")), "no generic name");
        c.True(refs.All(r => !Py.Eq(r.Get("scope"), "HiddenHmiRTDeviceFaceplateTypes")), "no internal scope");
        c.True(refs.Any(r => Py.Eq(r.Get("user"), "FP_Script V0.0.1") && Py.Eq(r.Get("scope"), "FP_Script V0.0.1")), "FP_Script V0.0.1");
        c.Done();
    }

    /// <summary>Link tokens of global script module objects in script code.</summary>
    [Test]
    public static void LinkTokens()
    {
        var c = new Check("script link tokens");
        c.Eq("Helpers", Projects.Tia.Model.Hmi.LinkText("Helpers@GlobalAlias"), "import alias");
        c.Eq("Helpers", Projects.Tia.Model.Hmi.LinkText("Helpers#2@GlobalReference"), "module reference");
        c.Eq("Clamp", Projects.Tia.Model.Hmi.LinkText("6f1c2a3e-0b4d-4c5e-9f60-718293a4b5c6#Clamp#_ScriptModuleLibraryVersionFunctionResolver_"), "library function");
        c.Eq(null, Projects.Tia.Model.Hmi.LinkText("Helpers"), "no link form");
        c.Done();
    }

    static void Find(object? o, Func<PyDict, bool> match, List<PyDict> found)
    {
        switch (o)
        {
            case PyDict d:
                if (match(d))
                    found.Add(d);
                foreach (var v in d.Values)
                    Find(v, match, found);
                break;
            case List<object?> list:
                foreach (var v in list)
                    Find(v, match, found);
                break;
        }
    }
}
