using System.Text.Json.Nodes;
using System.Windows;
using OpenPEData.Online.S7CommPlus;

namespace OpenPEData.Viewer;

/// <summary>The compiled hardware configuration of the S7-1200 and S7-1500 CPUs of the project: further tabs of the nodes
/// "Device configuration", of the modules and of the technology objects, read when such a tab is opened first.</summary>
public partial class MainWindow
{
    private ParserRun<IReadOnlyList<CompiledConfiguration>>? _compiled;

    /// <summary>A CPU of the project; without configuration when the hardware is not compiled or cannot be read.</summary>
    internal sealed record CompiledConfiguration(HardwareLoadData Data, HardwareConfiguration? Configuration, string Error);

    private Task<IReadOnlyList<CompiledConfiguration>> EnsureCompiled() => Ensure(ref _compiled, run => Task.Run<IReadOnlyList<CompiledConfiguration>>(() =>
        [.. run.Project.GetHardwareLoadData(run.Cts.Token).Select(data =>
        {
            run.Cts.Token.ThrowIfCancellationRequested();
            if (!data.IsCompiled) return new CompiledConfiguration(data, null, "The hardware of the CPU is not compiled in the project. Compile it in TIA Portal and save the project.");
            try { return new CompiledConfiguration(data, HardwareConfiguration.FromLoadData(data), ""); }
            catch (System.IO.InvalidDataException ex) { return new CompiledConfiguration(data, null, ex.Message); }
        })], run.Cts.Token));

    /// <summary>S7-1200 and S7-1500 with their compact, drive and software controllers, by article number.</summary>
    internal static bool HasLoadData(string? articleNumber) =>
        articleNumber?.Replace(" ", "") is { Length: > 7 } a && (a[4..6] is "21" or "51" || a[4..7] is "615" or "672");

    /// <summary>The compiled configuration of a module of the project. A HW identifier is unique only within a CPU, so the name of
    /// the station has to match as well.</summary>
    internal static (HardwareModule Module, HardwareLoadData Data)? CompiledModule(IEnumerable<CompiledConfiguration> cpus, string station, IReadOnlyList<int> hardwareIds)
    {
        foreach (var cpu in cpus)
        {
            if (cpu.Configuration is not { } c) continue;
            var modules = (cpu.Data.Station == station ? c.Modules : c.IoSystems.SelectMany(s => s.Devices).Where(d => d.StationName == station).SelectMany(d => d.Modules))
                .SelectMany(m => m.WithSubmodules()).ToList();
            foreach (int id in hardwareIds)
                if (modules.Find(m => m.HardwareId == id) is { } found) return (found, cpu.Data);
        }
        return null;
    }

    /// <summary>The HW identifiers of a device item: its own and, because the project keeps that of a module at a part of it, those of
    /// its direct parts.</summary>
    internal static List<int> HardwareIds(JsonNode? item) => [.. TreeBuilder.Arr(item?["items"]).Prepend(item)
        .Select(i => Number(i?["hwIdentifier"], "value")).OfType<int>()];

    private static int? Number(JsonNode? data, string property) => (data as JsonObject)?[property] is JsonValue v && v.TryGetValue<int>(out int n) ? n : null;

    private IEnumerable<(string Header, Func<UIElement> Create)> CompiledTabs(TreeNode node)
    {
        var station = node;
        while (station.Kind is NodeKind.Hardware or NodeKind.HwItem && station.Parent is { } parent) station = parent;
        switch (node.Kind)
        {
            case NodeKind.Hardware when TreeBuilder.Arr(node.Data?["items"]).Any(HasCpu):
                var read = EnsureCompiled();
                if (!read.IsCompletedSuccessfully)
                {
                    var state = RunState(node, read, "Reading the compiled hardware configuration …", () => _compiled = null);
                    yield return ("Modules", () => state);
                    break;
                }
                var cpu = read.Result.Where(c => c.Data.Station == station.Name).OrderBy(c => c.Configuration is null).FirstOrDefault();
                if (cpu?.Configuration is not { } configuration)
                {
                    yield return ("Compiled configuration", () => OnlineViews.CompiledTable([], cpu?.Error ?? "The project holds no compiled hardware configuration.", null));
                    break;
                }
                foreach (var (header, rows) in OnlineViews.ConfigurationLists(configuration))
                    yield return (header, () => OnlineViews.CompiledTable(rows, "", cpu.Data));
                break;
            case NodeKind.HwItem when HardwareIds(node.Data) is { Count: > 0 } ids:
                yield return ("Parameters", () => Compiled(node, cpus => CompiledModule(cpus, station.Name, ids) is { } m
                    ? OnlineViews.CompiledTable(OnlineViews.ConfigurationParameterRows(m.Module.Parameters), "The module has no parameters.", m.Data)
                    : OnlineViews.CompiledTable([], cpus.FirstOrDefault(c => c.Data.Station == station.Name)?.Error is { Length: > 0 } error ? error
                        : "The project holds no compiled parameters of the module.", null)));
                break;
            case NodeKind.Block when TreeBuilder.Str(node.Data?["type"]) == "TechnologyDB" && Number(node.Data, "number") is { } number:
                while (station.Kind != NodeKind.Plc && station.Parent is { } parent) station = parent;
                yield return ("Parameters", () => Compiled(node, cpus => Show(cpus.Where(c => c.Data.Cpu == TreeBuilder.Str(station.Data?["name"])),
                    c => OnlineViews.ConfigurationParameterRows(c.TechnologyObjects.FirstOrDefault(o => o.Number == number)?.CompactParameters() ?? []), "The parameters of the technology object are not available.")));
                break;
        }

        static bool HasCpu(JsonNode item) => HasLoadData(TreeBuilder.Str(item["orderNumber"])) || TreeBuilder.Arr(item["items"]).Any(HasCpu);

        static UIElement Show(IEnumerable<CompiledConfiguration> cpus, Func<HardwareConfiguration, List<Dictionary<string, string?>>> rows, string empty)
        {
            var found = cpus.ToList();
            if (found.FirstOrDefault(c => c.Configuration is not null) is { } first) return OnlineViews.CompiledTable(rows(first.Configuration!), empty, first.Data);
            return OnlineViews.CompiledTable([], found.Count > 0 ? found[0].Error : "The project holds no compiled hardware configuration.", null);
        }
    }

    private UIElement Compiled(TreeNode node, Func<IReadOnlyList<CompiledConfiguration>, UIElement> show)
    {
        var task = EnsureCompiled();
        return task.IsCompletedSuccessfully ? show(task.Result) : RunState(node, task, "Reading the compiled hardware configuration …", () => _compiled = null);
    }
}
