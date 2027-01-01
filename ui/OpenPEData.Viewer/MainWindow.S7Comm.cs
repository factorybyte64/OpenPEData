using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online;
using OpenPEData.Online.S7Comm;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Viewer;

/// <summary>A CPU connected over S7comm (S7-300/400, ET 200 CPU): status, blocks with their statement list and head
/// data, diagnostic buffer. Reading only.</summary>
public partial class MainWindow
{
    private S7CommConnection? _s7;
    /// <summary>The station read for the Station node, with the connection it was read over.</summary>
    private (S7CommConnection Plc, Task<S7CommStation> Reading)? _s7Station;

    /// <summary>"host:port" to host and port; an address without a port (or an IPv6 address) uses port 102.</summary>
    internal static (string Host, int Port) SplitPort(string address)
    {
        var colon = address.LastIndexOf(':');
        if (colon > 0 && address.IndexOf(':') == colon &&
            int.TryParse(address[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536)
            return (address[..colon], port);
        return (address, 102);
    }

    private void SaveConnection(string address)
    {
        if (App.Batch) return;
        var changed = ViewerSettings.Current.Clone();
        changed.LastOnlineHost = address;
        changed.Save();
    }

    /// <summary>The nodes of a CPU connected over S7comm: the CPU with its status, station, program blocks in the order OB, FB, FC, DB, diagnostic buffer.</summary>
    internal static TreeNode BuildS7CommNode(string host, IReadOnlyList<S7CommBlock> blocks)
    {
        var online = new TreeNode(host, NodeKind.Online) { IsExpanded = true };
        online.Add(new TreeNode("Station", NodeKind.OnlineStation));
        online.Add(new TreeNode("Online & diagnostics", NodeKind.OnlineDiagnostics));
        string[] order = ["OB", "FB", "FC", "DB"];
        var shown = blocks.Where(b => order.Contains(b.Type)).OrderBy(b => Array.IndexOf(order, b.Type)).ThenBy(b => b.Number).ToList();
        var folder = online.Add(new TreeNode("Program blocks", NodeKind.OnlineBlocks, null,
            shown.Count.ToString(CultureInfo.InvariantCulture)) { Tag = shown });
        foreach (var b in shown)
            folder.Add(new TreeNode(b.Type + b.Number.ToString(CultureInfo.InvariantCulture), NodeKind.OnlineBlock, null, b.Language) { Tag = b });
        return online;
    }

    private static bool WriteAllowed(S7CommOptions o) => o.AllowWrite || o.AllowStateChange || o.AllowDownload;

    private async Task ConnectS7CommAsync(string address, string host, S7CommOptions options)
    {
        ConnectButton.IsEnabled = false;
        SetBusy(true, $"Connecting to {address} …");
        S7CommConnection? plc = null;
        try
        {
            plc = await S7CommConnection.ConnectAsync(host, options);
            var blocks = await plc.GetBlocksAsync();
            _s7 = plc;
            _s7Options = options;
            _onlineCts = new CancellationTokenSource();
            _onlineNode = BuildS7CommNode(address, blocks);
            _top.Add(_onlineNode);
            _onlineLog.Clear();
            OnlineLog($"Connected to {address} over S7comm, rack {plc.Rack}, slot {plc.Slot}, {blocks.Count} blocks");
            ShowOnline(address);
            SaveConnection(address);
            SetBusy(false, $"Connected to {address}  ·  S7comm  ·  " + (WriteAllowed(options) ? "writing allowed" : "read-only"));
            _onlineNode.IsSelected = true;
            _ = FollowS7StateAsync(plc, address, _onlineCts.Token);
        }
        catch (Exception ex)
        {
            plc?.Dispose();
            SetBusy(false, "Not connected.");
            ShowError(ex is PlcAccessDeniedException ? "The CPU refused the password or the access." : ex.Message, "");
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    /// <summary>Shows the operating state in the status bar while connected and logs each change.</summary>
    private async Task FollowS7StateAsync(S7CommConnection plc, string address, CancellationToken stop)
    {
        try
        {
            await foreach (var change in plc.WatchOperatingStateAsync(TimeSpan.FromSeconds(2), stop))
            {
                if (_s7 != plc) return;
                if (change.Previous is not null)
                    OnlineLog($"Operating state {change.OperatingState} (before {change.Previous})" +
                              (change.ModeSelector is { } m ? $", mode selector {m}" : ""));
                if (Busy.Visibility != Visibility.Visible)
                    StatusText.Text = $"Connected to {address}  ·  S7comm  ·  {change.OperatingState}  ·  " +
                                      (_s7Options is { } o && WriteAllowed(o) ? "writing allowed" : "read-only");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (PlcConnectionException ex)
        {
            if (_s7 == plc) OnlineLog("Operating state no longer read: " + ex.Message);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private IEnumerable<(string Header, Func<UIElement> Create)> S7CommTabs(TreeNode node)
    {
        if (_s7 is not { } plc || _onlineCts is not { } cts) yield break;
        var stop = cts.Token;
        switch (node.Kind)
        {
            case NodeKind.Online:
                yield return ("CPU", () => FromCpu(async () =>
                {
                    var status = await plc.GetStatusAsync(stop);
                    node.Suffix = status.StationName;
                    return OnlineViews.S7Status(status, node.Name, () => Refresh(node), () => Disconnect("Disconnected."), S7StateActions(plc, node));
                }));
                yield return ("Values", () => OnlineViews.S7Values(addresses => plc.ReadValuesAsync(addresses, stop),
                    (addresses, ct) => plc.WatchValuesAsync(addresses, TimeSpan.FromMilliseconds(500), ct), Activity));
                if (S7MayWrite)
                    yield return ("Modify", () => OnlineViews.S7Modify(WriteS7Values));
                yield return ("System status lists", () => OnlineViews.S7Szl((id, index) => plc.ReadSzlAsync(id, index, stop)));
                yield return ("Log", () => OnlineViews.Log(_onlineLog));
                break;
            case NodeKind.OnlineStation:
            {
                // one reading of the station for all tabs; Refresh reads it again
                Task<S7CommStation> Station()
                {
                    if (_s7Station is { } s && s.Plc == plc && !s.Reading.IsFaulted && !s.Reading.IsCanceled)
                        return s.Reading;
                    var reading = plc.GetStationAsync(stop);
                    _s7Station = (plc, reading);
                    return reading;
                }
                void Again()
                {
                    _s7Station = null;
                    Refresh(node);
                }
                yield return ("Hardware", () => FromCpu(async () =>
                    OnlineViews.S7StationPicture(S7CommDiagram.DrawHardware(await Station()), "", Again)));
                yield return ("Network view", () => FromCpu(async () =>
                    OnlineViews.S7StationPicture(S7CommDiagram.DrawNetwork(await Station()), "The CPU tells no interface addresses.", Again)));
                yield return ("Modules", () => FromCpu(async () =>
                    OnlineViews.S7StationTable(OnlineViews.S7StationModuleRows(await Station()), "The CPU lists no modules.", Again)));
                yield return ("Interfaces", () => FromCpu(async () =>
                    OnlineViews.S7StationTable(OnlineViews.S7StationInterfaceRows(await Station()), "The CPU lists no interfaces.", Again)));
                yield return ("Properties", () => FromCpu(async () =>
                    OnlineViews.S7StationTable(OnlineViews.S7StationPropertyRows(await Station()), "The CPU tells no properties.", Again)));
                yield return ("System data", () => FromCpu(async () =>
                    OnlineViews.S7StationTable(OnlineViews.S7StationSystemDataRows(await Station()), "The CPU holds no system data blocks.", Again)));
                break;
            }
            case NodeKind.OnlineBlocks when node.Tag is IReadOnlyList<S7CommBlock> blocks:
                yield return ("Blocks", () => OnlineViews.S7Blocks(blocks, UploadS7CommProgram, S7BlockActions(node), node));
                yield return ("Compare", () => _s7CompareFolder is null && _step7Content is not { Programs.Count: > 0 }
                    ? OnlineViews.S7CompareStart(() => PickCompareFolder(node))
                    : FromCpu(async () =>
                    {
                        var (with, results) = Compare(await plc.GetBlockStampsAsync(stop));
                        MarkCompared(node, results);
                        return OnlineViews.S7Compare(results, with, () => Refresh(node), () => PickCompareFolder(node));
                    }));
                break;
            case NodeKind.OnlineBlock when node.Tag is S7CommBlock block:
                // one view: the interface, the networks with the names and comments of the open STEP 7 project, and the program status
                if (block.Type is "OB" or "FB" or "FC")
                    yield return ("Program", () => S7ProgramStatus(plc, block));
                if (block.Type == "DB")
                    yield return ("Values", () => FromCpu(async () =>
                        OnlineViews.S7DbValues(block.Number, await plc.ReadDataBlockAsync(block.Number, stop), OfflineBlock("DB", block.Number), () => Refresh(node),
                            token => plc.ReadDataBlockAsync(block.Number, token), Activity)));
                if (block.Type == "DB" && SequenceOf(block.Number) is { } graph)
                    yield return ("Sequence", () => FromCpu(async () => OnlineViews.S7Sequence(graph.Block,
                        graph.Sequence.StateOf(graph.Instance.ValuesOf(await plc.ReadDataBlockAsync(block.Number, stop))), () => Refresh(node))));
                yield return ("Block info", () => FromCpu(async () => OnlineViews.S7BlockInfo(await plc.GetBlockInfoAsync(block.Type, block.Number, stop), S7BlockInfoActions(block))));
                if (block.Type is "OB" or "FB" or "FC" && OfflineStatements(block.Type, block.Number) is { } offline)
                    yield return ("Compare", () => FromCpu(async () =>
                    {
                        var online = await plc.ReadBlockAsync(block.Type, block.Number, stop);
                        return OnlineViews.S7Diff(online.ToString(), Mc7Compare.DiffLines([.. online.Decode().Select(s => s.ToString())],
                            [.. offline.Select(s => s.ToString())]));
                    }));
                break;
            case NodeKind.OnlineDiagnostics:
                yield return ("Diagnostic buffer", () => FromCpu(async () => OnlineViews.S7Diagnostics(await plc.GetDiagnosticsAsync(stop), () => Refresh(node))));
                yield return ("Alarms", () => FromCpu(async () => OnlineViews.S7Alarms(await plc.GetAlarmsAsync(stop), () => Refresh(node))));
                yield return ("Modules", () => FromCpu(async () => OnlineViews.S7Modules(await plc.GetModuleStatesAsync(stop), () => Refresh(node))));
                break;
        }
    }

    /// <summary>The running program status of an S7-300/400 CPU.</summary>
    private CancellationTokenSource? _s7Status;

    /// <summary>Program status of an S7-300/400 code block as in the statement list editor: RLO, STA, accumulators and
    /// registers after each statement that ran in the last cycle. Started and stopped with the button; it also ends when the editor
    /// or the connection is closed, or when another block is monitored: these CPUs run one status at a time.</summary>
    private UIElement S7ProgramStatus(S7CommConnection plc, S7CommBlock block)
    {
        var start = new Button { Content = MonitorCaption(false), Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left };
        _monitorStart = start;
        var note = new TextBlock
        {
            Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            Text = "Reads the status of each statement in the running program; nothing in the CPU is changed.",
        };
        var text = ObjectLinks.WithCode(new TextBox
        {
            IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(8), FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, new CodeLanguage(Statements: true, Step7: true, German: Step7Views.Mnemonics == Mc7Mnemonics.German));
        var bar = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        DockPanel.SetDock(start, Dock.Left);
        bar.Children.Add(start);
        // STL as text, LAD and FBD as the networks with the signal flow; at first the language of the block
        var view = new ComboBox { Width = 70, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var v in new[] { "STL", "LAD", "FBD" }) view.Items.Add(v);
        view.SelectedItem = block.Language is "LAD" or "FBD" ? block.Language : "STL";
        DockPanel.SetDock(view, Dock.Left);
        bar.Children.Add(view);
        // call environment: the callers (direct caller first) or the open data blocks; empty for every call
        var callLabel = new TextBlock { Text = "Call environment", Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var call = new TextBox
        {
            Width = 140, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(3, 2, 3, 2),
            ToolTip = "Only the runs of the block in this call environment, empty for every run:\n" +
                      "the calling blocks, the direct caller first (for example FC123, FB10, OB1)\n" +
                      "or the open data blocks (for example DI 2 or DB 7, DI 3).",
        };
        foreach (var e in new FrameworkElement[] { callLabel, call })
        {
            DockPanel.SetDock(e, Dock.Left);
            bar.Children.Add(e);
        }
        bar.Children.Add(note);
        var diagrams = new ZoomScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var content = new ContentControl { Content = text };
        bar.Children.Insert(0, ZoomScrollViewer.CreateBox(content));
        // as STEP 7 does: a warning when the block in the CPU is not the one of the open project
        var warning = new TextBlock
        {
            Margin = new Thickness(10, 0, 10, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            Foreground = OnlineViews.CompareBrush(Mc7CompareState.Different),
        };
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        DockPanel.SetDock(warning, Dock.Top);
        panel.Children.Add(warning);
        var body = new ContentControl { Content = content };
        panel.Children.Add(body);

        Mc7Block? code = null;
        Step7Block? networks = null;
        Step7Sequence? sequence = null;
        S7CommBlockStatus? latest = null;
        string? last = null;
        void Show(S7CommBlockStatus? status)
        {
            if (code is null) return;
            var kind = view.SelectedItem as string;
            if (status is null)
            {
                // the block as in the editor, before the program status is started
                last = null;
                if (networks is null) content.Content = OnlineViews.S7Statements(code, Step7Views.Mnemonics);
                else if (kind == "GRAPH" && sequence is not null) content.Content = Step7Views.Sequencer(sequence);
                else
                {
                    diagrams.Content = Step7Views.DiagramList(networks, Kind(kind), null);
                    content.Content = diagrams;
                }
                return;
            }
            if (networks is null) return;
            var key = kind + ":" + string.Join(",", status.Lines);
            if (key == last) return;
            last = key;
            diagrams.Content = Step7Views.DiagramList(networks, Kind(kind), status.Lines.GroupBy(l => l.Address).ToDictionary(g => g.Key, g => g.Last()));
            content.Content = diagrams;
        }
        static Step7DiagramKind? Kind(string? language) => language switch { "LAD" => Step7DiagramKind.Ladder, "FBD" => Step7DiagramKind.FunctionBlock, _ => null };
        // further columns can need further registers: the status is then started again with them
        CancellationTokenSource? job = null;
        S7CommStatusRegisters registers = default;
        StatusColumns.Step7.Attach(diagrams, () =>
        {
            last = null;
            if (latest is not null) Show(latest);
            if (StatusColumns.Step7.Registers != registers) job?.Cancel();
        });
        view.SelectionChanged += (_, _) => Show(latest);
        async Task Load()
        {
            if (code is not null) return;
            var read = await plc.ReadBlockAsync(block.Type, block.Number, _onlineCts?.Token ?? CancellationToken.None);
            if (code is not null) return;
            code = read;
            var project = OfflineBlock(block.Type, block.Number);
            networks = code.IsKnowHowProtected ? null : project?.WithOnlineCode(code) ?? Step7Block.FromMc7(code);
            var compared = project is null ? null : Mc7Compare.Compare([Mc7BlockStamp.Of(code)], [project.ToStamp()]).FirstOrDefault();
            // the chart is only in the project: it is that of the CPU when the block is the same
            sequence = networks?.Sequence ?? (networks is not null && compared?.State == Mc7CompareState.Same ? project?.Sequence : null);
            if (compared is { State: Mc7CompareState.Different } r)
            {
                warning.Text = $"The block in the CPU differs from the one in the open project ({string.Join(", ", r.Differences)}): the block in the CPU is shown.";
                warning.Visibility = Visibility.Visible;
            }
            if (sequence is not null) view.Items.Insert(0, "GRAPH");
            view.SelectedItem = networks is null ? "STL" : sequence is not null ? "GRAPH" : Step7Views.DefaultView(networks);
            // the CPU does not keep the names of the interface, the project does
            var declared = networks is null ? [] : Step7Views.Sections(networks);
            if (declared.Count == 0 && networks is not null && project is not null) declared = Step7Views.Sections(project);
            if (declared.Count > 0)
            {
                body.Content = null;
                body.Content = BlockView.WithInterface(declared, content, block.Type, null, step7: true);
            }
            Show(null);
        }
        async void Open()
        {
            text.Text = "Reading from the CPU …";
            _onlineRequests++;
            try { await Load(); }
            catch (OperationCanceledException) { /* disconnected */ }
            catch (Exception ex) { text.Text = ex.Message; }
            finally { _onlineRequests--; }
        }
        Open();
        CancellationTokenSource? own = null;
        var hint = note.Text;
        start.Click += async (_, _) =>
        {
            if (own != null)
            {
                own.Cancel();
                return;
            }
            if (!TryCallEnvironment(call.Text, out var environment))
            {
                note.Text = "The call environment is a list of blocks (for example FC123, FB10) or of data blocks (for example DI 2 or DB 7, DI 3).";
                return;
            }
            _s7Status?.Cancel();
            own = _s7Status = CancellationTokenSource.CreateLinkedTokenSource(_onlineCts?.Token ?? CancellationToken.None);
            var mine = own;
            Activity.Start(mine);
            start.Content = MonitorCaption(true);
            note.Text = "Preparing …";
            var chart = false;
            try
            {
                await Load();
                chart = view.SelectedItem as string == "GRAPH";
                if (view.SelectedItem as string == "GRAPH") view.SelectedItem = "STL";   // the status is that of the statements
                latest = null;
                Show(null);
                OnlineLog($"Program status of {block.Type}{block.Number} started" + (environment is null ? "" : $" ({environment})"));
                call.IsEnabled = false;
                int cycles = 0;
                while (true)
                {
                    using var run = CancellationTokenSource.CreateLinkedTokenSource(mine.Token);
                    (job, registers) = (run, StatusColumns.Step7.Registers);
                    try
                    {
                        await foreach (var status in plc.MonitorBlockAsync(block.Type, block.Number, registers: registers, interval: TimeSpan.FromMilliseconds(250), environment: environment, cancellationToken: run.Token))
                        {
                            cycles++;
                            latest = status;
                            if (panel.IsLoaded) Show(status);   // behind another editor nothing is drawn
                            if (status.Lines.Count == 0) Activity.Idle(mine);
                            else Activity.Step(mine);
                            note.Text = status.Lines.Count == 0
                                ? environment is null
                                    ? "No status information: the block is not executed at the moment."
                                    : "No status information: the block is not executed in this call environment at the moment."
                                : $"Cycle {cycles}, {DateTime.Now:HH:mm:ss.fff}";
                        }
                        if (mine.IsCancellationRequested || !run.IsCancellationRequested) break;
                    }
                    catch (OperationCanceledException) when (run.IsCancellationRequested && !mine.IsCancellationRequested)
                    {
                    }
                    finally { job = null; }
                }
            }
            catch (OperationCanceledException) when (mine.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException)
            {
                // the connection was closed while the status was read
            }
            catch (Exception ex) when (ex is PlcConnectionException or PlcOperationNotSupportedException)
            {
                note.Text = ex.Message;
                OnlineLog("Program status: " + ex.Message);
            }
            finally
            {
                Activity.Stop(mine);
                if (ReferenceEquals(_s7Status, mine)) _s7Status = null;
                mine.Dispose();
                own = null;
                call.IsEnabled = true;
                start.Content = MonitorCaption(false);
                if (note.Text.StartsWith("Cycle", StringComparison.Ordinal) || note.Text.StartsWith("No status", StringComparison.Ordinal)) note.Text = hint;
                // without monitoring the program is shown without status
                latest = null;
                if (chart) view.SelectedItem = "GRAPH";
                Show(null);
                OnlineLog($"Program status of {block.Type}{block.Number} stopped");
            }
        };
        return panel;
    }

    /// <summary>A call environment as typed: blocks such as <c>FC123, FB10</c> or data blocks such as <c>DB 7, DI 3</c>;
    /// null when empty. False when the text is neither.</summary>
    internal static bool TryCallEnvironment(string text, out S7CommCallEnvironment? environment)
    {
        environment = null;
        var items = text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (items.Length == 0) return true;
        int? db = null, di = null;
        var path = new List<string>();
        foreach (var item in items)
        {
            var name = item.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
            int digits = 0;
            while (digits < name.Length && !char.IsAsciiDigit(name[digits])) digits++;
            if (!int.TryParse(name.AsSpan(digits), NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number > ushort.MaxValue) return false;
            switch (name[..digits])
            {
                case "DB" when db is null: db = number; break;
                case "DI" when di is null: di = number; break;
                case "OB" or "FB" or "FC": path.Add(name[..digits] + number.ToString(CultureInfo.InvariantCulture)); break;
                default: return false;
            }
        }
        if (path.Count > 0 && (db is not null || di is not null)) return false;
        environment = path.Count > 0
            ? new S7CommCallEnvironment { CallPath = path }
            : new S7CommCallEnvironment { DataBlock = db, InstanceDataBlock = di };
        return true;
    }

    /// <summary>The S7 program of the open STEP 7 project last compared with the CPU.</summary>
    private Step7Program? _s7Compared;

    /// <summary>A folder of .mc7 files (an earlier upload) to compare the CPU with in place of the open STEP 7 project.</summary>
    private string? _s7CompareFolder;

    private void PickCompareFolder(TreeNode node)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder with uploaded blocks (.mc7)" };
        if (dialog.ShowDialog(this) != true) return;
        _s7CompareFolder = dialog.FolderName;
        Refresh(node);
    }

    private IReadOnlyList<Mc7Block> FolderBlocks() =>
        [.. Directory.GetFiles(_s7CompareFolder!, "*.mc7").Select(f => Mc7Block.Parse(File.ReadAllBytes(f)))];

    /// <summary>Compares the blocks of the CPU with the chosen upload folder or else with the S7 program of the open
    /// STEP 7 project that matches it best (most blocks the same).</summary>
    private (string With, IReadOnlyList<Mc7CompareResult> Results) Compare(IReadOnlyList<Mc7BlockStamp> online)
    {
        if (_s7CompareFolder is { } folder)
            return ("the upload in " + folder, Mc7Compare.Compare(online, FolderBlocks().Select(b => Mc7BlockStamp.Of(b))));
        var best = _step7Content!.Programs
            .Select(p => (Program: p, Results: Mc7Compare.Compare(online, p.Blocks.Where(b => b.Type is "OB" or "FB" or "FC" or "DB" or "SDB").Select(b => b.ToStamp()))))
            .MaxBy(x => (x.Results.Count(r => r.State == Mc7CompareState.Same), x.Results.Count(r => r.State == Mc7CompareState.Different)));
        _s7Compared = best.Program;
        return ("the S7 program " + best.Program.Name, best.Results);
    }

    /// <summary>The offline statements of a block: from the upload folder, or from the S7 program last compared, or from
    /// the only program holding it.</summary>
    private IReadOnlyList<Mc7Statement>? OfflineStatements(string type, int number)
    {
        if (_s7CompareFolder is not null)
            return FolderBlocks().FirstOrDefault(b => b.Type == type && b.Number == number)?.Decode();
        return OfflineBlock(type, number) is { } block ? Mc7Decoder.Decode(block.Code.ToArray()) : null;
    }
    /// <summary>The S7-GRAPH sequencer whose instance a data block of the open STEP 7 project is: the function block
    /// with a sequencer whose steps and transitions the declaration of the data block holds.</summary>
    private (string Block, Step7Sequence Sequence, Step7Block Instance)? SequenceOf(int number)
    {
        if (OfflineBlock("DB", number) is not { } instance || _step7Content is null) return null;
        var names = instance.Values.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        if (!names.Contains("PSTT[0]") && !names.Any(n => n.StartsWith("G7S[", StringComparison.Ordinal))) return null;
        foreach (var fb in _step7Content.Programs.SelectMany(p => p.Blocks).Where(b => b.Type == "FB" && b.Sequence is not null))
        {
            var sequence = fb.Sequence!;
            if (sequence.Steps.Count > 0 && sequence.Steps.All(s => names.Contains($"G7S[{s.Number}].X")) && sequence.Transitions.All(t => names.Contains($"G7T[{t.Number}].TV"))
                && !names.Contains($"G7S[{sequence.Steps.Max(s => s.Number) + 1}].X"))
                return ("FB" + fb.Number.ToString(CultureInfo.InvariantCulture), sequence, instance);
        }
        return null;
    }
    /// <summary>The block in the open STEP 7 project: in the S7 program last compared, else in the first program holding it.</summary>
    private Step7Block? OfflineBlock(string type, int number)
    {
        if (_step7Content is null) return null;
        var holding = _step7Content.Programs.Where(p => p.Blocks.Any(b => b.Type == type && b.Number == number)).ToList();
        var program = _s7Compared is { } last && holding.Contains(last) ? last : holding.Count > 0 ? holding[0] : null;
        return program?.Blocks.First(b => b.Type == type && b.Number == number);
    }

    /// <summary>A dot after each block of the CPU: green the same, orange different, teal only online.</summary>
    private static void MarkCompared(TreeNode folder, IReadOnlyList<Mc7CompareResult> results)
    {
        foreach (var n in folder.Children)
            if (n.Tag is S7CommBlock b && results.FirstOrDefault(r => r.Type == b.Type && r.Number == b.Number) is { } r)
            {
                n.Badge = OnlineViews.CompareBrush(r.State);
                n.BadgeTip = "Online/offline: " + OnlineViews.CompareWord(r.State) + (r.Differences.Count > 0 ? " (" + string.Join(", ", r.Differences) + ")" : "");
            }
    }

    /// <summary>Uploads all blocks into a folder the user chooses (.mc7, .awl for code blocks, index.json).</summary>
    private async void UploadS7CommProgram()
    {
        if (_s7 is not { } plc || _onlineCts is not { } cts) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for the uploaded blocks" };
        if (dialog.ShowDialog(this) != true) return;
        SetBusy(true, "Uploading blocks …");
        try
        {
            var result = await plc.UploadProgramAsync(dialog.FolderName, new Progress<string>(n => SetBusy(true, "Uploading " + n + " …")), cts.Token);
            OnlineLog($"Upload: {result.Blocks.Count} blocks to {result.Folder}" + (result.Problems.Count == 0 ? "" : $", {result.Problems.Count} not read"));
            foreach (var problem in result.Problems) OnlineLog("Not read: " + problem);
            SetBusy(false, $"{result.Blocks.Count} blocks uploaded to {result.Folder}" + (result.Problems.Count == 0 ? "" : $"  ·  {result.Problems.Count} not read (see Log)"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetBusy(false, "Upload failed.");
            ShowError(ex.Message, "");
        }
        catch (OperationCanceledException)
        {
            SetBusy(false, "Upload canceled.");
        }
    }
}
