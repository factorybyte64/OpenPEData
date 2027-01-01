using System.Globalization;
using System.Text.Json.Nodes;

using OpenPEData.Projects.Tia.Rendering.Layout;

namespace OpenPEData.Projects.Tia.Rendering;

/// <summary>Controls with a window frame as the runtime of V21.1 draws them (Extended style): caption symbols, tool bar
/// with enabled, disabled and pressed buttons, status bar, columns of the tables, ruler of the trends. Measured in the
/// WinCC Unified runtime V21.1 (MTP700 simulation, 2026-12-30) with controls in their default configuration and without
/// data. Tool bar elements and columns the project configures itself are not read; the default ones are shown. All
/// symbols are drawings of our own that stand for the function.</summary>
internal static partial class ScreenRenderer
{
    /// <summary>State of a tool bar button at rest: N operable, D not operable (nothing to act on), P pressed.</summary>
    private sealed record ToolButton(string Symbol, char State = 'N');

    private static readonly Dictionary<string, ToolButton[]> ToolButtons = new()
    {
        ["HmiAlarmControl"] = [new("tableActive", 'P'), new("tableStored"), new("tableBoth"), new("statistics"),
            new("rowFirst", 'D'), new("rowPrevious", 'D'), new("rowNext", 'D'), new("rowLast", 'D'), new("ackOne", 'D'), new("ackAll", 'D'),
            new("resetRow", 'D'), new("scroll"), new("statisticsSetup", 'D'), new("windowSelect"), new("windowSort", 'D')],
        ["HmiTrendControl"] = [new("toFirst", 'D'), new("rewind", 'D'), new("hold"), new("fastForward", 'D'), new("toLast", 'D'),
            new("rulerMove", 'P'), new("zoomX"), new("zoomArea"), new("oneToOne", 'D'), new("timer")],
        ["HmiFunctionTrendControl"] = [new("hold"), new("zoomX"), new("zoomArea"), new("zoomY"), new("oneToOne", 'D'), new("rulerMove", 'P'), new("timer")],
        ["HmiTrendCompanion"] = [new("rulerMove", 'P'), new("exportFile")],
        ["HmiDetailedParameterControl"] = [new("newFile", 'D'), new("disk", 'D'), new("diskAs", 'D'), new("rename", 'D'), new("toDevice", 'D'),
            new("fromDevice", 'D'), new("trayIn", 'D'), new("trayOut", 'D'), new("undo", 'D'), new("bin", 'D')],
        ["HmiSystemDiagnosisControl"] = [new("house", 'D'), new("details", 'D'), new("arrowBack", 'D'), new("messages", 'D')],
        ["HmiMediaControl"] = [new("start", 'D'), new("hold", 'D'), new("halt", 'D'), new("fastForward", 'D'), new("rewind", 'D'), new("mute", 'D')],
        ["HmiWebControl"] = [new("house"), new("reload")],
        ["HmiProcessDiagnosisPlcCodeViewerControl"] = [new("networkPrevious", 'D'), new("networkNext", 'D'), new("magnify"), new("reduce"),
            new("networkHold"), new("networkView")],
    };

    private const string Grid4 = "M6,11 H26 V30 H6 Z M6,17 H26 M6,21.5 H26 M6,26 H26 M12.5,14 V30 M19.5,14 V30";
    private const string Lens = "M17,7 A8,8 0 1 1 16.99,7";
    private const string Handle = "M23.5,21.5 L31,29";

