using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>The editors: every opened object has a tab of its own above the detail pane, its properties and cross references
/// are in the inspector window below. An object only selected in the tree takes the one tab with the slanted name, a double
/// click keeps it open.</summary>
public partial class MainWindow
{
    /// <summary>An opened object with its views, which keep their state while another editor is in front.</summary>
    private sealed class Editor(TreeNode node)
    {
        public TreeNode Node { get; } = node;
        public bool Kept { get; set; }
        public List<TabItem> Views { get; } = [];
        public List<TabItem> Inspector { get; } = [];
        public TabItem? View { get; set; }
        public TabItem? InspectorView { get; set; }
        /// <summary>The object clicked last in the views, whose cross-references are shown; null: the object of the editor.</summary>
        public ReferenceTarget? Selected { get; set; }
        /// <summary>The item of a screen clicked last.</summary>
        public string? SelectedItem { get; set; }
        /// <summary>The monitorings started in the views. They go on while another editor is in front.</summary>
        public HashSet<CancellationTokenSource> Monitorings { get; } = [];

        /// <summary>The views are built again when the editor is shown next.</summary>
        public void Forget()
        {
            StopMonitoring();
            Views.Clear();
            Inspector.Clear();
            View = InspectorView = null;
        }

        public void StopMonitoring()
        {
            foreach (var running in Monitorings.ToList()) running.Cancel();
        }
    }

    private readonly List<Editor> _editors = [];
    /// <summary>The editor each monitoring was started in.</summary>
    private readonly Dictionary<CancellationTokenSource, Editor> _monitorings = [];
    private Editor? _editor;
    private bool _changingEditor;

    /// <summary>The object of the editor in front.</summary>
    private TreeNode? Shown => _editor?.Node;

    /// <summary>The view "Export" of the loaded project; it is not in the tree.</summary>
    private TreeNode? _exportNode;

    private static readonly string[] InspectorHeaders = ["Properties", "Cross-references"];

    /// <summary>Whether a view belongs into the inspector window.</summary>
    internal static bool IsInspectorView(string header) => InspectorHeaders.Contains(BaseHeader(header));

    /// <summary>Brings the editor of a node to the front; <paramref name="keep"/>: it stays open when another node is selected.</summary>
    private void ShowNode(TreeNode node, bool keep = false)
    {
        var editor = _editors.Find(e => e.Node == node);
        if (editor == null)
        {
            editor = new Editor(node);
            var passing = keep ? -1 : _editors.FindIndex(e => !e.Kept);
            if (passing >= 0) _editors[passing] = editor;
            else _editors.Insert(_editor == null ? _editors.Count : _editors.IndexOf(_editor) + 1, editor);
        }
        editor.Kept |= keep;
        Activate(editor);
    }

    /// <summary>Opens an object to stay and shows it in the tree.</summary>
    private void OpenNode(TreeNode node)
    {
        ShowNode(node, keep: true);
        if (InTree(node)) ShowInTree(node);
        else SelectNothing();
    }

    // by the nodes: a node selected just now may not be selected in the tree yet
    private void SelectNothing()
    {
        foreach (var node in _top.SelectMany(Descendants).Where(n => n.IsSelected)) node.IsSelected = false;
    }

    private bool InTree(TreeNode node)
    {
        while (node.Parent != null) node = node.Parent;
        return _top.Contains(node);
    }

    private void Activate(Editor editor)
    {
        if (editor != _editor || editor.Views.Count == 0)
        {
            _editor = editor;
            var node = editor.Node;
            DetailPath.Text = node.Parent is { } parent ? parent.PathText + "  ›  " : "";
            DetailTitle.Text = node.Display;
            OnlineBar.Visibility = IsOnline(node.Kind) ? Visibility.Visible : Visibility.Collapsed;
            _changingEditor = true;
            try
            {
                DetailTabs.Items.Clear();
                InspectorTabs.Items.Clear();
                if (editor.Views.Count == 0) BuildViews(editor);
                foreach (var tab in editor.Views) DetailTabs.Items.Add(tab);
                foreach (var tab in editor.Inspector) InspectorTabs.Items.Add(tab);
                DetailTabs.SelectedItem = editor.View;
                InspectorTabs.SelectedItem = editor.InspectorView;
            }
            finally { _changingEditor = false; }
            Fill(editor.View);
            LayOutInspector();
        }
        DrawEditorBar();
    }

