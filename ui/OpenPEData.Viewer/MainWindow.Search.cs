using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenPEData.Viewer;

/// <summary>An object found by "Search in project".</summary>
public sealed record SearchHit(TreeNode Node, string Name, string? Note, string? Glyph, string Place);

/// <summary>"Search in project": the hits below the search box; Enter or a click opens the object.</summary>
public partial class MainWindow
{
    private const int SearchLimit = 200;

    /// <summary>Objects whose name or address contains the text, and tags in their tables; names that start with the text first.</summary>
    internal static List<SearchHit> Search(IEnumerable<TreeNode> top, string text)
    {
        if (text.Length == 0) return [];
        static IEnumerable<SearchHit> Objects(TreeNode n)
        {
            yield return new SearchHit(n, n.Name, n.Suffix, null, n.Parent?.PathText ?? "");
            if (n.Kind == NodeKind.TagTable)
                foreach (var tag in TreeBuilder.Arr(n.Data?["tags"]).OfType<JsonObject>())
                    if (TreeBuilder.Str(tag["name"]) is { } name)
                        yield return new SearchHit(n, name, TreeBuilder.Str(tag["address"]), "\uE8EC", n.PathText);
            foreach (var hit in n.Children.SelectMany(Objects)) yield return hit;
        }
        return [.. top.SelectMany(Objects)
            .Where(h => h.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || h.Note?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)
            .OrderBy(h => h.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0 : h.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1 : 2)];
    }

    private void ShowHits()
    {
        var text = FilterBox.Text.Trim();
        var hits = Search(_top, text);
        SearchHits.ItemsSource = hits.Take(SearchLimit).ToList();
        SearchCount.Text = hits.Count == 0 ? "No object found." : hits.Count > SearchLimit ? $"{hits.Count} hits, the first {SearchLimit} are shown" : hits.Count == 1 ? "1 hit" : $"{hits.Count} hits";
        SearchPopup.IsOpen = text.Length > 0;
        SearchHits.SelectedIndex = hits.Count > 0 ? 0 : -1;
    }

    private void OpenHit(SearchHit? hit)
    {
        if (hit == null) return;
        SearchPopup.IsOpen = false;
        OpenNode(hit.Node);
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                if (_filterTimer.IsEnabled || !SearchPopup.IsOpen) { _filterTimer.Stop(); ShowHits(); }
                OpenHit(SearchHits.SelectedItem as SearchHit);
                break;
            case Key.Down or Key.Up when SearchPopup.IsOpen && SearchHits.Items.Count > 0:
                SearchHits.SelectedIndex = Math.Clamp(SearchHits.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, SearchHits.Items.Count - 1);
                SearchHits.ScrollIntoView(SearchHits.SelectedItem);
                break;
            case Key.Escape:
                SearchPopup.IsOpen = false;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnSearchFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FilterBox.Text.Trim().Length > 0 && IsLoaded) ShowHits();
    }

    private void OnHitClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(SearchHits, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: SearchHit hit }) OpenHit(hit);
    }
}