    /// <summary>Parts of a symbol in the box of a button (42 × 38): path data and line width, 0 = filled.</summary>
    private static readonly Dictionary<string, (string Data, double Line)[]> ButtonSymbols = new()
    {
        ["tableActive"] = [(Grid4, 1.4), ("M6,11 H26 V14 H6 Z M28.5,13 H38 L33.3,19 Z", 0), ("M26,7 C31,7 33.5,10 33.5,14", 2.6)],
        ["tableStored"] = [("M6,9 H26 V28 H6 Z M6,16 H26 M6,20 H26 M6,24 H26 M12.5,12 V28 M19.5,12 V28", 1.4), ("M6,9 H26 V12 H6 Z", 0), ("M29,22 H36 M29,26.5 H36 M29,31 H36", 3.4)],
        ["tableBoth"] = [(Grid4, 1.4), ("M6,11 H26 V14 H6 Z M28.5,12 H38 L33.3,18 Z", 0), ("M26,6 C31,6 33.5,9 33.5,13", 2.6), ("M29,22 H36 M29,26.5 H36 M29,31 H36", 3.4)],
        ["statistics"] = [("M9,22 H14 V31 H9 Z M18,16 H24 V31 H18 Z M28,25 H33 V31 H28 Z", 1.6), ("M21,6 L25,13 H17 Z", 0)],
        ["statisticsSetup"] = [("M9,22 H14 V31 H9 Z M18,16 H23 V28", 1.6), ("M20.5,6 L24.5,13 H16.5 Z M21,32 L23,26 L31,18 L35,22 L27,30 Z", 0)],
        ["rowFirst"] = [("M6,15 H27 V30 H6 Z M6,20 H27 M6,25 H27 M13,15 V30 M20,15 V30", 1.4), ("M6,8 H27 V13 H6 Z M33,8 L37,13 H34.5 V18 H31.5 V13 H29 Z", 0)],
        ["rowPrevious"] = [("M6,8 H27 M6,20 H27 V30 H6 Z M6,25 H27 M13,20 V30 M20,20 V30", 1.4), ("M6,12 H27 V17 H6 Z M33,12 L37,17 H34.5 V22 H31.5 V17 H29 Z", 0)],
        ["rowNext"] = [("M6,8 H27 V18 H6 Z M6,13 H27 M13,8 V18 M20,8 V18 M6,30 H27", 1.4), ("M6,21 H27 V26 H6 Z M33,26 L37,21 H34.5 V16 H31.5 V21 H29 Z", 0)],
        ["rowLast"] = [("M6,8 H27 V23 H6 Z M6,13 H27 M6,18 H27 M13,8 V23 M20,8 V23", 1.4), ("M6,25 H27 V30 H6 Z M33,30 L37,25 H34.5 V20 H31.5 V25 H29 Z", 0)],
        ["ackOne"] = [("M7,8 H28 M7,29 H20 M7,22 H20 M13,18 V29", 1.4), ("M7,12 H28 V18 H7 Z", 0), ("M20,25 L25,30 L35,19", 3)],
        ["ackAll"] = [("M7,9 H28 V19 M7,9 V29 H19 M7,16 H28 M7,22 H20 M14,12 V29 M21,12 V20", 1.4), ("M7,9 H28 V12 H7 Z", 0), ("M20,25 L25,30 L35,19", 3)],
        ["resetRow"] = [("M4,8 H26 M4,29 H15 M4,22 H15 M10,18 V29", 1.4), ("M4,12 H26 V17 H4 Z M29,25 H39 L34,19 Z", 0), ("M33,25 A7,7 0 1 1 30,20", 2.6)],
        ["scroll"] = [("M21,6 L29,15 H13 Z M21,32 L29,23 H13 Z", 0), ("M13,19 H29", 2.6)],
        ["windowSelect"] = [("M7,8 H35 V30 H7 Z", 2), ("M7,7 H35 V11 H7 Z", 0), ("M15,18 V15 H18 M24,15 H27 V18 M27,23 V26 H24 M18,26 H15 V23", 2.2)],
        ["windowSort"] = [("M7,8 H35 V30 H7 Z", 2), ("M7,7 H35 V11 H7 Z M25,13 L29,18 H26.5 V22 H23.5 V18 H21 Z M17,28 L21,23 H18.5 V19 H15.5 V23 H13 Z", 0)],
        ["toFirst"] = [("M14,10 H16.5 V28 H14 Z M27,10 V28 L17,19 Z", 0)],
        ["toLast"] = [("M25.5,10 H28 V28 H25.5 Z M15,10 V28 L25,19 Z", 0)],
        ["rewind"] = [("M20,11 V28 L10,19.5 Z M30,11 V28 L20,19.5 Z", 0)],
        ["fastForward"] = [("M12,11 V28 L22,19.5 Z M22,11 V28 L32,19.5 Z", 0)],
        ["hold"] = [("M13,11 H19 V28 H13 Z M23,11 H29 V28 H23 Z", 0)],
        ["start"] = [("M13,10 L30,19 L13,28 Z", 0)],
        ["halt"] = [("M13,11 H29 V28 H13 Z", 0)],
        ["mute"] = [("M5,14 H12 L22,5 V33 L12,24 H5 Z", 0), ("M26,14 L36,24 M36,14 L26,24", 1.4)],
        ["rulerMove"] = [("M21,7 V29", 6), ("M6,12 L11,7.5 V10.5 H15 V13.5 H11 V16.5 Z M37,24 L32,19.5 V22.5 H28 V25.5 H32 V28.5 Z", 0)],
        ["zoomX"] = [(Lens, 3), (Handle, 4.5), ("M11,15 L15,11.5 V14 H19 V11.5 L23,15 L19,18.5 V16 H15 V18.5 Z", 0)],
        ["zoomY"] = [(Lens, 3), (Handle, 4.5), ("M17,9 L20.5,13 H18 V17 H20.5 L17,21 L13.5,17 H16 V13 H13.5 Z", 0)],
        ["zoomArea"] = [(Lens, 3), (Handle, 4.5), ("M13.5,11.5 H20.5 V18.5 H13.5 Z", 1.8)],
        ["magnify"] = [("M23,6 A8.5,8.5 0 1 1 22.99,6", 2.6), ("M29,21 L36,28", 4.5), ("M7,27 H14 M10.5,23.5 V30.5", 2.4)],
        ["reduce"] = [("M23,6 A8.5,8.5 0 1 1 22.99,6", 2.6), ("M29,21 L36,28", 4.5), ("M7,27 H14", 2.4)],
        ["oneToOne"] = [("M11,9 H31 V29 H11 Z", 0)],
        ["timer"] = [("M20,13 A8.5,8.5 0 1 1 19.99,13", 1.8), ("M17,8 H23 V10.5 H17 Z M19,9 H21 V13 H19 Z M20,24 L18,17 H22 Z M27,10 L30,13 L28.5,14.5 L25.5,11.5 Z", 0)],
        ["exportFile"] = [("M9,7 H20 L26,13 V20 H22 V26 H26 V28 H9 Z M28,18 L37,23 L28,28 V25 H24 V21 H28 Z", 0)],
        ["newFile"] = [("M9,8 H19 L25,14 V17 L21,23 L22,28 H9 Z", 0), ("M30,17 V29 M24,23 H36 M26,19 L34,27 M34,19 L26,27", 1.6)],
        ["disk"] = [("M11,8 H29 L31,10 V29 H11 Z M15,8 V16 H27 V8 M15,29 V21 H27 V29", 2), ("M17,23 H21 V28 H17 Z", 0)],
        ["diskAs"] = [("M10,8 H26 L28,10 V26 H10 Z M14,8 V15 H24 V8 M14,26 V19 H24 V26", 2), ("M23,29 H26 V32 H23 Z M28,29 H31 V32 H28 Z M33,29 H36 V32 H33 Z", 0)],
        ["rename"] = [("M24,13 H7 V25 H24 M29,13 H34 V25 H29", 1.6), ("M11,19 H20", 3), ("M22,8 H31 M26.5,8 V30 M22,30 H31", 2.6)],
        ["toDevice"] = [("M8,18 H33 V30 H8 Z M21,16 L16,11 H19 V6 H23 V11 H26 Z", 0)],
        ["fromDevice"] = [("M8,18 H33 V30 H8 Z M21,6 L26,11 H23 V16 H19 V11 H16 Z", 0)],
        ["trayIn"] = [("M10,20 V29 H32 V20", 1.6), ("M21,23 L15.5,17 H19 V9 H23 V17 H26.5 Z", 0)],
        ["trayOut"] = [("M10,20 V29 H32 V20", 1.6), ("M21,8 L26.5,14 H23 V22 H19 V14 H15.5 Z", 0)],
        ["undo"] = [("M8,26 H27 A5,5 0 0 0 27,15 H20", 4), ("M21,8 V22 L13,15 Z", 0)],
        ["bin"] = [("M13,14 H29 V31 H13 Z M18,17 V28 M21,17 V28 M24,17 V28", 2), ("M11,10 H31 V13 H11 Z M17,7 H25 V10 H17 Z", 0)],
        ["house"] = [("M21,6 L33,18 H9 Z M12,20 H30 V30 H24 V23 H20 V30 H12 Z", 0)],
        ["details"] = [("M8,11 H33 M8,14.5 H33 M8,18 H33 M19,22 L25,28 L31,22", 1.4)],
        ["arrowBack"] = [("M5,19 L17,9 V15 H31 V23 H17 V29 Z M33,15 H36 V23 H33 Z", 0)],
        ["messages"] = [("M5,6 H27 V16 H13 V22 H5 Z M15,18 H38 V33 H15 Z", 0)],
        ["reload"] = [("M28,24 A9,9 0 1 1 27,13", 3), ("M31,8 V17 H22 Z", 0)],
        ["networkPrevious"] = [("M27,8 H37 V14 H27 Z M27,24 H37 V30 H27 Z M32,4 V8 M32,14 V24 M32,30 V34", 1.4), ("M7,24 C7,17 11,13 16,13", 3), ("M15,8 V18 L23,13 Z", 0)],
        ["networkNext"] = [("M27,8 H37 V14 H27 Z M27,24 H37 V30 H27 Z M32,4 V8 M32,14 V24 M32,30 V34", 1.4), ("M7,14 C7,21 11,25 16,25", 3), ("M15,20 V30 L23,25 Z", 0)],
        ["networkHold"] = [("M10,7 H20 V12 H10 Z M7,16 H23 V21 H7 Z M10,26 H20 V31 H10 Z M15,12 V16 M15,21 V26", 1.8), ("M25,19 H37 V25 L34,32 H28 L23,24 Z M26,12 H28 V20 H26 Z M30,10 H32 V20 H30 Z M34,12 H36 V20 H34 Z", 0)],
        ["networkView"] = [("M8,9 H17 V16 H8 Z M4,12.5 H8 M17,12.5 H20", 2), ("M9,30 L32,8", 1.8), ("M24,29 H38 M31,18 V29", 1.8)],
        ["alarmWindow"] = [("M8,10 H34 V29 H8 Z M21,16 L26,25 H16 Z", 2), ("M8,9 H34 V13 H8 Z", 0)],
    };