    /// <summary>Makes the views of an editor and shares them out to the detail pane and the inspector window.</summary>
    private void BuildViews(Editor editor)
    {
        var all = Views(editor.Node).ToList();
        var below = all.Where(t => IsInspectorView((string)t.Header) && editor.Node != _root).ToList();
        if (below.Count == all.Count) below.RemoveAll(t => BaseHeader((string)t.Header) == "Properties");   // nothing else to show
        if (below.Count == all.Count) below.Clear();
        if (HasCrossReferences(editor.Node.Kind)) below.Add(View("Cross-references", () => CrossReferencesView(editor)));
        editor.Views.AddRange(all.Except(below));
        editor.Inspector.AddRange(below);
        var wanted = DefaultTabs(editor.Node.Kind).AsEnumerable();
        if (_lastTab.TryGetValue(editor.Node.Kind, out var last)) wanted = wanted.Prepend(last);
        editor.View = wanted.Select(w => editor.Views.Find(t => BaseHeader((string)t.Header) == w)).FirstOrDefault(t => t != null) ?? editor.Views.FirstOrDefault();
        editor.InspectorView = below.Find(t => BaseHeader((string)t.Header) == _lastInspectorTab) ?? below.FirstOrDefault();
    }

    private string _lastInspectorTab = "Properties";

