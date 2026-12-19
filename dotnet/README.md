# OpenPEData for .NET

Library `OpenPEData.dll`, command-line program and test program (.NET 10; one NuGet dependency: BouncyCastle.Cryptography).

## Build

```
dotnet build dotnet\OpenPEData.sln -c Release
```

## Command line

```
OpenPEData.Cli.exe <project folder | .ap21 | .zap21 | library folder | .zal21> [switches]
```

| Switch | Output |
| --- | --- |
| (none) | project structure as text |
| `--json` | project structure as JSON |
| `--keys` | with `--json`: include record keys |
| `--verify` | integrity check; exit code 1 if it fails |
| `--xref` | cross references (JSON) |
| `--proginfo` | program information per PLC (JSON) |
| `--simaticml` | LAD/FBD networks as SimaticML (JSON) |
| `--sources=<folder>` | blocks, PLC data types and PLC tag tables as source files (`.scl`, `.awl`, `.db`, `.udt`; LAD/FBD/GRAPH and tag tables as SimaticML `.xml`) |
| `--screens=<folder>` | screens and faceplate types as SVG files; `--lang=<culture>` text language, `--runtime-visibility` leaves out items with Visible false |
| `--comm` | communication data per PLC: network interfaces, access settings, OPC UA, symbols (JSON) |
| `--state` | additionally on stderr: time of the save that was read, whether `XRef.db` belongs to it, what of a save in progress was left out (JSON line) |

Exit codes: 0 ok, 1 not readable or integrity check failed, 2 wrong arguments.

### Online

```
OpenPEData.Cli.exe online <host> <command> [arguments] [switches]
```

| Command | Output |
| --- | --- |
| `status` | operating state, identification, cycle times |
| `blocks` | blocks in the CPU |
| `block <type> <number>` | source text of a block; `--out=<folder>` writes all its parts as files |
| `dbvalues <number>` | current values of a data block; `--csv=<file>` |
| `upload [<folder>]` | the whole program as files: external sources, SIMATIC SD documents, values, PLC tags, index |
| `tags` | PLC tags with current values |
| `diag` | diagnostic buffer |
| `diag overview\|buffer\|hw\|alarms\|pn\|json\|follow\|texts` | state and memory, hardware tree, pending alarms, PROFINET interface, text lists |
| `watch <variable>...` | value changes until Ctrl+C |
| `monitor <type> <number>` | program status of a code block; `--instance=`, `--path=`, `--nw=` |
| `callers <type> <number>` | call environments of a function or function block |
| `assess [<type> <number>]` | whether the program status of the code blocks can be shown; sets no measuring point |
| `write <variable>=<value>...` | writes values; only with `--allow-write` |
| `setstate run\|stop` | changes the operating state; only with `--allow-state-change` |

Switches: `--password=`, `--password-file=`, `--user=`, `--port=`, `--timeout=`, `--json`.
`OpenPEData.Cli.exe online` lists all of them, also the connection tests and the tools for the object model of a CPU.
Exit codes: 0 ok, 1 error, 2 wrong arguments or command refused.

## Library

| Namespace | Content |
| --- | --- |
| `OpenPEData` | `OpenPEDataException` |
| `OpenPEData.Projects.Tia` | TIA Portal projects and global libraries: `TiaProject` |
| `OpenPEData.Projects.Tia.Rendering` | Screens and faceplate types as drawings: `HmiRenderer` |
| `OpenPEData.Online.S7CommPlus` | Connection to S7-1200 and S7-1500 CPUs: `S7CommPlusConnection` |
| `OpenPEData.Online` | Exceptions of the connections |
| `OpenPEData.Graphics` | Drawings: scene and SVG output |

```csharp
using OpenPEData.Projects.Tia;

using var p = TiaProject.Open(@"C:\Projects\Plant.zap21");
TiaProjectContent content = p.GetContent();          // typed: devices, PLC and HMI software, libraries
IntegrityReport check = p.GetIntegrityReport();      // typed integrity check
JsonObject structure = p.GetStructure();             // same as --json
JsonObject? xref = p.GetCrossReferences();           // same as --xref (null without XRef.db)
JsonObject info = p.GetProgramInfo();                // same as --proginfo
SourceExportResult src = p.ExportSources(@"C:\Export"); // same as --sources
TiaCommunicationInfo comm = p.GetCommunication();    // same as --comm
IReadOnlyList<ParseIssue> issues = p.GetIssues();    // objects that could not be read
TiaProjectInfo? what = TiaProject.Probe(path);       // version and kind without loading
```

