using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>Screen windows: which screen is shown in which screen window. Sources, in this order: the static Screen of
/// a window, a script dynamization of Screen/ScreenName that returns a screen name, ChangeScreen("screen", "window
/// path") in the event scripts, function lists and script dynamizations of the screen items (also through a global
/// module function that passes its parameter on to ChangeScreen, and through a local variable that holds the name),
/// and assignments such as FindItem("window").ScreenName = "screen". A screen that is loaded into a window can be
/// drawn inside the screen that holds the window. Screens set through a tag are known only at runtime.</summary>
public static partial class ScreenRenderer
{
    /// <summary>Per screen (by reference): the screen and the window it is shown in.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, WindowHost> Hosts = new();

    private sealed record WindowHost(JsonObject Host, string Window);

    /// <summary>Per HMI (by reference): the report of the resolution.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonNode, List<string>> Reports = new();

    /// <summary>Scripts of the faceplate instances of the project (screen, container name, code): event scripts and
    /// the triggers of interface property script dynamizations, which the screen items do not carry.</summary>
    private static List<(string Screen, string Container, string Code)> _faceplateScripts = [];

    /// <summary>While a screen is drawn in its screen windows: the screen to show per (screen name, window name),
    /// before the static Screen of the window.</summary>
    [ThreadStatic] private static Dictionary<(string, string), JsonObject>? _windowOverrides;

    /// <summary>While a screen is drawn in its screen windows: leave out statically hidden items of the screens.</summary>
    [ThreadStatic] private static bool _hideStatic;

    /// <summary>Screen windows being drawn (nesting), to tell screen items from faceplate contents.</summary>
    [ThreadStatic] private static int _windowDepth;

    /// <summary>An item of a screen (not of a faceplate) with Visible false and no Visible dynamization, while
    /// drawn in windows.</summary>
    private static bool StaticallyHidden(JsonNode it, JsonObject p) =>
        _hideStatic && _faceplateDepth == _windowDepth
        && p["Visible"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b
        && !TreeBuilder.Arr(it["dynamizations"]).Any(d => TreeBuilder.Str(d["property"]) == "Visible");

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

    /// <summary>A JavaScript string literal: group 1 the quote, group 2 the content (renumbered when combined).</summary>
    private const string Lit = @"([""'`])((?:(?!\1)[^\\]|\\.)*)\1";
    private static readonly Regex CallRx = new(@"\b(ChangeScreen|ChangeScreenByNumber)\s*\(", RegexOptions.CultureInvariant);
    private static readonly Regex LitRx = new("^" + Lit + "$", RegexOptions.CultureInvariant);
    private static readonly Regex IdentRx = new(@"^[A-Za-z_$][\w$]*$", RegexOptions.CultureInvariant);
    private static readonly Regex AssignRx = new(@"(?:FindItem|Items)\s*\(\s*" + Lit + @"\s*\)\s*\.\s*(?:Screen|ScreenName)\s*=\s*"
        + Lit.Replace(@"\1", @"\3"), RegexOptions.CultureInvariant);
    private static readonly Regex PopupRx = new(@"\bOpenScreenInPopup\s*\(\s*[^,]*,\s*" + Lit, RegexOptions.CultureInvariant);
    /// <summary>FindItem('window').Screen / .ScreenName = anything (library functions such as a history "back").</summary>
    private static readonly Regex AssignAnyRx = new(@"FindItem\s*\(\s*" + Lit + @"\s*\)\s*\.\s*(?:Screen|ScreenName)\s*=(?!=)", RegexOptions.CultureInvariant);

    /// <summary>Script code of the library types (script modules), for <see cref="AssignAnyRx"/>.</summary>
    private static string _libraryScripts = "";

    /// <summary>Collects the script code of the library type versions (parser library.libraries[].types[].versions[].scriptModule.code).</summary>
    public static void SetLibraryScripts(JsonNode? library)
    {
        var sb = new StringBuilder();
        foreach (var t in TreeBuilder.Arr(library?["libraries"]).SelectMany(l => TreeBuilder.Arr(l["types"])))
            foreach (var v in TreeBuilder.Arr(t["versions"]))
                if (TreeBuilder.Str(v["scriptModule"]?["code"]) is { Length: > 0 } code) sb.AppendLine(code);
        _libraryScripts = sb.ToString();
    }

    private static readonly Regex ReturnRx = new(@"\breturn\s+" + Lit, RegexOptions.CultureInvariant);
    private static readonly Regex VarRx = new(@"\b([A-Za-z_$][\w$]*)\s*=\s*" + Lit.Replace(@"\1", @"\2"), RegexOptions.CultureInvariant);
    private static readonly Regex LineComment = new(@"(?m)^\s*//.*$", RegexOptions.CultureInvariant);

    /// <summary>Arguments of the call whose "(" is at <paramref name="open"/>: top-level commas, nested brackets and
    /// string literals respected; empty when the call is not closed.</summary>
    private static List<string> Args(string code, int open)
    {
        var args = new List<string>();
        var cur = new StringBuilder();
        var depth = 0;
        char? quote = null;
        for (var i = open + 1; i < code.Length; i++)
        {
            var ch = code[i];
            if (quote is { } q)
            {
                cur.Append(ch);
                if (ch == '\\' && i + 1 < code.Length) cur.Append(code[++i]);
                else if (ch == q) quote = null;
                continue;
            }
            if (ch is '"' or '\'' or '`') quote = ch;
            else if (ch is '(' or '[' or '{') depth++;
            else if (ch is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    if (cur.Length > 0 || args.Count > 0) args.Add(cur.ToString().Trim());
                    return args;
                }
                depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                args.Add(cur.ToString().Trim());
                cur.Clear();
                continue;
            }
            cur.Append(ch);
        }
        return [];
    }

