using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>Screen windows: which screen is shown in which screen window. A window with a static Screen shows that
/// screen; a screen that a script loads into a window (ChangeScreen("screen", "window path") in the event scripts and
/// function lists of the screen items) can be drawn inside the screen that holds that window ("in its screen window").
/// Screens set through a tag or a script dynamization are known only at runtime and are not resolved.</summary>
public static partial class ScreenRenderer
{
    /// <summary>Per screen (by reference): the screen and the window it is shown in, from a static Screen of a window
    /// or else the first resolved ChangeScreen call.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, WindowHost> Hosts = new();

    private sealed record WindowHost(JsonObject Host, string Window);

    /// <summary>While a screen is drawn in its screen windows: the screen to show per (screen name, window name),
    /// before the static Screen of the window.</summary>
    [ThreadStatic] private static Dictionary<(string, string), JsonObject>? _windowOverrides;

    /// <summary>Draw a screen that is loaded into a screen window inside the screen that holds the window (screen
    /// export option and preview check box; start value from the viewer settings).</summary>
    public static bool InScreenWindows { get; set; } = ViewerSettings.Current.ScreensInWindows;

    /// <summary>Sets <see cref="InScreenWindows"/> and keeps the choice in the viewer settings.</summary>
    public static void SetInScreenWindows(bool on)
    {
        InScreenWindows = on;
        if (ViewerSettings.Current.ScreensInWindows == on) return;
        var s = ViewerSettings.Current.Clone();
        s.ScreensInWindows = on;
        s.Save();
    }

    private static readonly Regex ChangeScreenCall = new(
        @"\bChangeScreen\(\s*([""'])([^""']+)\1\s*,\s*([""'])([^""']*)\3\s*\)", RegexOptions.CultureInvariant);

