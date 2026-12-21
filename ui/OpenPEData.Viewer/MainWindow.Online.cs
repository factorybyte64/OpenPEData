using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Online.S7Comm;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online;

namespace OpenPEData.Viewer;

/// <summary>A connected CPU as a node next to the project: status, blocks with source and values, tags, diagnostic
/// buffer, program status. The viewer never writes to the CPU and never changes its operating state.</summary>
public partial class MainWindow
{
    private S7CommPlusConnection? _plc;
    private TreeNode? _onlineNode;
    /// <summary>Canceled when the connection is closed: ends running requests and the program status.</summary>
    private CancellationTokenSource? _onlineCts;
    /// <summary>The running program status; one at a time.</summary>
    private CancellationTokenSource? _monitorCts;
    /// <summary>The running monitoring; it removes its measuring points and ends its session when it is cancelled.</summary>
    private Task? _monitorPump;

    internal static bool IsOnline(NodeKind kind) => kind is NodeKind.Online or NodeKind.OnlineStatus or NodeKind.OnlineStation or NodeKind.OnlineBlocks
        or NodeKind.OnlineBlock or NodeKind.OnlineTags or NodeKind.OnlineDiagnostics;

    /// <summary>The nodes of a connected CPU, in the order of the "Online" part of the tree.</summary>
    internal static TreeNode BuildOnlineNode(string host, IReadOnlyList<OnlineBlock> blocks)
    {
        var online = new TreeNode("Online", NodeKind.Online, null, host) { IsExpanded = true };
        online.Add(new TreeNode("Status", NodeKind.OnlineStatus));
        var folder = online.Add(new TreeNode("Program blocks", NodeKind.OnlineBlocks, null,
            blocks.Count.ToString(CultureInfo.InvariantCulture)) { Tag = blocks });
        foreach (var b in blocks)
            folder.Add(new TreeNode(b.Name, NodeKind.OnlineBlock, null, b.Type + b.Number.ToString(CultureInfo.InvariantCulture)) { Tag = b });
        online.Add(new TreeNode("PLC tags", NodeKind.OnlineTags));
        online.Add(new TreeNode("Diagnostic buffer", NodeKind.OnlineDiagnostics));
        return online;
    }

    private async void OnConnectCpu(object sender, RoutedEventArgs e)
    {
        if (_plc != null || _s7 != null)
        {
            Disconnect("Disconnected.");
            return;
        }
        var dialog = new ConnectDialog(ViewerSettings.Current.LastOnlineHost, ViewerSettings.Current.LastOnlineProtocol) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await ConnectAsync(dialog.Host, dialog.Password.Length == 0 ? null : dialog.Password, dialog.Protocol, dialog.Rack, dialog.Slot);
    }


    /// <summary>Requests to the CPU that fill a tab and have not ended yet.</summary>
    private static int _onlineRequests;