    private static LinearGradientBrush DarkerDown(Color c, double top, double bottom) => new(Darker(c, top), Darker(c, bottom), 90);

    private static Color Darker(Color c, double f) =>
        Color.FromRgb((byte)Math.Round(c.R * (1 - f)), (byte)Math.Round(c.G * (1 - f)), (byte)Math.Round(c.B * (1 - f)));

    private static void Place(Canvas c, FrameworkElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        c.Children.Add(e);
    }

    private static void Fill(Canvas c, double x, double y, double w, double h, Brush? fill)
    {
        if (w > 0 && h > 0) Place(c, new Layout.Shapes.Rectangle { Width = w, Height = h, Fill = fill }, x, y);
    }

    private static void Draw(Canvas c, string data, Brush? line, double width, Brush? fill = null) =>
        c.Children.Add(new Layout.Shapes.Path { Data = Geometry.Parse(data), Stroke = line, StrokeThickness = width, Fill = fill });

    /// <summary>Text with its middle at y, cut off at the width.</summary>
    private static void Put(Canvas c, string text, JsonObject? font, Brush fore, double x, double y, double width = double.PositiveInfinity)
    {
        if (width <= 0) return;
        var size = MeasureText(text, font);
        var tb = Label(text, font, fore);
        if (size.Width > width) tb.Clip = new RectangleGeometry(new Rect(0, 0, width, size.Height));
        Place(c, tb, x, y - size.Height / 2);
    }

