using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using OpenPEData.Projects.Tia;

namespace OpenPEData.Viewer;

/// <summary>"Export sources…": blocks and PLC data types as external source files in a folder, as TIA Portal "Generate
/// source from blocks": .scl, .awl, .db, .udt, LAD/FBD/GRAPH as SimaticML .xml, for the version of the project or another
/// TIA Portal version. In the context menu of a PLC, of its folders and of single objects; the whole project in the view
/// "Export".</summary>
public partial class MainWindow
{
    private void OnTreeRightClick(object sender, MouseButtonEventArgs e)
    {
        // a right click selects the node, like in TIA Portal
        for (var d = e.OriginalSource as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is TreeViewItem { DataContext: TreeNode node })
            {
                node.IsSelected = true;
                return;
            }
    }

    private void OnTreeMenu(object sender, ContextMenuEventArgs e)
    {
        Tree.ContextMenu!.Items.Clear();
        if (Tree.SelectedItem is not TreeNode node)
        {
            e.Handled = true;
            return;
        }
        void Item(string header, string? keys, Action run)
        {
            var item = new MenuItem { Header = header, InputGestureText = keys ?? "" };
            item.Click += (_, _) => run();
            Tree.ContextMenu!.Items.Add(item);
        }
        Item("Open", null, () => OpenNode(node));
        ((MenuItem)Tree.ContextMenu.Items[0]!).FontWeight = FontWeights.SemiBold;
        if (InspectorTab("Cross-references") != null) Item("Cross-references", "F11", () => { SelectInEditor(null); ShowInInspector("Cross-references"); });
        if (HasSources(node) || node == _root && _exportNode != null) Tree.ContextMenu.Items.Add(new Separator());
        if (HasSources(node)) Item("Export sources…", null, async () => await ExportSourcesAsync(node));
        if (node == _root && _exportNode is { } export) Item("Export…", null, () => OpenNode(export));
        if (InspectorTab("Properties") == null) return;
        Tree.ContextMenu.Items.Add(new Separator());
        Item("Properties", "Alt+Enter", () => ShowInInspector("Properties"));
    }

    /// <summary>The PLC a node belongs to (the node itself for a PLC).</summary>
    private static TreeNode? PlcOf(TreeNode node)
    {
        for (var n = node; n != null; n = n.Parent)
            if (n.Kind == NodeKind.Plc) return n;
        return null;
    }

    /// <summary>Whether "Export sources…" is offered: PLCs, their folders of blocks and data types and the objects in
    /// them; a STEP 7 project with sources.</summary>
    internal static bool HasSources(TreeNode node) => node.Kind switch
    {
        NodeKind.Plc or NodeKind.Block or NodeKind.PlcType => PlcOf(node) != null,
        NodeKind.BlocksFolder or NodeKind.TypesFolder => PlcOf(node) != null && SourceObjects(node).Any(),
        NodeKind.Step7Project => Descendants(node).Any(n => n.Kind == NodeKind.Step7Source),
        _ => false,
    };

    private static IEnumerable<TreeNode> Descendants(TreeNode node) => node.Children.SelectMany(Descendants).Prepend(node);

    private static IEnumerable<TreeNode> SourceObjects(TreeNode node) =>
        Descendants(node).Where(n => n.Kind is NodeKind.Block or NodeKind.PlcType);

    /// <summary>Selects the sources of a node by PLC, folder and name; for a PLC all of its sources with the tag tables.</summary>
    internal static Func<string, string, string, bool> SourceFilter(TreeNode node)
    {
        var plc = TreeBuilder.Str(PlcOf(node)?.Data?["name"]);
        if (node.Kind == NodeKind.Plc) return (p, _, _) => p == plc;
        var keys = SourceObjects(node).Select(n =>
        {
            var group = (TreeBuilder.Str(n.Data?["group"]) ?? "").Trim('/');
            return ((n.Kind == NodeKind.Block ? "Program blocks" : "PLC data types") + (group.Length > 0 ? "/" + group : ""), n.Name);
        }).ToHashSet();
        return (p, folder, name) => p == plc && keys.Contains((folder, name));
    }

    /// <summary>What an export of sources wrote.</summary>
    private sealed record WrittenSources(string Path, IReadOnlyList<TiaSourceFile> Files, IReadOnlyList<SkippedSource> Skipped, TiaVersion Version)
    {
        public List<TiaSourceFile> Incomplete { get; } = [.. Files.Where(f => f.Notes.Count > 0)];
    }

    /// <summary>Asks for version and folder and writes the sources of the node (null: of the project). A single object is
    /// written into the chosen folder itself, everything else below "&lt;project&gt; sources". Null when cancelled.</summary>
    private async Task<WrittenSources?> WriteSourcesAsync(TiaProject project, TreeNode? node)
    {
        var version = new SourceVersionDialog(project.Version) { Owner = this };
        if (version.ShowDialog() != true) return null;
        var target = version.Target;
        var dlg = new OpenFolderDialog { Title = "Folder for the source files" };
        if (_path != null)
            dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (dlg.ShowDialog(this) != true) return null;
        var folder = Path.Combine(dlg.FolderName, Path.GetFileNameWithoutExtension(project.Path.TrimEnd('\\', '/')) + " sources");
        SetBusy(true, "Exporting sources…");
        if (node == null)
        {
            var all = await Task.Run(() => project.ExportSources(folder, target));
            return new WrittenSources(all.Folder, all.Sources, all.Skipped, target ?? project.Version);
        }
        var wanted = SourceFilter(node);
        var single = node.Kind is NodeKind.Block or NodeKind.PlcType;
        return await Task.Run(() =>
        {
            var set = project.GetSources(target);
            var files = set.Files.Where(f => wanted(f.Plc, f.Folder, f.Name)).ToList();
            var path = WriteSourceFiles(files, single ? dlg.FolderName : folder, single);
            return new WrittenSources(path, files, set.Skipped.Where(s => wanted(s.Plc, s.Folder, s.Name)).ToList(), target ?? project.Version);
        });
    }

