using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Viewer;

public partial class MainWindow : Window
{
    private string? _path;
    /// <summary>The loaded project, opened once; verify, cross references and program information read from it.</summary>
    private TiaProject? _project;
    private TreeNode? _root;
    /// <summary>Top level of the tree: the project node, libraries, plant objects and the connected CPU.</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<TreeNode> _top = [];
    /// <summary>Data of the analysis views for the loaded project.</summary>
    private AnalysisContext? _analysis;
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _filterTimer;
    /// <summary>The one parser run --proginfo of the loaded project (all PLCs); null until a node "Program info" is opened.</summary>
    private ParserRun<JsonArray>? _progInfo;
    /// <summary>The parser run --verify --json; null until the node "Integrity check" is opened.</summary>
    private ParserRun<JsonObject>? _verify;
    /// <summary>The parser run --xref (result null: no XRef.db); null until "Cross-references" or a cross reference tab is opened.</summary>
    private ParserRun<JsonObject?>? _xref;

    /// <summary>A parser run in the background, started on demand and kept until the project is loaded again.</summary>
    private sealed class ParserRun<T>(TiaProject project)
    {
        public TiaProject Project { get; } = project;
        public CancellationTokenSource Cts { get; } = new();
        public Task<T>? Task { get; set; }
    }

