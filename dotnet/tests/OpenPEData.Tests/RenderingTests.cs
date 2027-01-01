using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using OpenPEData.Projects.Tia.Rendering;
using OpenPEData.Projects.Tia.Rendering.Imaging;
using OpenPEData.Graphics;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Tests;

/// <summary>Drawing of screens and faceplate types (<see cref="HmiRenderer"/>): the SVG documents, the tree of the
/// screen items and the drawing itself. Runs without a display and on every platform.</summary>
public static class RenderingTests
{
    static string Sample(string name) => Path.Combine(Program.Root, "samples", name);

    static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    /// <summary>Sample 174: list of the screens, the SVG document of a screen, the item tree, hit test, scale and
    /// errors.</summary>
    [Test]
    public static void ScreenAsSvgAndElements()
    {
        var c = new Check("screen of sample 174 as SVG and as elements");
        using var project = TiaProject.Open(Sample("174_hmi_scripts.zap21"));
        var r = new HmiRenderer(project);
        c.Eq("HMI_1/Screen_1", string.Join(",", r.Screens().Select(s => s.Hmi + "/" + s.Screen)), "screens");
        var image = r.RenderScreen("HMI_1", "Screen_1");
        c.Eq("800x480", $"{image.Width}x{image.Height}", "size");
        c.Eq(0, image.NotRendered.Count, "every item drawn");
        var doc = XDocument.Parse(image.Svg);
        c.Eq("svg 800 480 0 0 800 480", $"{doc.Root!.Name.LocalName} {(string?)doc.Root.Attribute("width")} {(string?)doc.Root.Attribute("height")} {(string?)doc.Root.Attribute("viewBox")}", "SVG root");
        var named = doc.Descendants(Svg + "g").Select(g => (string?)g.Attribute("data-name")).Where(n => n != null).ToList();
        c.True(named.Contains("Rectangle_1") && named.Contains("Button_1"), "items carry their name");
        c.True(doc.Descendants(Svg + "text").Any(t => t.Value == "Text"), "button text is text");

        var screen = r.LoadScreen("HMI_1", "Screen_1");
        c.Eq("Screen_1 800x480", $"{screen.Name} {screen.Width}x{screen.Height}", "screen element");
        c.Eq(string.Join(",", named), string.Join(",", screen.Descendants().Select(i => i.Name)), "elements in drawing order");
        var button = screen.Descendants().First(i => i.Name == "Button_1");
        c.Eq("HmiButton", button.Type, "item type");
        c.True(button.Visual is { Name: "Button_1", Area: not null }, "item has its part of the drawing");
        c.True(ReferenceEquals(button.Visual, screen.Drawing.HitTest(60, 160)), "hit test finds the button");
        c.Eq(null, screen.Drawing.HitTest(790, 470), "hit test beside the items");
        c.Eq(image.Svg, screen.Drawing.ToSvg(), "the SVG is the drawing of the screen element");

        var big = r.RenderScreen(null, "Screen_1", new ImageOptions { Scale = 2 });
        c.Eq("1600x960", $"{big.Width}x{big.Height}", "scale 2");
        c.Eq("0 0 800 480", (string?)XDocument.Parse(big.Svg).Root!.Attribute("viewBox"), "scale keeps the units");
        try
        {
            r.RenderScreen("HMI_1", "NoSuchScreen");
            c.Fail("unknown screen: no exception");
        }
        catch (KeyNotFoundException) { }
        var file = Path.Combine(Path.GetTempPath(), $"opd-render-{Environment.ProcessId}.svg");
        image.Save(file);
        c.Eq(image.Svg, File.ReadAllText(file), "saved file");
        File.Delete(file);
        c.Done();
    }