    private static string Unescape(string s)
    {
        try { return Regex.Unescape(s); }
        catch (ArgumentException) { return s; }
    }

    /// <summary>A string literal without its quotes (a template literal with ${} is not a literal), else null.</summary>
    private static string? LitOf(string arg)
    {
        var m = LitRx.Match(arg.Trim());
        return m.Success && !(m.Groups[1].Value == "`" && m.Groups[2].Value.Contains("${")) ? Unescape(m.Groups[2].Value) : null;
    }

    /// <summary>Resolves the screen windows of the screens of a Unified HMI. Called once per HMI while the tree is built.</summary>
    public static void SetScreenWindows(JsonNode hmi)
    {
        var report = new List<string>();
        Reports.AddOrUpdate(hmi, report);
        var screens = TreeBuilder.Arr(hmi["screens"]).OfType<JsonObject>()
            .Where(s => TreeBuilder.Str(s["name"]) != null && !ClassicScreenRenderer.IsClassic(s))
            .GroupBy(s => TreeBuilder.Str(s["name"])!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (screens.Count == 0) return;
        var rootName = TreeBuilder.Str(hmi["runtimeSettings"]?["startScreen"]) is { } rn && screens.ContainsKey(rn) ? rn : null;

        // screen windows per screen: window name -> static Screen (null when not set)
        var windows = screens.ToDictionary(kv => kv.Key, kv => TreeBuilder.Arr(kv.Value["items"])
            .Where(i => TreeBuilder.Str(i["type"]) == "HmiScreenWindow" && TreeBuilder.Str(i["name"]) != null)
            .GroupBy(i => TreeBuilder.Str(i["name"])!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => StaticScreen(g.First()), StringComparer.Ordinal), StringComparer.Ordinal);

        var hosts = new Dictionary<string, (string Host, string Window, string Via)>(StringComparer.Ordinal);
        void Add(string target, string host, string window, string via)
        {
            if (target == host || !screens.ContainsKey(target)) return;
            // no cycle: the target must not hold the host (directly or further up)
            var h = host;
            for (var n = 0; n < 8 && hosts.TryGetValue(h, out var up); n++)
            {
                if (up.Host == target)
                {
                    report.Add($"{target}: {via} would make a cycle, ignored");
                    return;
                }
                h = up.Host;
            }
            if (hosts.TryAdd(target, (host, window, via))) return;
            var first = hosts[target];
            if ((first.Host, first.Window) != (host, window))
                report.Add($"{target}: also loaded into {host}/{window} ({via}); drawn in {first.Host}/{first.Window}");
        }

        // 1. static Screen, 2. script dynamization of Screen / ScreenName returning screen names
        foreach (var (sn, s) in screens.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            foreach (var it in TreeBuilder.Arr(s["items"]).Where(i => TreeBuilder.Str(i["type"]) == "HmiScreenWindow"))
            {
                var wn = TreeBuilder.Str(it["name"]);
                if (wn == null) continue;
                if (StaticScreen(it) is { } st)
                {
                    if (screens.ContainsKey(st)) Add(st, sn, wn, "static Screen");
                    else report.Add($"{sn}/{wn}: static Screen '{st}' not found");
                }
                foreach (var d in TreeBuilder.Arr(it["dynamizations"]).Where(d => TreeBuilder.Str(d["property"]) is "Screen" or "ScreenName"))
                {
                    var kind = TreeBuilder.Str(d["type"]);
                    var names = kind == "Script"
                        ? ReturnRx.Matches(TreeBuilder.Str(d["code"]) ?? "").Select(m => Unescape(m.Groups[2].Value)).Where(screens.ContainsKey).Distinct().ToList()
                        : [];
                    foreach (var n in names) Add(n, sn, wn, "Screen dynamization (script)");
                    if (names.Count == 0)
                        report.Add($"{sn}/{wn}: Screen set at runtime ({kind ?? "dynamization"}{(TreeBuilder.Str(d["tag"]) is { } tg ? " " + tg : "")}), not resolved");
                }
            }

        // global module functions that pass a parameter on to ChangeScreen: name -> (index of the screen parameter or
        // -1 with a fixed screen, fixed screen, index of the path parameter or -1 with a fixed path, fixed path)
        var funcs = new Dictionary<string, (int ScreenArg, string? Screen, int PathArg, string? Path)>(StringComparer.Ordinal);
        foreach (var mod in TreeBuilder.Arr(hmi["scriptModules"]))
            foreach (var f in TreeBuilder.Arr(mod["functions"]))
            {
                if (TreeBuilder.Str(f["name"]) is not { } fn || fn is "ChangeScreen" or "ChangeScreenByNumber") continue;
                var ps = TreeBuilder.Arr(f["parameters"]).Select(TreeBuilder.Str).ToList();
                var body = LineComment.Replace(TreeBuilder.Str(f["body"]) ?? "", "");
                foreach (Match m in CallRx.Matches(body))
                {
                    if (m.Groups[1].Value != "ChangeScreen") continue;
                    var a = Args(body, m.Index + m.Length - 1);
                    if (a.Count < 2) continue;
                    int si = ps.IndexOf(a[0]), pi = ps.IndexOf(a[1]);
                    var fs = LitOf(a[0]);
                    var fp = LitOf(a[1]);
                    if ((si >= 0 || fs != null) && (pi >= 0 || fp != null))
                        funcs.TryAdd(fn, (si, fs, pi, fp));
                }
            }
        var funcRx = funcs.Count > 0
            ? new Regex(@"(?<![\w$])(?:[A-Za-z_$][\w$]*\.)?(" + string.Join("|", funcs.Keys.Select(Regex.Escape)) + @")\s*\(", RegexOptions.CultureInvariant)
            : null;

        // 3. calls in the scripts of the items: (screen of the script, target screen, window path, where)
        var calls = new List<(string Source, string Target, string Path, string Via)>();
        // screens opened in a pop-up: a "." there is the pop-up, not a screen window
        var popups = new HashSet<string>(StringComparer.Ordinal);
        var sources = screens.OrderBy(kv => kv.Key, StringComparer.Ordinal).SelectMany(kv => TreeBuilder.Arr(kv.Value["items"]).Select(it =>
                (Screen: kv.Key, Item: TreeBuilder.Str(it["name"]), Codes: TreeBuilder.Arr(it["events"]).Select(e => TreeBuilder.Str(e["code"]))
                    .Concat(TreeBuilder.Arr(it["dynamizations"]).Where(d => TreeBuilder.Str(d["type"]) == "Script").Select(d => TreeBuilder.Str(d["code"]))))))
            .Concat(_faceplateScripts.Where(f => screens.ContainsKey(f.Screen)).GroupBy(f => (f.Screen, f.Container))
                .Select(g => (Screen: g.Key.Screen, Item: (string?)g.Key.Container, Codes: g.Select(f => (string?)f.Code))))
            .ToList();
        foreach (var (sn, item, codes) in sources)
        {
            var where = $"{sn}.{item}";
            foreach (var raw in codes.Distinct())
            {
                if (string.IsNullOrEmpty(raw)) continue;
                var code = LineComment.Replace(raw, "");
                foreach (Match pm in PopupRx.Matches(code)) popups.Add(Unescape(pm.Groups[2].Value));
                // local variables that hold a literal (let page = "Motors"; ChangeScreen(page, ...))
                var vars = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (Match v in VarRx.Matches(code)) vars[v.Groups[1].Value] = Unescape(v.Groups[3].Value);
                string? Value(string arg) => LitOf(arg) ?? (IdentRx.IsMatch(arg) && vars.TryGetValue(arg, out var vv) ? vv : null);
                foreach (Match m in CallRx.Matches(code))
                {
                    var fn = m.Groups[1].Value;
                    var a = Args(code, m.Index + m.Length - 1);
                    if (a.Count < 2) continue;
                    var target = Value(a[0]) ?? a[0];
                    if (fn == "ChangeScreenByNumber")
                        target = screens.Values.FirstOrDefault(x => int.TryParse(target, out var no)
                            && Num(x["properties"]?["ScreenNumber"] ?? x["screenNumber"]) == no) is { } bn ? TreeBuilder.Str(bn["name"])! : "";
                    else if (Value(a[0]) == null) target = "";
                    // "~" (or "/") alone: the screen replaces the top-level screen, no screen window;
                    // no screen (undefined, null, "") closes the screen in the window
                    if (Value(a[1])?.Trim() is "~" or "/" or "~/" || a[0] is "undefined" or "null" or "\"\"" or "''") continue;
                    if (Value(a[1]) is not { } path || target.Length == 0)
                        report.Add($"{where}: {fn}({string.Join(", ", a)}) not resolved (no literal screen name or window path)");
                    else if (!screens.ContainsKey(target)) report.Add($"{where}: {fn} screen '{target}' not found");
                    else calls.Add((sn, target, path, $"{fn} in {where}"));
                }
                foreach (Match m in AssignRx.Matches(code))
                {
                    var target = Unescape(m.Groups[4].Value);
                    if (screens.ContainsKey(target)) calls.Add((sn, target, Unescape(m.Groups[2].Value), $"Screen assignment in {where}"));
                    else report.Add($"{where}: Screen assignment, screen '{target}' not found");
                }
                if (funcRx == null) continue;
                foreach (Match m in funcRx.Matches(code))
                {
                    var (si, fs, pi, fp) = funcs[m.Groups[1].Value];
                    var a = Args(code, m.Index + m.Length - 1);
                    var target = si >= 0 ? (si < a.Count ? Value(a[si]) : null) : fs;
                    var path = pi >= 0 ? (pi < a.Count ? Value(a[pi]) : null) : fp;
                    if (path?.Trim() is "~" or "/" or "~/") continue;
                    if (target == null || path == null)
                        report.Add($"{where}: {m.Groups[1].Value}({string.Join(", ", a)}) not resolved (no literal screen name or window path)");
                    else if (screens.ContainsKey(target)) calls.Add((sn, target, path, $"{m.Groups[1].Value}() in {where}"));
                    else report.Add($"{where}: {m.Groups[1].Value}() screen '{target}' not found");
                }
            }
        }

        // a path relative to "." or ".." needs the window of the script's screen: resolve in passes
        // windows that get screens by a screen change naming the window (not "."), or by a library function that
        // sets FindItem('<window>').Screen of the start screen
        var explicitWindows = new HashSet<(string Host, string Window)>();
        if (rootName != null)
            foreach (Match m in AssignAnyRx.Matches(_libraryScripts))
                if (HasWindow(rootName, Unescape(m.Groups[2].Value))) explicitWindows.Add((rootName, Unescape(m.Groups[2].Value)));
        var open = Passes(calls);
        List<(string Source, string Target, string Path, string Via)> Passes(List<(string Source, string Target, string Path, string Via)> todo)
        {
            for (var pass = 0; pass < 8 && todo.Count > 0; pass++)
            {
                var next = new List<(string Source, string Target, string Path, string Via)>();
                foreach (var c in todo)
                    if (Resolve(c.Source, c.Path) is { } w)
                    {
                        Add(c.Target, w.Host, w.Window, c.Via);
                        if (c.Path.Trim() is not ("." or "./")) explicitWindows.Add((w.Host, w.Window));
                    }
                    else next.Add(c);
                if (next.Count == todo.Count) break;
                todo = next;
            }
            return todo;
        }
        // a "." call from a screen that is not shown in a known window: that screen was itself loaded by a screen
        // change. When exactly one screen window of the HMI gets screens by screen changes that name it, that is its
        // window (unique, whatever the sizes); with several such windows nothing is assumed.
        var changeWindows = explicitWindows.ToList();
        var guessed = false;
        if (changeWindows.Count == 1)
            foreach (var src in open.Where(c => c.Path.Trim() is "." or "./" && !hosts.ContainsKey(c.Source) && !popups.Contains(c.Source))
                         .Select(c => c.Source).Distinct().ToList())
            {
                if (changeWindows[0].Host == src) continue;
                Add(src, changeWindows[0].Host, changeWindows[0].Window, "screen change with \".\", the only window with screen changes");
                guessed = true;
            }
        if (guessed) open = Passes(open);
        // a "." call is reported only when its target got no window at all (the target may be loaded elsewhere)
        foreach (var c in open.Where(c => !hosts.ContainsKey(c.Target) && !popups.Contains(c.Source)))
            report.Add($"{c.Via}: window path '{c.Path}' not found (screen {c.Target})");
        var distinct = report.Distinct().ToList();
        report.Clear();
        report.AddRange(distinct);

        foreach (var (t, h) in hosts)
            Hosts.AddOrUpdate(screens[t], new WindowHost(screens[h.Host], h.Window));
        report.InsertRange(0, hosts.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key} -> {kv.Value.Host}/{kv.Value.Window} ({kv.Value.Via})"));

        // window path: "Window", "./Window", "../Window", "~/Window", "/Window", "~/A/B", "." (the window the
        // script's screen is shown in). A plain name that is not in the script's screen is looked for in the screens
        // that screen is shown in, then in the one screen that has such a window; "~" without a known start screen is
        // the screen with that window that is not shown in a window itself.
        (string Host, string Window)? Resolve(string source, string path)
        {
            path = path.Trim().Replace('\\', '/');
            if (path is "." or "./") return hosts.TryGetValue(source, out var own) ? (own.Host, own.Window) : null;
            var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            var absolute = path.StartsWith('~') || path.StartsWith('/');
            if (segs.Count > 0 && segs[0] == "~") segs.RemoveAt(0);
            if (segs.Count == 0) return null;
            string? cur = absolute ? rootName ?? Unique(segs[0], unhosted: true) : source;
            while (!absolute && segs.Count > 0 && segs[0] is "." or "..")
            {
                if (segs[0] == ".." && cur != null) cur = hosts.TryGetValue(cur, out var up) ? up.Host : null;
                segs.RemoveAt(0);
            }
            if (cur == null || segs.Count == 0) return null;
            if (!HasWindow(cur, segs[0]) && (!absolute || rootName == null))
            {
                var up = cur;
                for (var n = 0; n < 8 && up != null && !HasWindow(up, segs[0]); n++) up = hosts.TryGetValue(up, out var h) ? h.Host : null;
                cur = up != null && HasWindow(up, segs[0]) ? up : Unique(segs[0], unhosted: false);
                if (cur == null) return null;
            }
            for (var i = 0; i < segs.Count - 1; i++)
            {
                if (!windows.TryGetValue(cur, out var ws) || !ws.TryGetValue(segs[i], out var shown)) return null;
                // the screen in that window: static, else one already resolved for it
                var at = cur;
                shown ??= hosts.Where(kv => kv.Value.Host == at && kv.Value.Window == segs[i]).Select(kv => kv.Key).FirstOrDefault();
                if (shown == null) return null;
                cur = shown;
            }
            return HasWindow(cur, segs[^1]) ? (cur, segs[^1]) : null;
        }
        bool HasWindow(string screen, string window) => windows.TryGetValue(screen, out var ws) && ws.ContainsKey(window);
        string? Unique(string window, bool unhosted)
        {
            var c = windows.Where(kv => kv.Value.ContainsKey(window)).Select(kv => kv.Key).ToList();
            if (unhosted && c.Count > 1) c = c.Where(x => !hosts.ContainsKey(x)).ToList();
            return c.Count == 1 ? c[0] : null;
        }
    }

    /// <summary>Frame width and caption height of a window (WindowFlags ShowBorder 2 px, ShowCaption 32 px with frame).</summary>
    private static (double Frame, double Caption) WindowFrameOf(JsonObject p)
    {
        var flags = TreeBuilder.Str(p["WindowFlags"]) ?? "";
        if (flags.Length > 0 && char.IsDigit(flags[0])) flags = "ShowCaption, ShowBorder";
        var frame = flags.Contains("ShowBorder") ? 2.0 : 0;
        return (frame, flags.Contains("ShowCaption") ? 32.0 - frame : 0);
    }

    /// <summary>Static Screen of a screen window item (parser properties Screen, else ScreenName).</summary>
    private static string? StaticScreen(JsonNode it) =>
        TreeBuilder.Str(it["properties"]?["Screen"]) is { Length: > 0 } s ? s
        : TreeBuilder.Str(it["properties"]?["ScreenName"]) is { Length: > 0 } n ? n : null;

    /// <summary>The report of the screen window resolution of an HMI: one line per screen shown in a window, then
    /// what is not resolved.</summary>
    public static IReadOnlyList<string> ScreenWindowReport(JsonNode hmi) => Reports.TryGetValue(hmi, out var r) ? r : [];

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
        // the composed picture shows the pages as at runtime: an item of a screen that is statically hidden
        // (Visible false, no Visible dynamization) is left out; faceplate contents keep the editor view
        var saved = (_windowOverrides, _hideStatic);
        _windowOverrides = overrides;
        _hideStatic = true;
        try
        {
            return Render(top, TreeBuilder.Arr(top["items"]));
        }
        finally
        {
            (_windowOverrides, _hideStatic) = saved;
        }
    }

    /// <summary>The screen a screen window shows while drawn: override (drawn in windows), else the static Screen.</summary>
    private static JsonObject? WindowScreen(JsonObject p)
    {
        if (_screenName != null && TreeBuilder.Str(p["Name"]) is { } wn && _windowOverrides?.TryGetValue((_screenName, wn), out var o) == true)
            return o;
        var name = TreeBuilder.Str(p["Screen"]) is { Length: > 0 } s ? s : TreeBuilder.Str(p["ScreenName"]);
        return name != null && Screens.TryGetValue(name, out var st) ? st : null;
    }

    /// <summary>Adaption WindowToScreen: the window takes the size of its screen (content area plus frame and caption);
    /// null when the window keeps its configured size.</summary>
    private static (double W, double H)? WindowToScreenSize(JsonObject p)
    {
        if (TreeBuilder.Str(p["Adaption"]) != "WindowToScreen" || _faceplateDepth > 3 || WindowScreen(p) is not { } s
            || Num(s["width"]) is not { } sw || Num(s["height"]) is not { } sh) return null;
        var (frame, caption) = WindowFrameOf(p);
        return (sw + 2 * frame, sh + caption + 2 * frame);
    }

    /// <summary>Scroll bars of a screen window at scroll position 0 (Horizontal/VerticalScrollBarVisibility: Automatic
    /// when the screen is larger than the window, Visible always, Hidden never): 17 px track in F0F0F0 at the right and
    /// bottom edge, thumb in C2C2C2 sized to the visible share.</summary>
    private static void ScrollBars(Canvas area, JsonObject p, double sw, double sh, double w, double h)
    {
        const double t = 17;
        bool Show(string prop, bool over) => (TreeBuilder.Str(p[prop]) ?? "Automatic") switch
        {
            "Visible" => true,
            "Hidden" or "Disabled" or "None" => false,
            _ => over,
        };
        var v = Show("VerticalScrollBarVisibility", sh > h);
        var hz = Show("HorizontalScrollBarVisibility", sw > w - (v ? t : 0));
        v = v || Show("VerticalScrollBarVisibility", sh > h - (hz ? t : 0));
        var track = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));
        var thumb = new SolidColorBrush(Color.FromRgb(0xC2, 0xC2, 0xC2));
        void Rect(double x, double y, double rw, double rh, Brush b)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = Math.Max(0, rw), Height = Math.Max(0, rh), Fill = b };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            area.Children.Add(r);
        }
        if (v)
        {
            var len = h - (hz ? t : 0);
            Rect(w - t, 0, t, len, track);
            Rect(w - t + 4, 2, t - 8, Math.Max(16, (len - 4) * Math.Min(1, len / Math.Max(1, sh))), thumb);
        }
        if (hz)
        {
            var len = w - (v ? t : 0);
            Rect(0, h - t, len, t, track);
            Rect(2, h - t + 4, Math.Max(16, (len - 4) * Math.Min(1, len / Math.Max(1, sw))), t - 8, thumb);
        }
        if (v && hz) Rect(w - t, h - t, t, t, track);
    }

    /// <summary>Screen window content: the screen of the window in the window area, clipped. Adaption ScreenToWindow
    /// scales the screen uniformly to the window (top left); None draws it at 1:1; with WindowToScreen the window is
    /// already sized to the screen. Scroll position 0; nested screen windows up to 4 levels.</summary>
    private static FrameworkElement? ScreenWindowContent(JsonObject p, double w, double h)
    {
        if (_faceplateDepth > 3 || WindowScreen(p) is not { } screen || TreeBuilder.Str(screen["name"]) is not { } sn) return null;
        var saved = (_screenName, _style);
        _faceplateDepth++;
        _windowDepth++;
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
            var area = new Canvas { Width = w, Height = h, ClipToBounds = true, Children = { c } };
            if (TreeBuilder.Str(p["Adaption"]) != "ScreenToWindow") ScrollBars(area, p, c.Width, c.Height, w, h);
            return area;
        }
        finally
        {
            _faceplateDepth--;
            _windowDepth--;
            (_screenName, _style) = saved;
        }
    }
}