    public MainWindow()
    {
        InitializeComponent();
        Title = AppVersion.Title();
        // command line run without a window picture (--screen-png, --screen-windows, --dump): the window is laid
        // out off-screen, without activation and taskbar button, so nothing appears on the desktop
        var cl = Environment.GetCommandLineArgs();
        if (App.Batch && !cl.Contains("--snapshot") && !cl.Contains("--settings-snapshot"))
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowState = WindowState.Normal;
            Left = -32000;
            Top = -32000;
        }
        Tree.ItemsSource = _top;
        InitUpdates();
        InitWindowSize();
        Tree.ContextMenu = new ContextMenu();
        DetailViews.Open = OpenNode;
        InitObjectLinks();
        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            ShowHits();
        };
        InputBindings.Add(new KeyBinding(new RelayCommand(() => OnOpenFile(this, new RoutedEventArgs())), Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => { if (_path != null) _ = LoadAsync(_path); }), Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => FilterBox.Focus()), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => { if (_editor != null) CloseEditor(_editor); }), Key.F4, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => ShowInInspector("Cross-references")), Key.F11, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => ShowInInspector("Properties")), Key.Enter, ModifierKeys.Alt));
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToList();
            string? Opt(string name)
            {
                var i = args.IndexOf(name);
                if (i < 0 || i + 1 >= args.Count) return null;
                var v = args[i + 1];
                args.RemoveRange(i, 2);
                return v;
            }
            var select = Opt("--select");
            var tab = Opt("--tab");
            var snapshot = Opt("--snapshot");
            var dump = Opt("--dump");
            var screenPng = Opt("--screen-png");
            var screenWindows = Opt("--screen-windows");  // file.txt: which screen is shown in which screen window
            var compare = Opt("--compare");
            var settingsPng = Opt("--settings-snapshot");  // file.png or file.png:Page (documentation of the settings dialog)
            var connect = Opt("--connect");            // address of a CPU to connect to at start (no password)
            var protocol = Opt("--protocol") ?? "s7commplus";  // with --connect: auto, s7commplus or s7comm
            var blockFiles = Opt("--blocks");          // folder with block files to open at start
            ScreenRenderer.Language = _startLanguage = Opt("--lang");
            ScreenRenderer.RuntimeVisibility = args.Remove("--runtime-visibility") || ViewerSettings.Current.RuntimeVisibility;
            ScreenRenderer.InScreenWindows = ViewerSettings.Current.ScreensInWindows;
            // a switch or the language on the screen preview: draw the current screen again
            ScreenPreview.ViewChanged = () => RefreshProjectEditors(n => n.Kind is NodeKind.Screen or NodeKind.LibVersion);
            var monitor = args.Remove("--monitor");    // start the program status of the block selected with --select
            var verify = args.Remove("--verify");
            var xref = args.Remove("--xref");
            var proginfo = args.Remove("--proginfo");
            if (args.Count > 0) await LoadAsync(args[0]);
            else if (ViewerSettings.Current is { ReopenLastProject: true, LastProject: { } last } && (File.Exists(last) || Directory.Exists(last)))
                await LoadAsync(last);
            if (connect != null) await ConnectAsync(connect, null, protocol);
            if (blockFiles != null) OpenBlockFiles(blockFiles);
            // --xref, --proginfo, --verify: run at once; without --select the node is selected
            async Task RunOption(TreeNode? node, Func<Task> run)
            {
                if (select == null && node != null)
                {
                    for (var p = node.Parent; p != null; p = p.Parent) p.IsExpanded = true;
                    node.IsSelected = true;
                }
                try { await run(); } catch { /* shown in the detail pane */ }
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);  // result -> detail tabs
            }
            if (xref) await RunOption(RootNode(NodeKind.CrossRefs), EnsureXref);
            if (proginfo) await RunOption(FindProgInfoNodes().FirstOrDefault(), EnsureProgInfo);
            if (verify) await RunOption(RootNode(NodeKind.Verify), EnsureVerify);
            if (select != null)
            {
                SelectByPath(select);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (_onlineRequests > 0)
                {
                    // the nodes below the device configuration of a CPU exist once it is read
                    await OnlineIdleAsync();
                    SelectByPath(select);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
            }
            if (tab != null)
                foreach (var t in DetailTabs.Items.OfType<TabItem>().Concat(InspectorTabs.Items.OfType<TabItem>()))
                    if ((t.Header as string ?? "").StartsWith(tab, StringComparison.OrdinalIgnoreCase)) { t.IsSelected = true; break; }
            if (tab != null) await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (_compiled?.Task is { } compiled)
            {
                try { await compiled; } catch { /* shown in the detail pane */ }
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            if (monitor)
            {
                foreach (var t in DetailTabs.Items.OfType<TabItem>())
                    if (t.Header as string is "Program status" or "Program") t.IsSelected = true;
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (_monitorStart == null) await OnlineIdleAsync();
                // the program status of a block, else the button of the tab shown (tags, values of a data block)
                var start = _monitorStart ?? (DetailTabs.SelectedContent as DependencyObject is { } shown ? WatchButton(shown) : null);
                start?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                if (start != null) await Task.Delay(2500);   // the first values
            }
            // a command line run whose project could not be read has ended already (exit code 1): no output file
            if ((screenWindows ?? screenPng) != null && _root == null)
            {
                App.BatchFail("no project loaded");
                return;
            }
            if (screenWindows != null)
            {
                IEnumerable<TreeNode> Walk(TreeNode n) => (n.Kind == NodeKind.Hmi ? [n] : Enumerable.Empty<TreeNode>()).Concat(n.Children.SelectMany(Walk));
                File.WriteAllLines(screenWindows, (_root == null ? [] : Walk(_root)).Where(n => n.Data != null)
                    .SelectMany(n => ScreenRenderer.ScreenWindowReport(n.Data!).Select(l => $"{n.Name}: {l}")), new System.Text.UTF8Encoding(false));
                if (screenPng == null && snapshot == null && dump == null) { Close(); return; }
            }
            if (screenPng != null)
            {
                SaveScreen(screenPng, compare);
                if (snapshot == null && dump == null) { Close(); return; }
            }
            if (dump != null)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                File.WriteAllText(dump, DumpState(), new System.Text.UTF8Encoding(false));
                if (snapshot == null) Close();
            }
            if (settingsPng != null)
            {
                var cut = settingsPng.LastIndexOf(':');
                var page = cut > 1 ? settingsPng[(cut + 1)..] : null;
                var file = cut > 1 ? settingsPng[..cut] : settingsPng;
                var dlg = new SettingsWindow(page) { Owner = this, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000 };
                dlg.Show();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Snapshot.Save(dlg, file);
                dlg.Close();
                if (snapshot == null) { Close(); return; }
            }
            if (snapshot != null)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(400);
                await OnlineIdleAsync();
                Snapshot.Save(this, snapshot);
                Close();
            }
        };
    }

    /// <summary>The first button "Watch" in a view.</summary>
    private static Button? WatchButton(DependencyObject view)
    {
        if (view is Button { Tag: LiveValues.StartTag } button) return button;
        if (view is ContentControl { Content: DependencyObject content } && !(view is Button) && WatchButton(content) is { } inContent) return inContent;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(view); i++)
            if (WatchButton(System.Windows.Media.VisualTreeHelper.GetChild(view, i)) is { } found) return found;
        if (view is Panel panel)
            foreach (var child in panel.Children.OfType<DependencyObject>())
                if (WatchButton(child) is { } found) return found;
        return null;
    }

    /// <summary>Option --screen-png: the selected screen at 1:1 as PNG (inside its screen window like the preview); with --compare a reference screenshot, the
    /// comparison image (file_cmp.png) and the share of differing pixels (file.txt).</summary>
    private void SaveScreen(string file, string? reference)
    {
        if (Shown is not { Kind: NodeKind.Screen, Data: JsonObject screen })
        {
            File.WriteAllText(file + ".txt", "no screen selected\n");
            App.BatchFail("no screen selected (--select <HMI>/Screens/<screen>)");
            return;
        }
        var bmp = ScreenPreview.Bitmap(screen, TreeBuilder.Arr(screen["items"]));
        ScenePainter.SavePng(bmp, file);
        if (reference == null) return;
        var cmp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileNameWithoutExtension(file) + "_cmp.png");
        var share = ScenePainter.Compare(bmp, reference, cmp);
        File.WriteAllText(file + ".txt", string.Format(CultureInfo.InvariantCulture, "differing pixels: {0:P2}\n", share));
    }

    /// <summary>Text dump of the visible tree, the detail tabs and the selected tab (option --dump, for checks without a screen).</summary>
    private string DumpState()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("STATUS: " + StatusText.Text);
        sb.AppendLine("TREE:");
        void Walk(TreeNode n, int d)
        {
            sb.AppendLine($"{new string(' ', d * 2)}{(n.IsSelected ? "*" : "-")} {n.Display}  ({n.Kind})");
            if (n.IsExpanded) foreach (var c in n.Children) Walk(c, d + 1);
        }
        foreach (var n in _top) Walk(n, 1);
        sb.AppendLine("DETAIL: " + DetailPath.Text + "  |  " + DetailTitle.Text);
        sb.AppendLine("EDITORS: " + string.Join(" | ", _editors.Select(e => (e == _editor ? "*" : "") + e.Node.Name)));
        sb.AppendLine("INSPECTOR: " + string.Join(" | ", InspectorTabs.Items.OfType<TabItem>().Select(t => (t.IsSelected ? "*" : "") + t.Header)));
        sb.AppendLine("TABS: " + string.Join(" | ", DetailTabs.Items.OfType<TabItem>().Select(t => (t.IsSelected ? "*" : "") + t.Header)));
        switch ((DetailTabs.SelectedItem as TabItem)?.Content)
        {
            case TextBox tb:
                sb.AppendLine(tb.Text.Length > 6000 ? tb.Text[..6000] + "\n…" : tb.Text);
                break;
            case DataGrid g:
                sb.AppendLine(string.Join(" | ", g.Columns.Select(c => c.Header)));
                if (g.ItemsSource is System.Data.DataView v)
                    foreach (var r in v.Cast<System.Data.DataRowView>().Take(60))
                        sb.AppendLine(string.Join(" | ", r.Row.ItemArray.Select(x => x is DBNull ? "" : x?.ToString())));
                break;
            case DockPanel { Children: [TextBlock note, DataGrid { ItemsSource: System.Data.DataView rows }] }:
                sb.AppendLine(note.Text);
                foreach (var r in rows.Cast<System.Data.DataRowView>().Take(60)) sb.AppendLine(string.Join(" | ", r.Row.ItemArray));
                break;
            case TextBlock message:
                sb.AppendLine(message.Text);
                break;
            case DockPanel dp when dp.Children.OfType<Viewbox>().FirstOrDefault() is { } vb:
                sb.AppendLine("Buttons: " + string.Join(", ", dp.Children.OfType<Button>().Select(b => b.Content)));
                var canvas = ((vb.Child as Border)?.Child as Canvas)?.Children.OfType<Canvas>().FirstOrDefault();
                sb.AppendLine($"Preview {canvas?.Width}x{canvas?.Height}, objects {canvas?.Children.Count}");
                foreach (var b in canvas?.Children.OfType<Border>() ?? [])
                    sb.AppendLine($"  {Canvas.GetLeft(b)},{Canvas.GetTop(b)} {b.Width}x{b.Height} {(b.Child as TextBlock)?.Text} {b.Background}");
                break;
        }
        return sb.ToString();
    }

    /// <summary>Selects a node by display-name path segments separated by "/" (each segment: prefix match).</summary>
    private void SelectByPath(string path)
    {
        if (path == "Export" && _exportNode != null)
        {
            OpenNode(_exportNode);
            return;
        }
        var node = _root;
        var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        // the first segment may name a top-level node (the project or a view); otherwise the path starts in the project
        if (segs.Count > 0 && _top.FirstOrDefault(t => t.Display.StartsWith(segs[0], StringComparison.OrdinalIgnoreCase)) is { } top)
        {
            node = top;
            segs.RemoveAt(0);
        }
        foreach (var seg in segs)
        {
            var next = node?.Children.FirstOrDefault(c => c.Display.StartsWith(seg, StringComparison.OrdinalIgnoreCase));
            if (next == null) break;
            node!.IsExpanded = true;
            node = next;
        }
        if (node == null) return;
        // a node far down a long tree has no item yet, so the tree does not report it as selected: show it directly
        static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
        foreach (var other in _top.SelectMany(All).Where(n => n != node && n.IsSelected)) other.IsSelected = false;
        // the other top-level nodes close, so that the node is in sight
        var root = node;
        while (root.Parent != null) root = root.Parent;
        foreach (var other in _top.Where(t => t != root)) other.IsExpanded = false;
        node.IsExpanded = true;
        node.IsSelected = true;
        if (Tree.SelectedItem != node) ShowNode(node);
    }

    // ---------- opening ----------

    /// <summary>"Open project": every file the parser reads, for every supported TIA Portal version (projects .apNN,
    /// sessions of multiuser projects .amcNN and .alsNN, project archives .zapNN, global libraries .alNN, library archives .zalNN;
    /// V21.1: .ap21_1 and so on).</summary>
    public static string TiaFileFilter()
    {
        var nums = TiaVersion.Supported.Select(v => v.ToString()[1..].Replace('.', '_')).ToList();
        var label = string.Join(", ", TiaVersion.Supported.Select(v => v.ToString()));
        string Pat(params string[] kinds) => string.Join(";", kinds.SelectMany(k => nums.Select(n => $"*.{k}{n}")));
        return $"All TIA files – {label} ({Pat("ap", "zap", "al", "zal")})|{Pat("ap", "amc", "als", "zap", "al", "zal")}|" +
               $"Projects ({Pat("ap")})|{Pat("ap")}|Multiuser sessions ({Pat("amc", "als")})|{Pat("amc", "als")}|Project archives ({Pat("zap")})|{Pat("zap")}|" +
               $"Global libraries ({Pat("al")})|{Pat("al")}|Library archives ({Pat("zal")})|{Pat("zal")}|" +
               Step7Views.FileFilter + "|All files (*.*)|*.*";
    }

    private void OnOpenFile(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Open project", Filter = TiaFileFilter() };
        if (dlg.ShowDialog(this) == true) _ = LoadAsync(dlg.FileName);
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        if (_path != null) _ = LoadAsync(_path);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) _ = LoadAsync(files[0]);
    }

    private async Task LoadAsync(string path)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        SetBusy(true, $"Reading {path} …");
        if (OpenPEData.Projects.Step7.Step7Project.Probe(path))
        {
            await LoadStep7Async(path, cts);
            return;
        }
        try
        {
            var (project, res) = await ParserRunner.OpenAsync(path, cts.Token);
            if (cts.IsCancellationRequested)
            {
                project?.Dispose();
                return;
            }
            if (project == null || res.Json == null)
            {
                SetBusy(false, "Error while reading.");
                ShowError(res.Reason ?? "The project could not be read.", res.Reason is null ? res.StdErr : "");
                return;
            }
            _path = path;
            CloseProject();
            _project = project;
            _root = TreeBuilder.Build(res.Json, Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/')));
            _analysis = new AnalysisContext(res.Json, path, _root.Name)
            {
                ParserMessages = string.IsNullOrWhiteSpace(res.StdErr) ? null : res.StdErr.Trim(),
                TiaVersion = project.Version.ToString(),
                Navigate = kind => { if (RootNode(kind) is { } n) n.IsSelected = true; },
                Status = text => SetBusy(false, text),
                Root = _root,
                ExportSources = ExportProjectSourcesAsync,
            };
            _top.Clear();
            _top.Add(_root);
            // TIA shows these next to the project tree (task card "Libraries", tab "Plant objects")
            if (TreeBuilder.LibraryNode(res.Json) is { } libs) _top.Add(libs);
            if (TreeBuilder.PlantObjectsNode(res.Json) is { } plant) _top.Add(plant);
            _exportNode = AnalysisViews.ExportNode();
            ExportButton.IsEnabled = true;
            if (_onlineNode != null) _top.Add(_onlineNode);
            RememberProject(path);
            Title = AppVersion.Title(_root.Name);
            ReloadButton.IsEnabled = true;
            CloseLostEditors();
            _root.IsSelected = true;
            FillLanguages(res.Json);
            // the figures of the file are in the overview; here only what needs attention
            var errors = res.Json["statistics"]?["hashErrors"]?.ToString();
            SetBusy(false, $"{path}  ·  TIA Portal {project.Version}" +
                           (errors is null or "0" ? "" : $"  ·  {errors} hash errors") +
                           (string.IsNullOrWhiteSpace(res.StdErr) ? "" : "  ·  parser messages: see Overview"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetBusy(false, "Error while reading.");
            ShowError(ex.Message, ex.ToString());
        }
    }

    /// <summary>Closes the project shown and ends its background runs, before another one takes its place.</summary>
    private void CloseProject()
    {
        _project?.Dispose();
        _project = null;
        _step7?.Dispose();
        _step7 = null;
        _step7Content = null;
        _analysis = null;
        _exportNode = null;
        ExportButton.IsEnabled = false;
        _references = null;
        _progInfo?.Cts.Cancel();
        _compiled?.Cts.Cancel();
        _verify?.Cts.Cancel();
        _xref?.Cts.Cancel();
        _progInfo = null;
        _compiled = null;
        _verify = null;
        _xref = null;
    }

    /// <summary>The project to open again at the next start (not for command line runs that write a file).</summary>
    private static void RememberProject(string path)
    {
        if (Environment.GetCommandLineArgs().Any(a => a is "--dump" or "--snapshot" or "--screen-png")) return;
        var settings = ViewerSettings.Current.Clone();
        settings.LastProject = Path.GetFullPath(path);
        settings.RecentProjects = WithRecent(settings.RecentProjects, settings.LastProject);
        settings.Save();
    }

    /// <summary>A view node at the top level of the tree.</summary>
    private TreeNode? RootNode(NodeKind kind) => _top.FirstOrDefault(c => c.Kind == kind);

    /// <summary>Starts a background parser run once per loaded project and returns its task; a failed run stays until
    /// "Try again".</summary>
    private Task<T> Ensure<T>(ref ParserRun<T>? field, Func<ParserRun<T>, Task<T>> start)
    {
        if (_project == null) return Task.FromException<T>(new InvalidOperationException("No project loaded."));
        if (field is { Task: { } running } && field.Project == _project) return running;
        var run = field = new ParserRun<T>(_project);
        run.Task = start(run);
        return run.Task;
    }

    private Task<JsonObject> EnsureVerify() => Ensure(ref _verify, RunVerify);

    private async Task<JsonObject> RunVerify(ParserRun<JsonObject> run)
    {
        SetBusy(true, "Checking integrity …");
        try
        {
            var res = await ParserRunner.RunAsync(run.Project, run.Cts.Token, "--verify", "--json");
            if (res.Json is not JsonObject v)
                throw new InvalidOperationException("The check returned no JSON." + StdErrTail(res.StdErr));
            var ok = v["ok"]?.GetValue<bool>() == true;
            if (_verify == run)
            {
                if (RootNode(NodeKind.Verify) is { } node)
                {
                    node.Data = v;
                    node.Suffix = ok ? "OK" : "ERROR";
                }
                SetBusy(false, ok ? "Integrity check: all OK." : "Integrity check: deviations found.");
            }
            return v;
        }
        catch (Exception ex)
        {
            if (_verify == run && ex is not OperationCanceledException) SetBusy(false, "Check failed.");
            throw;
        }
    }

    private Task<JsonObject?> EnsureXref() => Ensure(ref _xref, RunXref);

    /// <summary>Reads XRef.db (parser --xref) for the overview; the cross-references of an object use it for blocks without a readable program.</summary>
    private async Task<JsonObject?> RunXref(ParserRun<JsonObject?> run)
    {
        SetBusy(true, "Reading cross-references from XRef.db …");
        try
        {
            var res = await ParserRunner.RunAsync(run.Project, run.Cts.Token, "--xref");
            if (res.Json is not JsonObject x)
            {
                if (res.ExitCode != 0)
                    throw new InvalidOperationException("The parser returned no cross-references." + StdErrTail(res.StdErr));
                if (_xref == run)
                {
                    if (RootNode(NodeKind.CrossRefs) is { } none) none.Suffix = "no XRef.db";
                    SetBusy(false, "The project contains no XRef.db.");
                }
                return null;
            }
            if (_xref == run)
            {
                var refs = x["references"] is JsonArray r ? r.Count : 0;
                if (RootNode(NodeKind.CrossRefs) is { } node)
                {
                    node.Data = x;
                    node.Suffix = refs.ToString(CultureInfo.InvariantCulture);
                }
                SetBusy(false, $"Cross-references: {refs} usages, {(x["addresses"] as JsonArray)?.Count ?? 0} addresses " +
                               $"({x["staleRelations"]} entries for deleted objects hidden).");
            }
            return x;
        }
        catch (Exception ex)
        {
            if (_xref == run && ex is not OperationCanceledException) SetBusy(false, "Cross-references could not be read.");
            throw;
        }
    }

    /// <summary>Tab of the overview with the result of a background parser run (integrity check or cross-references):
    /// loading, the error with "Try again", or the result with its own tabs.</summary>
    private UIElement RunTab(TreeNode overview, NodeKind kind)
    {
        Task task = kind == NodeKind.Verify ? EnsureVerify() : EnsureXref();
        if (!task.IsCompletedSuccessfully)
            return kind == NodeKind.Verify
                ? RunState(overview, task, "Checking integrity …", () => _verify = null)
                : RunState(overview, task, "Reading cross-references from XRef.db …", () => _xref = null);
        JsonNode? data = ((Task<JsonObject?>)task).Result;
        if (data == null) return StatePanel(NoXrefText, false, null);
        var inner = new TabControl();
        foreach (var (header, create) in DetailViews.Tabs(new TreeNode(kind == NodeKind.Verify ? "Integrity check" : "Cross-references", kind, data)))
            inner.Items.Add(new TabItem { Header = header, Tag = kind == NodeKind.CrossRefs && BaseHeader(header) == "Usages" ? () => StoredUsages(create(), data) : create });
        inner.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == inner && inner.SelectedItem is TabItem { Content: null, Tag: Func<UIElement> make } t) t.Content = make();
        };
        if (inner.Items.Count > 0) ((TabItem)inner.Items[0]!).IsSelected = true;
        return inner;
    }

    private const string NoXrefText = "The project contains no XRef.db, so there are no cross-references. " +
        "TIA Portal creates it in the project folder under XRef.";

    private IEnumerable<TreeNode> FindProgInfoNodes()
    {
        IEnumerable<TreeNode> Walk(TreeNode n) => (n.Kind == NodeKind.ProgramInfo ? [n] : Enumerable.Empty<TreeNode>())
            .Concat(n.Children.SelectMany(Walk));
        return _root == null ? [] : Walk(_root);
    }

    /// <summary>The parser run --proginfo, once per loaded project (it covers all PLCs).</summary>
    private Task<JsonArray> EnsureProgInfo() => Ensure(ref _progInfo, RunProgInfo);

    private async Task<JsonArray> RunProgInfo(ParserRun<JsonArray> run)
    {
        SetBusy(true, "Loading program info …");
        var sw = Stopwatch.StartNew();
        try
        {
            var res = await ParserRunner.RunAsync(run.Project, run.Cts.Token, "--proginfo");
            if (res.Json?["plcs"] is not JsonArray plcs)
                throw new InvalidOperationException("The parser returned no program info." + StdErrTail(res.StdErr));
            if (_progInfo == run) SetBusy(false, $"Program info: {plcs.Count} PLC, read in {sw.Elapsed.TotalSeconds:0.0} s.");
            return plcs;
        }
        catch (Exception ex)
        {
            if (_progInfo == run && ex is not OperationCanceledException) SetBusy(false, "Program info could not be read.");
            throw;
        }
    }

    /// <summary>Views of a node "Program info" once the run is done, otherwise a loading or error panel.</summary>
    private IEnumerable<TabItem> ProgInfoViews(TreeNode node)
    {
        var task = EnsureProgInfo();
        if (!task.IsCompletedSuccessfully)
        {
            var state = RunState(node, task, "Loading program info …", () => _progInfo = null);
            return [View("Program info", () => state)];
        }
        var plc = TreeBuilder.Str(node.Data?["plc"]);
        return task.Result.OfType<JsonObject>().FirstOrDefault(p => TreeBuilder.Str(p["name"]) == plc) is { } pi
            ? ProgramInfoViews.Tabs(pi).Select(t => View(t.Item1, t.Item2))
            : [View("Info", () => StatePanel($"The parser returns no program info for the PLC \"{plc}\".", false, null))];
    }

    /// <summary>Panel for a run that has not succeeded yet: loading (the node is shown again when the run ends) or the
    /// error with "Try again" (<paramref name="reset"/> drops the failed run).</summary>
    private FrameworkElement RunState(TreeNode node, Task task, string loading, Action reset)
    {
        if (task.IsFaulted)
            return StatePanel(task.Exception!.InnerException!.Message, false, () =>
            {
                reset();
                Refresh(node);
            });
        if (!task.IsCompleted)
            task.ContinueWith(_ => Refresh(node), CancellationToken.None, TaskContinuationOptions.None,
                TaskScheduler.FromCurrentSynchronizationContext());
        return StatePanel(loading, true, null);
    }

    private static FrameworkElement StatePanel(string text, bool busy, Action? retry)
    {
        var panel = new StackPanel { Margin = new Thickness(18), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14,
            Foreground = retry == null ? (System.Windows.Media.Brush)Application.Current.FindResource("Muted") : System.Windows.Media.Brushes.Firebrick,
        });
        if (busy)
            panel.Children.Add(new ProgressBar
            {
                IsIndeterminate = true, Height = 8, Width = 320, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            });
        if (retry != null)
        {
            var b = new Button
            {
                Content = "Try again", Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            b.Click += (_, _) => retry();
            panel.Children.Add(b);
        }
        return panel;
    }

    private void SetBusy(bool busy, string text)
    {
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = text;
        Cursor = busy ? Cursors.AppStarting : null;
    }

    private void ShowError(string message, string details)
    {
        var text = message + (string.IsNullOrWhiteSpace(details) ? "" : "\n\n" + Tail(details, 3000));
        if (App.Batch)
        {
            App.BatchFail(text);
            return;
        }
        MessageBox.Show(this, text, "OpenPEData Viewer", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : "…" + s[^n..];

    private static string StdErrTail(string stderr) => string.IsNullOrWhiteSpace(stderr) ? "" : "\n\n" + Tail(stderr.Trim(), 3000);

    // ---------- tree / details ----------

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    /// <summary>Last chosen tab per node kind; first visit uses <see cref="DefaultTab"/>.</summary>
    private readonly Dictionary<NodeKind, string> _lastTab = [];

    private static string[] DefaultTabs(NodeKind k) => k switch
    {
        NodeKind.TagTable or NodeKind.AllTags => ["Tags"],
        NodeKind.Screen or NodeKind.LibVersion => ["Preview"],
        NodeKind.Block => ["Program", "Interface", "Elements"],
        NodeKind.PlcType => ["Elements", "Values"],
        NodeKind.Verify => ["Properties"],
        NodeKind.CrossRefs => ["Usages"],
        NodeKind.ProgramInfo => ["Resources"],
        NodeKind.OnlineBlock => ["Values", "Program", "Networks", "Source", "Statements"],
        NodeKind.BlockFile => ["Networks"],
        NodeKind.Step7Block => ["Sequencer", "SCL", "Networks", "Values", "Interface"],
        _ => [],
    };

    private NodeKind? _shownKind;

    /// <summary>Language of the option --lang.</summary>
    private string? _startLanguage;

    /// <summary>Languages of the screen preview: the runtime languages of all HMI devices (parser runtimeLanguages, in their order);
    /// the start value is --lang, else the first one. Empty without HMI.</summary>
    private void FillLanguages(JsonNode json)
    {
        var langs = TreeBuilder.Arr(json["project"]?["devices"])
            .SelectMany(d => TreeBuilder.Arr(d["hmi"]))
            .SelectMany(h => TreeBuilder.Arr(h["runtimeLanguages"]))
            .Where(l => l["enable"] is not JsonValue en || !en.TryGetValue<bool>(out var b) || b)
            .OrderBy(l => l["order"] is JsonValue o && o.TryGetValue<int>(out var i) ? i : int.MaxValue)
            .Select(l => TreeBuilder.Str(l["language"])).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        // --lang also when no device has the language; a choice from another project only when this one has it
        if (_startLanguage is { } start && !langs.Contains(start)) langs.Insert(0, start);
        if (!langs.Contains(ScreenRenderer.Language)) ScreenRenderer.Language = null;
        ScreenRenderer.Language ??= langs.FirstOrDefault();
        ScreenPreview.Languages = langs!;
    }

    private void OnSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TreeNode node) ShowNode(node);
    }

    private static TabItem View(string header, Func<UIElement> create) => new() { Header = header, Tag = create, Padding = new Thickness(10, 4, 10, 4) };

    /// <summary>The views of a node.</summary>
    private IEnumerable<TabItem> Views(TreeNode node)
    {
        static IEnumerable<TabItem> All(IEnumerable<(string Header, Func<UIElement> Create)> tabs) => tabs.Select(t => View(t.Header, t.Create));
        if (node.Kind is NodeKind.BlockFiles or NodeKind.BlockFile) return All(BlockFileTabs(node));
        if (Step7Views.IsStep7(node.Kind)) return All(Step7Views.Tabs(node));
        if (IsOnline(node.Kind)) return All(OnlineTabs(node));
        if (node.Kind == NodeKind.ProgramInfo) return ProgInfoViews(node);
        if (AnalysisViews.IsView(node.Kind)) return All(AnalysisViews.Tabs(node, _analysis));
        // the project: the overview first, with the integrity check and the cross references (parser runs started when opened)
        if (node == _root && _analysis != null)
            return [.. All(AnalysisViews.Tabs(new TreeNode("Overview", NodeKind.Overview), _analysis)),
                View("Integrity check", () => RunTab(node, NodeKind.Verify)), View("Cross-references", () => RunTab(node, NodeKind.CrossRefs)),
                .. All(DetailViews.Tabs(node)).Where(t => BaseHeader((string)t.Header) != "Content")];
        return [.. All(DetailViews.Tabs(node)), .. All(CompiledTabs(node))];
    }

    private static string BaseHeader(string h)
    {
        var i = h.IndexOf(" (", StringComparison.Ordinal);
        return i < 0 ? h : h[..i];
    }
}

public sealed class RelayCommand(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