    /// <summary>Every screen (editor view and runtime visibility) and every faceplate type of WinCC Unified and WinCC
    /// Classic samples is drawn as a well-formed SVG document with unique ids.</summary>
    [Test]
    public static void SamplesAsWellFormedSvg()
    {
        var c = new Check("screens and faceplate types of samples as SVG");
        var images = 0;
        foreach (var sample in new[] { "165_hmi_item_defaults.zap21", "172_hmi_bar_segmented.zap21", "F01_hmi_allobjects.zap21", "F40_fp_type_scripts.zap21", "C01_classic_hmi.zap21", "C05_classic_hmi_graphics.zap21" })
        {
            if (!File.Exists(Sample(sample)))
            {
                c.Fail(sample + " not found");
                continue;
            }
            using var project = TiaProject.Open(Sample(sample));
            var r = new HmiRenderer(project);
            void One(string what, Func<RenderedImage> draw)
            {
                try
                {
                    var image = draw();
                    var doc = XDocument.Parse(image.Svg);
                    c.True(image.Width > 0, what + " size");
                    var ids = doc.Descendants().Select(e => (string?)e.Attribute("id")).Where(i => i != null).ToList();
                    c.Eq(ids.Count, ids.Distinct().Count(), what + " unique ids");
                    images++;
                }
                catch (Exception e)
                {
                    c.Fail($"{what}: {e.GetType().Name}: {e.Message}");
                }
            }
            foreach (var s in r.Screens())
            {
                One($"{sample} {s.Hmi}/{s.Screen}", () => r.RenderScreen(s.Hmi, s.Screen));
                One($"{sample} {s.Hmi}/{s.Screen} runtime", () => r.RenderScreen(s.Hmi, s.Screen, new ImageOptions { RuntimeVisibility = true, InScreenWindow = true }));
            }
            foreach (var f in r.Faceplates())
                One($"{sample} faceplate {f.Type} {f.Version}", () => r.RenderFaceplate(f.Type, f.Version));
        }
        c.True(images > 100, $"images drawn: {images}");
        c.Done();
    }

    /// <summary>Check boxes and option buttons take their colour from the template of the style, not from the BackColor of
    /// the group; the group shows all its entries.</summary>
    [Test]
    public static void SelectorsInTheColourOfTheStyle()
    {
        var c = new Check("check boxes and option buttons in the colour of the style");
        using var project = TiaProject.Open(Sample("F01_hmi_allobjects.zap21"));
        var r = new HmiRenderer(project);
        var screen = r.Screens().First(s => s.Screen == "FP_Elements");
        var doc = XDocument.Parse(r.RenderScreen(screen.Hmi, screen.Screen).Svg);
        foreach (var (name, back) in new[] { ("E_CheckBox1", "#FFFFCC"), ("E_Radio1", "#CCFFFF") })
        {
            var item = doc.Descendants(Svg + "g").Single(g => (string?)g.Attribute("data-name") == name);
            var fills = item.Descendants(Svg + "path").Select(p => (string?)p.Attribute("fill") ?? "").ToList();
            c.True(fills.Contains(back), name + " background");
            var selectors = fills.Where(f => f.StartsWith("url(#", StringComparison.Ordinal)).Select(f => f[5..^1]).ToHashSet();
            c.Eq("#F2F4FF #919299", string.Join(" ", doc.Descendants(Svg + "linearGradient").Where(g => selectors.Contains((string)g.Attribute("id")!))
                .SelectMany(g => g.Elements(Svg + "stop")).Select(s => (string?)s.Attribute("stop-color"))), name + " selectors");
        }
        c.True(doc.Descendants(Svg + "text").Any(t => t.Value == "F01 Check 4"), "last entry of the check box group");
        c.Done();
    }