    /// <summary>Writes the files like <see cref="TiaProject.ExportSources"/> (UTF-8 with byte order mark), with
    /// <paramref name="flat"/> without the folders of PLC and groups. Returns the folder, for one flat file its path.</summary>
    internal static string WriteSourceFiles(IReadOnlyList<TiaSourceFile> files, string folder, bool flat)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var encoding = new System.Text.UTF8Encoding(true);
        var path = folder;
        foreach (var f in files)
        {
            path = Path.Combine(folder, flat ? Path.GetFileName(f.RelativePath) : f.RelativePath);
            var stem = path[..^f.Extension.Length];
            for (var i = 2; !used.Add(path); i++) path = $"{stem}~{i}{f.Extension}";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, f.Content, encoding);
        }
        return flat && files.Count == 1 ? path : folder;
    }

    /// <summary>The whole project, for the view "Export": the folder written (null when cancelled) and a note.</summary>
    private async Task<(string? Folder, string? Note)> ExportProjectSourcesAsync()
    {
        if (_project is not { } project) return (null, null);
        try
        {
            if (await WriteSourcesAsync(project, null) is not { } r) return (null, null);
            var note = $"{r.Files.Count} files" + (r.Skipped.Count > 0 ? $", {r.Skipped.Count} blocks without a source skipped" : "") +
                       (r.Incomplete.Count > 0 ? $", {r.Incomplete.Count} incomplete: {string.Join(", ", r.Incomplete.Take(15).Select(f => f.Name))}" : "");
            SetBusy(false, "");
            return (r.Path, note);
        }
        catch
        {
            SetBusy(false, "Export failed");   // the card shows the error
            throw;
        }
    }

    private async Task ExportSourcesAsync(TreeNode node)
    {
        if (_step7 is { } step7)
        {
            await ExportStep7SourcesAsync(step7);
            return;
        }
        if (_project is not { } project) return;
        try
        {
            if (await WriteSourcesAsync(project, node) is not { } r) return;
            if (r.Files.Count == 0)
            {
                SetBusy(false, "No sources exported.");
                MessageBox.Show(this, r.Skipped.Count > 0
                    ? $"TIA Portal generates no source for this selection either: {string.Join(", ", r.Skipped.Select(s => s.Reason).Distinct())}."
                    : "The selection holds no sources.", "Export sources", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SetBusy(false, $"{r.Files.Count} source files in {r.Path}");
            var text = $"{r.Files.Count} source {(r.Files.Count == 1 ? "file" : "files")} for TIA Portal {r.Version} written to\n{r.Path}";
            if (r.Skipped.Count > 0)
                text += $"\n\n{r.Skipped.Count} blocks skipped (know-how protected or system blocks; TIA generates no source for them either).";
            if (r.Incomplete.Count > 0)
                text += $"\n\n{r.Incomplete.Count} sources are incomplete:\n" + string.Join("\n",
                    r.Incomplete.Take(15).Select(s => $"{s.RelativePath}: {string.Join("; ", s.Notes)}")) + (r.Incomplete.Count > 15 ? "\n…" : "");
            text += "\n\nOpen the folder?";
            if (MessageBox.Show(this, text, "Export sources", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("explorer.exe", File.Exists(r.Path) ? $"/select,\"{r.Path}\"" : $"\"{r.Path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetBusy(false, "Export failed");
            ShowError("The sources could not be exported.", ex.ToString());
        }
    }
}

/// <summary>"Export sources…": the TIA Portal version the source files are written for. First the version of the project,
/// then the other ones of <see cref="TiaProject.SourceTargetVersions"/>, newest first.</summary>
public sealed class SourceVersionDialog : Window
{
    private readonly ComboBox _version = new() { Padding = new Thickness(6, 3, 4, 3) };
    private readonly IReadOnlyList<TiaVersion?> _targets;

    /// <summary>The chosen version; null: the version of the project.</summary>
    public TiaVersion? Target => _targets[Math.Max(0, _version.SelectedIndex)];

    /// <summary>The choices of the list, in its order; null is the version of the project.</summary>
    internal static IReadOnlyList<TiaVersion?> Targets(TiaVersion project) =>
        [null, .. TiaProject.SourceTargetVersions.Where(v => v != project).OrderDescending().Select(v => (TiaVersion?)v)];

    public SourceVersionDialog(TiaVersion project)
    {
        Title = "Export sources";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        _targets = Targets(project);
        foreach (var t in _targets)
            _version.Items.Add(t is { } v ? $"TIA Portal {v}" : $"TIA Portal {project} (version of the project)");
        _version.SelectedIndex = 0;

        var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
        panel.Children.Add(new TextBlock { Text = "Write the source files for", Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(_version);
        panel.Children.Add(new TextBlock
        {
            Text = "The file format is that of the chosen version. Instructions and data types this version does not have are not converted.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = (Brush)Application.Current.FindResource("Muted"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        var ok = new Button { Content = "Next…", MinWidth = 90, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(12, 0, 12, 0), IsCancel = true };
        ok.Click += (_, _) => DialogResult = true;
        panel.Children.Add(OnlineDialogs.Buttons(ok, cancel));
        Content = panel;
    }
}
