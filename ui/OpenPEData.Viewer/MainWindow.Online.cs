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
    /// <summary>The running program status of blocks; each removes its measuring points and ends its session when it is cancelled.</summary>
    private readonly HashSet<Task> _monitorPumps = [];

    internal static bool IsOnline(NodeKind kind) => kind is NodeKind.Online or NodeKind.OnlineStation or NodeKind.OnlineBlocks
        or NodeKind.OnlineBlock or NodeKind.OnlineTags or NodeKind.OnlineTagGroup or NodeKind.OnlineDiagnostics
        or NodeKind.OnlineConfiguration or NodeKind.OnlineIoSystem or NodeKind.OnlineDevice or NodeKind.OnlineModule;

    /// <summary>The nodes of a connected CPU. The root has the address as its name and shows the status of the CPU; the
    /// name of the station follows when it is read.</summary>
    internal static TreeNode BuildOnlineNode(string host, IReadOnlyList<OnlineBlock> blocks, TagInfo? tags = null)
    {
        var online = new TreeNode(host, NodeKind.Online) { IsExpanded = true };
        online.Add(new TreeNode("Device configuration", NodeKind.OnlineConfiguration));
        online.Add(new TreeNode("Online & diagnostics", NodeKind.OnlineDiagnostics));
        var folder = online.Add(new TreeNode("Program blocks", NodeKind.OnlineBlocks, null,
            blocks.Count.ToString(CultureInfo.InvariantCulture)) { Tag = blocks });
        foreach (var b in blocks)
            folder.Add(new TreeNode(b.Name, NodeKind.OnlineBlock, null, b.Type + b.Number.ToString(CultureInfo.InvariantCulture)) { Tag = b });
        // every tag at the node itself, below it the tag tables in their groups
        var all = online.Add(new TreeNode("PLC tags", NodeKind.OnlineTags));
        foreach (var table in (tags?.Tables ?? []).OrderBy(t => t.Groups.Count == 0))
        {
            var parent = all;
            foreach (string group in table.Groups)
                parent = parent.Children.FirstOrDefault(n => n.Kind == NodeKind.OnlineTagGroup && n.Name == group) ?? parent.Add(new TreeNode(group, NodeKind.OnlineTagGroup));
            parent.Add(new TreeNode(table.Name, NodeKind.OnlineTags, null, table.Tags.Count.ToString(CultureInfo.InvariantCulture)) { Tag = table });
        }
        return online;
    }

    /// <summary>The tag tables of a CPU and the comments of its tags.</summary>
    internal sealed record TagInfo(IReadOnlyList<Online.S7CommPlus.Blocks.CpuTagTable> Tables, IReadOnlyDictionary<string, string> Comments)
    {
        /// <summary>The tags of a table, or every tag with the name of its table.</summary>
        public IReadOnlyList<OnlineVariable> Of(Online.S7CommPlus.Blocks.CpuTagTable? table, IReadOnlyList<OnlineVariable> tags) =>
            [.. tags.Where(t => table is null || t.Key is { } key && table.Tags.Contains(key)).Select(t => t with
            {
                Table = table is null && t.Key is { } key ? Tables.FirstOrDefault(x => x.Tags.Contains(key))?.Name : null,
                Comment = t.Key is { } own ? Comments.GetValueOrDefault(own) : null,
            })];
    }

    private static async Task<IReadOnlyList<string>> ReadLanguagesAsync(S7CommPlusConnection plc, CancellationToken cancel = default)
    {
        try { return await plc.ReadTextLanguagesAsync(cancel); }
        catch (PlcConnectionException) { return []; }   // the texts in the order of the library
    }

    /// <summary>The language of the texts of a CPU: the one chosen last, that of the system, English, else the first one the
    /// CPU has; null when it has none.</summary>
    internal static string? Language(IReadOnlyList<string> languages, params string?[] wanted) =>
        wanted.Append("en-US").FirstOrDefault(w => w is not null && languages.Contains(w)) ?? languages.FirstOrDefault();

    /// <summary>Shows the texts of the CPU in another language: the other tabs of the CPU are read again when they are shown.</summary>
    private void SetLanguage(S7CommPlusConnection plc, TreeNode status, string language)
    {
        plc.TextLanguage = ViewerSettings.Current.OnlineLanguage = language;
        ViewerSettings.Current.Save();
        foreach (var editor in _editors.Where(e => IsOnline(e.Node.Kind) && e.Node != status).ToList()) Refresh(editor.Node);
    }

    private static async Task<TagInfo> ReadTagInfoAsync(S7CommPlusConnection plc, CancellationToken cancel = default)
    {
        try
        {
            var (tables, comments) = await plc.ReadTagTablesAsync(cancel);
            return new(tables, comments);
        }
        catch (PlcConnectionException) { return new([], new Dictionary<string, string>()); }   // the tags without tables
    }

    private async void OnConnectCpu(object sender, RoutedEventArgs e)
    {
        if (_plc != null || _s7 != null)
        {
            Disconnect("Disconnected.");
            return;
        }
        var dialog = new ConnectDialog(ViewerSettings.Current.LastOnlineHost) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await ConnectAsync(dialog.Host, dialog.Password.Length == 0 ? null : dialog.Password);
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

    /// <summary>A red dot at a block whose program status cannot be shown, with the reason as its tip.</summary>
    internal static void MarkBlock(TreeNode node, BlockMonitorAssessment a)
    {
        node.Badge = a.CanMonitor ? null : OnlineViews.VerdictBrush(a.Verdict);
        node.BadgeTip = a.CanMonitor ? null : "No program status: " + a.Reason;
    }

    /// <summary>Why nothing answers at the address; null if the port accepts a connection. Asked once before the CPU is
    /// identified, so that a wrong address does not run into the time limit of every attempt.</summary>
    internal static async Task<string?> UnreachableAsync(string host, int port, TimeSpan timeout)
    {
        using var client = new System.Net.Sockets.TcpClient();
        using var stop = new CancellationTokenSource(timeout);
        try
        {
            await client.ConnectAsync(host, port, stop.Token);
            return null;
        }
        catch (OperationCanceledException) { return "no answer within the time limit."; }
        catch (System.Net.Sockets.SocketException ex) { return ex.Message; }
    }

    /// <summary>The family of the CPU and, if it is not slot 2 or 3, its slot. An S7-400 with a wide power supply has the
    /// CPU in slot 4 or 5. No family: the CPU does not answer over S7comm.</summary>
    private static async Task<(S7CommFamily? Family, int? Slot)> IdentifyAsync(string host, S7CommOptions options)
    {
        if (await S7CommConnection.DetectFamilyAsync(host, options) is { } family) return (family, null);
        var quick = TimeSpan.FromSeconds(Math.Min(2, options.Timeout.TotalSeconds));
        foreach (var slot in new[] { 4, 5 })
            if (await S7CommConnection.DetectFamilyAsync(host, options with { Slot = slot, Timeout = quick }) is { } other)
                return (other, slot);
        return (null, null);
    }

    /// <param name="address">Host name or IP address, with :port if the port is not 102.</param>
    /// <param name="protocol">auto (from the identification of the CPU), s7commplus or s7comm.</param>
    private async Task ConnectAsync(string address, string? password, string protocol = "auto")
    {
        if (_plc != null || _s7 != null) Disconnect("Disconnected.");
        var settings = ViewerSettings.Current;
        var (host, port) = SplitPort(address);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.OnlineTimeoutSeconds, 1, 600));
        if (protocol != "s7commplus")
        {
            var s7Options = new S7CommOptions
            {
                Port = port, Password = password, Timeout = timeout,
                AllowWrite = settings.S7AllowWrite,
                AllowInputAndPeripheryWrite = settings.S7AllowWrite && settings.S7AllowInputAndPeripheryWrite,
                AllowStateChange = settings.S7AllowStateChange,
                AllowDownload = settings.S7AllowDownload,
                Audit = settings.S7Audit ? S7CommAuditLog.File(ViewerSettings.AuditFile) : null,
            };
            if (protocol == "s7comm")
            {
                await ConnectS7CommAsync(address, host, s7Options);
                return;
            }
            ConnectButton.IsEnabled = false;
            SetBusy(true, $"Identifying the CPU at {address} …");
            if (await UnreachableAsync(host, port, timeout) is { } unreachable)
            {
                ConnectButton.IsEnabled = true;
                SetBusy(false, "Not connected.");
                ShowError($"No connection to {address}: {unreachable}", "");
                return;
            }
            var (family, slot) = await IdentifyAsync(host, s7Options);
            ConnectButton.IsEnabled = true;
            if (family is not null and not S7CommFamily.S7_1200 and not S7CommFamily.S7_1500)
            {
                await ConnectS7CommAsync(address, host, s7Options with { Slot = slot });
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
            var languages = await ReadLanguagesAsync(plc);
            plc.TextLanguage = Language(languages, ViewerSettings.Current.OnlineLanguage, CultureInfo.CurrentUICulture.Name);
            var blocks = await plc.GetBlocksAsync();
            var tags = await ReadTagInfoAsync(plc);
            _plc = plc;
            _onlineCts = new CancellationTokenSource();
            _onlineNode = BuildOnlineNode(address, blocks, tags);
            _top.Add(_onlineNode);
            _assessments.Clear();
            _onlineLog.Clear();
            _onlineSimulation = false;
            OnlineLog($"Connected to {address}, {(plc.IsEncrypted ? "encrypted" : "not encrypted")}, {blocks.Count} blocks");
            ShowOnline(address);
            SaveConnection(address);
            SetBusy(false, $"Connected to {address}  ·  {(plc.IsEncrypted ? "encrypted" : "not encrypted")}  ·  read-only");
            _onlineNode.IsSelected = true;
            _ = ReadStationNameAsync(plc, _onlineNode, _onlineCts.Token);
            _ = AssessBlocksAsync(plc, _onlineNode, _onlineCts.Token);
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

    private void StopAllMonitoring()
    {
        foreach (var running in _monitorings.Keys.ToList()) running.Cancel();
    }

    private void Disconnect(string status)
    {
        StopAllMonitoring();
        _onlineCts?.Cancel();
        _onlineCts = null;
        var plc = _plc;
        _plc = null;
        var s7 = _s7;
        _s7 = null;
        _s7Options = null;
        if (_onlineNode != null)
        {
            _top.Remove(_onlineNode);
            CloseLostEditors();
            if (_editor == null && _root != null) _root.IsSelected = true;
            _onlineNode = null;
        }
        ForgetOnlineReferences();
        ShowOnline(null);
        // closing ends the session; it waits for a request in progress, so not on the UI thread
        if (plc != null) Task.Run(plc.Dispose);
        if (s7 != null) Task.Run(s7.Dispose);
        SetBusy(false, status);
    }

    /// <summary>Closing the window ends the session with the CPU.</summary>
    protected override void OnClosed(EventArgs e)
    {
        StopAllMonitoring();
        // a monitoring in progress removes its measuring points and ends its session before the process ends
        try { Task.WaitAll([.. _monitorPumps], TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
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

    private MonitorActivity? _activity;
    private MonitorActivity Activity
    {
        get
        {
            if (_activity is not null) return _activity;
            _activity = new(ActivityFrame, ActivityMark);
            _activity.Started += OnMonitoringStarted;
            _activity.Ended += OnMonitoringEnded;
            return _activity;
        }
    }

    /// <summary>The nodes of a folder with block files: the blocks by type and number.</summary>
    internal static TreeNode BuildBlockFilesNode(string folder, IReadOnlyList<BlockFile> blocks)
    {
        var root = new TreeNode("Block files", NodeKind.BlockFiles, null, System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'))) { IsExpanded = true, Tag = blocks };
        string[] order = ["OB", "FB", "FC"];
        foreach (var b in blocks.OrderBy(b => Array.IndexOf(order, b.Networks.Block.Type)).ThenBy(b => b.Networks.Block.Number))
        {
            var block = b.Networks.Block;
            root.Add(new TreeNode(block.Name.Length > 0 ? block.Name : block.Type + block.Number, NodeKind.BlockFile, null,
                block.Type + block.Number.ToString(CultureInfo.InvariantCulture)) { Tag = b });
        }
        return root;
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
        CloseLostEditors();
        _blockFilesNode.Children[0].IsSelected = true;
        SetBusy(false, $"{blocks.Count} blocks from {folder}");
    }

    private static IEnumerable<(string Header, Func<UIElement> Create)> BlockFileTabs(TreeNode node)
    {
        switch (node.Tag)
        {
            case IReadOnlyList<BlockFile> blocks:
                yield return ("Blocks", () => OnlineViews.Opening(OnlineViews.Blocks([.. blocks.Select(b => b.Networks.Block)]), node));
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
            case NodeKind.Online:
                yield return ("CPU", () => FromCpu(async () =>
                {
                    var s = await plc.GetStatusAsync(stop);
                    return OnlineViews.Status(s, plc, await ReadLanguagesAsync(plc, stop), language => SetLanguage(plc, node, language), () => Refresh(node), () => Disconnect("Disconnected."));
                }));
                yield return ("Log", () => OnlineViews.Log(_onlineLog));
                break;
            case NodeKind.OnlineBlocks when node.Tag is IReadOnlyList<OnlineBlock> blocks:
                yield return ("Blocks", () => OnlineViews.Opening(OnlineViews.Blocks(blocks, plc.CommentOf), node));
                break;
            case NodeKind.OnlineBlock when node.Tag is OnlineBlock block:
                if (block.Type == "DB")
                    yield return ("Values", () => FromCpu(async () => OnlineViews.DbValues(await plc.ReadDbValuesAsync(block.Number, stop),
                        async token => (await plc.ReadDbValuesAsync(block.Number, token)).Variables, () => Refresh(node), on => MonitorCaption(on, "Monitor all"), Activity)));
                if (block.Type is "OB" or "FB" or "FC")
                    yield return ("Program", () => ProgramStatus(plc, block));   // one view, the source text where nothing can be drawn
                else yield return ("Source", () => FromCpu(async () => OnlineViews.Source(await plc.ReadBlockSourceAsync(block.Type, block.Number, stop))));
                break;
            case NodeKind.OnlineTags:
                yield return ("Tags", () => FromCpu(async () =>
                {
                    var info = await ReadTagInfoAsync(plc, stop);
                    // the table as it is now; it can have changed since the connection was made
                    var table = node.Tag is Online.S7CommPlus.Blocks.CpuTagTable shown ? info.Tables.FirstOrDefault(t => t.Name == shown.Name) ?? shown : null;
                    return OnlineViews.Tags(info.Of(table, await plc.ReadTagsAsync(false, stop)), async token => info.Of(table, await plc.ReadTagsAsync(true, token)),
                        () => Refresh(node), on => MonitorCaption(on, "Monitor all"), Activity);
                }));
                break;
            case NodeKind.OnlineTagGroup:
                yield return ("Tag tables", () => OnlineViews.TagTables(node));
                break;
            case NodeKind.OnlineConfiguration or NodeKind.OnlineIoSystem or NodeKind.OnlineDevice or NodeKind.OnlineModule:
                foreach (var tab in ConfigurationTabs(plc, node, stop)) yield return tab;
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

    /// <summary>Glasses, as on the button of the block editor.</summary>
    private static UIElement Glasses() => new Viewbox
    {
        Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,8 A3.5,3.5 0 1 0 8,8 A3.5,3.5 0 1 0 1,8 M11,8 A3.5,3.5 0 1 0 18,8 A3.5,3.5 0 1 0 11,8 M8,7.5 Q9.5,6 11,7.5 M1,7.5 L3,1.5 L5,1.5 M18,7.5 L16,1.5 L14,1.5"),
            Stroke = new SolidColorBrush(Color.FromRgb(0x1D, 0x27, 0x33)), StrokeThickness = 1.4, Width = 19, Height = 13,
        },
    };

    /// <summary>The switch for the program status, with the glasses as in the block editor.</summary>
    private static StackPanel MonitorCaption(bool on, string start = "Monitoring on") => new()
    {
        Orientation = Orientation.Horizontal,
        Children =
        {
            new Border { Child = Glasses(), Width = 19, Height = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
            new TextBlock { Text = on ? "Monitoring off" : start },
        },
    };

    /// <summary>The networks of a code block with the switch for its program status: started by the user, stopped with the button, by
    /// closing the editor or by disconnecting. Several blocks can be monitored at once.</summary>
    private UIElement ProgramStatus(S7CommPlusConnection plc, OnlineBlock block)
    {
        var start = new Button { Content = MonitorCaption(false), Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left };
        _monitorStart = start;
        var note = new TextBlock
        {
            Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            Text = "Sets measuring points in the running program. S7-1500 with firmware V2.5 or later.",
        };
        var text = ObjectLinks.WithCode(new TextBox
        {
            IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(8), FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, new CodeLanguage());
        var bar = new DockPanel { Margin = new Thickness(10, 8, 10, 8), MinHeight = 36 };   // room for a note of two lines: the program below does not move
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
        bar.Children.Insert(0, ZoomScrollViewer.CreateBox(content));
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
        // the interface above the program, as soon as it is read
        var body = new ContentControl { Content = content };
        panel.Children.Add(body);
        NetworkDiagrams? diagrams = null;
        // the networks as in the block editor whenever they can be read, the text otherwise
        void ShowContent() => content.Content = diagrams != null ? diagrams.Scroller : text;

        // the program without status, shown again when the monitoring ends
        var hint = note.Text;
        (object Content, string Text)? plain = null;
        CancellationTokenSource? own = null;

        // the program before monitoring, drawn as while monitoring; its source text where nothing can be drawn
        async Task Load()
        {
            text.Text = "Reading from the CPU …";
            _onlineRequests++;
            try
            {
                var token = _onlineCts?.Token ?? CancellationToken.None;
                try { diagrams = new NetworkDiagrams(await plc.ReadBlockNetworksAsync(block.Type, block.Number, token), monitored: true); }
                catch (PlcConnectionException) { /* text only */ }
                if (diagrams is not { HasDiagrams: true })
                {
                    var source = await plc.ReadBlockSourceAsync(block.Type, block.Number, token);
                    text.Text = source.Source ?? (source.IsKnowHowProtected ? "The block is know-how protected." : source.Error ?? "The CPU delivered no source for this block.");
                }
                else ShowContent();
                try
                {
                    var sections = BlockView.Sections(await plc.ReadBlockInterfaceAsync(block.Type, block.Number, token), block.Name);
                    body.Content = null;
                    body.Content = BlockView.WithInterface(sections, content, block.Type, block.Name, language: plc.TextLanguage);
                }
                catch (PlcConnectionException) { /* the program only */ }
            }
            catch (OperationCanceledException) { /* disconnected */ }
            catch (Exception ex) { text.Text = ex.Message; }
            finally { _onlineRequests--; }
        }
        var loading = Load();
        start.Click += async (_, _) =>
        {
            if (own != null)
            {
                own.Cancel();
                return;
            }
            own = CancellationTokenSource.CreateLinkedTokenSource(_onlineCts?.Token ?? CancellationToken.None);
            var mine = own;
            Activity.Start(mine);
            start.Content = MonitorCaption(true);
            note.Text = "Preparing …";
            Ended(null);
            text.TextWrapping = TextWrapping.NoWrap;
            try
            {
                await loading;
                plain = (content.Content, text.Text);
                ShowContent();
                string chosen = environment.Text.Trim();
                var active = System.Diagnostics.Stopwatch.StartNew();   // time since the last sign of life
                var options = new BlockMonitorOptions
                {
                    Progress = new Progress<string>(line => { if (ReferenceEquals(own, mine)) note.Text = line; OnlineLog("  " + line.Trim()); active.Restart(); }),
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
                _monitorPumps.RemoveWhere(p => p.IsCompleted);
                _monitorPumps.Add(pump);
                var pause = TimeSpan.FromMilliseconds(250);
                int counted = 0;
                bool idle = false;
                while (true)
                {
                    bool ended = pump.IsCompleted;
                    // the mark in the status bar moves on whenever samples arrived since the last look
                    int arrived = Volatile.Read(ref samples);
                    if (arrived != counted)
                    {
                        counted = arrived;
                        active.Restart();
                        Activity.Step(mine);
                        if (idle)
                        {
                            idle = false;
                            text.Opacity = 1;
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
                        Activity.Idle(mine);
                        shown = null;
                    }
                    // behind another editor nothing is drawn; the latest sample is, when the block is in front again
                    if (!idle && panel.IsLoaded && Volatile.Read(ref latest) is { } sample && !ReferenceEquals(sample, shown))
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
                if (mine.IsCancellationRequested) note.Text = hint;
                else if (samples == 0)
                {
                    note.Text = "Ended.";
                    Ended($"Monitoring ended: no sample within {waited:0} seconds, the block is not executed. The measuring points are removed.");
                }
                else
                {
                    note.Text = "Ended.";
                    Ended($"Monitoring ended: no further sample for {waited:0} seconds, the block is no longer executed. The measuring points are removed.");
                }
            }
            catch (OperationCanceledException)
            {
                note.Text = hint;
            }
            catch (PlcOperationNotAllowedException ex)
            {
                note.Text = "Not started.";
                plain = null;   // the reason stays in place of the program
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
                Activity.Stop(mine);
                text.Opacity = 1;
                if (plain is { } before)
                {
                    diagrams?.Show(null);
                    text.Text = before.Text;
                    content.Content = before.Content;
                }
                OnlineLog($"Monitoring {block.Type}{block.Number} ended: {(ended.Visibility == Visibility.Visible ? endedText.Text : note.Text)}");
                mine.Dispose();
                own = null;
                start.Content = MonitorCaption(false);
            }
        };
        return panel;
    }
}