    /// <summary>The look of the runtime of V21.1 belongs to the style (the version in its name): sample F01 with the name of
    /// its style changed. Columns and tool bars of the controls, scale of a gauge, and controls of every size.</summary>
    [Test]
    public static void StyleOfV211()
    {
        var c = new Check("screens in the style of V21.1");
        foreach (var (name, expected) in new[] { ("ExtendedStyleV2110", true), ("ExtendedStyleV2200", true), ("ExtendedStyleV2100", false), ("ExtendedStyleV20", false), ("Vario", false) })
            c.Eq(expected, TemplateRenderer.IsV211(new JsonObject { ["name"] = name }), name);
        c.Eq(false, TemplateRenderer.IsV211(null), "no style");

        using var project = TiaProject.Open(Sample("F01_hmi_allobjects.zap21"));
        var structure = project.GetStructure();
        var hmi = structure["project"]!["devices"]!.AsArray().SelectMany(d => d?["hmi"] as JsonArray ?? []).OfType<JsonObject>()
            .First(h => h["screens"]!.AsArray().Any(s => (string?)s!["name"] == "FP_Controls"));
        JsonObject[] Items(string screen) => [.. hmi["screens"]!.AsArray().Single(s => (string?)s!["name"] == screen)!["items"]!.AsArray().OfType<JsonObject>()];
        var web = Items("FP_Controls").Single(i => (string?)i["name"] == "C_Web1");
        c.Eq("https://example.invalid/f01", (string?)web["properties"]?["Url"], "address of the web control");

        List<string> Texts(string screen, string item) =>
            [.. XDocument.Parse(new HmiRenderer(structure).RenderScreen((string?)hmi["name"], screen).Svg).Descendants(Svg + "g")
                .Single(g => (string?)g.Attribute("data-name") == item).Descendants(Svg + "text").Select(t => t.Value)];
        var alarms = (string?)Items("FP_Controls").First(i => (string?)i["type"] == "HmiAlarmControl")["name"] ?? "";
        c.True(!Texts("FP_Controls", alarms).Contains("Alarm class"), "V21: no default columns");
        hmi["style"]!["name"] = "ExtendedStyleV2110";
        c.True(Texts("FP_Controls", alarms).Contains("Alarm class"), "V21.1: default columns");
        c.True(Texts("FP_Controls", "C_Web1").Contains("https://example.invalid/f01"), "V21.1: address in the tool bar");

        // every control at every size: nothing fails, nothing is left out
        foreach (var (w, h) in new[] { (1, 1), (10, 200), (30, 30), (90, 110), (190, 120), (320, 150), (690, 290), (1400, 900) })
        {
            foreach (var item in Items("FP_Controls").Where(i => i["properties"]?["Width"] != null))
                (item["properties"]!["Width"], item["properties"]!["Height"]) = (w, h);
            try
            {
                var image = new HmiRenderer(structure).RenderScreen((string?)hmi["name"], "FP_Controls");
                c.Eq(0, image.NotRendered.Count, $"{w} x {h}: every control drawn");
                c.True(!image.Svg.Contains("NaN", StringComparison.Ordinal) && !image.Svg.Contains(double.PositiveInfinity.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), $"{w} x {h}: numbers");
            }
            catch (InvalidOperationException e)
            {
                c.Fail($"{w} x {h}: {e.Message}");
            }
        }
        c.Done();
    }

