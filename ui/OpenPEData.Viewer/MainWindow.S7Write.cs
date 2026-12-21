using System.Globalization;
using System.IO;
using System.Windows;
using OpenPEData.Online;
using OpenPEData.Online.S7Comm;

namespace OpenPEData.Viewer;

/// <summary>Writing to S7-300/400 CPUs: each action needs its permission in the settings (passed into the connection)
/// and a confirmation that names the CPU and its operating state; the library checks again and writes the audit file.</summary>
public partial class MainWindow
{
    /// <summary>Options of the open S7comm connection (the permissions of the settings when it was made).</summary>
    private S7CommOptions? _s7Options;

    private bool S7MayWrite => _s7Options?.AllowWrite == true;

    private bool S7MayChangeState => _s7Options?.AllowStateChange == true;

    private bool S7MayDownload => _s7Options?.AllowDownload == true;

    /// <summary>Reads the operating state now and asks; false when the user says no or the state cannot be read.</summary>
    private async Task<(bool Ok, string State)> ConfirmS7Async(S7CommConnection plc, string action, string details)
    {
        string state = "", selector = "";
        try
        {
            await foreach (var s in plc.WatchOperatingStateAsync(TimeSpan.FromSeconds(1), _onlineCts?.Token ?? default))
            {
                state = s.OperatingState;
                selector = s.ModeSelector is { } m ? $" (mode selector {m})" : "";
                break;
            }
        }
        catch (PlcConnectionException ex)
        {
            ShowError("The operating state of the CPU cannot be read: " + ex.Message, "");
            return (false, "");
        }
        var text = $"{action}\n\n{details}\n\nCPU: {plc.OrderNumber ?? "unknown"} at {plc.Host}, rack {plc.Rack}, slot {plc.Slot}\n" +
                   $"Operating state: {state}{selector}\n\nThis changes the CPU at once. Continue?";
        var ok = MessageBox.Show(this, text, "Change the CPU", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        return (ok, state);
    }

    /// <summary>A second confirmation for a download or delete while the CPU runs.</summary>
    private bool ConfirmInRun(string state, string what) => state == "STOP" ||
        MessageBox.Show(this, $"The CPU is in {state}, not in STOP.\n\n{what} into the running CPU anyway?",
            "CPU not in STOP", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async Task<T?> RunS7Async<T>(string busy, Func<CancellationToken, Task<T>> action, Func<T, string> done)
    {
        if (_onlineCts is not { } cts) return default;
        SetBusy(true, busy);
        try
        {
            var result = await action(cts.Token);
            var text = done(result);
            OnlineLog(text);
            SetBusy(false, text);
            return result;
        }
        catch (Exception ex) when (ex is PlcConnectionException or FormatException or ArgumentException or IOException)
        {
            OnlineLog("Not done: " + ex.Message);
            SetBusy(false, "Not done.");
            ShowError(ex.Message, "");
            return default;
        }
        catch (OperationCanceledException)
        {
            SetBusy(false, "Canceled.");
            return default;
        }
    }

    /// <summary>Buttons of the CPU tab: STOP, restarts, clock.</summary>
    private IReadOnlyList<(string, Action)> S7StateActions(S7CommConnection plc, TreeNode node) => !S7MayChangeState ? [] :
    [
        ("STOP …", () => _ = ChangeState(S7CommStateRequest.Stop, "Set the CPU to STOP")),
        ("Warm restart …", () => _ = ChangeState(S7CommStateRequest.WarmRestart, "Warm restart: the CPU goes to RUN, non-retentive data are reset")),
        ("Cold restart …", () => _ = ChangeState(S7CommStateRequest.ColdRestart, "Cold restart: the CPU goes to RUN, all data take their initial values")),
        ("Set clock to PC time …", () => _ = SetClock()),
    ];

    private async Task ChangeState(S7CommStateRequest request, string action)
    {
        if (_s7 is not { } plc) return;
        var (ok, _) = await ConfirmS7Async(plc, action, "");
        if (!ok) return;
        await RunS7Async("Changing the operating state …", ct => plc.SetOperatingStateAsync(request, null, ct),
            state => $"{action.Split(':')[0]}: operating state now {state}");
        if (_onlineNode?.Children.FirstOrDefault() is { } status) Refresh(status);
    }

    private async Task SetClock()
    {
        if (_s7 is not { } plc) return;
        var (ok, _) = await ConfirmS7Async(plc, "Set the clock of the CPU to the time of this PC", $"PC time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        if (!ok) return;
        await RunS7Async("Setting the clock …", ct => plc.SetClockAsync(DateTime.Now, ct),
            clock => "Clock of the CPU set: " + clock?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
    }

    /// <summary>Writes after a confirmation that lists each address with its current and new value.</summary>
    private async Task<IReadOnlyList<S7CommWriteResult>?> WriteS7Values(IReadOnlyDictionary<string, string> values)
    {
        if (_s7 is not { } plc || _onlineCts is not { } cts) return null;
        var now = await plc.ReadValuesAsync([.. values.Keys], cts.Token);
        var lines = string.Join("\n", values.Select((v, i) => $"{v.Key}:  {now[i].Value ?? now[i].Error}  →  {v.Value}"));
        var (ok, _) = await ConfirmS7Async(plc, "Write values", lines);
        if (!ok) return null;
        return await RunS7Async("Writing values …", ct => plc.WriteValuesAsync(values, ct),
            r => $"Write: {r.Count(x => x.Error is null)} of {r.Count} values written as given");
    }

    /// <summary>Buttons of the Program blocks tab: download, compress, RAM to ROM.</summary>
    private IReadOnlyList<(string, Action)> S7BlockActions(TreeNode node) => !S7MayDownload ? [] :
    [
        ("Download blocks …", () => _ = DownloadS7Blocks(node)),
        ("Compress memory …", () => _ = CompressS7()),
        ("Copy RAM to ROM …", () => _ = CopyS7RamToRom()),
    ];

    private async Task DownloadS7Blocks(TreeNode node)
    {
        if (_s7 is not { } plc) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Blocks to download (load memory format, e.g. from an upload)", Filter = "Blocks (*.mc7)|*.mc7", Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        var blocks = dialog.FileNames.Select(File.ReadAllBytes).ToList();
        var names = string.Join(", ", dialog.FileNames.Select(Path.GetFileNameWithoutExtension));
        var (ok, state) = await ConfirmS7Async(plc, "Download blocks", names + "\n\nOrder: FC, FB, DB, OB. Blocks that are replaced are saved first.");
        if (!ok || !ConfirmInRun(state, "Download")) return;
        var results = await RunS7Async("Downloading blocks …", async ct => blocks.Count == 1
                ? [await plc.DownloadBlockAsync(blocks[0], state != "STOP", ct)]
                : await plc.DownloadBlocksAsync(blocks, state != "STOP", ct),
            r => $"Download: {r.Count} blocks" + (r.Any(x => x.Backup is not null) ? ", backup in " + SaveBackups(plc, r) : ""));
        if (results is not null) await ReloadS7Blocks(node);
    }

    /// <summary>Saves the blocks a download replaced into a new folder next to the audit file; returns the folder.</summary>
    private static string SaveBackups(S7CommConnection plc, IEnumerable<S7CommDownloadResult> results)
    {
        var folder = BackupFolder(plc);
        foreach (var r in results.Where(r => r.Backup is not null))
            File.WriteAllBytes(Path.Combine(folder, r.Block.Type + r.Block.Number + ".mc7"), r.Backup!);
        return folder;
    }

    private static string BackupFolder(S7CommConnection plc)
    {
        var host = string.Concat(plc.Host.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        var folder = Path.Combine(Path.GetDirectoryName(ViewerSettings.AuditFile)!, "backup", $"{host}_{DateTime.Now:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private async Task CompressS7()
    {
        if (_s7 is not { } plc) return;
        var (ok, _) = await ConfirmS7Async(plc, "Compress the memory of the CPU", "");
        if (ok) await RunS7Async("Compressing …", async ct => { await plc.CompressMemoryAsync(ct); return true; }, _ => "Memory compressed");
    }

    private async Task CopyS7RamToRom()
    {
        if (_s7 is not { } plc) return;
        var (ok, _) = await ConfirmS7Async(plc, "Copy RAM to ROM", "The program in the RAM replaces the one on the memory card.");
        if (ok) await RunS7Async("Copying RAM to ROM …", async ct => { await plc.CopyRamToRomAsync(ct); return true; }, _ => "RAM copied to ROM");
    }

    /// <summary>Button of the Block info tab of an OB, FB, FC or DB: delete.</summary>
    private IReadOnlyList<(string, Action)> S7BlockInfoActions(S7CommBlock block) =>
        !S7MayDownload || block.Type is not ("OB" or "FB" or "FC" or "DB") ? [] :
        [($"Delete {block.Type}{block.Number} …", () => _ = DeleteS7Block(block))];

    private async Task DeleteS7Block(S7CommBlock block)
    {
        if (_s7 is not { } plc) return;
        var name = block.Type + block.Number.ToString(CultureInfo.InvariantCulture);
        var (ok, state) = await ConfirmS7Async(plc, "Delete " + name, "The block is saved first.");
        if (!ok || !ConfirmInRun(state, "Delete " + name)) return;
        var backup = await RunS7Async("Deleting " + name + " …", ct => plc.DeleteBlockAsync(block.Type, block.Number, state != "STOP", ct),
            b =>
            {
                var file = Path.Combine(BackupFolder(plc), name + ".mc7");
                File.WriteAllBytes(file, b);
                return $"{name} deleted, saved as {file}";
            });
        if (backup is not null && _onlineNode?.Children.FirstOrDefault(n => n.Kind == NodeKind.OnlineBlocks) is { } folder)
            await ReloadS7Blocks(folder);
    }

    /// <summary>Reads the block list again after a download or delete and rebuilds the Program blocks folder.</summary>
    private async Task ReloadS7Blocks(TreeNode folder)
    {
        if (_s7 is not { } plc || _onlineCts is not { } cts || _onlineNode is null) return;
        try
        {
            var blocks = await plc.GetBlocksAsync(false, cts.Token);
            var rebuilt = BuildS7CommNode(_onlineNode.Suffix ?? plc.Host, blocks);
            var fresh = rebuilt.Children.First(n => n.Kind == NodeKind.OnlineBlocks);
            int at = _onlineNode.Children.IndexOf(folder);
            if (at < 0) return;
            _onlineNode.Children[at] = fresh;
            fresh.IsSelected = true;
        }
        catch (PlcConnectionException ex)
        {
            OnlineLog("Block list not read: " + ex.Message);
        }
    }
}