    /// <summary>Resolves the screen windows of the screens of a Unified HMI (parser screens with items, runtime
    /// settings startScreen as the root screen "~"). Called once per HMI while the tree is built.</summary>
    public static void SetScreenWindows(JsonNode hmi)
    {
        var screens = TreeBuilder.Arr(hmi["screens"]).OfType<JsonObject>()
            .Where(s => TreeBuilder.Str(s["name"]) != null && !ClassicScreenRenderer.IsClassic(s))
            .GroupBy(s => TreeBuilder.Str(s["name"])!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (screens.Count == 0) return;
        JsonObject? root = TreeBuilder.Str(hmi["runtimeSettings"]?["startScreen"]) is { } rn && screens.TryGetValue(rn, out var r) ? r : null;

        // screen windows per screen: window name -> static Screen (null when not set)
        var windows = screens.ToDictionary(kv => kv.Key, kv => TreeBuilder.Arr(kv.Value["items"])
            .Where(i => TreeBuilder.Str(i["type"]) == "HmiScreenWindow" && TreeBuilder.Str(i["name"]) != null)
            .GroupBy(i => TreeBuilder.Str(i["name"])!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => TreeBuilder.Str(g.First()["properties"]?["Screen"]), StringComparer.Ordinal), StringComparer.Ordinal);

        var hosts = new Dictionary<string, (string Host, string Window)>(StringComparer.Ordinal);
        foreach (var (sn, ws) in windows.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            foreach (var (wn, target) in ws.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                if (target != null && target != sn && screens.ContainsKey(target)) hosts.TryAdd(target, (sn, wn));

        // ChangeScreen calls: (screen of the script, target screen, window path), in screen and item order
        var calls = new List<(string Source, string Target, string Path)>();
        foreach (var (sn, s) in screens.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            foreach (var it in TreeBuilder.Arr(s["items"]))
                foreach (var ev in TreeBuilder.Arr(it["events"]))
                    foreach (Match m in ChangeScreenCall.Matches(TreeBuilder.Str(ev["code"]) ?? ""))
                        if (screens.ContainsKey(m.Groups[2].Value)) calls.Add((sn, m.Groups[2].Value, m.Groups[4].Value.Trim()));

        // a path relative to "." or ".." needs the window of the script's screen: resolve in passes
        for (var pass = 0; pass < 6 && calls.Count > 0; pass++)
        {
            var open = new List<(string, string, string)>();
            foreach (var c in calls)
            {
                if (hosts.ContainsKey(c.Target)) continue;
                var res = Resolve(c.Source, c.Path);
                if (res is { } w && w.Host != c.Target) hosts.TryAdd(c.Target, w);
                else if (res == null) open.Add(c);
            }
            if (open.Count == calls.Count) break;
            calls = open;
        }

        foreach (var (t, h) in hosts)
            Hosts.AddOrUpdate(screens[t], new WindowHost(screens[h.Host], h.Window));

        // window path of ChangeScreen: "Window", "./Window", "../Window", "~/Window", "~/Window/Window2", "." (the
        // window the script's screen is shown in); a path through a window without a known screen is not resolved
        (string Host, string Window)? Resolve(string source, string path)
        {
            if (path is "." or "./") return hosts.TryGetValue(source, out var own) ? own : null;
            string? cur = source;
            var segs = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (path.StartsWith('~')) { cur = root != null ? TreeBuilder.Str(root["name"]) : null; segs.RemoveAt(0); }
            while (segs.Count > 0 && segs[0] is "." or "..")
            {
                if (segs[0] == ".." && cur != null) cur = hosts.TryGetValue(cur, out var up) ? up.Host : null;
                segs.RemoveAt(0);
            }
            if (cur == null || segs.Count == 0) return null;
            for (var i = 0; i < segs.Count - 1; i++)
            {
                if (!windows.TryGetValue(cur, out var ws) || !ws.TryGetValue(segs[i], out var shown) || shown == null) return null;
                cur = shown;
            }
            return windows.TryGetValue(cur, out var last) && last.ContainsKey(segs[^1]) ? (cur, segs[^1]) : null;
        }
    }

    /// <summary>The screen and the screen window it is shown in (null when it is not loaded into a window).</summary>
    public static (string Host, string Window)? WindowOf(JsonObject screen) =>
        Hosts.TryGetValue(screen, out var h) && TreeBuilder.Str(h.Host["name"]) is { } hn ? (hn, h.Window) : null;

    /// <summary>The screen as <see cref="Render"/> draws it, with <see cref="InScreenWindows"/> inside the screen
    /// window it is loaded into, and that screen inside its own window, up to 4 levels.</summary>
    public static Canvas RenderInWindows(JsonObject screen, IEnumerable<JsonNode> items)
    {
        if (!InScreenWindows || !Hosts.TryGetValue(screen, out _)) return Render(screen, items);
        var overrides = new Dictionary<(string, string), JsonObject>();
        var top = screen;
        var seen = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance) { screen };
        while (overrides.Count < 4 && Hosts.TryGetValue(top, out var h) && seen.Add(h.Host) && TreeBuilder.Str(h.Host["name"]) is { } hn)
        {
            overrides[(hn, h.Window)] = top;
            top = h.Host;
        }
        var saved = _windowOverrides;
        _windowOverrides = overrides;
        try
        {
            return Render(top, TreeBuilder.Arr(top["items"]));
        }
        finally
        {
            _windowOverrides = saved;
        }
    }

    /// <summary>Screen window content: the screen of the window (override while drawn in windows, else the static
    /// Screen) in the window area, clipped. Adaption ScreenToWindow scales the screen uniformly to the window (top
    /// left); None and WindowToScreen draw it at 1:1 (the window keeps its configured size). Scroll position 0;
    /// nested screen windows up to 4 levels.</summary>
    private static FrameworkElement? ScreenWindowContent(JsonObject p, double w, double h)
    {
        if (_faceplateDepth > 3) return null;
        JsonObject? screen = null;
        if (_screenName != null && TreeBuilder.Str(p["Name"]) is { } wn && _windowOverrides?.TryGetValue((_screenName, wn), out var o) == true)
            screen = o;
        else if (TreeBuilder.Str(p["Screen"]) is { } name && Screens.TryGetValue(name, out var st))
            screen = st;
        if (screen == null || TreeBuilder.Str(screen["name"]) is not { } sn) return null;
        var saved = (_screenName, _style);
        _faceplateDepth++;
        _screenName = sn;
        try
        {
            // a screen shown in a screen window has no background of its own (WebRH DOM: the screen's rect fill="none",
            // also for a screen with BackColor white; TIA screen editor: no style grey)
            var shown = screen.DeepClone().AsObject();
            shown["backColor"] = "0x00000000";
            FrameworkElement c = Render(shown, TreeBuilder.Arr(screen["items"]));
            if (TreeBuilder.Str(p["Adaption"]) == "ScreenToWindow" && c.Width > 0 && c.Height > 0 && w > 0 && h > 0)
            {
                var f = Math.Min(w / c.Width, h / c.Height);
                c.RenderTransform = new ScaleTransform(f, f);
            }
            return new Canvas { Width = w, Height = h, ClipToBounds = true, Children = { c } };
        }
        finally
        {
            _faceplateDepth--;
            (_screenName, _style) = saved;
        }
    }
}