- Supported versions: `TiaVersion.Supported` (V19, V20, V21). Other versions throw `UnsupportedVersionException` unless
  `OpenOptions.AllowUnknownVersion` is set.
- All exceptions derive from `OpenPEDataException` (namespace `OpenPEData`).
- One instance handles calls one after another; separate instances can run in parallel. Every method takes a
  `CancellationToken`.

### Online

```csharp
using OpenPEData.Online.S7CommPlus;

await using var plc = await S7CommPlusConnection.ConnectAsync("192.168.0.1", new S7CommPlusOptions { Password = password });
PlcStatus status = await plc.GetStatusAsync();
IReadOnlyList<OnlineBlock> blocks = await plc.GetBlocksAsync();
OnlineDbValues values = await plc.ReadDbValuesAsync(1);
await foreach (OnlineValueChange change in plc.WatchAsync(["Tag_1"], cancellationToken: stop)) { }
```

- S7-1200 and S7-1500, with TLS and, for older firmware (S7-1500 before V2.9, S7-1200 before V4.5), without.
- A connection only reads. `WriteValuesAsync` needs `S7CommPlusOptions.AllowWrite`, `SetOperatingStateAsync`
  needs `S7CommPlusOptions.AllowStateChange`; otherwise they throw `PlcOperationNotAllowedException`. Writing to a fail-safe CPU
  is refused unless it is a simulation.
- Also: `UploadProgramAsync` (whole program as files), `ReadAlarmsAsync`, `ReadHardwareAsync`,
  `ReadProfinetInterfaceAsync`, `ReadCallEnvironmentsAsync`, `AssessBlockMonitoringAsync`, `ReadMonitorSafetyAsync`;
  `BlockFiles.Read` reads code blocks from a folder with their XML parts.
- Block sources, networks, upload of code blocks and program status use the dictionary files in the folder `dictionaries`
  next to the application (third-party files under LGPL-3.0, see `THIRD-PARTY-NOTICES.md`).
  `MonitorBlockAsync` supports S7-1500 standard CPUs with firmware V2.5 or later and uses the measuring points of the
  debug information the CPU holds for the block.
- The exceptions `PlcConnectionException`, `PlcAccessDeniedException` and `PlcOperationNotAllowedException` are in the
  namespace `OpenPEData.Online`.

## Screens and faceplate types as images

```csharp
using OpenPEData.Projects.Tia.Rendering;

var r = new HmiRenderer(p);                           // p: an open TiaProject
r.RenderScreen("HMI_1", "Screen_1").Save("Screen_1.svg");
r.RenderFaceplate("FP_Motor", "1.0.0", new ImageOptions { Scale = 2 }).Save("FP_Motor.svg");

ScreenElement screen = r.LoadScreen("HMI_1", "Screen_1");
foreach (ItemElement item in screen.Descendants())    // screen items with their properties and their part of the drawing
    Console.WriteLine($"{item.Name} {item.Type}");
```

- `Screens()` and `Faceplates()` list what can be drawn. `RenderScreen` and `RenderFaceplate` return an SVG document,
  its size and `NotRendered` (items drawn as a placeholder).
- `LoadScreen` and `LoadFaceplate` return the tree of the screen items (`OpenPEData.Projects.Tia.Rendering.Elements`)
  and the drawing (`OpenPEData.Graphics`): groups, paths, text and images that a program can paint itself.
- Platform independent, no further packages (tested on Windows and Linux). Text is measured with the font files of the system
  (additional folders: environment variable `OPENPEDATA_FONTS`); without a matching font, widths are estimated.
- EMF and WMF graphics are embedded in the SVG document but drawn as a frame. The viewer draws with the same code.

## NuGet package

`dotnet pack dotnet\src\OpenPEData -c Release` creates the package. A tag `lib-vX.Y.Z` (`X.Y.Z` = `<Version>` in `OpenPEData.csproj`) publishes
`OpenPEData` on nuget.org via `.github/workflows/nuget.yml`.

## Tests

```
dotnet\tests\OpenPEData.Tests\bin\Release\net10.0\OpenPEData.Tests.exe [name filter] [--samples text]
```

The tests run against the test projects in `samples\` and the expected results in `baseline.json` and `golden.json`.
No test opens a network connection. `public-api.txt` holds the public API; after an intended change
`OpenPEData.Tests.exe --write-public-api` writes it anew.