    /// <summary>Waits until the tabs that read from the CPU are filled (for --snapshot).</summary>
    private async Task OnlineIdleAsync()
    {
        for (var i = 0; i < 300 && _onlineRequests > 0; i++) await Task.Delay(100);
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>The assessment of every code block of the connected CPU, by "FB12".</summary>
    private readonly Dictionary<string, BlockMonitorAssessment> _assessments = new(StringComparer.Ordinal);
    private readonly List<string> _onlineLog = [];
    /// <summary>The user released monitoring from the debug information for the connected real CPU.</summary>
    private bool _onlineSimulation;

    private void OnlineLog(string line) => _onlineLog.Add($"{DateTime.Now:HH:mm:ss}  {line}");

    /// <summary>Assesses every code block (no measuring point is set) and marks it in the tree.</summary>
    private async Task AssessBlocksAsync(S7CommPlusConnection plc, TreeNode online, CancellationToken stop)
    {
        _onlineRequests++;
        try
        {
            var rules = await plc.ReadMonitorSafetyAsync(stop);
            _onlineSimulation = rules.Simulation;
            OnlineLog(rules.MonitoringAllowed ? "Monitoring: allowed for this CPU" : "Monitoring refused: " + rules.Refusal);
            var nodes = online.Children.Where(n => n.Kind == NodeKind.OnlineBlocks).SelectMany(n => n.Children)
                .Where(n => n.Tag is OnlineBlock { Type: "OB" or "FB" or "FC" }).ToList();
            foreach (var node in nodes)
            {
                if (stop.IsCancellationRequested || !ReferenceEquals(_plc, plc)) return;
                var block = (OnlineBlock)node.Tag!;
                BlockMonitorAssessment a;
                try { a = await plc.AssessBlockMonitoringAsync(block.Type, block.Number, stop); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { a = new BlockMonitorAssessment(block, BlockMonitorVerdict.Refused, ex.Message, 0, false, false); }
                _assessments[block.Type + block.Number] = a;
                MarkBlock(node, a);
                OnlineLog($"{block.Type}{block.Number} {block.Name}: {OnlineViews.VerdictWord(a.Verdict)} ({a.Reason})");
            }
            OnlineLog($"{nodes.Count} code blocks assessed, no measuring point set");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            OnlineLog("Assessment: " + ex.Message);
        }
        catch (OperationCanceledException) { }
        finally { _onlineRequests--; }
    }

    /// <summary>The dot of a block: green when its program status can be shown, else the colour of the verdict.</summary>
    internal static void MarkBlock(TreeNode node, BlockMonitorAssessment a)
    {
        node.Badge = OnlineViews.VerdictBrush(a.Verdict);
        node.BadgeTip = (a.CanMonitor ? "Program status: " : "No program status: ") + OnlineViews.VerdictWord(a.Verdict) + "\n" + a.Reason;
    }

    /// <param name="address">Host name or IP address, with :port if the port is not 102.</param>
    /// <param name="protocol">auto, s7commplus or s7comm.</param>
    private async Task ConnectAsync(string address, string? password, string protocol = "s7commplus", int rack = 0, int? slot = null)
    {
        if (_plc != null || _s7 != null) Disconnect("Disconnected.");
        var settings = ViewerSettings.Current;
        var (host, port) = SplitPort(address);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.OnlineTimeoutSeconds, 1, 600));
        if (protocol != "s7commplus")
        {
            var s7Options = new S7CommOptions
            {
                Port = port, Rack = rack, Slot = slot, Password = password, Timeout = timeout,
                AllowWrite = settings.S7AllowWrite,
                AllowInputAndPeripheryWrite = settings.S7AllowWrite && settings.S7AllowInputAndPeripheryWrite,
                AllowStateChange = settings.S7AllowStateChange,
                AllowDownload = settings.S7AllowDownload,
                Audit = settings.S7Audit ? S7CommAuditLog.File(ViewerSettings.AuditFile) : null,
            };
            if (protocol == "s7comm")
            {
                await ConnectS7CommAsync(address, host, s7Options, protocol);
                return;
            }
            ConnectButton.IsEnabled = false;
            SetBusy(true, $"Identifying the CPU at {address} …");
            var family = await S7CommConnection.DetectFamilyAsync(host, s7Options);
            ConnectButton.IsEnabled = true;
            if (family is not null and not S7CommFamily.S7_1200 and not S7CommFamily.S7_1500)
            {
                await ConnectS7CommAsync(address, host, s7Options, protocol);
                return;
            }
        }
        var options = new S7CommPlusOptions
        {
            Port = port,
            Password = password,
            Timeout = timeout,
        };
        ConnectButton.IsEnabled = false;
        SetBusy(true, $"Connecting to {address} …");
        S7CommPlusConnection? plc = null;
        try
        {
            plc = await S7CommPlusConnection.ConnectAsync(host, options);
            var blocks = await plc.GetBlocksAsync();
            _plc = plc;
            _onlineCts = new CancellationTokenSource();
            _onlineNode = BuildOnlineNode(address, blocks);
            _top.Add(_onlineNode);
            _assessments.Clear();
            _onlineLog.Clear();
            _onlineSimulation = false;
            OnlineLog($"Connected to {address}, {(plc.IsEncrypted ? "encrypted" : "not encrypted")}, {blocks.Count} blocks");
            _ = AssessBlocksAsync(plc, _onlineNode, _onlineCts.Token);
            ConnectText.Text = "Disconnect";
            SaveConnection(address, protocol);
            SetBusy(false, $"Connected to {address}  ·  {(plc.IsEncrypted ? "encrypted" : "not encrypted")}  ·  read-only");
            _onlineNode.Children[0].IsSelected = true;
        }
        catch (Exception ex)
        {
            plc?.Dispose();
            SetBusy(false, "Not connected.");
            ShowError(ex is PlcAccessDeniedException ? "The CPU refused the password." : ex.Message, "");
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private void Disconnect(string status)
    {
        _monitorCts?.Cancel();
        _monitorCts = null;
        _onlineCts?.Cancel();
        _onlineCts = null;
        var plc = _plc;
        _plc = null;
        var s7 = _s7;
        _s7 = null;
        _s7Options = null;
        if (_onlineNode != null)
        {
            var shown = Tree.SelectedItem as TreeNode;
            while (shown?.Parent != null) shown = shown.Parent;
            _top.Remove(_onlineNode);
            if (ReferenceEquals(shown, _onlineNode))
            {
                DetailTabs.Items.Clear();
                DetailPath.Text = "";
                DetailTitle.Text = "";
                if (_root != null) _root.IsSelected = true;
            }
            _onlineNode = null;
        }
        ConnectText.Text = "Connect to CPU";
        // closing ends the session; it waits for a request in progress, so not on the UI thread
        if (plc != null) Task.Run(plc.Dispose);
        if (s7 != null) Task.Run(s7.Dispose);
        SetBusy(false, status);
    }

    /// <summary>Closing the window ends the session with the CPU.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _monitorCts?.Cancel();
        // a monitoring in progress removes its measuring points and ends its session before the process ends
        try { _monitorPump?.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
        _onlineCts?.Cancel();
        _plc?.Dispose();
        _plc = null;
        _s7?.Dispose();
        _s7 = null;
        base.OnClosed(e);
    }

    private TreeNode? _blockFilesNode;

    /// <summary>The start button of the program status tab shown last, for the start option --monitor.</summary>
    private Button? _monitorStart;

    /// <summary>Time without a sample after which the program status says that the block is not executed.</summary>
    private static readonly TimeSpan NoStatusAfter = TimeSpan.FromSeconds(3);
    private static readonly Brush ActivityLive = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    private static readonly Brush ActivityIdle = new SolidColorBrush(Color.FromRgb(0xB8, 0xBE, 0xC6));

    /// <summary>The nodes of a folder with block files: the blocks by type and number.</summary>
    internal static TreeNode BuildBlockFilesNode(string folder, IReadOnlyList<BlockFile> blocks)
    {
        var root = new TreeNode("Block files", NodeKind.BlockFiles, null, System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'))) { IsExpanded = true, Tag = blocks };
        string[] order = ["OB", "FB", "FC"];
        foreach (var b in blocks.OrderBy(b => Array.IndexOf(order, b.Networks.Block.Type)).ThenBy(b => b.Networks.Block.Number))
        {
            var block = b.Networks.Block;
            var node = root.Add(new TreeNode(block.Name.Length > 0 ? block.Name : block.Type + block.Number, NodeKind.BlockFile, null,
                block.Type + block.Number.ToString(CultureInfo.InvariantCulture)) { Tag = b });
            // files without code points only show the structure: no dot
            if (b.Assessment.Verdict != BlockMonitorVerdict.Refused) MarkBlock(node, b.Assessment);
        }
        return root;
    }

    private void OnOpenBlockFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder with block files" };
        if (dialog.ShowDialog(this) == true) OpenBlockFiles(dialog.FolderName);
    }

    /// <summary>Shows the code blocks of a folder next to the project. No connection is made.</summary>
    private void OpenBlockFiles(string folder)
    {
        IReadOnlyList<BlockFile> blocks;
        try { blocks = BlockFiles.Read(folder); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError(ex.Message, "");
            return;
        }
        if (blocks.Count == 0)
        {
            ShowError("The folder holds no block files.", "A block folder holds the XML parts of a code block (2533_n_BodyDescription.xml), as an upload from a CPU writes them.");
            return;
        }
        if (_blockFilesNode != null) _top.Remove(_blockFilesNode);
        _blockFilesNode = BuildBlockFilesNode(folder, blocks);
        _top.Add(_blockFilesNode);
        _blockFilesNode.Children[0].IsSelected = true;
        SetBusy(false, $"{blocks.Count} blocks from {folder}");
    }

    private static IEnumerable<(string Header, Func<UIElement> Create)> BlockFileTabs(TreeNode node)
    {
        switch (node.Tag)
        {
            case IReadOnlyList<BlockFile> blocks:
                yield return ("Blocks", () => OnlineViews.Blocks([.. blocks.Select(b => b.Networks.Block)]));
                break;
            case BlockFile file:
                yield return ("Networks", () => new NetworkDiagrams(file.Networks).View);
                yield return ("Assessment", () => OnlineViews.Assessment(file.Assessment));
                break;
        }
    }

    private IEnumerable<(string Header, Func<UIElement> Create)> OnlineTabs(TreeNode node)
    {
        if (_s7 != null)
        {
            foreach (var tab in S7CommTabs(node)) yield return tab;
            yield break;
        }
        if (_plc is not { } plc || _onlineCts is not { } cts) yield break;
        var stop = cts.Token;
        switch (node.Kind)
        {
            case NodeKind.Online or NodeKind.OnlineStatus:
                yield return ("CPU", () => FromCpu(async () =>
                {
                    var s = await plc.GetStatusAsync(stop);
                    return OnlineViews.Status(s, plc, () => Refresh(node), () => Disconnect("Disconnected."));
                }));
                yield return ("Monitoring rules", () => FromCpu(async () => OnlineViews.MonitoringRules(await plc.ReadMonitorSafetyAsync(stop))));
                yield return ("Log", () => OnlineViews.Log(_onlineLog));
                break;
            case NodeKind.OnlineBlocks when node.Tag is IReadOnlyList<OnlineBlock> blocks:
                yield return ("Blocks", () => OnlineViews.Blocks(blocks));
                break;
            case NodeKind.OnlineBlock when node.Tag is OnlineBlock block:
                if (block.Type == "DB")
                    yield return ("Values", () => FromCpu(async () => OnlineViews.DbValues(await plc.ReadDbValuesAsync(block.Number, stop), () => Refresh(node))));
                if (block.Type is "OB" or "FB" or "FC")
                    yield return ("Networks", () => FromCpu(async () =>
                    {
                        var diagrams = new NetworkDiagrams(await plc.ReadBlockNetworksAsync(block.Type, block.Number, stop));
                        // a block without LAD or FBD networks: its source text
                        return diagrams.HasDiagrams ? diagrams.View : OnlineViews.Source(await plc.ReadBlockSourceAsync(block.Type, block.Number, stop));
                    }));
                yield return ("Source", () => FromCpu(async () => OnlineViews.Source(await plc.ReadBlockSourceAsync(block.Type, block.Number, stop))));
                if (block.Type is "OB" or "FB" or "FC")
                {
                    yield return ("Program status", () => ProgramStatus(plc, block));
                    yield return ("Assessment", () => FromCpu(async () =>
                        {
                            var a = await plc.AssessBlockMonitoringAsync(block.Type, block.Number, stop);
                            _assessments[block.Type + block.Number] = a;
                            MarkBlock(node, a);
                            return OnlineViews.Assessment(a);
                        }));
                }
                break;
            case NodeKind.OnlineTags:
                yield return ("Tags", () => FromCpu(async () => OnlineViews.Tags(await plc.ReadTagsAsync(true, stop), () => Refresh(node))));
                break;
            case NodeKind.OnlineDiagnostics:
                yield return ("Diagnostic buffer", () => FromCpu(async () => OnlineViews.Diagnostics(await plc.GetDiagnosticsAsync(stop), () => Refresh(node))));
                yield return ("Alarms", () => FromCpu(async () => OnlineViews.Alarms(await plc.ReadAlarmsAsync(false, stop), () => Refresh(node))));
                yield return ("Hardware", () => FromCpu(async () => OnlineViews.Hardware(await plc.ReadHardwareAsync(stop), () => Refresh(node))));
                yield return ("PROFINET", () => FromCpu(async () => OnlineViews.Profinet(await plc.ReadProfinetInterfaceAsync(stop), () => Refresh(node))));
                break;
        }
    }

    /// <summary>A tab that is filled when the CPU has answered; an error is shown in its place.</summary>
    private static UIElement FromCpu(Func<Task<UIElement>> load)
    {
        var host = new ContentControl { Content = StatePanel("Reading from the CPU …", true, null) };
        async void Run()
        {
            _onlineRequests++;
            try
            {
                host.Content = await load();
            }
            catch (OperationCanceledException)
            {
                host.Content = StatePanel("Canceled.", false, null);
            }
            catch (Exception ex)
            {
                host.Content = StatePanel(ex.Message, false, Run);
            }
            finally
            {
                _onlineRequests--;
            }
        }
        Run();
        return host;
    }

    /// <summary>Program status of a code block: started by the user after a confirmation, stopped with the button, by
    /// leaving the tab or by disconnecting.</summary>
    private UIElement ProgramStatus(S7CommPlusConnection plc, OnlineBlock block)
    {
        var start = new Button { Content = "Start monitoring", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left };
        _monitorStart = start;
        var note = new TextBlock
        {
            Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            Text = "Sets measuring points in the running program. S7-1500 with firmware V2.5 or later.",
        };
        var text = new TextBox
        {
            IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(8), FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var bar = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        DockPanel.SetDock(start, Dock.Left);
        bar.Children.Add(start);
        bar.Children.Add(note);
        // call environment of a function or function block: every call, or one call path read from the CPU
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var environment = new ComboBox
        {
            IsEditable = true, Width = 300, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Call environment: empty for every call, an instance data block (DB18), an instance path or a call path from the list",
            Visibility = block.Type is "FB" or "FC" ? Visibility.Visible : Visibility.Collapsed,
        };
        bool environmentsRead = false;
        environment.DropDownOpened += async (_, _) =>
        {
            if (environmentsRead) return;
            environmentsRead = true;
            string typed = environment.Text;
            environment.Items.Add(new ComboBoxItem { Content = "Reading the call sites …", IsEnabled = false });
            try
            {
                var list = await plc.ReadCallEnvironmentsAsync(block.Type, block.Number, _onlineCts?.Token ?? CancellationToken.None);
                environment.Items.Clear();
                environment.Items.Add(new ComboBoxItem { Content = "", ToolTip = "Every call (the first call in the cycle)" });
                foreach (var e in list)
                {
                    paths[e.Label] = e.Path;
                    environment.Items.Add(new ComboBoxItem { Content = e.Label, ToolTip = e.Label + (e.InstancePath is { } ip ? "\nInstance " + ip : "") });
                }
                if (list.Count == 0) environment.Items.Add(new ComboBoxItem { Content = "No call found in the program of the CPU", IsEnabled = false });
            }
            catch (Exception ex)
            {
                environment.Items.Clear();
                environment.Items.Add(new ComboBoxItem { Content = ex.Message, IsEnabled = false });
                environmentsRead = false;
            }
            environment.Text = typed;
        };
        DockPanel.SetDock(environment, Dock.Left);
        bar.Children.Insert(1, environment);
        var content = new ContentControl { Content = text };
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        // shown when the monitoring ends by itself; the last values stay below it
        var endedText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x4A, 0x00)) };
        var ended = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xC2)), BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x30)),
            BorderThickness = new Thickness(0, 1, 0, 1), Padding = new Thickness(12, 8, 12, 8), Child = endedText, Visibility = Visibility.Collapsed,
        };
        DockPanel.SetDock(ended, Dock.Top);
        panel.Children.Add(ended);
        var warnInk = endedText.Foreground;
        var warnFill = ended.Background;
        var warnLine = ended.BorderBrush;
        void Ended(string? message, bool info = false)
        {
            endedText.Text = message ?? "";
            endedText.Foreground = info ? (Brush)FindResource("Muted") : warnInk;
            ended.Background = info ? new SolidColorBrush(Color.FromRgb(0xF1, 0xF3, 0xF6)) : warnFill;
            ended.BorderBrush = info ? (Brush)FindResource("Line") : warnLine;
            ended.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        }
        panel.Children.Add(content);
        NetworkDiagrams? diagrams = null;
        // the networks as in the block editor whenever they can be read, the text otherwise
        void ShowContent() => content.Content = diagrams != null ? diagrams.View : text;

        CancellationTokenSource? own = null;
        void Stop()
        {
            own?.Cancel();
        }
        panel.Unloaded += (_, _) => Stop();
        start.Click += async (_, _) =>
        {
            if (own != null)
            {
                Stop();
                return;
            }
            _monitorCts?.Cancel();
            own = _monitorCts = CancellationTokenSource.CreateLinkedTokenSource(_onlineCts?.Token ?? CancellationToken.None);
            var mine = own;
            start.Content = "Stop monitoring";
            note.Text = "Preparing …";
            Ended(null);
            text.TextWrapping = TextWrapping.NoWrap;
            text.Text = "";
            try
            {
                if (diagrams == null)
                {
                    try { diagrams = new NetworkDiagrams(await plc.ReadBlockNetworksAsync(block.Type, block.Number, mine.Token)); }
                    catch (PlcConnectionException) { /* text only */ }
                }
                ShowContent();
                string chosen = environment.Text.Trim();
                var active = System.Diagnostics.Stopwatch.StartNew();   // time since the last sign of life
                var options = new BlockMonitorOptions
                {
                    Progress = new Progress<string>(line => { note.Text = line; OnlineLog("  " + line.Trim()); active.Restart(); }),
                    KeepWaiting = true,   // a block that is not called is waited for, as in the block editor
                    Instance = chosen.Length == 0 ? null : paths.GetValueOrDefault(chosen, chosen),
                };
                OnlineLog($"Monitoring {block.Type}{block.Number} {block.Name} started" + (options.Instance is { } inst ? ", call environment " + inst : ""));
                // A block delivers one sample per execution, that is per PLC cycle. The samples are taken off the window's
                // thread and only the latest one is drawn, a few times per second, so the window stays operable.
                var samples = 0;
                BlockMonitorSample? latest = null, shown = null;
                var pump = Task.Run(async () =>
                {
                    await foreach (var sample in plc.MonitorBlockAsync(block.Type, block.Number, options, mine.Token).ConfigureAwait(false))
                    {
                        Volatile.Write(ref latest, sample);
                        Interlocked.Increment(ref samples);
                    }
                });
                _monitorPump = pump;
                var pause = TimeSpan.FromMilliseconds(250);
                int counted = 0;
                bool idle = false;
                MonitorActivityMark.Fill = ActivityLive;
                MonitorActivity.Visibility = Visibility.Visible;
                while (true)
                {
                    bool ended = pump.IsCompleted;
                    // the mark in the status bar moves on whenever samples arrived since the last look
                    int arrived = Volatile.Read(ref samples);
                    if (arrived != counted)
                    {
                        counted = arrived;
                        active.Restart();
                        double next = Canvas.GetLeft(MonitorActivityMark) is var left && !double.IsNaN(left) ? left + 8 : 0;
                        Canvas.SetLeft(MonitorActivityMark, next > 56 ? -8 : next);
                        if (idle)
                        {
                            idle = false;
                            text.Opacity = 1;
                            MonitorActivityMark.Fill = ActivityLive;
                            Ended(null);
                        }
                    }
                    else if (!idle && !ended && active.Elapsed >= NoStatusAfter)
                    {
                        // nothing arrives: the block is not called at the moment; the monitoring goes on
                        idle = true;
                        Ended("No status information: the block is not executed at the moment.", info: true);
                        note.Text = "Waiting for the block to be executed …";
                        // no values while nothing is executed: the networks keep their size, the text is dimmed
                        if (shown is { Networks.Count: > 0 }) diagrams?.Show([]);
                        text.Opacity = 0.45;
                        MonitorActivityMark.Fill = ActivityIdle;
                        shown = null;
                    }
                    if (!idle && Volatile.Read(ref latest) is { } sample && !ReferenceEquals(sample, shown))
                    {
                        var drawn = System.Diagnostics.Stopwatch.StartNew();
                        shown = sample;
                        text.Text = sample.Text;
                        if (sample.Networks.Count > 0) diagrams?.Show(sample.Networks);
                        else if (sample.Steps.Count > 0) diagrams?.ShowGraph(sample.Steps, sample.Transitions);
                        note.Text = $"Sample {sample.Number}, {sample.Timestamp:HH:mm:ss.fff}";
                        // a large block takes long to draw: leave at least twice that time for input
                        pause = TimeSpan.FromMilliseconds(Math.Clamp(drawn.ElapsedMilliseconds * 2, 250, 2000));
                    }
                    if (ended) break;
                    await Task.WhenAny(pump, Task.Delay(pause));
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);   // pending input first
                }
                await pump;   // an error of the monitoring surfaces here
                double waited = options.SampleTimeout.TotalSeconds;
                if (mine.IsCancellationRequested) note.Text = "Stopped.";
                else if (samples == 0)
                {
                    note.Text = "Ended.";
                    Ended($"Monitoring ended: no sample within {waited:0} seconds, the block is not executed. The measuring points are removed.");
                }
                else
                {
                    note.Text = "Ended.";
                    Ended($"Monitoring ended: no further sample for {waited:0} seconds, the block is no longer executed. The values below are the last ones read. The measuring points are removed.");
                }
            }
            catch (OperationCanceledException)
            {
                note.Text = "Stopped.";
            }
            catch (PlcOperationNotAllowedException ex)
            {
                note.Text = "Not started.";
                text.TextWrapping = TextWrapping.Wrap;
                text.Text = "Monitoring was refused:\n\n" + ex.Message;
                content.Content = text;
            }
            catch (Exception ex)
            {
                note.Text = "Error.";
                Ended("Monitoring ended: " + ex.Message);
            }
            finally
            {
                MonitorActivity.Visibility = Visibility.Collapsed;
                text.Opacity = 1;
                OnlineLog($"Monitoring {block.Type}{block.Number} ended: {(ended.Visibility == Visibility.Visible ? endedText.Text : note.Text)}");
                if (ReferenceEquals(_monitorCts, mine)) _monitorCts = null;
                mine.Dispose();
                own = null;
                start.Content = "Start monitoring";
            }
        };
        return panel;
    }
}
