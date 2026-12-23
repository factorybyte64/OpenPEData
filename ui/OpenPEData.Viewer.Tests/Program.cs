using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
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
        Eq(true, tree.ApplyFilter("fb2") && blocks.Children[2].IsVisible && !blocks.Children[0].IsVisible, "STEP 7: search filter");

        string Tabs(TreeNode n) => string.Join("|", Step7Views.Tabs(n).Select(t => t.Header));
        Eq("Properties|S7 programs (1)", Tabs(tree), "STEP 7: tabs of the project");
        Eq("Blocks (30)", Tabs(blocks), "STEP 7: tabs of the block folder");
        Eq(true, Step7Views.BlockRows((OpenPEData.Projects.Step7.Step7Program)blocks.Tag!).All(r => Step7Views.Target(blocks, r["Block"]!)?.Name == r["Block"]),
            "STEP 7: every row of the block list opens its block");
        Eq("Networks (7)|Interface|Properties|Declaration", Tabs(blocks.Children[2]), "STEP 7: tabs of a function block");
        Eq("Sequencer (6)|Networks (17)|Interface|Properties|Declaration", Tabs(blocks.Children.First(c => c.Name == "FB10")), "STEP 7: tabs of a block written in S7-GRAPH");
        Eq("SCL|Networks (1)|Interface|Properties|Declaration", Tabs(blocks.Children.First(c => c.Name == "FC20")), "STEP 7: tabs of a block written in SCL");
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
        Eq("IN|Start|BOOL||Start button", string.Join("|", Step7Views.InterfaceRows(fb1)[0].Values), "STEP 7: interface row");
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
    static void OnlineNodes()
    {
        var blocks = new List<OpenPEData.Online.S7CommPlus.OnlineBlock>
        {
            new("OB", 1, "Main", null), new("FB", 1, "FB_Motor", "Motor control"), new("DB", 1, "DB_Data", null),
        };
        var online = MainWindow.BuildOnlineNode("192.168.0.1", blocks);
        Eq("Online", online.Name, "online: root name");
        Eq("192.168.0.1", online.Suffix, "online: address after the name");
        Eq("Status|Program blocks|PLC tags|Diagnostic buffer", string.Join("|", online.Children.Select(c => c.Name)), "online: children");
        var folder = online.Children[1];
        Eq("3", folder.Suffix, "online: block count");
        Eq("Main OB1|FB_Motor FB1|DB_Data DB1", string.Join("|", folder.Children.Select(c => c.Name + " " + c.Suffix)), "online: blocks");
        Eq(true, folder.Children.All(c => c.Kind == NodeKind.OnlineBlock && c.Tag is OpenPEData.Online.S7CommPlus.OnlineBlock), "online: block nodes");
        Eq(true, online.Children.Concat(folder.Children).Append(online).All(c => MainWindow.IsOnline(c.Kind)), "online: kinds");
        Eq(false, MainWindow.IsOnline(NodeKind.Block), "online: a project block is not an online node");
        Eq(true, online.ApplyFilter("motor") && folder.Children[1].IsVisible && !folder.Children[0].IsVisible, "online: search filter");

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
        var diag = OnlineViews.DiagnosticRows([new(1, new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc), 0x400E, true, "Info", "CPU info:\n  WARM RESTART", [])]);
        Eq("1|2026-01-02 03:04:05.678|16#400E|incoming|Info|CPU info: WARM RESTART|", string.Join("|", diag[0].Values), "online: diagnostic row");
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
        // SCL statements and STL lines as rows with values
        var scl = new NetworkDiagrams(new(block, [new(1, "SCL", "<Network Lang=\"SCL\" />"), new(2, "STL", "<Network Lang=\"STL\" />")], operands));
        scl.Show(
        [
            new(1, "SCL", true, []) { Statements = [new("#sum := #a + #b;", 0, true, null, [new("#a", "3"), new("#b", "4")], new("#sum", "7")), new("IF #sum > 5 THEN", 0, true, true, [new("#sum", "7")], null)] },
            new(2, "STL", true, [new("1", "A", "A %M10.3", null, true, [new("operand", "%M10.3", "TRUE")])]),
        ]);
        Eq(true, scl.List.Children[1] is StackPanel { Children.Count: 2 }, "online status: SCL statements as rows");
        Eq(true, scl.List.Children[3] is StackPanel { Children.Count: 1 }, "online status: STL lines as rows");
        // a network keeps its size while monitoring, also in a sample that has no values for it
        static double BodyHeight(NetworkDiagrams d, int child)
        {
            var body = (FrameworkElement)d.List.Children[child];
            body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return body.DesiredSize.Height;
        }
        double withValues = BodyHeight(scl, 1);
        scl.Show([new(1, "SCL", false, []), new(2, "STL", false, [])]);
        Eq(withValues, BodyHeight(scl, 1), "online status: height kept without values");
        scl.Show(null);
        Eq(true, BodyHeight(scl, 1) < withValues, "online status: plain structure after monitoring");
        scl.ShowGraph([new(1, "Init", true, true, 1200, 1200, [new("N", "#valve", "TRUE", null)], [], [], "T1")], [new(1, "Trans1", true, false, [], "S2")]);
        Eq(true, scl.Scroller.Content is StackPanel { Children.Count: 4 }, "online status: GRAPH steps and transitions");
        scl.Show(null);
        Eq(true, ReferenceEquals(scl.Scroller.Content, scl.List), "online status: back to the networks");
        // assessment of a block: dot in the tree, rows of the tab
        var verified = new OpenPEData.Online.S7CommPlus.BlockMonitorAssessment(block, OpenPEData.Online.S7CommPlus.BlockMonitorVerdict.DebugInfo, "from the debug information", 3, true, false);
        var refused = new OpenPEData.Online.S7CommPlus.BlockMonitorAssessment(block, OpenPEData.Online.S7CommPlus.BlockMonitorVerdict.Refused, "firmware not supported", 0, false, false);
        var dot = new TreeNode("Main", NodeKind.OnlineBlock) { Tag = block };
        Eq(true, dot.Badge == null, "online assessment: no dot before the assessment");
        MainWindow.MarkBlock(dot, verified);
        Eq("Program status: from debug information\nfrom the debug information", dot.BadgeTip, "online assessment: tip");
        MainWindow.MarkBlock(dot, refused);
        Eq("No program status: not available\nfirmware not supported", dot.BadgeTip, "online assessment: tip of a refused block");
        Eq(true, verified.CanMonitor && !refused.CanMonitor, "online assessment: can monitor");
        Eq("Verdict=from debug information|Networks=3", string.Join("|", OnlineViews.AssessmentRows(verified).Where(r => r[0] is "Verdict" or "Networks").Select(r => r[0] + "=" + r[1])), "online assessment: rows");
        Eq("Firmware=not verified", string.Join("|", OnlineViews.RuleRows(new(false, "x", false, [new("Firmware", "not verified", true)])).Select(r => r[0] + "=" + r[1])), "online rules: rows");
        // diagnostics: alarms, hardware tree, ports
        var module = new OpenPEData.Online.S7CommPlus.OnlineModule("Station", null, false, "", null, null, null,
            [new("CPU", 5, true, "fault; IO state: bad", "6ES7 000", "S1", "V1.0", [])]);
        Eq("Station||   CPU|fault; IO state: bad", string.Join("|", OnlineViews.ModuleRows(new("root", null, false, "", null, null, null, [module])).Select(r => r["Name"] + "|" + r["State"])), "online hardware: rows");
        Eq("16#3955", OnlineViews.AlarmRows([new(1, null, "text", "source", "", 0x3955, 2)])[0]["Event"], "online alarms: event");
        Eq("up", OnlineViews.PortRows(new("plc", "00", "1.2.3.4", "255.0.0.0", "1.2.3.1", [new("port-001", true, "TP", ["sw / port-002"])]))[0]["Link"], "online PROFINET: port");
        // block files: nodes by type and number, with the dot of the assessment
        var files = MainWindow.BuildBlockFilesNode(@"C:\data\blocks",
        [
            new(@"C:\data\blocks\FC2", new(new("FC", 2, "Logic", null), [], operands), refused),
            new(@"C:\data\blocks\OB1", new(new("OB", 1, "", null), [], operands), verified),
        ]);
        Eq("blocks|OB1 [OB1]|Logic [FC2]", files.Suffix + "|" + string.Join("|", files.Children.Select(n => n.Display)), "block files: nodes");
        Eq("True|False", string.Join("|", files.Children.Select(n => n.Badge != null)), "block files: dot only with an assessment");
        double before = ZoomScrollViewer.Factor;
        ZoomScrollViewer.Step(1);
        Eq(1.1, ZoomScrollViewer.Factor, "online diagrams: zoom step");
        ZoomScrollViewer.Factor = before;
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
        OnlineNodes();
        Step7Nodes();
        Step7HardwareNodes();
        OnlineDiagrams();
        ChangelogEntries();
        Console.WriteLine($"OpenPEData viewer tests: {_checks - Failures.Count}/{_checks} checks passed");
        foreach (var f in Failures) Console.WriteLine("  FAIL " + f);
        return Failures.Count == 0 ? 0 : 1;
    }
}