    /// <summary>A drawing built by hand: SVG output of paths, gradients, clips, text and images; hit test through a
    /// transform.</summary>
    [Test]
    public static void SceneToSvg()
    {
        var c = new Check("scene drawing as SVG");
        var png = ImageCodecs.EncodePng(2, 1, [255, 0, 0, 255, 0, 0, 255, 128]);
        var item = new SceneGroup
        {
            Name = "Item<1>", Title = "Item\n1", Area = new SceneRect(0, 0, 40, 20), Transform = Matrix2D.Translate(10, 5).Then(Matrix2D.Scale(2, 2)),
            Children =
            [
                new ScenePath("M0 0H40V20H0Z")
                {
                    Fill = new LinearGradientPaint(0, 0, 0, 1) { Stops = [new GradientStop(0, new ArgbColor(255, 255, 255, 255)), new GradientStop(1, new ArgbColor(128, 0, 0, 255))] },
                    Stroke = new Stroke(new SolidPaint(new ArgbColor(255, 0, 0, 0)), 1),
                },
                new SceneText("a & b", 20, 14, new SceneFont("Arial", 10)) { Anchor = TextAnchor.Middle },
                new SceneImage(png, "image/png", 0, 0, 4, 2),
            ],
        };
        var drawing = new SceneDrawing(100, 50, new SceneGroup { Children = [item], Clip = "M0 0H100V50H0Z" });
        var doc = XDocument.Parse(drawing.ToSvg(1.5));
        c.Eq("150 75 0 0 100 50", $"{(string?)doc.Root!.Attribute("width")} {(string?)doc.Root.Attribute("height")} {(string?)doc.Root.Attribute("viewBox")}", "root");
        var g = doc.Descendants(Svg + "g").Single(x => (string?)x.Attribute("data-name") == "Item<1>");
        c.Eq("Item\n1", g.Element(Svg + "title")?.Value, "title");
        c.Eq("matrix(2 0 0 2 20 10)", (string?)g.Attribute("transform"), "transform");
        var gradient = doc.Descendants(Svg + "linearGradient").Single();
        c.Eq($"url(#{(string?)gradient.Attribute("id")})", (string?)g.Element(Svg + "path")?.Attribute("fill"), "gradient fill");
        c.Eq("0.502", (string?)gradient.Elements(Svg + "stop").Last().Attribute("stop-opacity"), "stop opacity");
        c.Eq("a & b|middle|Arial", $"{g.Element(Svg + "text")?.Value}|{(string?)g.Element(Svg + "text")?.Attribute("text-anchor")}|{((string?)g.Element(Svg + "text")?.Attribute("font-family"))?.Split(',')[0].Trim('\'')}", "text");
        c.True(((string?)g.Element(Svg + "image")?.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href") ?? "").StartsWith("data:image/png;base64,iVBOR", StringComparison.Ordinal), "image embedded");
        c.Eq(1, doc.Descendants(Svg + "clipPath").Count(), "clip path");
        c.True(ReferenceEquals(item, drawing.HitTest(20, 10)) && ReferenceEquals(item, drawing.HitTest(89, 44)), "hit inside the scaled item");
        c.True(drawing.HitTest(19, 10) == null && drawing.HitTest(50, 9) == null && drawing.HitTest(200, 10) == null, "no hit outside");
        c.Done();
    }

    /// <summary>Image files: PNG written and read back, BMP and GIF read, sizes of the formats that are only embedded.</summary>
    [Test]
    public static void ImageFiles()
    {
        var c = new Check("image files");
        byte[] bgra = [0, 0, 255, 255, 0, 255, 0, 128, 255, 0, 0, 0, 10, 20, 30, 255, 1, 2, 3, 4, 250, 251, 252, 253];
        var png = ImageCodecs.EncodePng(3, 2, bgra);
        c.Eq("image/png", ImageCodecs.MediaType(png), "media type of PNG");
        c.Eq((3, 2), ImageCodecs.Size(png), "size of PNG");
        var back = ImageCodecs.Decode(png);
        c.True(back is { Width: 3, Height: 2 } && back.Value.Bgra.AsSpan().SequenceEqual(bgra), "PNG round trip");
        // 2 x 2 BMP, 24 bit, bottom-up: blue, green / red, white
        byte[] bmp =
        [
            0x42, 0x4D, 70, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 1, 0, 24, 0, 0, 0, 0, 0, 16, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 255, 255, 255, 255, 0, 0,
            255, 0, 0, 0, 255, 0, 0, 0,
        ];
        c.Eq("image/bmp", ImageCodecs.MediaType(bmp), "media type of BMP");
        var b = ImageCodecs.Decode(bmp);
        c.True(b is { Width: 2, Height: 2 } && b.Value.Bgra.AsSpan().SequenceEqual<byte>([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]), "BMP pixels");
        // 1 x 1 GIF, one red pixel
        byte[] gif =
        [
            0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 1, 0, 1, 0, 0x80, 0, 0, 255, 0, 0, 0, 0, 0,
            0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0, 0x3B,
        ];
        c.Eq("image/gif", ImageCodecs.MediaType(gif), "media type of GIF");
        var g = ImageCodecs.Decode(gif);
        c.True(g is { Width: 1, Height: 1 } && g.Value.Bgra.AsSpan().SequenceEqual<byte>([0, 0, 255, 255]), "GIF pixel");
        c.Eq(null, ImageCodecs.MediaType([1, 2, 3, 4, 5, 6, 7, 8]), "unknown file");
        c.Done();
    }
}