    /// <summary>Makes the content of a view when it is shown for the first time.</summary>
    private static void Fill(TabItem? tab)
    {
        if (tab is not { Content: null, Tag: Func<UIElement> create }) return;
        try { tab.Content = create(); }
        catch (Exception ex) { tab.Content = new TextBox { Text = ex.ToString(), IsReadOnly = true }; }
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingEditor || e.OriginalSource != DetailTabs || _editor == null || DetailTabs.SelectedItem is not TabItem tab) return;
        _editor.View = tab;
        _lastTab[_editor.Node.Kind] = BaseHeader(tab.Header as string ?? "");
        Fill(tab);
    }

    private void OnInspectorTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingEditor || e.OriginalSource != InspectorTabs || _editor == null || InspectorTabs.SelectedItem is not TabItem tab) return;
        _editor.InspectorView = tab;
        _lastInspectorTab = BaseHeader(tab.Header as string ?? "");
        if (_inspectorOpen) Fill(tab);
    }

    /// <summary>Builds the views of a node again (after a background run, or "Try again") if it is open.</summary>
    private void Refresh(TreeNode node)
    {
        if (_editors.Find(e => e.Node == node) is not { } editor) return;
        editor.Forget();
        if (editor == _editor) Activate(editor);
    }

    /// <summary>Builds the views of all editors again that show the project.</summary>
    private void RefreshProjectEditors(Func<TreeNode, bool>? which = null)
    {
        foreach (var editor in _editors.Where(e => !IsOnline(e.Node.Kind) && (which == null || which(e.Node))).ToList()) Refresh(editor.Node);
    }

    // ---------- monitoring ----------

    /// <summary>A monitoring was started in the editor in front: it stays open, and its tab gets the glasses.</summary>
    private void OnMonitoringStarted(CancellationTokenSource monitoring)
    {
        if (_editor is not { } editor) return;
        _monitorings[monitoring] = editor;
        editor.Monitorings.Add(monitoring);
        editor.Kept = true;
        DrawEditorBar();
    }

    private void OnMonitoringEnded(CancellationTokenSource monitoring)
    {
        if (!_monitorings.Remove(monitoring, out var editor)) return;
        editor.Monitorings.Remove(monitoring);
        DrawEditorBar();
    }

    // ---------- closing ----------

    private void CloseEditor(Editor editor)
    {
        var at = _editors.IndexOf(editor);
        if (at < 0) return;
        _editors.RemoveAt(at);
        if (editor != _editor) DrawEditorBar();
        else if (_editors.Count == 0) ShowNothing();
        else BringToFront(_editors[Math.Min(at, _editors.Count - 1)]);
    }

    /// <summary>Closes the editors whose object is gone (another project, disconnected).</summary>
    private void CloseLostEditors()
    {
        _editors.RemoveAll(e => e.Node != _exportNode && !InTree(e.Node));
        if (_editor == null || _editors.Contains(_editor)) DrawEditorBar();
        else if (_editors.Count == 0) ShowNothing();
        else BringToFront(_editors[^1]);
    }

    private void ShowNothing()
    {
        _editor = null;
        DetailTabs.Items.Clear();
        InspectorTabs.Items.Clear();
        DetailPath.Text = DetailTitle.Text = "";
        OnlineBar.Visibility = Visibility.Collapsed;
        // so that a click on the same node opens it again
        SelectNothing();
        LayOutInspector();
        DrawEditorBar();
    }

    /// <summary>Shows an editor and selects its object in the tree.</summary>
    private void BringToFront(Editor editor)
    {
        Activate(editor);
        if (InTree(editor.Node)) ShowInTree(editor.Node);
        else SelectNothing();
    }

    // ---------- bar with the tabs ----------

    private void DrawEditorBar()
    {
        // what was monitored in an editor that is closed ends
        foreach (var editor in _monitorings.Values.Distinct().Where(e => !_editors.Contains(e)).ToList()) editor.StopMonitoring();
        EditorBar.Children.Clear();
        FrameworkElement? front = null;
        foreach (var editor in _editors)
        {
            var active = editor == _editor;
            var close = new Button
            {
                Content = "\uE8BB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8, Padding = new Thickness(4),
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("FlatButton"), ToolTip = "Close (Ctrl+F4)",
            };
            close.Click += (_, _) => CloseEditor(editor);
            var tab = new Border
            {
                Background = active ? Brushes.White : Brushes.Transparent, Padding = new Thickness(10, 4, 6, 5), Cursor = Cursors.Hand,
                BorderBrush = !active ? (Brush)FindResource("Line") : (Brush)FindResource(IsOnline(editor.Node.Kind) ? "Online" : "Accent"),
                BorderThickness = active ? new Thickness(0, 3, 0, 0) : new Thickness(0, 0, 1, 0), ToolTip = editor.Node.PathText,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new NodeIcon { Node = editor.Node, Margin = new Thickness(0, 0, 6, 0) },
                        new Border
                        {
                            Child = Glasses(), Width = 16, Height = 11, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
                            ToolTip = "Monitoring is on", Visibility = editor.Monitorings.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
                        },
                        new TextBlock { Text = editor.Node.Name, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal, FontStyle = editor.Kept ? FontStyles.Normal : FontStyles.Italic, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis },
                        close,
                    },
                },
            };
            tab.MouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle) CloseEditor(editor);
                else if (e.ChangedButton == MouseButton.Left)
                {
                    if (e.ClickCount == 2) editor.Kept = true;
                    BringToFront(editor);
                }
            };
            var menu = new ContextMenu();
            void Item(string header, Action run)
            {
                var item = new MenuItem { Header = header };
                item.Click += (_, _) => run();
                menu.Items.Add(item);
            }
            Item("Close", () => CloseEditor(editor));
            Item("Close others", () => { _editors.RemoveAll(e => e != editor); BringToFront(editor); });
            Item("Close all", () => { _editors.Clear(); ShowNothing(); });
            tab.ContextMenu = menu;
            EditorBar.Children.Add(tab);
            if (active) front = tab;
        }
        if (front != null) Dispatcher.InvokeAsync(front.BringIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnEditorBarWheel(object sender, MouseWheelEventArgs e)
    {
        EditorScroll.ScrollToHorizontalOffset(EditorScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>A double click in the tree keeps the editor open; on a folder it only opens the folder.</summary>
    private void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.Primitives.ToggleButton) return;
            if (d is not TreeViewItem { DataContext: TreeNode node }) continue;
            if (node.Children.Count == 0) ShowNode(node, keep: true);
            return;
        }
    }

    // ---------- inspector window ----------

    private bool _inspectorOpen = true;
    private double _inspectorHeight = 160;

    private void LayOutInspector()
    {
        if (InspectorSplitter.Visibility == Visibility.Visible && InspectorRow.ActualHeight > 60) _inspectorHeight = InspectorRow.ActualHeight;
        var any = InspectorTabs.Items.Count > 0;
        InspectorPane.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        InspectorSplitter.Visibility = any && _inspectorOpen ? Visibility.Visible : Visibility.Collapsed;
        InspectorRow.Height = !any ? new GridLength(0) : new GridLength(_inspectorOpen ? _inspectorHeight : 32);
        InspectorToggle.Content = _inspectorOpen ? "\uE70D" : "\uE70E";
        InspectorToggle.ToolTip = _inspectorOpen ? "Close the inspector window" : "Open the inspector window";
        if (_inspectorOpen) Fill(InspectorTabs.SelectedItem as TabItem);
    }

    private void OnInspectorToggle(object sender, RoutedEventArgs e)
    {
        LayOutInspector();   // keeps the height
        _inspectorOpen = !_inspectorOpen;
        LayOutInspector();
    }

    /// <summary>The view of the inspector window with one of these names, for the node in front.</summary>
    private TabItem? InspectorTab(params string[] headers) =>
        InspectorTabs.Items.OfType<TabItem>().FirstOrDefault(t => headers.Contains(BaseHeader(t.Header as string ?? "")));

    private void ShowInInspector(params string[] headers)
    {
        if (InspectorTab(headers) is not { } tab) return;
        if (!_inspectorOpen) OnInspectorToggle(this, new RoutedEventArgs());
        tab.IsSelected = true;
    }

    // ---------- export ----------

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (_exportNode != null) OpenNode(_exportNode);
    }
}