    /// <summary>A copy of a font with another size or weight.</summary>
    private static JsonObject FontLike(JsonObject? font, double size, string weight = "Normal")
    {
        var f = font?.DeepClone() as JsonObject ?? new JsonObject();
        (f["Size"], f["Weight"]) = (size, weight);
        return f;
    }

    /// <summary>One tool bar button with its symbol.</summary>
    private static FrameworkElement ToolBarButton(string symbol, char state, double w, double h, Color back, Color border)
    {
        var box = new Canvas { Width = 42, Height = 38 };
        foreach (var (data, line) in ButtonSymbols[symbol])
            Draw(box, data, line > 0 ? Brushes.Black : null, line, line > 0 ? null : Brushes.Black);
        if (symbol == "rulerMove") Draw(box, "M21,9 V27", new SolidColorBrush(Darker(back, 0.2)), 2.2);
        if (symbol == "oneToOne") Put(box, "1:1", FontLike(null, 13, "Bold"), Brushes.White, 12, 19);
        return new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(border),
            Background = state == 'P' ? DarkerDown(back, 0.38, 0) : DarkerDown(back, 0, 0.4), Opacity = state == 'D' ? 0.5 : 1,
            Child = new Viewbox { Width = Math.Max(0, w - 2), Height = Math.Max(0, h - 2), Child = box },
        };
    }

    /// <summary>The tool bar of a control: buttons 10 px from the left, 4 px apart, cut off at the right edge.</summary>
    private static void ToolBarV211(Canvas c, JsonObject p, string type, double top)
    {
        var part = (p["ToolBar"] as JsonObject)?["Elements"]?["HmiControlBarButtonPart"] as JsonObject;
        double w = Num(part?["Width"]) ?? 42, h = Num(part?["Height"]) ?? 38, margin = Num(part?["Margin"]?["Top"]) ?? 16;
        var back = Brush(JsonValues.Str(part?["BackColor"]) ?? "0xFFF2F4FF") is SolidColorBrush b ? b.Color : Colors.White;
        var border = Brush(JsonValues.Str(part?["BorderColor"]) ?? "0xFF64646A") is SolidColorBrush f ? f.Color : Colors.Gray;
        var x = 10.0;
        foreach (var button in ToolButtons.GetValueOrDefault(type) ?? [])
        {
            Place(c, ToolBarButton(button.Symbol, button.State, w, h, back, border), x, top + margin);
            x += w + 4;
        }
        if (type != "HmiWebControl") return;
        var box = new Border { Width = 180, Height = h, CornerRadius = new CornerRadius(4), Background = Brushes.White, BorderBrush = Brushes.Black, BorderThickness = new Thickness(1) };
        Place(c, box, x, top + margin);
        var url = JsonValues.Str(p["Url"]) is { Length: > 0 } u ? u : "about:blank";
        var font = (p["ToolBar"] as JsonObject)?["Font"] as JsonObject;
        var width = MeasureText(url, font).Width;
        Put(c, url, font, Brushes.Black, x + Math.Max(8, (180 - width) / 2), top + margin + h / 2, 166);
    }

    /// <summary>Status bar: number of alarms, state of the connection.</summary>
    private static void StatusBarV211(Canvas c, JsonObject p, string type, double top)
    {
        var font = (p["StatusBar"] as JsonObject)?["Font"] as JsonObject;
        var grey = new SolidColorBrush(Color.FromRgb(0x91, 0x92, 0x99));
        if (type == "HmiAlarmControl") Put(c, "0", font, grey, 46, top + 18.5);
        if (type == "HmiDetailedParameterControl" && c.Width > 450)
            Put(c, "Parameter set type is not available.", font, grey, 224, top + 18.5);
        var connected = type is "HmiAlarmControl" or "HmiTrendCompanion" or "HmiProcessDiagnosisPlcCodeViewerControl";
        if (!connected && type is not ("HmiTrendControl" or "HmiFunctionTrendControl")) return;
        var screens = new Canvas { Width = 36, Height = 30 };
        foreach (var (x, y) in new[] { (15.0, 0.0), (0.0, 10.0) })
        {
            string At(double dx, double dy) => Fmt(x + dx) + "," + Fmt(y + dy);
            Draw(screens, $"M {At(1, 1)} H {Fmt(x + 18)} V {Fmt(y + 13)} H {Fmt(x + 1)} Z", Brushes.Black, 1.4, new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xEB)));
            Draw(screens, $"M {At(9.5, 13)} V {Fmt(y + 17)} M {At(4, 17)} H {Fmt(x + 15)}", Brushes.Black, 1.8);
            Draw(screens, connected ? $"M {At(5.5, 7)} L {At(8.5, 10)} L {At(14, 4)}" : $"M {At(6, 3.8)} L {At(13, 10.2)} M {At(13, 3.8)} L {At(6, 10.2)}", Brushes.Black, 2.2);
        }
        Place(c, screens, type == "HmiAlarmControl" ? 97 : 13, top + 4);
    }

    /// <summary>Symbols of the caption: maximise and close; the process diagnosis controls show a missing connection.</summary>
    private static void CaptionV211(Canvas c, string type, string flags, double w, Brush fore)
    {
        if (flags.Contains("CanMaximize"))
            Draw(c, $"M {Fmt(w - 54)},9.5 H {Fmt(w - 41)} M {Fmt(w - 53.5)},11.5 H {Fmt(w - 41.5)} V 21.5 H {Fmt(w - 53.5)} Z", fore, 1);
        if (flags.Contains("CanClose"))
            Draw(c, $"M {Fmt(w - 27)},9 L {Fmt(w - 15)},21 M {Fmt(w - 15)},9 L {Fmt(w - 27)},21", fore, 1);
        if (type is not ("HmiProcessDiagnosisOverviewControl" or "HmiProcessDiagnosisGraphOverviewControl")) return;
        Draw(c, "M 9,17 V 13 H 22 V 10", new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x60)), 1.2);
        Draw(c, "M 16.5,4.5 H 24.5 V 10.5 H 16.5 Z", new SolidColorBrush(Color.FromRgb(0x50, 0x60, 0x80)), 1, new SolidColorBrush(Color.FromRgb(0xD8, 0xE4, 0xFA)));
        Fill(c, 5, 15, 8, 9, new SolidColorBrush(Color.FromRgb(0xE3, 0x1B, 0x23)));
        Draw(c, "M 7,17.5 L 11,21.5 M 11,17.5 L 7,21.5", Brushes.White, 1.5);
    }

    /// <summary>Default columns of the table of a control: heading and width.</summary>
    private static readonly Dictionary<string, (string Title, double Width)[]> DefaultColumns = new()
    {
        ["HmiAlarmControl"] = [("Alarm class", 120), ("Origin", 120), ("Area", 120), ("Alarm text", 120), ("Modification Time", 130), ("Raise time", 100), ("Status text", 150)],
        ["HmiTrendCompanion"] = [("Name", 150), ("Y value", 150), ("X value or time stamp", 150)],
        ["HmiProcessDiagnosisCriteriaAnalysisControl"] = [("Symbol name", 200), ("Address", 125), ("Value", 100), ("Comment", 175)],
    };

    /// <summary>Headings and lines of the default columns over a table that starts at x; a scroll bar when they do not fit.</summary>
    private static void TableColumns(Canvas c, JsonObject view, string type, double x, double w, double top, double bottom, double rowHeight, double line)
    {
        if (!DefaultColumns.TryGetValue(type, out var columns)) return;
        var header = view["HeaderSettings"] as JsonObject;
        var font = (header?["Font"] ?? view["Font"]) as JsonObject;
        var fore = Brush(JsonValues.Str(header?["HeaderForeColor"])) ?? Brushes.Black;
        var headLine = Brush(JsonValues.Str(header?["HeaderGridLineColor"]));
        var gridLine = Brush(JsonValues.Str(view["GridLineColor"]));
        var right = x;
        foreach (var (title, width) in columns)
        {
            Put(c, title, font, fore, right + 14, top + (rowHeight + line) / 2 - 0.5, Math.Min(width - 16, w - right - 16));
            right += width;
            if (right >= w) break;
            Fill(c, right - line, top, line, Math.Min(rowHeight, bottom - top), headLine);
            Fill(c, right - line, top + rowHeight + line, line, bottom - line - (top + rowHeight + line), gridLine);
        }
        Fill(c, w - line, top, line, Math.Min(rowHeight, bottom - top), headLine);
        var total = columns.Sum(k => k.Width);
        if (type != "HmiAlarmControl" || total <= w - x || bottom - top < rowHeight + 16) return;
        var length = (w - x - 18) * (w - x) / total;
        Place(c, new Border { Width = length, Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromRgb(0x7C, 0x7D, 0x85)) }, x + 9, bottom - 7);
    }

    /// <summary>The ruler in the middle of a trend area with its reading.</summary>
    private static void RulerV211(Canvas c, JsonObject area, bool function, JsonObject? axis, double left, double right, double top, double bottom)
    {
        if (axis == null || bottom - top < 20) return;
        var color = Brush(JsonValues.Str(area["Ruler"]?["Color"])) ?? Brushes.DimGray;
        double x = Math.Round((left + right) / 2), y = Math.Round((top + bottom) / 2);
        var font = axis["LabelFont"] as JsonObject;
        Line(c, x, x, top, bottom, color);
        if (!function)
        {
            var span = TimeRange(axis);
            var time = DateTime.Today - span / 2;
            var us = CultureInfo.GetCultureInfo("en-US");
            Bubble(c, time.ToString("M/d/yyyy", us) + "\n" + time.ToString(span.TotalSeconds < 3 ? "h:mm:ss.fff tt" : "h:mm:ss tt", us), font, x, top + 1, 16);
            return;
        }
        Line(c, left, right, y, null, color);
        string Middle(JsonObject a) => Math.Round(((Num(a["BeginValue"]) ?? 0) + (Num(a["EndValue"]) ?? 100)) / 2, 3).ToString(CultureInfo.InvariantCulture);
        Bubble(c, Middle(axis), font, x, top + 1, 10);
        if ((Parts(area, "LeftValueAxes").FirstOrDefault(Visible) ?? Parts(area, "RightValueAxes").FirstOrDefault(Visible)) is not { } value) return;
        var turned = new Canvas { Width = 0, Height = 0, RenderTransform = new RotateTransform(-90, 0, 0) };
        Bubble(turned, Middle(value), value["LabelFont"] as JsonObject, 0, -27, 10, pointer: false);
        Place(c, turned, right, y);
    }

    /// <summary>Reading of a ruler: a light rounded frame, dark inside, with a pointer down to the line.</summary>
    private static void Bubble(Canvas c, string text, JsonObject? font, double x, double y, double margin, bool pointer = true)
    {
        var size = MeasureText(text, font);
        double w = Math.Round(size.Width) + 30, h = Math.Round(size.Height) + margin;
        var frame = Color.FromRgb(0xF2, 0xF4, 0xFF);
        if (pointer) Draw(c, $"M {Fmt(x - 5)},{Fmt(y + h - 1)} H {Fmt(x + 5)} L {Fmt(x)},{Fmt(y + h + 5)} Z", null, 0, new SolidColorBrush(Darker(frame, 0.4)));
        Place(c, new Border { Width = w, Height = h, CornerRadius = new CornerRadius(h / 2), Background = DarkerDown(frame, 0, 0.4), BorderBrush = new SolidColorBrush(Color.FromRgb(0x64, 0x64, 0x6A)), BorderThickness = new Thickness(1) }, x - w / 2, y);
        double iw = w - 11, ih = h - 11;
        if (margin < 12) (iw, ih) = (w - 9, h - 9);
        Place(c, new Border { Width = iw, Height = ih, CornerRadius = new CornerRadius(ih / 2), Background = new LinearGradientBrush(Color.FromRgb(0x1D, 0x1D, 0x1F), Color.FromRgb(0x64, 0x64, 0x6A), 90) }, x - iw / 2, y + (h - ih) / 2);
        var tb = Label(text, font, new SolidColorBrush(Color.FromRgb(0x7D, 0xCD, 0xF5)));
        tb.TextAlignment = TextAlignment.Center;
        tb.Width = size.Width;
        Place(c, tb, x - size.Width / 2, y + (h - size.Height) / 2);
    }

    /// <summary>Content between caption and tool bar of the controls that show more than their background.</summary>
    private static void ContentV211(Canvas c, JsonObject p, string type, double w, double top, double bottom)
    {
        double h = bottom - top;
        if (h <= 0) return;
        var clip = new Canvas { Width = w, Height = h, ClipToBounds = true };
        Place(c, clip, 0, top);
        var grey = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
        switch (type)
        {
            case "HmiProcessDiagnosisPlcCodeViewerControl":
            {
                // handle on the divider
                double x = w * (Num(p["OverviewDetailRatio"]) ?? 0.5), y = h / 2 + 2;
                if (h < 40) break;
                Place(clip, new Layout.Shapes.Ellipse { Width = 40, Height = 40, Fill = new SolidColorBrush(Color.FromRgb(0x7C, 0x7D, 0x85)) }, x - 20, y - 20);
                Draw(clip, $"M {Fmt(x - 5)},{Fmt(y - 9)} V {Fmt(y + 9)} L {Fmt(x - 13)},{Fmt(y)} Z M {Fmt(x + 5)},{Fmt(y - 9)} V {Fmt(y + 9)} L {Fmt(x + 13)},{Fmt(y)} Z", null, 0, Brushes.Black);
                break;
            }
            case "HmiSystemDiagnosisControl":
                if (p["ShowStatusPath"]?.GetValueKind() == System.Text.Json.JsonValueKind.False) break;
                Fill(clip, 0, 0, w, 40, new SolidColorBrush(Color.FromRgb(0xDF, 0xE6, 0xED)));
                Put(clip, Text(p["DiagnosisOverviewPathText"]) is { Length: > 0 } title ? title : "Diagnostics overview", FontLike(p["Font"] as JsonObject, 14, "Bold"),
                    new SolidColorBrush(Color.FromRgb(0x69, 0x78, 0x81)), 10, 20, w - 20);
                break;
            case "HmiProcessDiagnosisGraphOverviewControl":
            {
                // operating mode and step at the top, below it three rows
                var line = Brush(JsonValues.Str(p["GridLineColor"])) ?? grey;
                var middle = w < 332 ? 0 : w - 312;
                foreach (var x in new[] { 50.0, 100, 100 + middle, 250 + middle })
                    if (x < w) Fill(clip, x, 0, 1, 60, grey);
                Place(clip, ToolBarButton("fastForward", 'D', 42, 38, Color.FromRgb(0xF2, 0xF4, 0xFF), Color.FromRgb(0x64, 0x64, 0x6A)), w - 52, 12);
                var alternate = Brush(JsonValues.Str(p["GraphOverview"]?["AlternateBackColor"]));
                var row = (h - 60) / 3;
                if (row < 8) break;
                for (var i = 0; i < 3; i++)
                {
                    if (i == 1) Fill(clip, 0, 60 + row, w, row, alternate);
                    Fill(clip, 0, 60 + i * row, w, 1, line);
                }
                Fill(clip, 80, 60, 1, h - 60, line);
                break;
            }
            case "HmiDetailedParameterControl":
                ParameterFields(clip, p, w, h);
                break;
        }
    }

    /// <summary>Detailed parameter control without a parameter set: selection fields with their numbers and the table.</summary>
    private static void ParameterFields(Canvas c, JsonObject p, double w, double h)
    {
        if (h < 40) return;
        var font = p["Font"] as JsonObject;
        var small = FontLike(font, 12);
        var frame = new SolidColorBrush(Color.FromRgb(0xDA, 0xDA, 0xDB));
        var pale = new SolidColorBrush(Color.FromRgb(0xBA, 0xBA, 0xBA));
        for (var i = 0; i < 2; i++)
        {
            var y = 50.0 * i;
            Put(c, i == 0 ? "Parameter set type" : "Parameter set", small, Brushes.Black, 10, y + 16);
            Put(c, "Number", small, Brushes.Black, 265, y + 16);
            Place(c, new Border { Width = 240, Height = 30, CornerRadius = new CornerRadius(4), BorderBrush = frame, BorderThickness = new Thickness(1) }, 10, y + 25);
            Place(c, new Border { Width = 29, Height = 27, CornerRadius = new CornerRadius(3), Background = new LinearGradientBrush(Color.FromRgb(0xEC, 0xEC, 0xEE), Color.FromRgb(0xD8, 0xD8, 0xDA), 90) }, 219, y + 26);
            Draw(c, $"M 229,{Fmt(y + 38)} H 240 L 234.5,{Fmt(y + 44)} Z", null, 0, new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0)));
            Put(c, "No elements available", FontLike(font, 14), pale, 16, y + 40);
            Place(c, new Border { Width = 101, Height = 31, CornerRadius = new CornerRadius(2), BorderBrush = frame, BorderThickness = new Thickness(2) }, 264, y + 25);
        }
        if (p["ParameterView"] is not JsonObject view || h < 130) return;
        var header = view["HeaderSettings"] as JsonObject;
        var line = Brush(JsonValues.Str(header?["HeaderGridLineColor"]));
        var height = Math.Min(30, h - 125);
        Fill(c, 10, 115, w - 20, height, line);
        double x = 12;
        foreach (var (title, width) in new[] { ("", 54.0), ("Name", 268.0), ("Value", 118.0), ("Unit of measurement", 178.0), ("", w) })
        {
            var room = Math.Min(width, w - 12 - x);
            if (room <= 0) break;
            Fill(c, x, 117, room, height - 4, Brush(JsonValues.Str(header?["HeaderBackColor"])));
            Put(c, title, FontLike(font, 14, "Bold"), Brushes.Black, x + 15, 129, room - 16);
            x += width + 2;
        }
    }
}
