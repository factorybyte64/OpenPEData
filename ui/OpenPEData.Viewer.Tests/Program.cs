using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Projects.Tia.Rendering;
using LCanvas = OpenPEData.Projects.Tia.Rendering.Layout.Canvas;
using OpenPEData.Viewer;
using OpenPEData.Viewer.Updates;
using Velopack;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Viewer.Tests;

/// <summary>Checks of the viewer's template expressions (docs\spec\hmi-rendering.md). Runs every check in both
/// display modes (TIA screen editor and "Like runtime") and reports all failures; exit code 1 when any failed.</summary>
public static class Program
{
    static readonly List<string> Failures = [];
    static int _checks;

    static void Eq(object? expected, object? actual, string what)
    {
        _checks++;
        if (!Equals(expected, actual))
            Failures.Add($"{what}: expected {expected ?? "null"}, got {actual ?? "null"}");
    }

    static object? Eval(string expr) => TemplateExpr.Eval(expr, new TemplateScope());

    static string Hex(object? v) => v is double d ? "0x" + ((uint)d).ToString("X8", CultureInfo.InvariantCulture) : v?.ToString() ?? "null";

    /// <summary>Converter.Darker/Lighter keep the alpha of the color in the editor and in the runtime: a button
    /// with a fully transparent BackColor stays transparent (both gradient stops), a half transparent one half
    /// transparent (TIA V21 screen editor, 2026-11-20).</summary>
    static void DarkerLighterKeepAlpha(string mode)
    {
        const uint transparent = 0x00F2F4FF, half = 0x80F2F4FF, opaque = 0xFFF2F4FF;
        Eq("0x00919299", Hex(Eval($"Converter.Darker({transparent}, 0.4)")), $"{mode}: Darker of a transparent color");
        Eq("0x80919299", Hex(Eval($"Converter.Darker({half}, 0.4)")), $"{mode}: Darker of a half transparent color");
        Eq("0xFF919299", Hex(Eval($"Converter.Darker({opaque}, 0.4)")), $"{mode}: Darker of an opaque color");
        Eq("0x00F7F8FF", Hex(Eval($"Converter.Lighter({transparent}, 0.4)")), $"{mode}: Lighter of a transparent color");
        Eq(0.0, Eval($"Converter.Alpha(Converter.Darker({transparent}, 0.4))"), $"{mode}: Alpha of the darker transparent color");
        Eq("rgba(145,146,153,0)", Eval($"Converter.RGBA(Converter.Darker({transparent}, 0.4))"), $"{mode}: RGBA of the darker transparent color");
        Eq("rgba(145,146,153,0.502)", Eval($"Converter.RGBA(Converter.Darker({half}, 0.4))"), $"{mode}: RGBA of the darker half transparent color");
    }

    /// <summary>Enum properties carry their names; the bar template calculates and compares with them
    /// (ThresholdIndicators % 2, ge( ..., HmiThresholdIndicator.Markers ), has( PeakIndicators, ... )).</summary>
    static void EnumArithmetic()
    {
        object? E(string expr, JsonObject props) => TemplateExpr.Eval(expr, new TemplateScope { Hmi = props });
        var lines = new JsonObject { ["ThresholdIndicators"] = "Lines", ["PeakIndicators"] = "Low, High", ["BarMode"] = "UnicolorStatic",
            ["StraightScale"] = new JsonObject { ["ScaleMode"] = "None" } };
        Eq(true, E("eq( HmiProps.ThresholdIndicators % 2, HmiThresholdIndicator.Lines )", lines), "enum: Lines draws threshold lines");
        Eq(false, E("ge( HmiProps.ThresholdIndicators, HmiThresholdIndicator.Markers )", lines), "enum: Lines draws no markers");
        Eq(true, E("ge( HmiProps.ThresholdIndicators, HmiThresholdIndicator.Markers )", new JsonObject { ["ThresholdIndicators"] = "Markers" }), "enum: Markers");
        Eq(true, E("has( HmiProps.PeakIndicators, HmiPeakIndicator.High )", lines), "enum: flags Low, High has High");
        Eq(false, E("has( HmiProps.PeakIndicators, HmiPeakIndicator.High )", new JsonObject { ["PeakIndicators"] = "Low" }), "enum: Low has no High");
        Eq(true, E("HmiProps.BarMode == HmiBarMode.UnicolorStatic", lines), "enum: compare with a literal");
        Eq(false, E("HmiProps.BarMode == HmiBarMode.Unicolor", lines), "enum: other literal");
        Eq(true, E("HmiProps.BarMode == 'UnicolorStatic'", lines), "enum: compare with a name");
        Eq(false, E("has( HmiProps.StraightScale.ScaleMode, HmiScaleMode.Labels )", lines), "enum: ScaleMode None has no labels");
        Eq("UnicolorStatic", TemplateExpr.Str(E("HmiProps.BarMode", lines)), "enum: text is the name");
    }

    /// <summary>Release list of the updater: drafts and non-version tags are left out, pre-releases recognized,
    /// newest version first; the offered update skips pre-releases (unless wanted), releases without update package
    /// and the skipped version, but offers a newer one than the skipped version.</summary>
    static void UpdaterReleases()
    {
        static string Rel(string tag, bool pre = false, bool draft = false, bool feed = true)
        {
            var assets = new System.Text.Json.Nodes.JsonArray();
            if (feed)
                assets.Add(new System.Text.Json.Nodes.JsonObject { ["name"] = "releases.win.json", ["browser_download_url"] = "https://example.invalid/f", ["url"] = "https://example.invalid/a", ["size"] = 10 });
            assets.Add(new System.Text.Json.Nodes.JsonObject { ["name"] = "OpenPEData-Setup.exe", ["browser_download_url"] = "https://example.invalid/s", ["url"] = "https://example.invalid/b", ["size"] = 20 });
            return new System.Text.Json.Nodes.JsonObject
            {
                ["tag_name"] = tag, ["name"] = "OpenPEData " + tag, ["draft"] = draft, ["prerelease"] = pre,
                ["published_at"] = "2026-11-20T10:00:00Z", ["body"] = "notes", ["html_url"] = "https://example.invalid/" + tag, ["assets"] = assets,
            }.ToJsonString();
        }
        var json = "[" + string.Join(",", Rel("v0.1.0", feed: false), Rel("v0.3.0", pre: true), Rel("v0.2.0"), Rel("v0.2.1"),
            Rel("v0.4.0", draft: true), Rel("nightly"), Rel("v0.3.1-beta.1")) + "]";
        var list = GitHubReleases.Parse(json);
        Eq("v0.3.1-beta.1,v0.3.0,v0.2.1,v0.2.0,v0.1.0", string.Join(",", list.Select(r => r.Tag)), "updater: releases newest first, no draft, no non-version tag");
        Eq(true, list.Single(r => r.Tag == "v0.3.1-beta.1").Prerelease, "updater: version label means pre-release");
        Eq(false, list.Single(r => r.Tag == "v0.1.0").CanInstall, "updater: release without releases.win.json is not installable");
        var current = SemanticVersion.Parse("0.2.0");
        Eq("v0.2.1", GitHubReleases.FindUpdate(list, current, false, null)?.Tag, "updater: newest stable update");
        Eq("v0.3.1-beta.1", GitHubReleases.FindUpdate(list, current, true, null)?.Tag, "updater: with pre-releases");
        Eq(null, GitHubReleases.FindUpdate(list, current, false, "0.2.1")?.Tag, "updater: skipped version not offered");
        Eq("v0.2.1", GitHubReleases.FindUpdate(list, SemanticVersion.Parse("0.1.0"), false, "0.2.0")?.Tag, "updater: newer than the skipped version is offered");
        Eq(null, GitHubReleases.FindUpdate(list, SemanticVersion.Parse("0.2.1"), false, null)?.Tag, "updater: no update on the newest version");
    }

