using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenPEData.Viewer;

/// <summary>The objects in the views: a click selects one and shows its cross-references in the inspector window, a double click
/// opens it, a right click offers both.</summary>
public partial class MainWindow
{
    private CrossReferences? _references;

    /// <summary>The names and uses of the project shown, made when they are first asked for.</summary>
    private CrossReferences References => _references ??= new CrossReferences(_root is null ? [] : [_root]);

    /// <summary>The same for the connected CPU; null until its program has been read.</summary>
    private CrossReferences? _onlineReferences;
    private Task? _onlineReading;
    private string? _onlineReadingError;
    private int _onlineUnread;
    private event Action<int, int>? OnlineReadingProgress;

    private CrossReferences ReferencesFor(TreeNode? node) => IsOnline(node?.Kind ?? NodeKind.Folder) && _onlineReferences is { } online ? online : References;

    private static bool HasCrossReferences(NodeKind kind) => kind is NodeKind.Block or NodeKind.PlcType or NodeKind.Screen or NodeKind.TagTable or NodeKind.AllTags
        or NodeKind.WatchTable or NodeKind.Alarms or NodeKind.Step7Block or NodeKind.Step7Symbols
        or NodeKind.OnlineBlock or NodeKind.OnlineTags;

    private void InitObjectLinks()
    {
        ObjectLinks.MenuItems = source => Find(source, out _, out _) is { } link ? ObjectMenu(link) : [];
        foreach (var tabs in new[] { DetailTabs, InspectorTabs })
        {
            tabs.PreviewMouseLeftButtonDown += OnObjectDown;
            // the text boxes set their own cursor and have their own menu
            tabs.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(OnObjectCursor), true);
            tabs.AddHandler(ContextMenuOpeningEvent, new ContextMenuEventHandler(OnObjectMenu), true);
        }
    }

    private static ObjectLink? Find(object? source, out bool inTable, out bool inDrawing) => ObjectLinks.Find(source, Mouse.GetPosition, out inTable, out inDrawing);

    private ReferenceTarget? Resolve(ObjectLink link)
    {
        var at = link.Node ?? Shown;
        if (link.Item is { } item) return at is null ? null : new ReferenceTarget(at, null, item);
        return link.Node is { } node ? new ReferenceTarget(node, null, node.Name) : ReferencesFor(at).ScopeOf(at)?.Resolve(at, link.Text, link.German);
    }

    /// <summary>What a double click on an object opens, with the place in it; null: nothing.</summary>
    private (TreeNode Node, Location? At, ReferenceTarget? Element)? Opens(ObjectLink link)
    {
        if (link.SelectOnly || Resolve(link) is not { } target) return null;
        if (link.Item is { } item) return target.Node is { } screen && Shown == screen ? (screen, new Location(Item: item), null) : null;
        if (link.At is not null && target.Node is { } place) return (place, link.At, null);
        var references = ReferencesFor(link.Node ?? Shown);
        var scope = references.ScopeOf(link.Node ?? Shown);
        // the call of an instance opens its function block
        if (scope is not null && (link.IsCall || target.IsLocal) && CrossReferences.TypeOf(scope, target) is { } block && block != Shown) return (block, null, null);
        if (target.Node is not null && target.Node != Shown) return (target.Node, target.Element is { } element ? new Location(Item: element) : null, target.Element is null ? null : target);
        // an element of the object shown: what stands behind it
        return (!IsOnline(Shown?.Kind ?? NodeKind.Folder) || _onlineReferences is not null) && references.Behind(target) is { Node: { } behind } used && behind != Shown
            ? (behind, used.Element is { } part ? new Location(Item: part) : null, used.Element is null ? null : used) : null;
    }

    private void OnObjectDown(object sender, MouseButtonEventArgs e) => e.Handled = Click(e.OriginalSource, e.GetPosition, e.ClickCount, sender == InspectorTabs);

    /// <summary>A click on what a view shows; true when it opened an object.</summary>
    internal bool Click(object source, Func<IInputElement, Point> position, int clicks, bool inInspector)
    {
        var link = ObjectLinks.Find(source, position, out _, out var inDrawing);
        if (clicks == 2) return link is not null && OpenObject(link);
        if (clicks == 1 && !inInspector && (link is not null || inDrawing)) Select(link);
        return false;
    }

    private void OnObjectCursor(object sender, QueryCursorEventArgs e)
    {
        if (Mouse.LeftButton == MouseButtonState.Released && Find(e.OriginalSource, out var inTable, out _) is { } link && !inTable && Resolve(link) is { } target
            && (link.Item is not null || target.Node is not null || target.Element?.StartsWith('%') == true)) (e.Cursor, e.Handled) = (Cursors.Hand, true);
    }

    private void OnObjectMenu(object sender, ContextMenuEventArgs e)
    {
        // the statements with a program status have a menu of their own, with the same entries in it
        if (!e.Handled)
            for (var at = e.OriginalSource as DependencyObject; at is Visual && at != sender; at = VisualTreeHelper.GetParent(at))
                if (at is FrameworkElement { ContextMenu: not null } and not DataGrid) return;
        if (Find(e.OriginalSource, out _, out _) is not { } link || ObjectMenu(link) is not { Count: > 0 } entries) return;
        var menu = new ContextMenu { PlacementTarget = e.OriginalSource as UIElement, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        foreach (var entry in entries) menu.Items.Add(entry);
        if (e.Source is TextBox or DataGrid)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Command = ApplicationCommands.Copy, CommandTarget = (IInputElement)e.Source });
        }
        e.Handled = true;
        menu.IsOpen = true;
    }

    private List<Control> ObjectMenu(ObjectLink link)
    {
        var entries = new List<Control>();
        void Item(string header, string keys, Action run)
        {
            var item = new MenuItem { Header = new TextBlock { Text = header }, InputGestureText = keys };
            item.Click += (_, _) => run();
            entries.Add(item);
        }
        if (Opens(link) is { } open)
        {
            Item(link.Item is not null ? "Show in the list of items" : "Open " + open.Node.Name, "", () => OpenObject(link));
            entries[0].FontWeight = FontWeights.SemiBold;
        }
        if (Shown is { } shown && HasCrossReferences(shown.Kind) && Resolve(link) is not null)
            Item("Cross-references", "F11", () =>
            {
                Select(link);
                ShowInInspector("Cross-references");
            });
        return entries;
    }

    private void Select(ObjectLink? link)
    {
        var target = link is null ? null : Resolve(link);
        ObjectLinks.Selected = target is null ? null : link!.Text;
        ObjectLinks.Redraw(DetailTabs);
        SelectInEditor(target, link?.Item);
    }

    /// <summary>The cross-references follow the object clicked.</summary>
    private void SelectInEditor(ReferenceTarget? target, string? item = null)
    {
        if (_editor is not { } editor || editor.Selected == target && editor.SelectedItem == item) return;
        (editor.Selected, editor.SelectedItem) = (target, item);
        ShowCrossReferences(editor);
    }

    private void ShowCrossReferences(Editor editor)
    {
        if (editor.Inspector.Find(t => (string)t.Header == "Cross-references") is not { } tab) return;
        tab.Content = null;
        if (editor == _editor && _inspectorOpen && InspectorTabs.SelectedItem == tab) Fill(tab);
    }

    private bool OpenObject(ObjectLink link)
    {
        if (Opens(link) is not var (node, at, element)) return false;
        OpenAt(node, at, element, link.At is null ? null : link.Text);
        return true;
    }

    /// <summary>Opens an object and shows a place in it.</summary>
    /// <param name="mark">The text to mark in its diagrams.</param>
    private void OpenAt(TreeNode node, Location? at, ReferenceTarget? element, string? mark)
    {
        if (!string.IsNullOrEmpty(mark)) ObjectLinks.Selected = mark;
        OpenNode(node);
        if (element is not null) SelectInEditor(element);
        if (at is null || at == new Location()) return;
        string[] views = at.Network > 0 || at.Line > 0 ? ["Program", "SCL", "Networks"] : ["Program", "Elements", "Interface", "Tags", "Symbols", "Entries", "Screen items", "Discrete alarms", "Networks", "SCL", "Values"];
        if (views.Select(v => DetailTabs.Items.OfType<TabItem>().FirstOrDefault(t => BaseHeader(t.Header as string ?? "") == v)).FirstOrDefault(t => t is not null) is { } view) view.IsSelected = true;
        // when the view has its place on the screen
        Dispatcher.InvokeAsync(async () =>
        {
            if (IsOnline(node.Kind)) await OnlineIdleAsync();   // the view is filled when the CPU has answered
            if (Shown == node && DetailTabs.SelectedContent is DependencyObject content) ObjectLinks.Show(content, at);
        }, DispatcherPriority.Loaded);
    }

    // ---------- inspector window ----------

    /// <summary>The cross-references of the object clicked last, else of the object of the editor.</summary>
    private UIElement CrossReferencesView(Editor editor)
    {
        var target = editor.Selected ?? new ReferenceTarget(editor.Node, null, editor.Node.Name);
        var online = IsOnline(editor.Node.Kind);
        if (online && _onlineReferences is null) return OnlineReadingView(editor);
        var rows = ReferencesFor(editor.Node).Rows(target, editor.SelectedItem);
        if (target.Element is null && editor.SelectedItem is null && target.Node is { } node && _project is not null && !online) rows.AddRange(Stored(editor, node));

        var muted = (Brush)FindResource("Muted");
        var head = new DockPanel { Margin = new Thickness(10, 6, 10, 6), LastChildFill = false };
        head.Children.Add(new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Inlines =
            {
                new System.Windows.Documents.Run("Cross-references of ") { Foreground = muted }, new System.Windows.Documents.Run(target.Display) { FontWeight = FontWeights.SemiBold },
                new System.Windows.Documents.Run($"   {rows.Count(r => r.Reference == "Used by")} used by, {rows.Count(r => r.Reference == "Uses")} uses"
                    + (online && _onlineUnread > 0 ? $"  ·  without {_onlineUnread} {(_onlineUnread == 1 ? "block" : "blocks")} whose program cannot be read" : "")) { Foreground = muted },
            },
        });
        if (online)
        {
            var again = new Button { Content = "Refresh", Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Reads the program from the CPU again" };
            again.Click += (_, _) =>
            {
                ForgetOnlineReferences();
                ShowCrossReferences(editor);
            };
            DockPanel.SetDock(again, Dock.Right);
            head.Children.Add(again);
        }
        if (editor.Selected is not null)
        {
            var whole = new Button { Content = new TextBlock { Text = "Show " + editor.Node.Name }, Padding = new Thickness(10, 0, 10, 0), ToolTip = "The cross-references of the whole object" };
            whole.Click += (_, _) => Select(null);
            DockPanel.SetDock(whole, Dock.Right);
            head.Children.Add(whole);
        }
        var view = new DockPanel { Background = Brushes.White };
        DockPanel.SetDock(head, Dock.Top);
        view.Children.Add(head);
        view.Children.Add(rows.Count == 0 ? new TextBlock { Text = "No cross-references.", Margin = new Thickness(12, 6, 12, 6), Foreground = muted } : CrossReferencesTable(rows));
        return view;
    }

    private void ForgetOnlineReferences() => (_onlineReferences, _onlineReading, _onlineReadingError, _onlineUnread) = (null, null, null, 0);

    /// <summary>Reads the program of the CPU in the background, the first time cross-references are asked for.</summary>
    private UIElement OnlineReadingView(Editor editor)
    {
        if (_onlineReadingError is { } error)
            return StatePanel(error, false, () =>
            {
                ForgetOnlineReferences();
                ShowCrossReferences(editor);
            });
        const string reading = "Reading the program from the CPU …";
        var text = new TextBlock { Text = reading, Margin = new Thickness(12, 10, 12, 6), Foreground = (Brush)FindResource("Muted") };
        Action<int, int> show = (done, of) => text.Text = $"{reading}  {done} of {of} blocks";
        text.Loaded += (_, _) => { OnlineReadingProgress -= show; OnlineReadingProgress += show; };
        text.Unloaded += (_, _) => OnlineReadingProgress -= show;
        _onlineReading ??= ReadOnlineReferences();
        return text;
    }

    private async Task ReadOnlineReferences()
    {
        if (_onlineNode is not { } node || _onlineCts is not { } cts) return;
        // the view that asks is not in its place yet
        await Dispatcher.Yield(DispatcherPriority.Background);
        _onlineRequests++;
        try
        {
            void Progress(int done, int of) => OnlineReadingProgress?.Invoke(done, of);
            var program = _plc is { } plc ? await OnlineProgram.ReadAsync(plc, node, Progress, cts.Token)
                : _s7 is { } s7 ? await OnlineProgram.ReadAsync(s7, node, b => OfflineBlock(b.Type, b.Number), Progress, cts.Token) : null;
            if (program is null || _onlineNode != node) return;
            var references = new CrossReferences([node], program);
            await Task.Run(() => references.Usages);
            if (_onlineNode != node) return;
            (_onlineReferences, _onlineUnread) = (references, program.Unread.Count);
        }
        catch (OperationCanceledException) { return; }   // disconnected
        catch (Exception e) when (_onlineNode == node) { _onlineReadingError = e.Message; }
        catch (ObjectDisposedException) { return; }
        finally { _onlineRequests--; }
        foreach (var editor in _editors.Where(e => IsOnline(e.Node.Kind))) ShowCrossReferences(editor);
    }

    internal static UIElement CrossReferencesTable(IReadOnlyList<CrossReferenceRow> rows)
    {
        var table = DetailViews.ToTable([.. rows.Select(r => new Dictionary<string, string?>
        {
            ["Object"] = r.Object, ["Address"] = r.Address, ["Reference type"] = r.Reference, ["Place"] = r.Place, ["Access"] = r.Access, ["As"] = r.As, ["Path"] = r.Path,
        })]);
        return ObjectLinks.WithRows(DetailViews.Grid(table, false), (item, _) =>
            item is System.Data.DataRowView row && rows[table.Rows.IndexOf(row.Row)] is { Opens: { } node } r ? new ObjectLink(r.As ?? "", node) { At = r.At } : null);
    }

    /// <summary>The list of all relations of the project: a row opens the user, its column of the object used that object.</summary>
    private UIElement StoredUsages(UIElement table, JsonNode data) => table is not DataGrid { ItemsSource: System.Data.DataView { Table: { } rows } } grid ? table
        : ObjectLinks.WithRows(grid, (item, column) => item is System.Data.DataRowView row && data["references"]?[rows.Rows.IndexOf(row.Row)] is { } r
            && TreeBuilder.Str(r[column?.Header as string is { } header && header.StartsWith("Used", StringComparison.Ordinal) && !header.StartsWith("User", StringComparison.Ordinal) ? "used" : "user"]) is { } name
            && References.ScopeNamed(TreeBuilder.Str(r["scope"]))?.Resolve(null, name.StartsWith('"') || name.StartsWith('%') ? name : "\"" + name + "\"") is { Node: { } node } used
                ? new ObjectLink("", node) { At = used.Element is null ? null : new Location(Item: used.Element) } : null);

    /// <summary>The relations TIA Portal stored in the project, for blocks whose program cannot be read (know-how protection).
    /// They have no place. The first time they are read in the background.</summary>
    private IEnumerable<CrossReferenceRow> Stored(Editor editor, TreeNode node)
    {
        var task = EnsureXref();
        if (!task.IsCompleted)
        {
            task.ContinueWith(_ => ShowCrossReferences(editor), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.FromCurrentSynchronizationContext());
            return [];
        }
        if (!task.IsCompletedSuccessfully || task.Result?["references"] is not JsonArray stored || References.ScopeOf(node) is not { } scope) return [];
        return StoredRows(References, scope, node, stored);
    }

    internal static List<CrossReferenceRow> StoredRows(CrossReferences references, CrossReferences.Scope scope, TreeNode node, JsonArray stored)
    {
        var rows = new List<CrossReferenceRow>();
        var of = TreeBuilder.Str(scope.Node.Data?["name"]);
        foreach (var r in TreeBuilder.Arr(stored).Where(r => of is null || TreeBuilder.Str(r["scope"]) == of))
        {
            if (TreeBuilder.Str(r["user"]) is not { } user || TreeBuilder.Str(r["used"]) is not { } used || user == used) continue;
            var (other, by) = used == node.Name ? (user, true) : user == node.Name ? (used, false) : (null, false);
            if (other is null || scope.Object(user) is not { } program || references.Knows(program)) continue;
            var row = new CrossReferenceRow(by ? program : scope.Object(other), new Location(), other, null, by ? "Used by" : "Uses", "", null, null, "");
            if (!rows.Contains(row)) rows.Add(row);
        }
        return rows;
    }
}
