using System.Windows;
using OpenPEData.Online;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>The hardware configuration of a connected CPU: the node "Device configuration" with the central
/// modules and the IO systems with their devices, read once after connecting.</summary>
public partial class MainWindow
{
    /// <summary>The configuration read for the connection.</summary>
    private (S7CommPlusConnection Plc, Task<HardwareConfiguration> Reading, DateTime Time)? _configuration;

    private Task<HardwareConfiguration> Configuration(S7CommPlusConnection plc, TreeNode root, CancellationToken stop)
    {
        if (_configuration is { } c && c.Plc == plc && !c.Reading.IsFaulted && !c.Reading.IsCanceled) return c.Reading;
        var reading = ReadAsync();
        _configuration = (plc, reading, DateTime.Now);
        return reading;

        async Task<HardwareConfiguration> ReadAsync()
        {
            var configuration = await plc.ReadHardwareConfigurationAsync(stop);
            root.Children.Clear();
            AddConfiguration(root, configuration);
            if (root.Parent is { } cpu) cpu.Suffix = configuration.StationName;
            return configuration;
        }
    }

    /// <summary>Reads the configuration in the background: the name of the station stands after the address.</summary>
    private async Task ReadStationNameAsync(S7CommPlusConnection plc, TreeNode online, CancellationToken stop)
    {
        _onlineRequests++;
        try { await Configuration(plc, online.Children.First(n => n.Kind == NodeKind.OnlineConfiguration), stop); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { OnlineLog("Station name not read: " + ex.Message); }
        finally { _onlineRequests--; }
    }

    /// <summary>The nodes as in the device view: the modules by slot, then the IO systems with their devices.</summary>
    internal static void AddConfiguration(TreeNode root, HardwareConfiguration configuration)
    {
        foreach (var m in configuration.Modules) AddModule(root, m);
        foreach (var s in configuration.IoSystems)
        {
            var system = root.Add(new TreeNode(s.Name, NodeKind.OnlineIoSystem, null, s.Kind) { Tag = s });
            foreach (var d in s.Devices)
            {
                var device = system.Add(new TreeNode(d.Name, NodeKind.OnlineDevice, null, $"{d.Number}: {d.TypeName}") { Tag = d });
                foreach (var m in d.Modules) AddModule(device, m);
            }
        }

        if (configuration.TechnologyObjects.Count > 0)
        {
            var folder = root.Add(new TreeNode("Technology objects", NodeKind.OnlineModule) { Tag = configuration.TechnologyObjects });
            foreach (var o in configuration.TechnologyObjects) folder.Add(new TreeNode(o.Name, NodeKind.OnlineModule, null, $"DB{o.Number}: {o.TypeName}") { Tag = o });
        }

        static void AddModule(TreeNode parent, HardwareModule m)
        {
            string info = m.OrderNumber.Length > 0 ? m.OrderNumber : m.TypeName;
            var node = parent.Add(new TreeNode(m.Name, NodeKind.OnlineModule, null, info.Length > 0 ? $"{m.Position}: {info}" : m.Position) { Tag = m });
            foreach (var s in m.Submodules) AddModule(node, s);
        }
    }

    private IEnumerable<(string Header, Func<UIElement> Create)> ConfigurationTabs(S7CommPlusConnection plc, TreeNode node, CancellationToken stop)
    {
        var root = node;
        while (root.Kind != NodeKind.OnlineConfiguration && root.Parent is { } parent) root = parent;
        void Again()
        {
            _configuration = null;
            if (ReferenceEquals(root, node)) Refresh(root);
            else root.IsSelected = true;
        }
        UIElement Show(List<Dictionary<string, string?>> rows, string empty) =>
            OnlineViews.ConfigurationTable(rows, empty, Again, _configuration?.Time ?? DateTime.Now);

        switch (node.Tag)
        {
            case HardwareIoSystem s:
                yield return ("Devices", () => Show(OnlineViews.ConfigurationDeviceRows([s]), "The IO system has no devices."));
                foreach (var tab in Details(s.Parameters, s.Records)) yield return tab;
                break;
            case HardwareDevice d:
                yield return ("General", () => Show(OnlineViews.ConfigurationPropertyRows(d), ""));
                yield return ("Modules", () => Show(OnlineViews.ConfigurationModuleRows(d.Name, d.Modules), "The device has no modules."));
                foreach (var tab in Details(d.Parameters, d.Records)) yield return tab;
                break;
            case HardwareModule m:
                yield return ("General", () => Show(OnlineViews.ConfigurationPropertyRows(m), ""));
                foreach (var tab in Details(m.Parameters, m.Records)) yield return tab;
                break;
            case HardwareTechnologyObject o:
                yield return ("Parameters", () => Show(OnlineViews.ConfigurationParameterRows(o.CompactParameters()), "The CPU delivered no settings."));
                break;
            case IReadOnlyList<HardwareTechnologyObject> objects:
                yield return ("Technology objects", () => Show(OnlineViews.ConfigurationTechnologyRows(objects), ""));
                break;
            default:
                var read = Configuration(plc, root, stop);
                if (!read.IsCompletedSuccessfully)
                {
                    var state = RunState(root, read, "Reading from the CPU …", () => _configuration = null);
                    yield return ("Modules", () => state);
                    break;
                }
                var configuration = read.Result;
                var lists = OnlineViews.ConfigurationLists(configuration).ToList();
                if (lists.Count == 0) yield return ("Modules", () => Show([], "The CPU holds no hardware configuration."));
                foreach (var (header, rows) in lists) yield return (header, () => Show(rows, ""));
                foreach (var (header, notes) in new[] { ("Not delivered", configuration.NotDelivered), ("Not in plain text", configuration.NotInPlainText) })
                    if (notes.Count > 0)
                        yield return (header, () => Show([.. notes.Select(n => new Dictionary<string, string?> { ["Note"] = n })], ""));
                break;
        }

        IEnumerable<(string, Func<UIElement>)> Details(IReadOnlyList<HardwareParameter> parameters, IReadOnlyList<HardwareRecord> records)
        {
            if (parameters.Count > 0) yield return ("Parameters", () => Show(OnlineViews.ConfigurationParameterRows(parameters), ""));
            if (records.Any(r => r.State != HardwareRecordState.Decoded || r.LayoutVersion.Length > 0))
                yield return ("Records not in plain text", () => Show(OnlineViews.ConfigurationRecordRows(records), ""));
        }
    }
}