    /// <summary>Renders the screens of the classic samples that have runtime screenshots and compares them with the
    /// screenshots (report only, no failure): render-compare/*.png and render-compare/summary.md. C01 (all objects and
    /// controls) and C02 (property variants): one screenshot per screen. C03 (dynamics): one screenshot per state S1–S4,
    /// rendered with the state's tag values (states/&lt;device&gt;.json) and the focus on the pressed state button. The
    /// TIA test projects are not part of the build; without them the comparison is skipped.</summary>
    static void ClassicRenderCompare()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "samples", "C01_classic_hmi.zap21"))) root = Path.GetDirectoryName(root);
        if (root == null)
        {
            Console.WriteLine("classic render compare: sample C01 not found, skipped");
            return;
        }
        var outDir = Path.Combine(root, "render-compare");
        Directory.CreateDirectory(outDir);
        var lines = new List<string>();
        foreach (var sample in new[] { "C01_classic_hmi", "C02_classic_hmi_props", "C03_classic_hmi_dyn", "C03b_classic_hmi_alarms_trends_recipes", "C04_classic_hmi_styles", "C05_classic_hmi_graphics", "C06_classic_hmi_faceplates" })
        {
            var zap = Path.Combine(root, "samples", sample + ".zap21");
            var truth = Path.Combine(root, "samples", sample + "_truth");
            if (!File.Exists(zap)) continue;
            // C04: one folder of screenshots per project style (runtime/<style>/), rendered with that style's values
            var rt = Path.Combine(truth, "runtime");
            var styles = Directory.Exists(rt) && !Directory.EnumerateFiles(rt, "*.png").Any()
                ? Directory.GetDirectories(rt).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList()
                : new List<string?> { null };
            foreach (var style in styles)
            {
                lines.Add("");
                lines.Add("## " + sample + (style != null ? $" ({style})" : ""));
                lines.Add("");
                lines.Add("| Screen | differing pixels |");
                lines.Add("|---|---:|");
                var total = new List<double>();
                ClassicCompareSample(zap, truth, Path.Combine(outDir, sample + (style != null ? "_" + style.Replace(' ', '_') : "")), lines, total, style);
                if (total.Count > 0)
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "| **mean of {0}** | **{1:P2}** |", total.Count, total.Average()));
            }
        }
        File.WriteAllLines(Path.Combine(outDir, "summary.md"), lines);
        Console.WriteLine("classic render compare:");
        foreach (var l in lines.Where(l => l.StartsWith("## ", StringComparison.Ordinal) || l.Contains("mean of", StringComparison.Ordinal)))
            Console.WriteLine("  " + l);
    }

    /// <summary>VB literal of a state file (C03 states/&lt;device&gt;.json) as a tag value.</summary>
    static object? VbValue(string vb)
    {
        vb = vb.Trim();
        if (vb.Length >= 2 && vb[0] == '"' && vb[^1] == '"') return vb[1..^1].Replace("\"\"", "\"");
        if (vb.Equals("True", StringComparison.OrdinalIgnoreCase)) return true;
        if (vb.Equals("False", StringComparison.OrdinalIgnoreCase)) return false;
        var m = System.Text.RegularExpressions.Regex.Match(vb, @"DateSerial\((\d+),\s*(\d+),\s*(\d+)\)\s*\+\s*TimeSerial\((\d+),\s*(\d+),\s*(\d+)\)");
        if (m.Success)
        {
            int G(int i) => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
            return new DateTime(G(1), G(2), G(3), G(4), G(5), G(6));
        }
        return double.TryParse(vb, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : vb;
    }

    /// <summary>The device style with the values of a project style (style.library, sample C04): colors, borders and
    /// the other values of the project style, the fonts of the device (the device copy scales them to the device).</summary>
    static JsonObject? StyleFor(JsonObject? device, string? name)
    {
        // the folder names write the style names with '_' (runtime/WinCC_Fresh)
        if (device == null || name == null || device["library"] is not JsonObject all) return device;
        if ((all[name] ?? all[name.Replace('_', ' ')]) is not JsonObject lib) return device;
        var o = (JsonObject)device.DeepClone();
        var values = new JsonObject();
        foreach (var (type, lv) in lib)
        {
            if (lv is not JsonObject l) continue;
            var v = (JsonObject)l.DeepClone();
            if (device["values"]?[type] is JsonObject dv)
                foreach (var (k, x) in dv)
                    if (k.Contains("Font", StringComparison.Ordinal)) v[k] = x?.DeepClone();
            values[type] = v;
        }
        o["values"] = values;
        o["name"] = name;
        return o;
    }

    /// <summary>Tag values of a recipe data record (element tag -> value).</summary>
    static Dictionary<string, object?>? RecordValues(JsonNode? hmi, string recipe, int number)
    {
        var r = (hmi?["recipes"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => x["name"]?.ToString() == recipe);
        var rec = (r?["records"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => x["number"]?.ToString() == number.ToString(CultureInfo.InvariantCulture));
        if (r == null || rec == null) return null;
        var o = new Dictionary<string, object?>();
        foreach (var e in (r["elements"] as JsonArray ?? []).OfType<JsonObject>())
            if (e["tag"]?.ToString() is { } tag && rec["values"]?[e["index"]?.ToString() ?? ""]?.ToString() is { } v)
                o[tag] = double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : v;
        return o;
    }

    static void ClassicCompareSample(string zap, string truth, string outDir, List<string> lines, List<double> total, string? styleName = null)
    {
        var runtimeDir = styleName != null ? Path.Combine(truth, "runtime", styleName) : Path.Combine(truth, "runtime");
        Directory.CreateDirectory(outDir);
        var (project, res) = ParserRunner.OpenAsync(zap, CancellationToken.None).GetAwaiter().GetResult();
        using var _ = project;
        if (res.Json == null)
        {
            lines.Add("| parser returned no JSON | " + res.StdErr.Replace('|', '/').Replace('\n', ' ') + " |");
            return;
        }
        // project graphics (graphic views, graphic lists); C05 and C06 use the states of C03 (they are the C03 project plus their content)
        ScreenRenderer.SetGraphics(res.Json["project"]?["graphics"]);
        var statesDir = Directory.Exists(Path.Combine(truth, "states")) ? Path.Combine(truth, "states")
            : Path.Combine(Path.GetDirectoryName(truth)!, "C03_classic_hmi_dyn_truth", "states");
        void One(string dev, JsonObject s, string label, string refFile, string outFile, Action<LCanvas>? overlay = null)
        {
            try
            {
                var canvas = ScreenRenderer.Render(s, (s["items"] as JsonArray ?? []).OfType<JsonNode>());
                overlay?.Invoke(canvas);
                var bmp = ScenePainter.ToBitmap(canvas.ToDrawing());
                var share = ScenePainter.Compare(bmp, refFile, outFile);
                total.Add(share);
                lines.Add(string.Format(CultureInfo.InvariantCulture, "| {0}/{1} | {2:P2} |", dev, label, share));
            }
            catch (Exception ex)
            {
                lines.Add($"| {dev}/{label} | error: {ex.GetType().Name}: {ex.Message.Replace('|', '/').Replace('\n', ' ')} |");
            }
        }
        void Walk(JsonNode? n)
        {
            if (n is JsonArray a) { foreach (var c in a) Walk(c); return; }
            if (n is not JsonObject o) return;
            if (o["hmi"] is JsonArray hmis)
            {
                var dev = o["name"]?.ToString() ?? "?";
                foreach (var hmi in hmis)
                {
                    ScreenRenderer.SetTextLists(hmi?["textLists"]);
                    ScreenRenderer.SetGraphicLists(hmi?["graphicLists"]);
                    ScreenRenderer.SetRecipes(hmi?["recipes"]);
                    ScreenRenderer.SetAlarms(hmi);
                    var screens = (hmi?["screens"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                    var style = StyleFor(hmi?["style"] as JsonObject, styleName);
                    foreach (var s in screens)
                        ScreenRenderer.SetStyle(s, style);
                    var statesFile = Path.Combine(statesDir, dev + ".json");
                    var states = File.Exists(statesFile) ? JsonNode.Parse(File.ReadAllText(statesFile)) as JsonObject : null;
                    foreach (var s in screens)
                    {
                        var name = s["name"]?.ToString() ?? "?";
                        var single = Path.Combine(runtimeDir, $"{dev}_{name}_runtime.png");
                        if (File.Exists(single))
                        {
                            // C03b: the runtime shows the values of data record 1 of Recipe_1, written last (README)
                            ClassicScreenRenderer.TagValues = truth.Contains("C03b", StringComparison.Ordinal) ? RecordValues(hmi, "Recipe_1", 1) : null;
                            try { One(dev, s, name, single, Path.Combine(outDir, $"{dev}_{name}_cmp.png")); }
                            finally { ClassicScreenRenderer.TagValues = null; }
                        }
                        if (states == null) continue;
                        // C05: pop-up screen at its configured position (200,120) and the top slide-in screen opened, in the
                        // state S4 (README of the sample)
                        if (states["4"] is JsonObject s4)
                        {
                            void Overlay(string suffix, Action<LCanvas> add, string? focus)
                            {
                                var refFile = Path.Combine(runtimeDir, $"{dev}_{name}_{suffix}_runtime.png");
                                if (!File.Exists(refFile)) return;
                                ClassicScreenRenderer.TagValues = s4.ToDictionary(kv => kv.Key, kv => VbValue(kv.Value?.ToString() ?? ""));
                                ClassicScreenRenderer.FocusItem = focus;
                                try { One(dev, s, $"{name}_{suffix}", refFile, Path.Combine(outDir, $"{dev}_{name}_{suffix}_cmp.png"), add); }
                                finally
                                {
                                    ClassicScreenRenderer.TagValues = null;
                                    ClassicScreenRenderer.FocusItem = null;
                                }
                            }
                            JsonObject? Kind(string kind) => screens.FirstOrDefault(x => x["kind"]?.ToString() == kind && (kind != "SlideinScreen" || x["properties"]?["Activate"]?.ToString() == "true"));
                            IEnumerable<JsonNode> ItemsOf(JsonObject x) => (x["items"] as JsonArray ?? []).OfType<JsonNode>();
                            if (Kind("PopupScreen") is { } pop)
                                Overlay("Popup", c =>
                                {
                                    var pc = ScreenRenderer.Render(pop, ItemsOf(pop));
                                    LCanvas.SetLeft(pc, 200);
                                    LCanvas.SetTop(pc, 120);
                                    c.Children.Add(pc);
                                }, "Popup"); // the focus stays on the Popup button of the screen: the pop-up window has none
                            if (Kind("SlideinScreen") is { } slide)
                                Overlay("SlideIn", c => c.Children.Add(ClassicScreenRenderer.RenderSlideIn(slide, ItemsOf(slide), c.Width)), null);
                        }
                        foreach (var (sn, vals) in states)
                        {
                            var refFile = Path.Combine(runtimeDir, $"{dev}_{name}_S{sn}_runtime.png");
                            if (!File.Exists(refFile) || vals is not JsonObject vo) continue;
                            ClassicScreenRenderer.TagValues = vo.ToDictionary(kv => kv.Key, kv => VbValue(kv.Value?.ToString() ?? ""));
                            ClassicScreenRenderer.FocusItem = "S" + sn;
                            try { One(dev, s, $"{name}_S{sn}", refFile, Path.Combine(outDir, $"{dev}_{name}_S{sn}_cmp.png")); }
                            finally
                            {
                                ClassicScreenRenderer.TagValues = null;
                                ClassicScreenRenderer.FocusItem = null;
                            }
                        }
                    }
                }
            }
            foreach (var kv in o) if (kv.Key != "hmi") Walk(kv.Value);
        }
        Walk(res.Json);
    }

    /// <summary>Trend and function trend control without stored parts (sample 173): the default trend area is drawn
    /// with value axis labels 0..100, time or value labels below, and every tool bar button that fits carries a symbol.</summary>
    static void TrendControls(string mode)
    {
        var screen = JsonNode.Parse("""{"name":"Screen_1","width":800,"height":480}""")!.AsObject();
        var items = JsonNode.Parse("""
            [{"name":"Trend_1","type":"HmiTrendControl","left":10,"width":380,"height":300,"properties":{"Left":10,"Top":10,"Width":380,"Height":300}},
             {"name":"FTrend_1","type":"HmiFunctionTrendControl","left":410,"width":380,"height":300,"properties":{"Left":410,"Top":10,"Width":380,"Height":300}}]
            """)!.AsArray().Select(n => n!).ToList();
        var canvas = ScreenRenderer.Render(screen, items);
        var texts = new List<string>();
        var symbols = 0;
        void Walk(object o)
        {
            if (o is OpenPEData.Projects.Tia.Rendering.Layout.TextBlock tb) texts.Add(tb.Text);
            if (o is OpenPEData.Projects.Tia.Rendering.Layout.Viewbox { Child: LCanvas { Children.Count: 1 } c } && c.Children[0] is OpenPEData.Projects.Tia.Rendering.Layout.Shapes.Path) symbols++;
            switch (o)
            {
                case OpenPEData.Projects.Tia.Rendering.Layout.Panel panel:
                    foreach (var child in panel.Children) Walk(child);
                    break;
                case OpenPEData.Projects.Tia.Rendering.Layout.Border { Child: { } child }: Walk(child); break;
                case OpenPEData.Projects.Tia.Rendering.Layout.Viewbox { Child: { } child }: Walk(child); break;
            }
        }
        Walk(canvas);
        Eq(true, texts.Contains("100") && texts.Contains("0"), $"{mode}: value axis labels 0 and 100");
        Eq(true, texts.Count(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d{1,2}/\d{1,2}/\d{4}\n\d{1,2}:\d{2}:\d{2} [AP]M$")) >= 2,
            $"{mode}: time axis labels date and time (M/d/yyyy, h:mm:ss tt)");
        Eq(true, texts.Contains("Legend:"), $"{mode}: legend heading");
        Eq(true, texts.Contains("50"), $"{mode}: function trend bottom axis label 50");
        Eq(14, symbols, $"{mode}: tool bar symbols (the 7 buttons that fit into 380 px per control)");
    }

    /// <summary>Analysis views: project-wide lists over all PLCs and HMIs (system data types with the PLC data types,
    /// system folder names readable, comment texts as own columns), the list filter over all columns, CSV quoting and
    /// the HTML report.</summary>
    static void AnalysisLists()
    {
        var json = JsonNode.Parse("""
            {"project":{"name":"P","devices":[
              {"name":"S1","plcs":[{"name":"PLC_1","typeName":"CPU","blocks":[
                 {"name":"Main","type":"OB","number":1,"language":"LAD","group":"","networks":[{}]},
                 {"name":"Program_Alarm","type":"FB","number":700,"language":"STL","group":"SystemBlocksFolder/ProgramResourcesFolder"},
                 {"name":"ALARM_BASE","type":"FBT","group":"SystemDataTypeFolder"}],
               "tagTables":[{"name":"T1","tags":[{"name":"Start","dataType":"Bool","address":"%I0.0","comment":{"en-US":"Start; \"button\""}}]}],
               "types":[{"name":"UDT_A","group":"Types","members":[{}]}]}]},
              {"name":"S2","hmi":[{"name":"HMI_1","tagTables":[{"name":"HT","tags":[{"name":"H1","dataType":"Int","loggingTags":[{}]}]}],
               "discreteAlarms":[{"name":"A1"}],"analogAlarms":[],"screens":[{"name":"Main","items":[{},{}]}]}]}],
             "plcAlarms":{"alarms":[{"name":"Alarm_1","plc":"PLC_1","block":"FB_A","texts":{"alarmText":{"en-US":"Pump"}}}]}},
             "statistics":{"objects":10}}
            """)!;
        var ctx = new AnalysisContext(json, @"C:\p.ap21", "P");
        int Rows(string key) => ctx.List(key).Rows.Count;
        Eq("2,2,2,1,1,1,1,0,1", string.Join(",", new[] { "devices", "blocks", "plcTypes", "plcTags", "hmiTags", "plcAlarms",
            "hmiDiscreteAlarms", "hmiAnalogAlarms", "screens" }.Select(Rows)), "analysis: row counts of the lists");
        var fb = ctx.List("blocks").Rows[1];
        Eq("System blocks/Program resources", fb["folder"], "analysis: system folder names in the block list");
        Eq(false, ctx.List("blocks").Rows[0].ContainsKey("networks"), "analysis: code structures are no columns");
        Eq("Start; \"button\"", ctx.List("plcTags").Rows[0].GetValueOrDefault("comment.en-US"), "analysis: comment text as column");
        Eq("Pump", ctx.List("plcAlarms").Rows[0].GetValueOrDefault("texts.alarmText.en-US"), "analysis: alarm text as column");
        Eq("2", ctx.List("screens").Rows[0]["objects"], "analysis: screen objects counted");

        var table = DetailViews.ToTable(ctx.List("plcTags").Rows);
        table.DefaultView.RowFilter = AnalysisViews.RowFilter(table, "i0.0");
        Eq(1, table.DefaultView.Count, "analysis: filter finds the address, case ignored");
        table.DefaultView.RowFilter = AnalysisViews.RowFilter(table, "x'[*%]");
        Eq(0, table.DefaultView.Count, "analysis: filter with quote, brackets and wildcards is valid");
        Eq("\"Start; \"\"button\"\"\"", AnalysisViews.Csv.Quote("Start; \"button\"", ";"), "analysis: CSV quoting");
        Eq("Data type|Tag table|PLC|Comment (en-US)|Alarm text (en-US)|Know how protected|OPC UA server",
            string.Join("|", new[] { "dataType", "tagTable", "plc", "comment.en-US", "texts.alarmText.en-US", "knowHowProtected", "opcUaServer" }
                .Select(DetailViews.Caption)), "analysis: column captions in plain words");
        var filter = MainWindow.TiaFileFilter();
        Eq(true, new[] { "*.ap21", "*.amc21", "*.als21", "*.zap21", "*.al21", "*.zal21" }.All(filter.Split('|')[1].Split(';').Contains),
            "open dialog: projects, archives and libraries of the supported versions");
        Eq(true, TiaVersion.Supported.All(v => filter.Split('|')[1].Split(';').Contains("*.zap" + v.ToString()[1..].Replace('.', '_'))), "open dialog: every supported version");
        Eq("V21.1", SourceVersionDialog.Targets(TiaVersion.V21)[1]?.ToString(), "source export: newest version first");
        foreach (var v in TiaVersion.Supported)
        {
            var targets = SourceVersionDialog.Targets(v);
            Eq(true, targets[0] is null && !targets.Contains(v) && TiaProject.SourceTargetVersions.All(t => t == v || targets.Contains(t)),
                $"source export of a {v} project: its own version first, then every other target version once");
        }
        var html = AnalysisViews.Report.Html(ctx);
        Eq(true, html.Contains("<h2 id=\"plcTags\">PLC tags") && html.Contains("Start; &quot;button&quot;"), "analysis: report has lists, HTML encoded");
    }

    /// <summary>HmiRenderer (OpenPEData.Projects.Tia.Rendering): the screens and faceplate types of a project are listed and drawn
    /// as SVG; the drawing of a screen is the one the viewer shows and exports (same renderer); the tree of the
    /// screen items; scale and errors.</summary>
    static void HmiRendererApi()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "samples", "174_hmi_scripts.zap21"))) root = Path.GetDirectoryName(root);
        if (root == null)
        {
            Failures.Add("render API: samples/174_hmi_scripts.zap21 not found");
            return;
        }
        using (var project = TiaProject.Open(Path.Combine(root, "samples", "174_hmi_scripts.zap21")))
        {
            var r = new HmiRenderer(project);
            Eq("HMI_1/Screen_1", string.Join(",", r.Screens().Select(s => s.Hmi + "/" + s.Screen)), "render API: screens");
            var image = r.RenderScreen("HMI_1", "Screen_1");
            Eq("800x480", $"{image.Width}x{image.Height}", "render API: screen size");
            Eq(true, image.Svg.StartsWith("<svg ", StringComparison.Ordinal) && image.Svg.TrimEnd().EndsWith("</svg>", StringComparison.Ordinal), "render API: SVG document");
            Eq(0, image.NotRendered.Count, "render API: every item drawn");
            var loaded = r.LoadScreen("HMI_1", "Screen_1");
            Eq("Screen_1 800x480", $"{loaded.Name} {loaded.Width}x{loaded.Height}", "render API: screen element");
            Eq(true, loaded.Items.Count > 0 && loaded.Descendants().All(i => i.Name.Length > 0 && i.Visual != null), "render API: items with their drawing");
            Eq(image.Svg, loaded.Drawing.ToSvg(), "render API: the SVG is the drawing of the screen element");
            // the same drawing as the viewer: renderer state from the structure, then Render + ToDrawing
            var json = project.GetStructure();
            ScreenRenderer.SetGraphics(json["project"]?["graphics"], json["library"]);
            var hmi = json["project"]!["devices"]!.AsArray().SelectMany(d => d!["hmi"] as JsonArray ?? []).First()!;
            ScreenRenderer.UseHmi(hmi);
            var screen = hmi["screens"]!.AsArray().First(s => (string?)s!["name"] == "Screen_1")!.AsObject();
            ScreenRenderer.SetStyle(screen, hmi["style"] as JsonObject);
            var drawing = ScreenRenderer.Render(screen, (screen["items"] as JsonArray ?? []).OfType<JsonNode>()).ToDrawing();
            var bmp = ScenePainter.ToBitmap(drawing);
            Eq("800x480", $"{bmp.PixelWidth}x{bmp.PixelHeight}", "render API: viewer bitmap size");
            Eq(true, ScenePainter.Pixels(bmp, 800, 480).AsSpan().SequenceEqual(ScenePainter.Pixels(ScenePainter.ToBitmap(loaded.Drawing), 800, 480)), "render API: same pixels as the viewer drawing");
            var big = r.RenderScreen(null, "Screen_1", new ImageOptions { Scale = 2 });
            Eq("1600x960", $"{big.Width}x{big.Height}", "render API: scale 2");
            var thrown = false;
            try { r.RenderScreen("HMI_1", "NoSuchScreen"); }
            catch (KeyNotFoundException) { thrown = true; }
            Eq(true, thrown, "render API: unknown screen");
        }
        using (var project = TiaProject.Open(Path.Combine(root, "samples", "F40_fp_type_scripts.zap21")))
        {
            var r = new HmiRenderer(project);
            Eq(true, r.Faceplates().Any(f => f.Type == "FP_Script" && f.Version == "0.0.1"), "render API: faceplate types");
            var svg = r.RenderFaceplate("FP_Script");
            Eq(true, svg.Svg.StartsWith("<svg ", StringComparison.Ordinal) && svg.Svg.Contains("data-name=\"S_Button1\""), "render API: SVG of a faceplate type names its items");
            Eq(true, svg.Width > 0 && svg.Height > 0, "render API: faceplate size");
        }
    }

    /// <summary>A STEP 7 project: the tree as the SIMATIC Manager lists it and the rows of its lists.</summary>
    static void Step7Nodes()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !Directory.Exists(Path.Combine(root, "samples", "step7", "stl300"))) root = Path.GetDirectoryName(root);
        if (root == null) { Failures.Add("STEP 7: sample project not found"); return; }
        var path = Path.Combine(root, "samples", "step7", "stl300");
        Eq(true, OpenPEData.Projects.Step7.Step7Project.Probe(path), "STEP 7: the folder is a project");
        using var project = OpenPEData.Projects.Step7.Step7Project.Open(path);
        var content = project.GetContent();
        var tree = Step7Views.Build(content, project.GetIssues());
        Eq("Basic300", tree.Name, "STEP 7: project node");
        var program = tree.Children[0];
        Eq("Sources|Blocks|Symbols", string.Join("|", program.Children.Select(c => c.Name)), "STEP 7: folders of the program");
        var blocks = program.Children[1];
        Eq("OB1 STL|FB1 STL|FB2 STL|FB3 STL|FB4 STL|FB10 GRAPH", string.Join("|", blocks.Children.Take(6).Select(c => (c.Name + " " + c.Suffix).Trim())), "STEP 7: blocks by type and number");
        Eq("DB3|DB10|UDT1|SFC0 STL|SFC52 STL|SFC64 STL", string.Join("|", blocks.Children.TakeLast(6).Select(c => (c.Name + " " + c.Suffix).Trim())), "STEP 7: data blocks, data types, system blocks");
        Eq(true, tree.Children.Concat(program.Children).Concat(blocks.Children).Append(tree).All(c => Step7Views.IsStep7(c.Kind)), "STEP 7: kinds");
        Eq(false, Step7Views.IsStep7(NodeKind.Block), "STEP 7: a TIA block is not a STEP 7 node");
        Eq("FB2", MainWindow.Search([tree], "fb2").FirstOrDefault()?.Name, "STEP 7: search");

        string Tabs(TreeNode n) => string.Join("|", Step7Views.Tabs(n).Select(t => t.Header));
        Eq("Properties|S7 programs (1)", Tabs(tree), "STEP 7: tabs of the project");
        Eq("Blocks (30)", Tabs(blocks), "STEP 7: tabs of the block folder");
        Eq(true, Step7Views.BlockRows((OpenPEData.Projects.Step7.Step7Program)blocks.Tag!).All(r => Step7Views.Target(blocks, r["Block"]!)?.Name == r["Block"]),
            "STEP 7: every row of the block list opens its block");
        Eq("Networks (7)|Properties|Declaration", Tabs(blocks.Children[2]), "STEP 7: tabs of a function block");
        Eq("Sequencer (6)|Networks (17)|Properties|Declaration", Tabs(blocks.Children.First(c => c.Name == "FB10")), "STEP 7: tabs of a block written in S7-GRAPH");
        Eq("SCL|Networks (1)|Properties|Declaration", Tabs(blocks.Children.First(c => c.Name == "FC20")), "STEP 7: tabs of a block written in SCL");
        Eq("SCL source(1)", Step7Views.BlockProperties((OpenPEData.Projects.Step7.Step7Block)blocks.Children.First(c => c.Name == "FC20").Tag!).First(r => r.Item1 == "Source").Item2, "STEP 7: source of a block written in SCL");
        Eq("Symbols (12)", Tabs(program.Children[2]), "STEP 7: tabs of the symbol table");
        Eq("Source", Tabs(program.Children[0].Children[0]), "STEP 7: tabs of a source");
        var db = blocks.Children.First(c => c.Name == "DB1");
        Eq(true, Tabs(db).StartsWith("Values (", StringComparison.Ordinal), "STEP 7: a data block shows its values first");

        var s7 = content.Programs[0];
        var rows = Step7Views.BlockRows(s7);
        Eq("FB1|Motor_Control|STL", string.Join("|", rows[1].Values.Take(3)), "STEP 7: block row with the symbolic name");
        Eq("Start_Button|I 0.0|BOOL|Start button of the motor", string.Join("|", Step7Views.SymbolRows(s7).First(r => r["Symbol"] == "Start_Button").Values), "STEP 7: symbol row");
        var values = Step7Views.ValueRows((OpenPEData.Projects.Step7.Step7Block)db.Tag!);
        Eq("2.0|Limit|INT|500|500|Counter limit", string.Join("|", values[1].Values), "STEP 7: value row");
        var fb1 = (OpenPEData.Projects.Step7.Step7Block)blocks.Children[1].Tag!;
        var fields = new StatusColumns(StatusColumns.S7300, true, () => new StatusLayout(), () => { });
        var ran = fb1.Networks.SelectMany(n => n.Statements).ToDictionary(s => s.Offset, s => new OpenPEData.Online.S7Comm.S7CommStatusLine(s.Offset, 2, 1, 0, null, null));
        var statements = Step7Views.DiagramList(fb1, null, ran, fields).Children.OfType<StatementGrid>().ToList();
        Eq(fb1.Networks.Count + " " + string.Join(",", fb1.Networks.Select(n => n.Lines.Count(l => l.Operation.Length > 0))),
            statements.Count + " " + string.Join(",", statements.Select(g => g.Area!.Values.Children.OfType<Border>().Count() / 3)), "STEP 7: status beside every statement");
        Eq(true, Step7Views.DiagramList(fb1, null, null, fields).Children.OfType<StatementGrid>().All(g => g.Area is null), "STEP 7: no columns without a status");
        Eq("IN|Start|BOOL||Start button", string.Join("|", new[] { "section" }.Select(k => Step7Views.Sections(fb1)[0]![k]!.ToString()).Concat(Step7Views.Sections(fb1)[0]!["members"]![0]!.AsObject().Select(m => m.Value!.ToString()))), "STEP 7: interface row");
        Eq("STEP 7 project", Step7Views.ProjectRows(content).First(r => r.Item1 == "Kind").Item2, "STEP 7: kind of the project");
        Eq(true, MainWindow.TiaFileFilter().Contains("*.s7p;*.s7l;*.zip", StringComparison.Ordinal), "STEP 7: open dialog lists the project files");
        Eq("STL|LAD|FBD", string.Join("|", new[] { "FB1", "FC2", "FC3" }.Select(n => Step7Views.DefaultView((OpenPEData.Projects.Step7.Step7Block)blocks.Children.First(c => c.Name == n).Tag!))),
            "STEP 7: a block opens in the language it was written in");
        var text = fb1.ToText();
        Eq(true, text.StartsWith("Network 1: Latch\n\n      A(\n      O     #Start\n", StringComparison.Ordinal), "STEP 7: statement list of a block");
        Eq(true, fb1.ToText(OpenPEData.Blocks.Mc7.Mc7Mnemonics.German).Contains("      U(\n", StringComparison.Ordinal), "STEP 7: German mnemonics");

        // online/offline comparison and current values of a data block against this project
        var dbBlock = (OpenPEData.Projects.Step7.Step7Block)db.Tag!;
        var stamps = s7.Blocks.Select(b => b.ToStamp()).ToList();
        var compared = OpenPEData.Blocks.Mc7.Mc7Compare.Compare(stamps.Skip(1), stamps);
        var compareRows = OnlineViews.S7CompareRows(compared);
        Eq("offline only", compareRows[0]["Result"], "S7comm: block only offline");
        Eq(true, compareRows.Skip(1).All(r => r["Result"] == "same"), "S7comm: blocks the same");
        Eq("different", OnlineViews.CompareWord(OpenPEData.Blocks.Mc7.Mc7CompareState.Different), "S7comm: word for a difference");
        var dbRows = OnlineViews.S7DbValueRows(dbBlock.ValuesOf(dbBlock.Code.Span));
        Eq("2.0|Limit|INT|500|500|Counter limit", string.Join("|", dbRows[1].Values), "S7comm: DB value row");
        var watchRows = OnlineViews.S7DbWatchRows(dbBlock.ValuesOf(dbBlock.Code.Span),
            new Dictionary<string, DateTime> { ["0.0 Cycles"] = new DateTime(2026, 1, 2, 3, 4, 5, 678) });
        Eq("03:04:05.678|", watchRows[0]["Changed"] + "|" + watchRows[1]["Changed"], "S7comm: time a watched DB value changed");
        var alarmRows = OnlineViews.S7AlarmRows([new OpenPEData.Online.S7Comm.S7CommAlarm(0x60000002, true, false, new DateTime(2026, 1, 2, 3, 4, 5, 678), "0D20", null, "")]);
        Eq("16#60000002|coming|no|2026-01-02 03:04:05.678|16#0D20||", string.Join("|", alarmRows[0].Values), "S7comm: alarm row");

        // the state of an S7-GRAPH sequencer from its instance data block
        var graphBlocks = content.Programs[0].Blocks;
        var instance = graphBlocks.Single(b => b.Type == "DB" && b.Number == 10);
        var running = instance.Code.ToArray();
        running[187] |= 0x01;
        var state = graphBlocks.Single(b => b.Type == "FB" && b.Number == 10).Sequence!.StateOf(instance.ValuesOf(running));
        var sequenceRows = OnlineViews.S7SequenceRows(state);
        Eq("S2|Fill|active", string.Join("|", sequenceRows[1].Values.Take(3)), "S7comm: active step of a sequencer");
        Eq("T1|Start|", string.Join("|", sequenceRows.First(r => r["Element"] == "T1").Values.Take(3)), "S7comm: transition of a sequencer");
        var writeRows = OnlineViews.S7WriteRows([new OpenPEData.Online.S7Comm.S7CommWriteResult("MW10:INT", "0", "5", null),
            new OpenPEData.Online.S7Comm.S7CommWriteResult("QB0", "16#00", "16#0C", "written, but the CPU shows 16#0C")]);
        Eq("MW10:INT|0|5|written", string.Join("|", writeRows[0].Values), "S7comm: row of a written value");
        Eq("written, but the CPU shows 16#0C", writeRows[1]["Result"], "S7comm: row of a value the CPU shows differently");
        Eq("MW10:INT=5|DB2.DBB0:STRING[20]='a b'", string.Join("|", OnlineViews.Split("MW10:INT=5  \"DB2.DBB0:STRING[20]='a b'\"")),
            "S7comm: Modify splits at blanks outside quotes");
        var station = new OpenPEData.Online.S7Comm.S7CommStation
        {
            Racks = [new OpenPEData.Online.S7Comm.S7CommStationRack(0, [new OpenPEData.Online.S7Comm.S7CommStationModule
            {
                Slot = 4, Position = "4", Kind = "Input module", TypeCode = 0x9FC2, Inputs = new(0, 2), State = "OK", Source = "SZL 16#0D91, SDB 1",
            }])],
            Subsystems = [new OpenPEData.Online.S7Comm.S7CommStationSubsystem
            {
                Kind = "PROFINET IO", Number = 100, Stations = [new OpenPEData.Online.S7Comm.S7CommStationDevice { Number = 1, Name = "dev", IpAddress = "10.0.0.2" }],
            }],
            Interfaces = [new OpenPEData.Online.S7Comm.S7CommStationInterface { Position = "X1", Kind = "PROFIBUS", Address = 2, BaudRate = "1.5 Mbit/s" }],
            Properties = [new OpenPEData.Online.S7Comm.S7CommStationProperty("System areas", "Timers", "256", "SZL 16#0014")],
            SystemData = [new OpenPEData.Online.S7Comm.S7CommSystemDataBlock(1, 224, "addresses of the central modules")],
            NotDelivered = ["SZL 16#0131 index 16#0007: not available"],
        };
        var moduleRows = OnlineViews.S7StationModuleRows(station);
        Eq("Rack 0|4|Input module|16#9FC2||0..1", string.Join("|", moduleRows[0].Values.Take(6)), "S7comm station: module row");
        Eq("IO device, 10.0.0.2", moduleRows[1]["Module"], "S7comm station: IO device row with its IP address");
        Eq("X1|PROFIBUS|2|1.5 Mbit/s", string.Join("|", OnlineViews.S7StationInterfaceRows(station)[0].Values.Take(4)), "S7comm station: interface row");
        Eq("System areas|Timers|256", string.Join("|", OnlineViews.S7StationPropertyRows(station)[0].Values.Take(3)), "S7comm station: property row");
        Eq(2, OnlineViews.S7StationSystemDataRows(station).Count, "S7comm station: system data and what was not delivered");
    }

    /// <summary>A STEP 7 project with hardware: stations, CPUs and subnets in the tree, the configuration tables of HW
    /// Config and the nodes of NetPro.</summary>
    static void Step7HardwareNodes()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !Directory.Exists(Path.Combine(root, "samples", "step7", "hw300"))) root = Path.GetDirectoryName(root);
        if (root == null) { Failures.Add("STEP 7 hardware: sample project not found"); return; }
        using var project = OpenPEData.Projects.Step7.Step7Project.Open(Path.Combine(root, "samples", "step7", "hw300"));
        var tree = Step7Views.Build(project.GetContent(), project.GetIssues(), project.GetHardware(), project.GetNetworks());
        Eq("Ethernet(1)|MPI(1)|PROFIBUS(1)|Station A|Station B|Station C|Station H", string.Join("|", tree.Children.Select(c => c.Name)), "STEP 7 hardware: subnets and stations by name");
        var station = tree.Children[3];
        var cpu = station.Children.Single();
        Eq("CPU 315-2 PN/DP/S7 Program(1)", cpu.Name + "/" + cpu.Children.Single().Name, "STEP 7 hardware: the program below its CPU");
        Eq(true, tree.Children.Append(cpu).All(c => Step7Views.IsStep7(c.Kind)), "STEP 7 hardware: kinds");
        string Tabs(TreeNode n) => string.Join("|", Step7Views.Tabs(n).Select(t => t.Header));
        Eq("Properties|S7 programs (5)|Network view|Subnets (3)|Topology (2)|Not readable (1)", Tabs(tree), "STEP 7 hardware: tabs of the project");
        Eq("(0) UR|PROFIBUS(1): DP master system (1)|Ethernet(1): PROFINET IO system (100)|Properties", Tabs(station), "STEP 7 hardware: tabs of a station");
        Eq("Properties|Interfaces (2)", Tabs(cpu), "STEP 7 hardware: tabs of a CPU");
        Eq("Nodes (4)|Properties", Tabs(tree.Children[2]), "STEP 7 hardware: tabs of a subnet");
        var s = ((Step7Views.Step7StationView)station.Tag!).Station;
        var rack = Step7Views.RackRows(s.Racks[0]);
        Eq("1|2|X1|X2|X3|X4|4|5|6", string.Join("|", rack.Select(r => r["Slot"])), "STEP 7 hardware: slots of the rack");
        Eq("2|CPU 315-2 PN/DP|6ES7 315-2EH14-0AB0|V3.2", string.Join("|", rack[1]["Slot"], rack[1]["Module"], rack[1]["Order number"], rack[1]["Firmware"]), "STEP 7 hardware: CPU row");
        Eq("X2|plc-a||2046|192.168.0.10", string.Join("|", rack[3]["Slot"], rack[3]["Module"], rack[3]["Order number"], rack[3]["Diagnostic address"], rack[3]["Subnet address"]), "STEP 7 hardware: interface row");
        Eq("0..1", rack[6]["I address"], "STEP 7 hardware: input addresses");
        var dp = Step7Views.SubsystemRows(s.Subsystems[0]);
        Eq("3|ET 200M|6ES7 153-1AA03-0XB0|2041", string.Join("|", dp[0]["Address"], dp[0]["Module"], dp[0]["Order number"], dp[0]["Diagnostic address"]), "STEP 7 hardware: DP slave row");
        Eq("2|4|5", string.Join("|", dp.Skip(1).Select(r => r["Slot"])), "STEP 7 hardware: slots of the DP slave");
        var interfaces = Step7Views.InterfaceRows(((Step7Views.Step7ModuleView)cpu.Tag!).Module);
        Eq("X2|Industrial Ethernet|192.168.0.10|255.255.255.0|Ethernet(1)", string.Join("|", interfaces[1]["Slot"], interfaces[1]["Kind"], interfaces[1]["Address"], interfaces[1]["Subnet mask"], interfaces[1]["Subnet"]), "STEP 7 hardware: interface of the CPU");
        var nodes = Step7Views.NodeRows((OpenPEData.Projects.Step7.Step7Subnet)tree.Children[2].Tag!);
        Eq("2 Station A CPU 315-2 PN/DP|3 Station A ET 200M|4 Station B CP 342-5|5 Station B ET 200M",
            string.Join("|", nodes.Select(n => $"{n["Address"]} {n["Station"]} {n["Module"]}")), "STEP 7 hardware: nodes of PROFIBUS(1)");
    }

    /// <summary>The "Online" part of the tree and the rows of its lists, built from results as a CPU delivers them
    /// (no connection).</summary>
    /// <summary>"Export sources…" of the project tree: which nodes offer it and which sources a node stands for.</summary>
    static void SourceSelection()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "samples", "073_code_stress.zap21"))) root = Path.GetDirectoryName(root);
        if (root == null)
        {
            Failures.Add("sources: samples/073_code_stress.zap21 not found");
            return;
        }
        string? Reason(string path) => ParserRunner.OpenAsync(path, default).GetAwaiter().GetResult().Result.Reason;
        var other = Path.Combine(root, "samples.lock.json");
        Eq("This is not a TIA Portal or STEP 7 project:\n" + other, Reason(other), "open: a file that is no project");
        Eq("The file or folder does not exist:\n" + other + ".zap21", Reason(other + ".zap21"), "open: a missing file");
        var (project, result) = ParserRunner.OpenAsync(Path.Combine(root, "samples", "073_code_stress.zap21"), default).GetAwaiter().GetResult();
        using (project)
        {
            var tree = TreeBuilder.Build(result.Json!, "p");
            IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
            var plc = All(tree).First(n => n.Kind == NodeKind.Plc);
            var blocks = plc.Children.First(n => n.Name == "Program blocks");
            var group = blocks.Children.First(n => n.Name == "BlockGroup_1");
            var block = blocks.Children.First(n => n.Name == "FB_BigScl");
            Eq(true, new[] { plc, blocks, block }.All(MainWindow.HasSources), "sources: offered for PLC, blocks folder and block");
            Eq(false, MainWindow.HasSources(tree) || MainWindow.HasSources(plc.Children.First(n => n.Name == "PLC tags")), "sources: not for project and tags");
            Eq(false, MainWindow.HasSources(new TreeNode("Types", NodeKind.TypesFolder)), "sources: not in a library");

            var set = project!.GetSources();
            List<TiaSourceFile> Of(TreeNode n)
            {
                var wanted = MainWindow.SourceFilter(n);
                return [.. set.Files.Where(f => wanted(f.Plc, f.Folder, f.Name))];
            }
            Eq(set.Files.Count, Of(plc).Count, "sources: a PLC has all of its sources");
            Eq(set.Files.Count(f => f.Folder.StartsWith("Program blocks", StringComparison.Ordinal)), Of(blocks).Count, "sources: all blocks");
            Eq(set.Files.Count(f => f.Folder == "Program blocks/BlockGroup_1"), Of(group).Count, "sources: blocks of a group");
            Eq("FB_BigScl.scl", string.Join("|", Of(block).Select(f => f.Name + f.Extension)), "sources: one block");

            var folder = Path.Combine(Path.GetTempPath(), "openpedata-sources-" + Guid.NewGuid().ToString("N"));
            try
            {
                Eq(Path.Combine(folder, "FB_BigScl.scl"), MainWindow.WriteSourceFiles(Of(block), folder, true), "sources: a single block goes into the folder itself");
                Eq(folder, MainWindow.WriteSourceFiles(Of(blocks), folder, false), "sources: folder of several blocks");
                Eq(true, File.ReadAllBytes(Path.Combine(folder, Of(block)[0].RelativePath)).SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "FB_BigScl.scl"))), "sources: same content in both layouts");
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }
    }

    /// <summary>An address where nothing listens is reported before the CPU is identified.</summary>
    static void Unreachable()
    {
        var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        free.Start();
        var port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        Eq(null, MainWindow.UnreachableAsync("127.0.0.1", port, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), "connect: port open");
        free.Stop();
        Eq(true, MainWindow.UnreachableAsync("127.0.0.1", port, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() != null, "connect: port closed");
    }

    static void Properties()
    {
        static string Text(IEnumerable<PropertyView.Row> rows) => string.Join("|", rows.Select(r => $"{r.Group}/{r.Name}={r.Value}"));
        Eq("General/Name=FB_Motor|General/Type=FB|General/Know-how protection=Yes|General/Comment (en-US)=Drive", Text(PropertyView.Rows((JsonObject)JsonNode.Parse(
            """{"name":"FB_Motor","type":"FB","languageInternal":"LAD_CLASSIC","group":"","knowHowProtected":true,"interface":[{}],"comment":{"en-US":"Drive","de-DE":null},"key":"hex:0102","id":"1c130bbc-f35a-4068-aaab-1eba6135e5b0"}""")!, ["interface"])),
            "properties: plain words, no internal values");
        Eq("192, 0, 16|Transparent|255, 0, 0 (50 %)", string.Join("|", new[] { "0xFFC00010", "0x00FFFFFF", "0x80FF0000" }.Select(PropertyView.ColorText)), "properties: colours");
        var cpu = JsonNode.Parse("""
            {"name":"PLC_1","typeName":"CPU","orderNumber":"6ES7 000-0AA00-0AA0","subtype":"S71500.CPU","items":[
              {"name":" PLC_1","subtype":"S71500.CPU.CpuProxy","hwIdentifier":{"value":49}},
              {"name":"OPC UA_1","subtype":"S71500.CPU.OPC_UA"},
              {"name":"CPU exec unit_1","subtype":"S71500.CPU.CPUexecUnit","parameters":{"MaxCycleConfig":200,"Other":1},"opennessNames":{"MaxCycleConfig":"CycleMaximumCycleTime"}},
              {"name":"PROFINET interface_1","typeName":"X1","subtype":"S71500.CPU.Interface.IE","nodes":[{"name":"X1","subnet":"PN/IE_1","ipAddress":"192.0.2.1","subnetMask":"255.255.255.0"}],
               "items":[{"name":"IOController_PROFINET","subtype":"Internal.IOController"},{"name":"Port_1","subtype":"S71500.CPU.Port"}]},
              {"name":"Virtual communication interface","subtype":"S71500.CPU.Interface.IE","nodes":[{"name":"C","ipAddress":"0.0.0.0"}],"items":[{"name":"P","subtype":"S71500.CPU.HSync.Port"}]}]}
            """)!;
        var project = JsonNode.Parse($$$"""{"name":"P","devices":[{"name":"PLC_1","typeName":"Station","plcs":[{"name":"PLC_1","typeName":"CPU"}],"hardware":{"items":[{{{cpu.ToJsonString()}}}]}}],"network":{"subnets":[{"name":"PN/IE_1","catalog":"SubnetIE"}]}}""")!;
        var tree = TreeBuilder.Build(new JsonObject { ["project"] = project }, "P");
        var plc = tree.Children.First(c => c.Kind == NodeKind.Plc);
        static string Names(TreeNode n) => n.Name + (n.Children.Count == 0 ? "" : "(" + string.Join(",", n.Children.Select(Names)) + ")");
        Eq("PLC_1(PROFINET interface_1(Port_1))", Names(plc.Children[0].Children[0]), "device configuration: modules, interfaces and ports only");
        Eq("General/Name=PLC_1|General/Type=CPU|General/Article number=6ES7 000-0AA00-0AA0|General/HW identifier=49|Parameters/Cycle maximum cycle time=200",
            Text(PropertyView.Hardware(cpu, TreeBuilder.HiddenParts(cpu))), "device configuration: properties of a module with those of its parts");
        Eq("PLC_1 X1 192.0.2.1 PN/IE_1", string.Join("|", NetworkView.DeviceRows(NetworkView.Devices(project)).Select(r => $"{r["Device"]} {r["Interface"]} {r["Address"]} {r["Subnet"]}")), "network view: interfaces of the devices");
        Eq("Network view|Devices (1)|Subnets (1)", string.Join("|", DetailViews.Tabs(tree.Children[0]).Select(t => t.Header)), "network view: tabs");
        Eq("OB|FB|DB|UDT|", string.Join("|", new[] { new TreeNode("Main", NodeKind.Block, null, "OB1"), new TreeNode("X", NodeKind.Block, null, "FB12"), new TreeNode("DB3", NodeKind.Step7Block), new TreeNode("T", NodeKind.PlcType), new TreeNode("DB1", NodeKind.Folder) }.Select(n => n.Tile)), "icons: block types");

        var screen = (JsonObject)JsonNode.Parse("""
            {"layers":[{"name":"Layer_0","guid":"1c130bbc-f35a-4068-aaab-1eba6135e5b0"}],"items":[{"name":"Button_1","type":"HmiButton","left":77,"width":160,"text":{"en-US":"Start"},
             "properties":{"Top":33,"Left":77,"Width":160,"BackColor":"0xFF102030","Layer":"1c130bbc-f35a-4068-aaab-1eba6135e5b0"},"events":[{"name":"OnTapped","code":" f(); "}]}]}
            """)!;
        var layers = new Dictionary<string, string> { ["1c130bbc-f35a-4068-aaab-1eba6135e5b0"] = "Layer_0" };
        Eq("Button_1|Button|Layer_0|77|33|160||Start||OnTapped|", string.Join("|", ScreenItems.Rows(TreeBuilder.Arr(screen["items"]), layers)[0].Values), "screen items: one column for each value");
        Eq("Name|Type|Layer|Top|Left|Width|Background color|OnTapped", string.Join("|", ScreenItems.Properties((JsonObject)screen["items"]![0]!, layers).Select(r => r.Name)), "screen items: properties once");
        Eq("IO field|Circular arc", ScreenItems.TypeName("HmiIOField") + "|" + ScreenItems.TypeName("HmiCircularArc"), "screen items: type names");

        var lines = new List<LiveValues.Line> { new(new("A", "Int", null, "1")) };
        Eq("no value False", $"{lines[0].Value ?? "no value"} {lines[0].IsLive}", "monitor all: no value before");
        Eq("True 2 False", $"{LiveValues.Take(lines, [new("A", "Int", null, "2")])} {lines[0].Value} {LiveValues.Take(lines, [new("B", "Int", null, "3")])}", "monitor all: new values");
        Eq(true, lines[0].IsLive, "monitor all: the value is highlighted");
        lines[0].Take(null);
        Eq(false, lines[0].IsLive, "monitor all: no value afterwards");
        var frame = new System.Windows.Controls.Border { Visibility = System.Windows.Visibility.Collapsed };
        var mark = new System.Windows.Shapes.Rectangle();
        var activity = new MonitorActivity(frame, mark);
        using CancellationTokenSource a = new(), b = new();
        int running = 0;
        activity.Started += _ => running++;
        activity.Ended += _ => running--;
        activity.Start(a);
        activity.Step(a);
        activity.Start(b);
        activity.Step(b);
        activity.Idle(a);
        var live = mark.Fill;
        activity.Idle(b);
        Eq("2 True", $"{running} {!Equals(live, mark.Fill)}", "status bar: the mark waits when nothing arrives for any monitoring");
        activity.Stop(a);
        activity.Stop(a);
        Eq("1 Visible 8", $"{running} {frame.Visibility} {System.Windows.Controls.Canvas.GetLeft(mark)}", "status bar: the mark stays while a monitoring runs");
        activity.Stop(b);
        Eq(System.Windows.Visibility.Collapsed, frame.Visibility, "status bar: no mark after the monitoring");
        MonitorSwitch(activity, frame);
    }

    /// <summary>The table of tags before, while and after monitoring.</summary>
    static void MonitorSwitch(MonitorActivity activity, System.Windows.FrameworkElement frame)
    {
        void Wait(int milliseconds)
        {
            var pump = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); pump.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(pump);
        }
        var before = System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
            int reads = 0;
            IReadOnlyList<OpenPEData.Online.S7CommPlus.OnlineVariable> Tags() => [new("A", "Int", "%MW2", (++reads).ToString())];
            var view = (System.Windows.Controls.DockPanel)LiveValues.View(Tags(), _ => Task.FromResult(Tags()), () => { }, "1 tag", "", on => new System.Windows.Controls.TextBlock { Text = on ? "off" : "on" }, activity);
            var button = view.Children.OfType<System.Windows.Controls.StackPanel>().Single().Children.OfType<System.Windows.Controls.Button>().First();
            var line = view.Children.OfType<System.Windows.Controls.DataGrid>().Single().Items.OfType<LiveValues.Line>().Single();
            string State() => $"{line.Value ?? "-"} {((System.Windows.Controls.TextBlock)button.Content).Text} {frame.Visibility}";
            void Press() => button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Eq("- on Collapsed", State(), "monitor all: empty before");
            Press();
            Eq("2 off Visible", State(), "monitor all: values while monitoring");
            Wait(800);
            Eq(true, reads > 2, "monitor all: the values are read again");
            Press();
            Wait(100);
            Eq("- on Collapsed", State(), "monitor all: empty after switching off");
        }
        finally { System.Threading.SynchronizationContext.SetSynchronizationContext(before); }
    }

    static void OnlineNodes()
    {
        var blocks = new List<OpenPEData.Online.S7CommPlus.OnlineBlock>
        {
            new("OB", 1, "Main", null), new("FB", 1, "FB_Motor", "Motor control"), new("DB", 1, "DB_Data", null),
        };
        var online = MainWindow.BuildOnlineNode("192.168.0.1", blocks);
        Eq("192.168.0.1", online.Name, "online: the root has the address");
        Eq(true, online.Suffix is null, "online: no station name before it is read");
        var s7 = MainWindow.BuildS7CommNode("192.168.0.2", []);
        Eq("192.168.0.2: Station|Online & diagnostics|Program blocks", s7.Name + ": " + string.Join("|", s7.Children.Select(c => c.Name)), "online: S7comm children");
        Eq("Device configuration|Online & diagnostics|Program blocks|PLC tags", string.Join("|", online.Children.Select(c => c.Name)), "online: children");
        Eq(0, online.Children[3].Children.Count, "online: tags without tables");
        Eq("de-DE|en-US|fr-FR|", string.Join("|", MainWindow.Language(["de-DE", "en-US"], "de-DE", "en-US"), MainWindow.Language(["de-DE", "en-US"], "it-IT", "it-IT"),
            MainWindow.Language(["fr-FR"], null, "de-DE"), MainWindow.Language([], "de-DE")), "online: language of the texts");
        string? chosen = null;
        var box = OnlineViews.Languages(["de-DE", "en-US"], "en-US", l => chosen = l);
        Eq("German (Germany)|English (United States) 1 ", string.Join("|", box.Items.OfType<System.Windows.Controls.ComboBoxItem>().Select(i => i.Content)) + $" {box.SelectedIndex} {chosen}", "online: the languages of the CPU");
        box.SelectedIndex = 0;
        Eq("de-DE", chosen, "online: language chosen");
        var info = new MainWindow.TagInfo([new("Default", true, [], new HashSet<string> { "I1" }), new("Drives", false, ["Area 1", "Line 2"], new HashSet<string> { "M1", "M2" })],
            new Dictionary<string, string> { ["M1"] = "Speed" });
        var tagNode = MainWindow.BuildOnlineNode("192.168.0.1", blocks, info).Children[3];
        Eq("Area 1 |Default 1", string.Join("|", tagNode.Children.Select(n => n.Name + " " + n.Suffix)), "online: groups, then tables");
        Eq("Drives 2", string.Join("|", tagNode.Children[0].Children[0].Children.Select(n => n.Name + " " + n.Suffix)), "online: table in its groups");
        List<OpenPEData.Online.S7CommPlus.OnlineVariable> cpuTags = [new("In", "Bool", "%I0.0", "TRUE") { Key = "I1" }, new("Speed", "Int", "%MW2", "5") { Key = "M1" }, new("Free", "Int", "%MW4", "6") { Key = "M9" }];
        Eq("In Default |Speed Drives Speed|Free  ", string.Join("|", info.Of(null, cpuTags).Select(t => $"{t.Name} {t.Table} {t.Comment}")), "online: every tag with its table");
        Eq("Speed  Speed", string.Join("|", info.Of(info.Tables[1], cpuTags).Select(t => $"{t.Name} {t.Table} {t.Comment}")), "online: the tags of a table");
        var folder = online.Children[2];
        Eq("3", folder.Suffix, "online: block count");
        Eq("Main OB1|FB_Motor FB1|DB_Data DB1", string.Join("|", folder.Children.Select(c => c.Name + " " + c.Suffix)), "online: blocks");
        Eq(true, folder.Children.All(c => c.Kind == NodeKind.OnlineBlock && c.Tag is OpenPEData.Online.S7CommPlus.OnlineBlock), "online: block nodes");
        Eq(true, online.Children.Concat(folder.Children).Append(online).All(c => MainWindow.IsOnline(c.Kind)), "online: kinds");
        Eq(false, MainWindow.IsOnline(NodeKind.Block), "online: a project block is not an online node");
        var links = new CrossReferences([]).ScopeOf(folder.Children[0])!;
        Eq("FB_Motor FB_Motor", $"{links.Resolve(folder.Children[0], "\"FB_Motor\"")?.Node?.Name} {links.Resolve(folder.Children[0], "%FB1")?.Node?.Name}", "online: block called, by name and by number");
        Eq("FB_Motor", string.Join("|", MainWindow.Search([online], "motor").Select(h => h.Name)), "search: part of the name");
        Eq("DB_Data", string.Join("|", MainWindow.Search([online], "db1").Select(h => h.Name)), "search: address");
        Eq(0, MainWindow.Search([online], "").Count, "search: no text, no hits");
        var table = new TreeNode("Tags", NodeKind.TagTable, JsonNode.Parse("""{"tags":[{"name":"MotorOn","address":"%I0.0"},{"name":"Stop","address":"%I0.1"}]}"""));
        Eq("MotorOn|FB_Motor", string.Join("|", MainWindow.Search([online, table], "motor").Select(h => h.Name)), "search: tags too, names that start with the text first");
        Eq(true, MainWindow.Search([table], "stop")[0].Node == table, "search: a tag leads to its table");
        Eq(true, MainWindow.IsInspectorView("Cross-references") && MainWindow.IsInspectorView("Properties") && !MainWindow.IsInspectorView("Program"), "inspector window: views");

        var rows = OnlineViews.BlockRows(blocks);
        Eq("FB|1|FB_Motor|Motor control", string.Join("|", rows[1].Values), "online: block row");
        var status = new OpenPEData.Online.S7CommPlus.PlcStatus("RUN", "6ES7 512-1DM03-0AB0", "S C-A1B2C3D40000", "V4.1.0", 3, 1,
            TimeSpan.FromMilliseconds(1.1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2));
        var s = OnlineViews.StatusRows(status, "192.168.0.1", true).ToDictionary(r => r.Label, r => r.Value);
        Eq("RUN", s["Operating state"], "online: operating state");
        Eq("1.1 ms (shortest 1.0 ms, longest 2.0 ms)", s["Cycle time"], "online: cycle time");
        Eq("encrypted (TLS)", s["Connection"], "online: connection");
        Eq("read-only", s["Access"], "online: access");
        Eq("", OnlineViews.StatusRows(status with { LastCycle = null }, "h", false).First(r => r.Label == "Cycle time").Value, "online: no cycle time");
        var tags = OnlineViews.VariableRows([new("Tag_1", "Bool", "%I0.0", "FALSE")]);
        Eq("Tag_1|Bool|%I0.0|FALSE", string.Join("|", tags[0].Values), "online: tag row");
        var diag = OnlineViews.DiagnosticRows([new(1, new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc), 0x400E, true, "Info", "CPU info:\n  WARM RESTART", [])], true);
        Eq("1|2026-01-02 03:04:05.678|16#400E|incoming|Info|CPU info: WARM RESTART|", string.Join("|", diag[0].Values), "online: diagnostic row");
        Eq("c|a|b", string.Join("|", MainWindow.WithRecent(["a", "C", "b"], "c")), "recent projects: newest first, each once");
        Eq(8, MainWindow.WithRecent(Enumerable.Range(0, 20).Select(i => "p" + i), "x").Count, "recent projects: number");
        var children = DetailViews.ChildRows([new TreeNode("DB_Data", NodeKind.Block, new System.Text.Json.Nodes.JsonObject { ["type"] = "GlobalDB", ["number"] = 1, ["language"] = "DB" }, "DB1"),
            new TreeNode("FB_Graph", NodeKind.Block, new System.Text.Json.Nodes.JsonObject { ["type"] = "FB", ["language"] = "GRAPH_PLUS" }, "FB2")]);
        Eq("DB_Data|DB1|Global DB|DB/FB_Graph|FB2|FB|GRAPH", string.Join("/", children.Select(r => string.Join("|", r.Values))), "content: block rows");
        // blocks of a project: networks as diagrams, GRAPH as a chart, interface with sections and structures
        var ladBlock = System.Text.Json.Nodes.JsonNode.Parse("""
            {"name":"FB_T","type":"FB","number":1,"networks":[{"index":1,"language":"LAD","title":{"en-US":"Start"},"comment":{},
              "parts":[{"uid":21,"kind":"part","name":"Contact","negated":["operand"]},{"uid":22,"kind":"part","name":"Coil"},
                {"uid":23,"kind":"operand","identKind":"InterfaceAccess","name":"a","scope":"Local","type":"Bool"},
                {"uid":24,"kind":"operand","identKind":"GlobalAccess","name":"DB_X.q","scope":"Global","type":"Bool"}],
              "wires":[{"uid":25,"ends":[{"powerrail":true},{"part":21,"pin":"in"}]},{"uid":26,"ends":[{"operand":"a"},{"part":21,"pin":"operand"}]},
                {"uid":27,"ends":[{"part":21,"pin":"out"},{"part":22,"pin":"in"}]},{"uid":28,"ends":[{"operand":"DB_X.q"},{"part":22,"pin":"operand"}]}]},
              {"index":2,"language":"STL","title":{},"comment":{},"stl":"NOP 0"}]}
            """)!;
        var read = ProjectNetworks.Read(ladBlock);
        Eq("#a|\"DB_X\".q", string.Join("|", read.Networks.Operands.Values.Select(o => o.Name)), "project networks: operand names");
        Eq("Start|NOP 0", read.Networks.Networks[0].Title + "|" + read.Code[2], "project networks: title and text");
        Eq(true, new NetworkDiagrams(read.Networks, read.Code) is { HasDiagrams: true, List.Children.Count: 4 }, "project networks: diagram and text");
        var graphBlock = System.Text.Json.Nodes.JsonNode.Parse("""
            {"name":"FB_G","networks":[{"index":1,"language":"GRAPH_SEQUENCE","sequence":{"steps":[{"number":1,"name":"A","init":true},{"number":2,"name":"B","init":false},{"number":3,"name":"C","init":false}],
              "transitions":[{"number":1,"name":"T1"},{"number":2,"name":"T2"}],
              "connections":[{"from":"S1","to":"T1","linkType":"Direct"},{"from":"T1","to":"BranchRef No=1 In=0","linkType":"Direct"},{"from":"BranchRef No=1 Out=0","to":"S2","linkType":"Direct"},
                {"from":"BranchRef No=1 Out=1","to":"S3","linkType":"Direct"},{"from":"S2","to":"BranchRef No=2 In=0","linkType":"Direct"},{"from":"S3","to":"BranchRef No=2 In=1","linkType":"Direct"},
                {"from":"BranchRef No=2 Out=0","to":"T2","linkType":"Direct"},{"from":"T2","to":"S1","linkType":"Jump"}]}},
              {"index":2,"language":"GRAPH_ACTIONS","graphRole":"Actions","graphElement":"B","actions":[{"event":"S1","interlock":true,"qualifier":"S","operands":["#q"]},{"event":"","interlock":false,"qualifier":"","operands":[]}]},
              {"index":3,"language":"LAD","graphRole":"Transition","graphElement":"T1",
                "parts":[{"uid":1,"kind":"part","name":"Contact"},{"uid":2,"kind":"part","name":"Contact","negated":["operand"]},{"uid":3,"kind":"part","name":"O"},{"uid":4,"kind":"part","name":"TrCoil"},
                  {"uid":5,"kind":"operand","name":"x","scope":"Local"},{"uid":6,"kind":"operand","name":"y","scope":"Local"}],
                "wires":[{"ends":[{"powerrail":true},{"part":1,"pin":"in"},{"part":2,"pin":"in"}]},{"ends":[{"operand":"x"},{"part":1,"pin":"operand"}]},{"ends":[{"operand":"y"},{"part":2,"pin":"operand"}]},
                  {"ends":[{"part":1,"pin":"out"},{"part":3,"pin":"in1"}]},{"ends":[{"part":2,"pin":"out"},{"part":3,"pin":"in2"}]},{"ends":[{"part":3,"pin":"out"},{"part":4,"pin":"in"}]}]}]}
            """)!;
        var chart = ProjectNetworks.Sequences(graphBlock);
        Eq("Transition 1 T1: S1 -> S2 + S3  when #x OR NOT #y|Transition 2 T2: S2 + S3 -> S1", string.Join("|", chart[0].Transitions), "project GRAPH: transitions");
        Eq("S1 SC   #q", chart[0].Steps[1].Actions.Single().ToString(), "project GRAPH: action");
        var lines = StructureTable.Sections((System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse("""
            [{"section":"Input","members":[{"name":"m","comment":{"en-US":"c"},"retain":false,"dataType":"Struct","members":[{"name":"x","dataType":"Bool","startValue":"true"}]}]}]
            """)!);
        Eq("Input|m", string.Join("|", StructureTable.Shown(lines).Select(l => l.Name)), "interface: structures closed");
        lines[0].Children[0].IsOpen = true;
        Eq("Input|m|x", string.Join("|", StructureTable.Shown(lines).Select(l => l.Name)), "interface: structure opened");
        Eq("dataType|startValue|retain|comment", string.Join("|", StructureTable.Columns(lines)), "interface: columns");
        Eq("dataType|startValue|comment", string.Join("|", StructureTable.Columns(lines, "FC")), "interface: columns of an FC");
        StructureTable.OneComment(lines);
        Eq("c", lines[0].Children[0]["comment"], "interface: one comment");
        var twoLanguages = StructureTable.Sections((System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse("""
            [{"section":"Input","members":[{"name":"a","dataType":"Bool","comment.de-DE":"eins","comment.en-US":"one"},{"name":"b","dataType":"Bool","comment.en-US":"two"}]}]
            """)!);
        StructureTable.OneComment(twoLanguages, "de-DE");
        Eq("eins|two", string.Join("|", twoLanguages[0].Children.Select(l => l["comment"])), "interface: comment in the language chosen");
        var fc = StructureTable.Sections([new System.Text.Json.Nodes.JsonObject { ["section"] = "Temp", ["members"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["name"] = "tx", ["dataType"] = "Bool" }) }], "FC", "FC_1");
        Eq("Input|Output|InOut|Temp|tx|Constant|Return|FC_1", string.Join("|", StructureTable.Shown(fc).Select(l => l.Name)), "interface: all sections of an FC");
        Eq("Void", fc[^1].Children[0]["dataType"], "interface: no return value");
        Eq("Program|Both|Interface|Interface", string.Join("|", BlockView.Next(BlockView.Split.Both, false), BlockView.Next(BlockView.Split.Program, true), BlockView.Next(BlockView.Split.Both, true), BlockView.Next(BlockView.Split.Interface, true)), "interface: buttons of the bar");
        Eq("Input|Temp|Constant", string.Join("|", StructureTable.Sections([], "OB").Select(l => l.Name)), "interface: sections of an OB");
        Eq("True|False|False", DetailViews.IsFlag("retain", ["true", null, "false"]) + "|" + DetailViews.IsFlag("startValue", ["true"]) + "|" + DetailViews.IsFlag("retain", [null]), "tables: columns with check marks");
        var settings = new ViewerSettings();
        Eq(10, settings.OnlineTimeoutSeconds, "online: default time limit");
    }

    /// <summary>LAD and FBD networks read from a CPU are drawn as diagrams, with and without a sample of the program
    /// status; other networks are not.</summary>
    static void OnlineDiagrams()
    {
        const string ns = "http://www.siemens.com/automation/2015/FunctionLadderDiagram";
        string lad = $"<Network Lang=\"LAD_CLASSIC\"><FlgNet xmlns=\"{ns}\" Lang=\"LAD_CLASSIC\"><Parts>" +
            "<Part UId=\"21\" Gate=\"Contact\" /><Part UId=\"23\" Gate=\"Contact\"><Negated PinName=\"operand\" /></Part><Part UId=\"25\" Gate=\"Coil\" />" +
            "<ORef UId=\"22\" RefId=\"2\" /><ORef UId=\"24\" RefId=\"3\" /><ORef UId=\"26\" RefId=\"4\" /></Parts><Wires>" +
            "<Wire UId=\"27\"><Powerrail /><PCon UId=\"21\" PinName=\"in\" /></Wire>" +
            "<Wire UId=\"28\"><OCon UId=\"22\" /><PCon UId=\"21\" PinName=\"operand\" /></Wire>" +
            "<Wire UId=\"29\"><PCon UId=\"21\" PinName=\"out\" /><PCon UId=\"23\" PinName=\"in\" /></Wire>" +
            "<Wire UId=\"30\"><OCon UId=\"24\" /><PCon UId=\"23\" PinName=\"operand\" /></Wire>" +
            "<Wire UId=\"31\"><PCon UId=\"23\" PinName=\"out\" /><PCon UId=\"25\" PinName=\"in\" /></Wire>" +
            "<Wire UId=\"32\"><OCon UId=\"26\" /><PCon UId=\"25\" PinName=\"operand\" /></Wire></Wires></FlgNet></Network>";
        var operands = new Dictionary<string, OpenPEData.Online.S7CommPlus.NetworkOperand>
        {
            ["2"] = new("\"Data\".a", null, 1, true, null), ["3"] = new("%M10.3", "%M10.3", 1, true, null), ["4"] = new("\"Data\".q", null, 1, true, null),
        };
        var block = new OpenPEData.Online.S7CommPlus.OnlineBlock("FC", 2, "Logic", null);
        var networks = new OpenPEData.Online.S7CommPlus.OnlineBlockNetworks(block,
            [new(1, "LAD_CLASSIC", lad) { Title = "Start", Comment = "Latch" }, new(2, "SCL", "<Network Lang=\"SCL\" />"), new(3, "LAD_CLASSIC", "<Network")], operands);
        var diagrams = new NetworkDiagrams(networks);
        Eq(true, diagrams.HasDiagrams, "online diagrams: a LAD network is drawn");
        var list = diagrams.List;
        Eq(6, list.Children.Count, "online diagrams: a header and a body per network");
        Eq(true, list.Children[1] is LadDiagram, "online diagrams: LAD diagram");
        Eq(true, list.Children[0] is StackPanel { Children.Count: 2 }, "online diagrams: title band and comment");
        Eq(true, list.Children[3] is TextBlock && list.Children[5] is TextBlock, "online diagrams: other networks as a note");
        var status = new List<OpenPEData.Online.S7CommPlus.MonitoredNetwork>
        {
            new(1, "LAD_CLASSIC", true,
            [
                new("21", "Contact", "", true, true, [new("operand", "\"Data\".a", "TRUE")]),
                new("23", "Contact", "", true, false, [new("operand", "%M10.3", "TRUE")]),
                new("25", "Coil", "", false, false, [new("operand", "\"Data\".q", "FALSE")]),
            ]),
        };
        diagrams.Show(status);
        var drawn = (diagrams.List).Children[1] as LadDiagram;
        Eq(true, drawn != null, "online diagrams: LAD diagram with status");
        drawn!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Eq(true, drawn.DesiredSize is { Width: > 100, Height: > 40 }, "online diagrams: size of the diagram");
        Eq(false, new NetworkDiagrams(new(block, [new(1, "SCL", "<Network Lang=\"SCL\" />")], operands)).HasDiagrams, "online diagrams: SCL only");
        // a call whose ENO is not used: the line after the box has the signal of EN
        var call = new NetworkDiagrams(new(block, [new(1, "LAD_CLASSIC", "<Network Lang=\"LAD_CLASSIC\"><FlgNet><Parts><CRef UId=\"21\" RefId=\"2\"/></Parts>" +
            "<Wires><Wire UId=\"22\"><Powerrail /><PCon UId=\"21\" PinName=\"en\" /></Wire></Wires></FlgNet></Network>")], operands));
        (int On, int Off) Colours(bool en)
        {
            call.Show([new(1, "LAD_CLASSIC", true, [new("21", "CRef", "Call", en, false, [])])]);
            var drawing = (LadDiagram)call.List.Children[1];
            drawing.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            drawing.Arrange(new Rect(drawing.DesiredSize));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)drawing.DesiredSize.Width + 1, (int)drawing.DesiredSize.Height + 1, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            int on = 0, off = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 1] > 150 && pixels[i] < 90 && pixels[i + 2] < 90) on++;
                if (pixels[i] > 150 && pixels[i + 1] < 90 && pixels[i + 2] < 90) off++;
            }
            return (on, off);
        }
        Eq(true, Colours(true) is { On: > 100, Off: 0 }, "online diagrams: unused ENO with EN");
        Eq(true, Colours(false).Off > 50, "online diagrams: unused ENO without EN");
        var member = new OpenPEData.Online.S7CommPlus.Blocks.Export.ExportMember { Name = "speed", Type = "Real", StartValue = "1.5", Retain = true };
        member.Comments["en-US"] = "Setpoint";
        var read = new OpenPEData.Online.S7CommPlus.Blocks.Export.BlockInterface();
        read.Sections.Add(new("Input", [member]));
        read.Sections.Add(new("Temp", []));
        Eq("""[{"section":"Input","members":[{"name":"speed","dataType":"Real","startValue":"1.5","retain":true,"comment.en-US":"Setpoint"}]}]""",
            BlockView.Sections(read).ToJsonString(), "online interface: sections with members");
        // SCL and STL: the lines of the program with the values beside them
        var layout = new StatusLayout();
        int saved = 0;
        var tia = new StatusColumns(StatusColumns.S71500, false, () => layout, () => saved++);
        var scl = new NetworkDiagrams(new(block,
        [
            new(1, "SCL", "<Network Lang=\"SCL\" />") { Lines = ["#sum := #a + #b;", "", "IF #sum > 5 THEN", "    #q := 1;", "END_IF;"], StatementLines = [0, 2, 3] },
            new(2, "STL", "<Network Lang=\"STL\" />") { Lines = ["      A     %M10.3", "      =     #q"], StatementLines = [0, 1] },
        ], operands), null, true, true, tia);
        List<OpenPEData.Online.S7CommPlus.MonitoredNetwork> sample =
        [
            new(1, "SCL", true, []) { Statements = [new("#sum := #a + #b;", 0, true, null, [new("#a", "3"), new("#b", "4")], new("#sum", "7")), new("IF #sum > 5 THEN", 0, true, true, [new("#sum", "7")], null), new("#q := 1;", 1, false, null, [], new("#q", "0"))] },
            new(2, "STL", true, [new("1", "A", "A %M10.3", null, true, [new("operand", "%M10.3", "TRUE")]), new("2", "=", "= #q", null, false, [new("operand", "#q", "FALSE"), new("extra", "", "OV=0")])]),
        ];
        static string Cells(StatementGrid g) => string.Join("|", g.Area!.Values.Children.Cast<UIElement>().Select(c => c is Border b ? ((TextBlock)b.Child).Text : ((TextBlock)c).Text));
        static string Tops(NetworkDiagrams d, int child) => string.Join(" ", ((Grid)d.List.Children[child]).Children.OfType<StatusArea>().SelectMany(c => c.Values.Children.Cast<UIElement>()).Select(c => (int)Math.Floor((Canvas.GetTop(c) + 11) / 22)));
        Eq(true, scl.HasDiagrams, "online networks: SCL and STL are shown before monitoring");
        Eq("", Tops(scl, 1) + Tops(scl, 3), "online networks: no values before monitoring");
        // everything keeps its place when the monitoring starts, with the first sample and when it ends
        static string Places(NetworkDiagrams d)
        {
            d.Scroller.Measure(new Size(1200, 900));
            d.Scroller.Arrange(new Rect(0, 0, 1200, 900));
            d.Scroller.UpdateLayout();
            var root = (StackPanel)d.Scroller.Content;
            return string.Join(" ", root.Children.Cast<FrameworkElement>().Select(c => $"{c.TranslatePoint(default, root).Y:0.#}+{c.ActualHeight:0.#}"));
        }
        void Unmoved(NetworkDiagrams d, Action<NetworkDiagrams> monitor, string what)
        {
            d.Show(null);
            string before = Places(d);
            d.Show([]);
            Eq(before, Places(d), $"online status: {what} in the same place before the first sample");
            monitor(d);
            Eq(before, Places(d), $"online status: {what} in the same place with values");
            d.Show(null);
            Eq(before, Places(d), $"online status: {what} in the same place after monitoring");
        }
        scl.Show(sample);
        Eq("0 2", Tops(scl, 1), "online status: values of the SCL statements beside their lines, none for a statement not executed");
        Eq("RLO|1|0|Value|TRUE|FALSE|Extra|OV=0", Cells((StatementGrid)scl.List.Children[3]), "online status: standard columns of STL");
        double Left(int child) => ((StatementGrid)scl.List.Children[child]).Area!.Margin.Left;
        Eq(true, Left(1) == Left(3) && Left(1) >= 300, "online status: the values of all networks at the same place");
        tia.Toggle(StatusColumns.Value);
        scl.Show(sample);
        Eq("RLO|1|0|Extra|OV=0 1", Cells((StatementGrid)scl.List.Children[3]) + $" {saved}", "online status: a column switched off");
        tia.Toggle(StatusColumns.Value);
        scl.Show(sample);
        Eq("RLO|1|0|Value|TRUE|FALSE|Extra|OV=0", Cells((StatementGrid)scl.List.Children[3]), "online status: a column switched on stands at its place");
        Places(scl);
        tia.Move(scl.Scroller, 123);
        string moved = $"{Left(1)} {Left(3)}";
        scl.Show(sample);
        Eq("123 123 123 123", $"{moved} {Left(1)} {Left(3)}", "online status: moved columns stay there with the next sample");
        tia.Move(scl.Scroller, -5);
        Eq("0", $"{Left(3)}", "online status: columns do not leave the network");
        tia.Reset();
        scl.Show(sample);
        Eq(true, layout is { Columns: null, Left: null } && Left(3) >= 300, "online status: standard columns and position");
        // S7-300/400: standard fields first, the others on request
        var step7Layout = new StatusLayout();
        var step7 = new StatusColumns(StatusColumns.S7300, true, () => step7Layout, () => { });
        var after = new OpenPEData.Online.S7Comm.S7CommStatusLine(0, 0x86, 0x40200000, 5, 0x84000057, 0x20);
        string Fields() => string.Join("|", step7.Visible.Select(c => $"{c.Caption} {step7.Cells(after)[c.Key].Text}"));
        Eq("RLO 1|STA 1|STANDARD 16#40200000", Fields(), "S7-300 status: standard fields");
        Eq(OpenPEData.Online.S7Comm.S7CommStatusRegisters.Accumulators, step7.Registers, "S7-300 status: registers of the standard fields");
        foreach (var key in new[] { StatusColumns.StatusWord, StatusColumns.Ar2, StatusColumns.Ar1, StatusColumns.Accu2 }) step7.Toggle(key);
        step7.SetNumbers(StatusColumns.FloatingPoint);
        Eq("RLO 1|STA 1|STANDARD 2.5|ACCU 2 7.006492E-45|AR 1 P#DBX 10.7|AR 2 P#4.0|Status word 0 1000 0110", Fields(), "S7-300 status: all fields");
        Eq(7, (int)step7.Registers, "S7-300 status: registers of all fields");
        step7.SetNumbers(StatusColumns.Decimal);
        Eq("5", step7.Cells(after)[StatusColumns.Accu2].Text, "S7-300 status: decimal");
        Eq("Decimal", string.Join("|", step7.MenuItems().OfType<MenuItem>().Skip(7).Where(i => i.IsChecked).Select(i => i.Header)), "S7-300 status: representation in the menu");
        Unmoved(scl, d => d.Show(sample), "SCL and STL");
        Eq(1, new NetworkDiagrams(new(block, [new(1, "SCL", "<Network Lang=\"SCL\" />") { Lines = ["#a := 1;"], StatementLines = [0] }], operands)).List.Children.Count, "online networks: an SCL block without a network header");
        Unmoved(new NetworkDiagrams(networks, monitored: true), d => d.Show(status), "LAD");
        var box = "<FlgNet><Parts><ORef UId=\"22\" RefId=\"2\"/><ORef UId=\"24\" RefId=\"3\"/><Part UId=\"21\" Gate=\"Move\"/></Parts><Wires><Wire UId=\"25\"><Powerrail /><PCon UId=\"21\" PinName=\"en\" /></Wire>" +
            "<Wire UId=\"26\"><OCon UId=\"22\" /><PCon UId=\"21\" PinName=\"in\" /></Wire><Wire UId=\"27\"><PCon UId=\"21\" PinName=\"out1\" /><OCon UId=\"24\" /></Wire></Wires></FlgNet>";
        foreach (string language in new[] { "LAD", "FBD" })
            Unmoved(new NetworkDiagrams(new(block, [new(1, language + "_CLASSIC", $"<Network Lang=\"{language}_CLASSIC\">{box}</Network>")], operands), monitored: true),
                d => d.Show([new(1, language + "_CLASSIC", true, [new("21", "Move", "MOVE", true, true, [new("in", "\"Data\".a", "5"), new("out1", "%M10.3", "5")])])]), language + " box");
        OpenPEData.Online.S7CommPlus.NetworkElementStatus Contact(string value, bool? on) => new("N", "Contact", "NO contact", on, on, [new("operand", "#valve", value)]);
        OpenPEData.Online.S7CommPlus.MonitoredStep Step(bool? active, long? time, string value) => new(1, "Init", true, active, time, time, [new("N", "#valve", value, null)], [Contact(value, active)], [], "T1");
        var graph = new NetworkDiagrams(new(block, [new(1, "GRAPH_SEQUENCE", "<Network Lang=\"GRAPH_SEQUENCE\" />")], operands)
            { Steps = [Step(null, null, "-")], Transitions = [new(1, "Trans1", null, null, [Contact("-", null)], "S2")] }, monitored: true);
        Eq(true, graph.HasDiagrams && graph.Scroller.Content is StackPanel { Children.Count: 4 }, "online networks: GRAPH steps and transitions before monitoring");
        Unmoved(graph, d => d.ShowGraph([Step(true, 1200, "TRUE")], [new(1, "Trans1", true, false, [Contact("TRUE", true)], "S2")]), "GRAPH");
        scl.ShowGraph([Step(true, 1200, "TRUE")], [new(1, "Trans1", true, false, [], "S2")]);
        scl.Show(null);
        Eq(true, ReferenceEquals(scl.Scroller.Content, scl.List), "online status: back to the networks");
        // assessment of a block: dot in the tree, rows of the tab
        var verified = new OpenPEData.Online.S7CommPlus.BlockMonitorAssessment(block, OpenPEData.Online.S7CommPlus.BlockMonitorVerdict.DebugInfo, "from the debug information", 3, true, false);
        var refused = new OpenPEData.Online.S7CommPlus.BlockMonitorAssessment(block, OpenPEData.Online.S7CommPlus.BlockMonitorVerdict.Refused, "firmware not supported", 0, false, false);
        var dot = new TreeNode("Main", NodeKind.OnlineBlock) { Tag = block };
        Eq(true, dot.Badge == null, "online assessment: no dot before the assessment");
        MainWindow.MarkBlock(dot, verified);
        Eq(true, dot.Badge == null && dot.BadgeTip == null, "online assessment: no dot when the program status can be shown");
        MainWindow.MarkBlock(dot, refused);
        Eq("No program status: firmware not supported", dot.BadgeTip, "online assessment: tip of a refused block");
        Eq(true, verified.CanMonitor && !refused.CanMonitor, "online assessment: can monitor");
        Eq("Verdict=from debug information|Networks=3", string.Join("|", OnlineViews.AssessmentRows(verified).Where(r => r[0] is "Verdict" or "Networks").Select(r => r[0] + "=" + r[1])), "online assessment: rows");
        // diagnostics: alarms, hardware tree, ports
        var module = new OpenPEData.Online.S7CommPlus.OnlineModule("Station", null, false, "", null, null, null,
            [new("CPU", 5, true, "fault; IO state: bad", "6ES7 000", "S1", "V1.0", [])]);
        Eq("Station||   CPU|fault; IO state: bad", string.Join("|", OnlineViews.ModuleRows(new("root", null, false, "", null, null, null, [module])).Select(r => r["Name"] + "|" + r["State"])), "online hardware: rows");
        Eq("16#3955", OnlineViews.AlarmRows([new(1, null, "text", "source", "", 0x3955, 2)], false)[0]["Event"], "online alarms: event");
        Eq("up", OnlineViews.PortRows(new("plc", "00", "1.2.3.4", "255.0.0.0", "1.2.3.1", [new("port-001", true, "TP", ["sw / port-002"])]))[0]["Link"], "online PROFINET: port");
        // block files: nodes by type and number
        var files = MainWindow.BuildBlockFilesNode(@"C:\data\blocks",
        [
            new(@"C:\data\blocks\FC2", new(new("FC", 2, "Logic", null), [], operands), refused),
            new(@"C:\data\blocks\OB1", new(new("OB", 1, "", null), [], operands), verified),
        ]);
        Eq("blocks|OB1 [OB1]|Logic [FC2]", files.Suffix + "|" + string.Join("|", files.Children.Select(n => n.Display)), "block files: nodes");
        Eq(true, files.Children.All(n => n.Badge == null), "block files: no dots");
        double before = ZoomScrollViewer.Factor;
        ZoomScrollViewer.Step(1);
        Eq(1.1, ZoomScrollViewer.Factor, "online diagrams: zoom step");
        ZoomScrollViewer.Factor = before;
    }

    /// <summary>The hardware configuration of a CPU: the viewer shows every parameter and every undecoded record with the
    /// value the library writes as text and as JSON.</summary>
    static void OnlineConfiguration()
    {
        var configuration = new HardwareConfiguration
        {
            StationName = "Station",
            Racks = [new() { Name = "Rail", OrderNumber = "6ES7 000-0AA00-0AA1", HardwareId = 256 }],
            Modules =
            [
                new()
                {
                    Name = "CPU", Position = "1", Slot = 1, HardwareId = 49, OrderNumber = "6ES7 000-0AA00-0AA0", Firmware = "V1.0",
                    Parameters = [new("Cycle", "Maximum cycle time", "150", "ms", "CycleMaximumCycleTime", "150")],
                    Submodules = [new() { Name = "Interface", Position = "1 X1", Network = new() { Kind = "PROFINET", IpAddress = "192.0.2.1" } }],
                },
            ],
            IoSystems =
            [
                new()
                {
                    Name = "IO system", Kind = "PROFINET IO", Number = 100,
                    Devices =
                    [
                        new()
                        {
                            Name = "Device", Number = 1, Network = new() { Kind = "PROFINET", IpAddress = "192.0.2.2" }, Rack = new() { Name = "Rack" },
                            Modules =
                            [
                                new()
                                {
                                    Name = "DI", Position = "2", Slot = 2, Inputs = new(0, 2),
                                    Parameters = [new("Input 0", "Input delay", "3.2 ms"), new("Input 1", "Input delay", "0.1 ms") { LayoutVersion = "V1.0" }],
                                    Records = [new(128, new byte[] { 0x10, 0x02 }, HardwareRecordState.Decoded), new(129, new byte[] { 0xAB }, HardwareRecordState.Raw)],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
        configuration = configuration with
        {
            TechnologyObjects =
            [
                new()
                {
                    Number = 5, Name = "Axis", TypeName = "TO_SpeedAxis", AssignedObjects = ["Cam"],
                    Parameters = [new("Actor", "Actor.MotorType", "Rotary motor"), new("Filter", "Filter[1].T", "0", "s"), new("Filter", "Filter[2].T", "0", "s")],
                },
            ],
        };
        var root = new TreeNode("Device configuration", NodeKind.OnlineConfiguration);
        MainWindow.AddConfiguration(root, configuration);
        Eq("CPU|IO system|Technology objects", string.Join("|", root.Children.Select(n => n.Name)), "online configuration: nodes");
        var nodes = new List<TreeNode>();
        void Collect(TreeNode n) { nodes.Add(n); foreach (var c in n.Children) Collect(c); }
        Collect(root);
        Eq(string.Join("|", configuration.AllModules().Select(m => m.Name)), string.Join("|", nodes.Select(n => n.Tag).OfType<HardwareModule>().Select(m => m.Name)), "online configuration: every module has a node");
        Eq("Station Rail 256|Station CPU 49|Station Interface |Device Rack |Device DI ",
            string.Join("|", OnlineViews.ConfigurationModuleRows(configuration).Select(r => $"{r["Station"]} {r["Module"]} {r["HW identifier"]}")), "online configuration: racks and modules");
        Eq("Axis TO_SpeedAxis DB5 Cam", string.Join("|", OnlineViews.ConfigurationTechnologyRows(configuration.TechnologyObjects).Select(r => string.Join(" ", r.Values))), "online configuration: technology objects");
        Eq("Actor.MotorType=Rotary motor|Filter[1..2].T=0 s", string.Join("|", OnlineViews.ConfigurationParameterRows(configuration.TechnologyObjects[0].CompactParameters()).Select(r => $"{r["Parameter"]}={r["Value"]}")), "online configuration: settings of a technology object");
        string text = configuration.ToText(), json = configuration.ToJson().ToJsonString();
        foreach (var m in configuration.AllModules())
        {
            var rows = OnlineViews.ConfigurationParameterRows(m.Parameters);
            Eq(m.Parameters.Count, rows.Count, $"online configuration: parameters of {m.Name}");
            string Block(Dictionary<string, string?> r) => r["Group"] + (r["Value"]!.EndsWith(" (not certain)", StringComparison.Ordinal) ? " ?" : "");
            Eq(m.Parameters.GroupBy(p => (p.Group, p.LayoutVersion.Length > 0)).Count(), rows.Where((r, i) => i == 0 || Block(r) != Block(rows[i - 1])).Count(), $"online configuration: each group of {m.Name} in one place");
            foreach (var (row, p) in rows.Zip(m.Parameters.GroupBy(p => (p.Group, p.LayoutVersion)).SelectMany(g => g)))
            {
                string value = row["Value"]!.Replace(" (not certain)", "");
                Eq(p.LayoutVersion.Length > 0, row["Value"] != value, $"online configuration: mark of {p.Group}");
                Eq(true, text.Contains($"{row["Parameter"]}: {value}\n"), $"online configuration: {p.Group} as text");
                Eq(true, json.Contains($"\"group\":\"{p.Group}\",\"name\":\"{p.Name}\",\"value\":\"{p.Value}\",\"unit\":\"{p.Unit}\""), $"online configuration: {p.Group} as JSON");
            }
        }
        Eq("129|not in plain text|AB", string.Join("|", OnlineViews.ConfigurationRecordRows(configuration.AllModules().SelectMany(m => m.Records)).Select(r => $"{r["Record"]}|{r["State"]}|{r["Bytes"]}")), "online configuration: undecoded records");
        Eq(true, text.Contains("record 129 (1 byte, not in plain text): AB\n") && !text.Contains("record 128"), "online configuration: undecoded records as text");
    }

    /// <summary>The compiled hardware configuration of a project: which CPUs have one, and which module of it belongs to a device
    /// item of the project.</summary>
    static void CompiledConfiguration()
    {
        foreach (var (number, expected) in new[] { ("6ES7 511-0AA00-0AA0", true), ("6ES7 214-0AA00-0AA0", true), ("6AG1 511-0AA00-0AA0", true),
            ("6ES7 615-0AA00-0AA0", true), ("6ES7 315-0AA00-0AA0", false), ("6ES7 155-0AA00-0AA0", false), ("", false), (null, false) })
            Eq(expected, MainWindow.HasLoadData(number), $"compiled configuration: CPU {number}");
        var item = JsonNode.Parse("""{"hwIdentifier":null,"items":[{"hwIdentifier":{"value":259}},{"hwIdentifier":{"value":null}},{"name":"x"}]}""");
        Eq("259", string.Join("|", MainWindow.HardwareIds(item)), "compiled configuration: identifier of a part");
        Eq("48|49", string.Join("|", MainWindow.HardwareIds(JsonNode.Parse("""{"hwIdentifier":{"value":48},"items":[{"hwIdentifier":{"value":49}}]}"""))), "compiled configuration: own identifier first");
        Eq("", string.Join("|", MainWindow.HardwareIds(null)), "compiled configuration: no item");

        static MainWindow.CompiledConfiguration Cpu(string station) => new(new(station, "PLC"), new()
        {
            Modules = [new() { Name = station + " DI", HardwareId = 259 }],
            IoSystems = [new() { Devices = [new() { Name = "Head", StationName = station + " device", Modules = [new() { Name = station + " DQ", HardwareId = 260 }] }] }],
        }, "");
        MainWindow.CompiledConfiguration[] cpus = [new(new("C", "PLC"), null, "not compiled"), Cpu("A"), Cpu("B")];
        string? Name(string station, params int[] ids) => MainWindow.CompiledModule(cpus, station, ids)?.Module.Name;
        Eq("B DI", Name("B", 48, 259), "compiled configuration: module of the station of the second CPU");
        Eq("A DQ", Name("A device", 260), "compiled configuration: module of a device");
        Eq(null, Name("A", 260), "compiled configuration: identifier of another station");
        Eq(null, Name("C", 259), "compiled configuration: CPU without load data");
    }

    /// <summary>CHANGELOG.md is embedded and parsed: the newest entry is the viewer version, every version has a date
    /// and at least one change.</summary>
    static void ChangelogEntries()
    {
        var entries = Changelog.Load();
        Eq(true, entries.Count > 0, "changelog: entries");
        if (entries.Count == 0) return;
        Eq(AppVersion.Display, entries[0].Version, "changelog: newest entry is the viewer version");
        foreach (var e in entries)
        {
            Eq(true, e.Date.Length == 10, $"changelog {e.Version}: date");
            Eq(true, e.Groups.Sum(g => g.Items.Count) > 0, $"changelog {e.Version}: changes");
        }
        var parsed = Changelog.Parse("## 1.2.3 – 2026-01-02\r\n### Viewer\r\n- one `code`\r\n- two\r\n");
        Eq("1.2.3|2026-01-02|Viewer|2", $"{parsed[0].Version}|{parsed[0].Date}|{parsed[0].Groups[0].Title}|{parsed[0].Groups[0].Items.Count}", "changelog: parse");
    }

    /// <summary>Parameter set types of a WinCC Unified device: a node between the alarms and the logs, with its groups.</summary>
    static void ParameterSetNodes()
    {
        static TreeNode Hmi(string types) => TreeBuilder.Build(JsonNode.Parse("""
            {"project":{"name":"P","devices":[{"name":"S1","hmi":[{"name":"HMI_1","dataLogs":[{"name":"L1"}],"parameterSetTypes":
            """ + types + "}]}]}}")!, "P").Children.Single(c => c.Kind == NodeKind.Hmi);
        static string Tree(TreeNode n) => n.Display + (n.Children.Count > 0 ? "(" + string.Join(",", n.Children.Select(Tree)) + ")" : "");

        var hmi = Hmi("""
            [{"name":"B","group":"","parameterSets":[{"name":"S1"}]},{"name":"A","group":"G/H","parameterSets":[{"name":"S1"},{"name":"S2"}]}]
            """);
        Eq("Screens|HMI tags|Connections|HMI alarms|Parameter set types|Logs|Cycles|Text and graphic lists",
            string.Join("|", hmi.Children.Select(c => c.Name)), "parameter sets: place in the tree");
        Eq("Parameter set types [2](G(H(A [2 sets])),B [1 set])", Tree(hmi.Children[4]), "parameter sets: groups and types");
        Eq(false, Hmi("[]").Children.Any(c => c.Name == "Parameter set types"), "parameter sets: no node without types");
    }

    /// <summary>The objects named in program texts, with their access.</summary>
    static void ProgramTexts()
    {
        static string Read(string text, CodeLanguage language, Func<string, string, string?>? section = null) =>
            string.Join("|", CodeReferences.Read(text, language, section).Select(r => $"{r.Line} {r.Text} {r.Access}"));
        var scl = new CodeLanguage();
        Eq("1 #a Write|1 \"DB\".x[#i].y Read|1 #i Read", Read("#a := \"DB\".x[#i].y; // \"Not\"", scl), "texts: assignment with an index");
        Eq("2 \"FB_DB\" Call|2 #in Read|2 #out Write", Read("(* \"No\" *)\n\"FB_DB\"(In := #in, Out => #out);", scl), "texts: call with parameters");
        Eq("1 \"FC\" Call|1 #x Read/write", Read("\"FC\"(io := #x);", scl, (_, p) => p == "io" ? "InOut" : null), "texts: in/out parameter");
        var stl = new CodeLanguage(Statements: true);
        Eq("1 \"FC\" Call|2 #i1 |4 %MW10 Write", Read("CALL \"FC\"\n ( x := #i1 )\nNOP 0\nT %MW10", stl), "texts: statement list");
        var step7 = new CodeLanguage(Statements: true, Step7: true);
        Eq("1 FB 1 Call|1 DB 2 Instance|2 I 0.0 Read|3 DB1.DBW 0 Read", Read("CALL FB 1, DB 2\nA I 0.0\nL DB1.DBW 0", step7), "texts: STEP 7");
        Eq("Q4.0", ObjectName.Parse("A 4.0", step7 with { German = true })?.Path, "texts: German address");
        Eq("DB1 DB1.DBW2 True", ObjectName.Parse("%DB1.DBW2") is { } n ? $"{n.Root} {n.Path} {n.IsAddress}" : null, "texts: absolute address of a data block");
    }

    static (TreeNode Tree, CrossReferences References)? ReferencesOf(string sample)
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !Path.Exists(Path.Combine(root, "samples", sample))) root = Path.GetDirectoryName(root);
        if (root == null) { Failures.Add($"cross-references: samples/{sample} not found"); return null; }
        var path = Path.Combine(root, "samples", sample);
        TreeNode tree;
        if (Directory.Exists(path))
        {
            using var project = OpenPEData.Projects.Step7.Step7Project.Open(path);
            tree = Step7Views.Build(project.GetContent(), project.GetIssues());
        }
        else
        {
            var (project, result) = ParserRunner.OpenAsync(path, default).GetAwaiter().GetResult();
            using (project) tree = TreeBuilder.Build(result.Json!, "P");
        }
        return (tree, new CrossReferences([tree]));
    }

    /// <summary>Where the objects of the samples are used, and what a double click on a call opens.</summary>
    static void CrossReferenceRows()
    {
        static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
        static string Line(CrossReferenceRow r) => $"{r.Reference} {r.Object} {r.Place} {r.Access}";

        if (ReferencesOf("075_stl_calls.zap21") is var (tree, references))
        {
            TreeNode Block(string name) => All(tree).First(n => n.Kind == NodeKind.Block && n.Name == name);
            var scope = references.ScopeOf(Block("FC_Stl"))!;
            var calls = references.Rows(new(Block("FC_StlPar"), null, "")).Where(r => r.Reference == "Used by").ToList();
            Eq(true, calls.Count > 0 && calls.All(r => r.Access == Access.Call && r.Opens is { Kind: NodeKind.Block } && r.At.Line > 0), "cross-references: calls of a block with their line");
            Eq("Used by FB_Iface iMotor Data type", references.Rows(new(All(tree).First(n => n.Name == "UDT_Motor"), null, "")).Where(r => r.Object == "FB_Iface").Select(Line).FirstOrDefault(), "cross-references: data type");
            Eq("Used by FB_Iface Line 1 Write", references.Rows(scope.Resolve(Block("FB_Iface"), "#tInt")!).Select(Line).FirstOrDefault(), "cross-references: local variable");
            Eq(true, references.Rows(new(Block("FB_StlInner"), null, "")).Any(r => r.Object == "DB_StlInner" && r.Access == Access.Instance), "cross-references: instance data block");
            Eq("FB_StlInner", CrossReferences.TypeOf(scope, scope.Resolve(Block("FC_Stl"), "\"DB_StlInner\""))?.Name, "cross-references: block of an instance");
            Eq("FB_StlInner", CrossReferences.TypeOf(scope, scope.Resolve(Block("FB_StlCall"), "#inner"))?.Name, "cross-references: block of a multi-instance");
            Eq(null, scope.Resolve(Block("FC_Stl"), "\"No such block\"")!.Node, "cross-references: unknown name");
        }
        if (ReferencesOf("031_lad_all.zap21") is var (lad, uses))
        {
            var tag = uses.ScopeOf(All(lad).First(n => n.Name == "FC_SclAbs"))!.Resolve(null, "\"Tag_4\"")!;
            Eq("Tag_4", tag.Element, "cross-references: tag");
            Eq("Used by FC_SclAbs Line 3 Read", uses.Rows(tag).Select(Line).FirstOrDefault(r => r.Contains("FC_SclAbs ")), "cross-references: uses of a tag");
            Eq(true, uses.Rows(new(tag.Node, null, "")).Count >= uses.Rows(tag).Count, "cross-references: uses of a tag table");
        }
        if (ReferencesOf("174_hmi_scripts.zap21") is var (hmi, hmiUses))
        {
            var screen = All(hmi).First(n => n.Kind == NodeKind.Screen);
            Eq("Uses HmiTag_Ext1 Button_1, OnTapped Write", string.Join("|", hmiUses.Rows(new(screen, null, "Button_1"), "Button_1").Select(Line)), "cross-references: item of a screen");
            var table = All(hmi).First(n => n.Kind == NodeKind.TagTable && TreeBuilder.Arr(n.Data?["tags"]).Any(t => TreeBuilder.Str(t["name"]) == "HmiTag_Ext1"));
            Eq("Tag_Bool_1", hmiUses.Behind(new(table, "HmiTag_Ext1", ""))?.Element, "cross-references: PLC tag of an HMI tag");
        }
        if (ReferencesOf(Path.Combine("step7", "stl300")) is var (step7, step7Uses))
        {
            TreeNode Block(string name) => All(step7).First(n => n.Kind == NodeKind.Step7Block && n.Name == name);
            Eq("Used by OB1 Network 2, line 1 Call", step7Uses.Rows(new(Block("FB1"), null, "")).Where(r => r.Object == "OB1").Select(Line).FirstOrDefault(), "cross-references: STEP 7 call");
            Eq("FB1", CrossReferences.TypeOf(step7Uses.ScopeOf(Block("FB2"))!, new(Block("FB2"), "#Motor", ""))?.Name, "cross-references: STEP 7 multi-instance");
            Eq("Used by OB1 Network 2, line 2 Read", step7Uses.Rows(step7Uses.ScopeOf(Block("OB1"))!.Resolve(null, "\"Start_Button\"")!).Where(r => r.Object == "OB1").Select(Line).FirstOrDefault(), "cross-references: STEP 7 symbol");
            Eq(false, step7Uses.ScopeOf(Block("OB1"))!.Resolve(null, "DB1.DBW 0")!.Element!.StartsWith("DBW", StringComparison.Ordinal), "cross-references: element at an address");
            Eq(true, MainWindow.CrossReferencesTable(step7Uses.Rows(new(Block("DB1"), null, ""))) is DataGrid { Items.Count: > 0 }, "cross-references: table");
        }
    }

    /// <summary>The cross-references of a connected CPU, from the source texts of its blocks.</summary>
    static void OnlineCrossReferences()
    {
        List<OpenPEData.Online.S7CommPlus.OnlineBlock> blocks = [new("OB", 1, "Main", null), new("FB", 1, "FB_Motor", null), new("FC", 1, "FC_Scale", null), new("FB", 2, "FB_Seq", null), new("DB", 1, "DB_Data", null), new("DB", 2, "Motor1", null), new("UDT", 1, "UDT_Drive", null)];
        var info = new MainWindow.TagInfo([new("Drives", false, [], new HashSet<string> { "M1" })], new Dictionary<string, string>());
        var online = MainWindow.BuildOnlineNode("192.168.0.1", blocks, info);
        TreeNode Node(string name) => online.Children[2].Children.First(n => n.Name == name);
        var program = new OnlineProgram { Tags = [new("Speed", "Int", "%MW2", null) { Key = "M1" }, new("Free", "Bool", "%M4.0", null) { Key = "M9" }] };
        void Source(string name, string text) => program.Blocks[Node(name)] = OnlineProgram.Parse(text);
        Source("Main", """
            ORGANIZATION_BLOCK "Main"
            // OB1, read from the CPU

            BEGIN
                // ---- Network 1: "Drive" (one) (LAD_CLASSIC, shown as SCL)
                "Motor1"(start := "Free", speed := "Speed", state := "DB_Data".drive);   // not connected: "DB_Data"
                IF P_TRIG("Free", "DB_Data".edge) THEN "DB_Data".done := TRUE; END_IF;
                // ---- Network 2 (STL)
                L "Speed";
                T "DB_Data".values[1];
                // ---- Network 3 (SCL)
                // comment
                "DB_Data".done := "FC_Scale"(x := %MW2);
            END_ORGANIZATION_BLOCK
            """);
        Source("FB_Motor", """
            FUNCTION_BLOCK "FB_Motor"
            // FB1, read from the CPU
               VAR_INPUT
                  start : Bool := FALSE;   // starts : "DB_Data"
                  speed : Int;
               END_VAR
               VAR_IN_OUT
                  state : "UDT_Drive";
               END_VAR
               VAR
                  inner : Struct
                     drive : Array[0..1] of "UDT_Drive";
                  END_STRUCT;
                  count : Int;
               END_VAR

            BEGIN
                #count := #count + 1;
            END_FUNCTION_BLOCK
            """);
        Source("FB_Seq", """
            FUNCTION_BLOCK "FB_Seq"
            // FB2, read from the CPU

            BEGIN
                // GRAPH sequence
                INITIAL_STEP Run (*#1*):
                    N   "DB_Data".done;
                    INTERLOCK := "Free";
                END_STEP

                TRANSITION Go (*#1*)
                    FROM Run
                    TO Run (jump)
                CONDITION := NOT "Free";
                END_TRANSITION

            END_FUNCTION_BLOCK
            """);
        Source("Motor1", "DATA_BLOCK \"Motor1\"\n// DB2, read from the CPU\n\"FB_Motor\"   // instance DB\n\nBEGIN\nEND_DATA_BLOCK\n");
        var references = new CrossReferences([online], program);
        var scope = references.ScopeOf(Node("Main"))!;
        string Rows(string? element, string? node = null) => string.Join("|", references.Rows(element is null ? new(Node(node!), null, "") : scope.Resolve(Node(node ?? "Main"), element)!)
            .Where(r => r.Reference == "Used by").Select(r => $"{r.Object} {r.Place} {r.Access}"));
        Eq("Main Network 1 Call|Motor1  Instance", Rows(null, "FB_Motor"), "online cross-references: calls of an instance");
        Eq("FB_Motor", CrossReferences.TypeOf(scope, scope.Resolve(null, "\"Motor1\""))?.Name, "online cross-references: block of an instance");
        Eq("FB_Motor state Data type|FB_Motor inner.drive Data type", Rows(null, "UDT_Drive"), "online cross-references: data type");
        Eq("Main Network 1 Read|Main Network 2, line 1 Read|Main Network 3, line 2 Read", Rows("\"Speed\""), "online cross-references: tag, by name and by address");
        Eq("Drives|PLC tags", scope.Resolve(null, "\"Speed\"")!.Node!.Name + "|" + scope.Resolve(null, "\"Free\"")!.Node!.Name, "online cross-references: table of a tag");
        Eq("Main Network 1 Read/write", Rows("\"DB_Data\".drive"), "online cross-references: parameter of the section InOut");
        Eq("Main Network 1 Read/write", Rows("\"DB_Data\".edge"), "online cross-references: memory of an edge");
        Eq("FB_Seq Run Write|Main Network 1 Write|Main Network 3, line 2 Write", Rows("\"DB_Data\".done"), "online cross-references: element of a data block");
        Eq("Main Network 2, line 2 Write", Rows("\"DB_Data\".values"), "online cross-references: array");
        Eq("FB_Seq Run Read|FB_Seq Go Read|Main Network 1 Read", Rows("\"Free\""), "online cross-references: sequence");
        Eq("FB_Motor Line 1 Write|FB_Motor Line 1 Read", Rows("#count", "FB_Motor"), "online cross-references: local variable");

        // S7-300/400: the blocks of a sample as if read from the CPU
        if (ReferencesOf(Path.Combine("step7", "stl300")) is not var (step7, _)) return;
        static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
        var read = All(step7).Select(n => n.Tag).OfType<OpenPEData.Projects.Step7.Step7Block>().Where(b => b.Type is "OB" or "FB" or "FC" or "DB").ToList();
        var cpu = MainWindow.BuildS7CommNode("192.168.0.2", [.. read.Select(b => new OpenPEData.Online.S7Comm.S7CommBlock(b.Type, b.Number, "STL"))]);
        var classic = new OnlineProgram();
        foreach (var node in cpu.Children[2].Children)
            if (read.Find(b => b.Type + b.Number == node.Name && b.Type != "DB") is { } block) classic.Step7[node] = block;
        var uses = new CrossReferences([cpu], classic);
        var called = cpu.Children[2].Children.First(n => n.Name == "FB1");
        Eq("Used by OB1 Network 2, line 1 Call", uses.Rows(new(called, null, "")).Where(r => r.Object == "OB1").Select(r => $"{r.Reference} {r.Object} {r.Place} {r.Access}").FirstOrDefault(), "online cross-references: S7-300 call");
    }

    /// <summary>A click in a diagram finds the block called and the operands.</summary>
    static void DiagramLinks()
    {
        foreach (var sample in new[] { "031_lad_all.zap21", "032_fbd_all.zap21" })
        {
            if (ReferencesOf(sample) is not var (tree, _)) continue;
            static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
            var found = new HashSet<string>();
            foreach (var block in All(tree).Where(n => n.Kind == NodeKind.Block && TreeBuilder.Arr(n.Data?["networks"]).Any(p => TreeBuilder.Arr(p["parts"]).Any(q => TreeBuilder.Str(q["kind"]) == "call"))))
                if (BlockView.Program((JsonObject)block.Data!) is FrameworkElement view)
                {
                    view.Measure(new Size(1600, 100000));
                    view.Arrange(new Rect(0, 0, 1600, 100000));
                    view.UpdateLayout();
                    foreach (var diagram in Diagrams(view))
                    {
                        new System.Windows.Media.Imaging.RenderTargetBitmap(1, 1, 96, 96, System.Windows.Media.PixelFormats.Pbgra32).Render((System.Windows.Media.Visual)diagram);
                        var size = ((FrameworkElement)diagram).RenderSize;
                        for (double y = 2; y < size.Height; y += 6)
                            for (double x = 2; x < size.Width; x += 12)
                                if (diagram.LinkAt(new Point(x, y)) is { } link) found.Add((link.IsCall ? "call " : "") + link.Text);
                    }
                }
            Eq(true, found.Any(f => f.StartsWith("call \"", StringComparison.Ordinal)), $"links: block calls in {sample}");
            Eq(true, found.Any(f => f.StartsWith('#')) || found.Any(f => f.StartsWith('"')), $"links: operands in {sample}");
        }

        if (ReferencesOf(Path.Combine("step7", "stl300")) is var (step7, _))
        {
            var networks = step7.Children[0].Children[1].Children.Select(n => n.Tag).OfType<OpenPEData.Projects.Step7.Step7Block>().Where(b => b.Name is "OB1" or "FB1" or "FB2").SelectMany(b => b.Networks);
            var found = new HashSet<string>();
            foreach (var network in networks)
                if (OpenPEData.Projects.Step7.Step7Diagram.Draw(network, OpenPEData.Projects.Step7.Step7DiagramKind.Ladder) is { } drawing && ScenePainter.Element(drawing, new CodeLanguage(Step7: true)) is IObjectLinks links)
                    for (double y = 2; y < drawing.Height; y += 4)
                        for (double x = 2; x < drawing.Width; x += 8)
                            if (links.LinkAt(new Point(x, y)) is { } link) found.Add(link.Text);
            Eq(true, found.Contains("#Start") && found.Contains("#Running"), "links: operands of a STEP 7 network as LAD");
            Eq("FB 1", ObjectLinks.At([new("FB 1", new Rect(10, 10, 40, 12))], new Point(20, 15), new CodeLanguage(Step7: true))?.Name.Text, "links: call in a STEP 7 drawing");
        }

        static IEnumerable<IObjectLinks> Diagrams(DependencyObject at) => at is IObjectLinks links ? [links]
            : Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(at)).SelectMany(i => Diagrams(System.Windows.Media.VisualTreeHelper.GetChild(at, i)));
    }

    [STAThread]
    public static int Main()
    {
        var saved = ScreenRenderer.RuntimeVisibility;
        try
        {
            foreach (var runtime in new[] { false, true })
            {
                ScreenRenderer.RuntimeVisibility = runtime;
                DarkerLighterKeepAlpha(runtime ? "runtime" : "editor");
                TrendControls(runtime ? "runtime" : "editor");
            }
        }
        finally
        {
            ScreenRenderer.RuntimeVisibility = saved;
        }
        EnumArithmetic();
        UpdaterReleases();
        ClassicRenderCompare();
        AnalysisLists();
        HmiRendererApi();
        ParameterSetNodes();
        OnlineNodes();
        SourceSelection();
        Unreachable();
        Step7Nodes();
        Step7HardwareNodes();
        OnlineDiagrams();
        OnlineConfiguration();
        CompiledConfiguration();
        Properties();
        ProgramTexts();
        CrossReferenceRows();
        OnlineCrossReferences();
        DiagramLinks();
        ChangelogEntries();
        Console.WriteLine($"OpenPEData viewer tests: {_checks - Failures.Count}/{_checks} checks passed");
        foreach (var f in Failures) Console.WriteLine("  FAIL " + f);
        return Failures.Count == 0 ? 0 : 1;
    }
}
