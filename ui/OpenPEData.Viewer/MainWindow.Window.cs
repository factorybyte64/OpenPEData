using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>The window itself: its size, the projects opened last, and the way from a table to an object of the tree.</summary>
public partial class MainWindow
{
    private const int RecentCount = 8;

    /// <summary>Takes over the size of the last session and keeps the one of this session (not for command line runs).</summary>
    private void InitWindowSize()
    {
        if (App.Batch) return;
        var s = ViewerSettings.Current;
        if (s.WindowWidth >= MinWidth) Width = Math.Min(s.WindowWidth, SystemParameters.WorkArea.Width);
        if (s.WindowHeight >= MinHeight) Height = Math.Min(s.WindowHeight, SystemParameters.WorkArea.Height);
        if (s.TreeWidth >= TreeColumn.MinWidth) TreeColumn.Width = new GridLength(Math.Min(s.TreeWidth, Width - 320));
        if (s.InspectorHeight > 60) _inspectorHeight = Math.Min(s.InspectorHeight, Height / 2);
        _inspectorOpen = !s.InspectorClosed;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        Closing += (_, _) =>
        {
            // read again: another window of the viewer may have changed the file
            var now = ViewerSettings.Load();
            now.WindowMaximized = WindowState == WindowState.Maximized;
            now.WindowWidth = RestoreBounds.Width;
            now.WindowHeight = RestoreBounds.Height;
            now.TreeWidth = TreeColumn.ActualWidth;
            LayOutInspector();
            now.InspectorHeight = _inspectorHeight;
            now.InspectorClosed = !_inspectorOpen;
            now.Save();
        };
    }

    /// <summary>The list of recent projects with this one at the top.</summary>
    internal static List<string> WithRecent(IEnumerable<string> recent, string path) =>
        [.. recent.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).Prepend(path).Take(RecentCount)];

    /// <summary>The projects opened last, below the button "Open project".</summary>
    private void OnRecent(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var path in ViewerSettings.Current.RecentProjects)
        {
            var row = new StackPanel();
            row.Children.Add(new TextBlock { Text = Path.GetFileName(path.TrimEnd('\\', '/')) });
            row.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path.TrimEnd('\\', '/')), FontSize = 11, Foreground = (Brush)FindResource("Muted") });
            var item = new MenuItem { Header = row, IsEnabled = File.Exists(path) || Directory.Exists(path) };
            item.Click += (_, _) => _ = LoadAsync(path);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No project opened yet", IsEnabled = false });
        menu.IsOpen = true;
    }

    /// <summary>Selects a node of the tree, opens the way to it and brings it into view.</summary>
    private void ShowInTree(TreeNode node)
    {
        var way = new List<TreeNode>();
        for (var n = node; n != null; n = n.Parent) way.Insert(0, n);
        foreach (var n in way.SkipLast(1)) n.IsExpanded = true;
        static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
        foreach (var other in _top.SelectMany(All).Where(n => n != node && n.IsSelected)) other.IsSelected = false;
        node.IsSelected = true;

        // the tree makes items only for the nodes in sight: scroll level by level
        ItemsControl level = Tree;
        foreach (var n in way)
        {
            level.UpdateLayout();
            if (level.ItemContainerGenerator.ContainerFromItem(n) is not TreeViewItem item)
            {
                Panel(level)?.BringIndexIntoViewPublic(level.Items.IndexOf(n));
                level.UpdateLayout();
                item = (level.ItemContainerGenerator.ContainerFromItem(n) as TreeViewItem)!;
                if (item == null) break;
            }
            if (n == node) item.BringIntoView();
            level = item;
        }
        if (Tree.SelectedItem != node) ShowNode(node);

        static VirtualizingPanel? Panel(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is VirtualizingPanel panel) return panel;
                if (Panel(child) is { } found) return found;
            }
            return null;
        }
    }

    /// <summary>Shows in the status bar whether and with which CPU the viewer is connected; null: offline.</summary>
    private void ShowOnline(string? address)
    {
        OnlineMark.Visibility = address == null ? Visibility.Collapsed : Visibility.Visible;
        OnlineText.Text = address == null ? "" : "Online  " + address;
        ConnectText.Text = address == null ? "Go online" : "Go offline";
    }
}
