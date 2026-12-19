using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>The changes of all versions from CHANGELOG.md in the repository root, embedded in the viewer (no network).
/// Format: "## &lt;version&gt; – &lt;date&gt;", "### &lt;group&gt;", "- &lt;change&gt;"; `code` is shown in a fixed-width font.</summary>
internal static class Changelog
{
    internal sealed record Group(string Title, List<string> Items);
    internal sealed record Entry(string Version, string Date, List<Group> Groups);

    public static IReadOnlyList<Entry> Load()
    {
        using var stream = typeof(Changelog).Assembly.GetManifestResourceStream("CHANGELOG.md");
        return stream is null ? [] : Parse(new StreamReader(stream).ReadToEnd());
    }

    internal static List<Entry> Parse(string markdown)
    {
        var entries = new List<Entry>();
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var head = line[3..].Trim();
                var dash = head.IndexOf(" – ", StringComparison.Ordinal);
                entries.Add(dash < 0 ? new Entry(head, "", []) : new Entry(head[..dash].Trim(), head[(dash + 3)..].Trim(), []));
            }
            else if (entries.Count > 0 && line.StartsWith("### ", StringComparison.Ordinal))
                entries[^1].Groups.Add(new Group(line[4..].Trim(), []));
            else if (entries.Count > 0 && line.StartsWith("- ", StringComparison.Ordinal))
            {
                if (entries[^1].Groups.Count == 0) entries[^1].Groups.Add(new Group("", []));
                entries[^1].Groups[^1].Items.Add(line[2..].Trim());
            }
        }
        return entries;
    }

    /// <summary>One card per version, newest first; the installed version is marked. The text of a card can be
    /// selected and copied.</summary>
    public static void Fill(Panel target, FrameworkElement resources)
    {
        var muted = (Brush)resources.FindResource("Muted");
        var accent = (Brush)resources.FindResource("Accent");
        var cardStyle = (Style)resources.FindResource("Card");
        var entries = Load();
        if (entries.Count == 0)
        {
            target.Children.Add(new TextBlock { Text = "No changelog in this build.", Foreground = muted });
            return;
        }

        foreach (var entry in entries)
        {
            var doc = new FlowDocument { PagePadding = new Thickness(0), FontFamily = new FontFamily("Segoe UI"), FontSize = 13 };
            var head = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
            head.Inlines.Add(new Run("V" + entry.Version) { FontSize = 15, FontWeight = FontWeights.SemiBold });
            if (entry.Date.Length > 0)
                head.Inlines.Add(new Run("   " + entry.Date) { Foreground = muted });
            if (entry.Version == AppVersion.Display)
                head.Inlines.Add(new InlineUIContainer(new Border
                {
                    Background = accent, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(10, 0, 0, -2),
                    Child = new TextBlock { Text = "installed", Foreground = Brushes.White, FontSize = 11 },
                }) { BaselineAlignment = BaselineAlignment.Center });
            doc.Blocks.Add(head);

            foreach (var group in entry.Groups)
            {
                if (group.Title.Length > 0)
                    doc.Blocks.Add(new Paragraph(new Run(group.Title) { FontWeight = FontWeights.SemiBold }) { Margin = new Thickness(0, 6, 0, 2) });
                var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0), Padding = new Thickness(18, 0, 0, 0) };
                foreach (var item in group.Items)
                {
                    var para = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                    AddInlines(para.Inlines, item);
                    list.ListItems.Add(new ListItem(para));
                }
                doc.Blocks.Add(list);
            }

            var box = new RichTextBox
            {
                Document = doc, IsReadOnly = true, IsReadOnlyCaretVisible = false, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, Padding = new Thickness(0), Cursor = System.Windows.Input.Cursors.IBeam,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            box.PreviewMouseWheel += PassWheelToPage;
            target.Children.Add(new Border { Style = cardStyle, Child = box });
        }
    }

    /// <summary>A text box takes the mouse wheel even when it has nothing to scroll: hand it on to the page.</summary>
    internal static void PassWheelToPage(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not UIElement element || VisualTreeHelper.GetParent(element) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent, Source = sender,
        });
    }

    private static void AddInlines(InlineCollection inlines, string item)
    {
        var parts = item.Split('`');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            inlines.Add(i % 2 == 1
                ? new Run(parts[i]) { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 }
                : new Run(parts[i]));
        }
    }
}
