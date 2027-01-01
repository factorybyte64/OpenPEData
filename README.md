# OpenPEData

OpenPEData is a NuGet package for reading TIA Portal and STEP 7 projects and for connecting to SIMATIC S7 CPUs.
Neither TIA Portal nor STEP 7 is needed. A test UI for Windows is included.

- **TIA Portal V16 to V21.1**: projects (folder, `.apNN`, `.zapNN`, sessions of multiuser projects `.amcNN`/`.alsNN`) and global
  libraries (folder, `.zalNN`) with devices, blocks, tags, data types and HMI screens; WinCC Unified devices from V19.
- **STEP 7 V5**: projects and libraries (folder, `.s7p`, `.s7l`, archive `.zip`) with blocks, networks (STL, LAD, FBD), S7-GRAPH
  sequencers, SCL sources, data block values and symbol tables.
- **Online**: S7-1200 and S7-1500, S7-300 and S7-400. A connection only reads unless writing is switched on explicitly.

The test UI with the program status of a ladder diagram, connected to an S7-1500 CPU:

![Test UI with the program status of a ladder diagram](docs/images/viewer-program-status.png)

## Quick start

Add the package to a .NET 10 project:

```
dotnet add package OpenPEData
```

### Export HMI screens as SVG

```csharp
using OpenPEData.Projects.Tia;
using OpenPEData.Projects.Tia.Rendering;

using var project = TiaProject.Open(@"C:\Projects\Plant.zap20");
var renderer = new HmiRenderer(project);

foreach (ScreenRef screen in renderer.Screens())
    renderer.RenderScreen(screen.Hmi, screen.Screen).Save($"{screen.Hmi}_{screen.Screen}.svg");
```

### Subscribe to values

The S7-1200 or S7-1500 CPU reports each change by itself:

```csharp
using OpenPEData.Online.S7CommPlus;

await using var plc = await S7CommPlusConnection.ConnectAsync("192.168.0.1");

await foreach (OnlineValueChange change in plc.WatchAsync(["Tag_1", "Data.Speed"]))
    Console.WriteLine($"{change.TimestampUtc:HH:mm:ss} {change.Name} = {change.Value}");
```

### Poll values

The values of an S7-1200 or S7-1500 CPU are read once per second until the loop is canceled. After an
interruption the connection is opened again.

```csharp
using OpenPEData.Online.S7CommPlus;

var options = new PollOptions { Interval = TimeSpan.FromSeconds(1) };

await foreach (OnlineSample sample in S7CommPlusPoller.RunAsync("192.168.0.1", ["Tag_1", "Data.Speed"], options: options))
    foreach (OnlineValue value in sample.Values)
        Console.WriteLine($"{sample.TimestampUtc:HH:mm:ss} {value.Name} = {value.Text}");
```

### List and export blocks

The PLC program is written as source files:

```csharp
using OpenPEData.Projects.Tia;

using var project = TiaProject.Open(@"C:\Projects\Plant.zap20");

foreach (PlcSoftware plc in project.GetContent().Plcs)
    foreach (PlcBlock block in plc.Blocks)
        Console.WriteLine($"{plc.Name}: {block.Name} ({block.Language})");

project.ExportSources(@"C:\Export");
```

### More examples

[`PACKAGE.md`](dotnet/src/OpenPEData/PACKAGE.md) (STEP 7 V5, S7-300 and S7-400) and [`dotnet/README.md`](dotnet/README.md).

## Command line

The command-line program is built from source. This prints the project structure as JSON:

```
dotnet build dotnet/OpenPEData.sln -c Release
dotnet/src/OpenPEData.Cli/bin/Release/net10.0/OpenPEData.Cli.exe C:\Projects\Plant.zap20 --json
```

## Repository

| Folder | Content |
| --- | --- |
| `dotnet/src/OpenPEData` | Library `OpenPEData.dll` (.NET 10, one dependency: BouncyCastle.Cryptography), NuGet package `OpenPEData` |
| `dotnet/src/OpenPEData.Cli` | Command-line program |
| `dotnet/tests/OpenPEData.Tests` | Tests of library and command-line program |
| `ui/OpenPEData.Viewer` | Test UI (WPF viewer) with setup and auto-updater |
| `ui/OpenPEData.Viewer.Tests` | Tests of the test UI |

Details: [`dotnet/README.md`](dotnet/README.md), [`ui/README.md`](ui/README.md).

## License

Mozilla Public License 2.0 (`LICENSE`, `NOTICE`). Third-party code: `THIRD-PARTY-NOTICES.md`.

OpenPEData is not affiliated with Siemens AG. SIMATIC, STEP 7, TIA Portal and WinCC are trademarks of Siemens AG.
The software is provided without warranty.
