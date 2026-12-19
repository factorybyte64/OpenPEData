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

    /// <summary>One card per version, newest first; the installed version is marked.</summary>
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
            var body = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            head.Children.Add(new TextBlock { Text = "V" + entry.Version, FontSize = 15, FontWeight = FontWeights.SemiBold });
            if (entry.Date.Length > 0)
                head.Children.Add(new TextBlock { Text = entry.Date, Foreground = muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom });
            if (entry.Version == AppVersion.Display)
                head.Children.Add(new Border
                {
                    Background = accent, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "installed", Foreground = Brushes.White, FontSize = 11 },
                });
            body.Children.Add(head);

            foreach (var group in entry.Groups)
            {
                if (group.Title.Length > 0)
                    body.Children.Add(new TextBlock { Text = group.Title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2) });
                foreach (var item in group.Items)
                {
                    var row = new DockPanel { Margin = new Thickness(4, 1, 0, 1) };
                    var bullet = new TextBlock { Text = "•", Foreground = muted, Width = 14 };
                    DockPanel.SetDock(bullet, Dock.Left);
                    row.Children.Add(bullet);
                    var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
                    AddInlines(text, item);
                    row.Children.Add(text);
                    body.Children.Add(row);
                }
            }
            target.Children.Add(new Border { Style = cardStyle, Child = body });
        }
    }

    private static void AddInlines(TextBlock text, string item)
    {
        var parts = item.Split('`');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            text.Inlines.Add(i % 2 == 1
                ? new Run(parts[i]) { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 }
                : new Run(parts[i]));
        }
    }
}
