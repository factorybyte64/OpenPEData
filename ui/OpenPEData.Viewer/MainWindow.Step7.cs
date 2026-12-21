using System.Diagnostics;
using System.IO;
using System.Windows;
using OpenPEData.Projects.Step7;

namespace OpenPEData.Viewer;

/// <summary>A STEP 7 project in place of a TIA file: opened with the same "Open" (project file .s7p, library file .s7l or
/// the project folder), shown as its own tree (Step7Views).</summary>
public partial class MainWindow
{
    private Step7Project? _step7;
    private Step7ProjectContent? _step7Content;

    private async Task LoadStep7Async(string path, CancellationTokenSource cts)
    {
        var sw = Stopwatch.StartNew();
        Step7Project? project = null;
        try
        {
            var (content, hardware, networks, uses, issues) = await Task.Run(() =>
            {
                project = Step7Project.Open(path, cts.Token);
                return (project.GetContent(cts.Token), project.GetHardware(cts.Token), project.GetNetworks(cts.Token),
                    project.GetConnectionUses(cts.Token), project.GetIssues(cts.Token));
            }, cts.Token);
            if (cts.IsCancellationRequested)
            {
                project?.Dispose();
                return;
            }
            _path = path;
            CloseProject();
            _step7 = project;
            _step7Content = content;
            _s7CompareFolder = null;
            _s7Compared = null;
            _root = Step7Views.Build(content, issues, hardware, networks, uses);
            _top.Clear();
            _top.Add(_root);
            if (_onlineNode != null) _top.Add(_onlineNode);
            if (_blockFilesNode != null) _top.Add(_blockFilesNode);
            RememberProject(path);
            Title = AppVersion.Title(_root.Name);
            ReloadButton.IsEnabled = true;
            if (FilterBox.Text.Length > 0) foreach (var n in _top) n.ApplyFilter(FilterBox.Text.Trim());
            _root.IsSelected = true;
            LangBox.ItemsSource = null;
            SetBusy(false, $"{path}  ·  {hardware.Stations.Count} stations, {content.Programs.Count} S7 programs, {content.Programs.Sum(p => p.Blocks.Count)} blocks, " +
                           $"{content.Programs.Sum(p => p.Sources.Count)} sources, {content.Programs.Sum(p => p.Symbols.Count)} symbols" +
                           $"  ·  read in {sw.Elapsed.TotalSeconds:0.0} s" + (issues.Count > 0 ? $"  ·  {issues.Count} not readable: see the project" : ""));
        }
        catch (OperationCanceledException)
        {
            project?.Dispose();
        }
        catch (Exception ex)
        {
            project?.Dispose();
            SetBusy(false, "Error while reading.");
            ShowError(ex.Message, ex.ToString());
        }
    }

    /// <summary>Writes the sources of the STEP 7 project into a folder ("Export sources…").</summary>
    private async Task ExportStep7SourcesAsync(Step7Project project)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for the source files" };
        if (_path != null)
            dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(_path.TrimEnd('\\', '/')));
        if (dlg.ShowDialog(this) != true) return;
        var folder = Path.Combine(dlg.FolderName, project.Info.Name + " sources");
        SetBusy(true, "Exporting sources…");
        try
        {
            var written = await Task.Run(() => project.ExportSources(folder));
            SetBusy(false, $"{written.Count} source files in {folder}");
            if (written.Count == 0)
                MessageBox.Show(this, "The project holds no sources.", "Export sources", MessageBoxButton.OK, MessageBoxImage.Information);
            else if (MessageBox.Show(this, $"{written.Count} source files written to\n{folder}\n\nOpen the folder?", "Export sources",
                         MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetBusy(false, "Export failed");
            ShowError("The sources could not be exported.", ex.ToString());
        }
    }
}
