# OpenPEData for .NET

Library `OpenPEData.dll`, command-line program and test program (.NET 10; one NuGet dependency: BouncyCastle.Cryptography).

## Build

```
dotnet build dotnet\OpenPEData.sln -c Release
```

## Command line

```
OpenPEData.Cli.exe <project folder | .ap21 | .amc21 | .als21 | .zap21 | library folder | .zal21> [switches]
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
| `--sources=<folder>` | blocks, PLC data types and PLC tag tables as source files (`.scl`, `.awl`, `.db`, `.udt`, `.nvt`; LAD/FBD/GRAPH and tag tables as SimaticML `.xml`); `--target=Vnn` writes them for another TIA Portal version |
| `--screens=<folder>` | screens and faceplate types as SVG files; `--lang=<culture>` text language, `--runtime-visibility` leaves out items with Visible false |
| `--comm` | communication data per PLC: network interfaces, access settings, OPC UA, symbols (JSON) |
| `--hw` | compiled hardware configuration of the S7-1200 and S7-1500 CPUs; `--plc=<name>`, `--noparameters`, `--gsd=<folder>`, `--json`; exit code 1 when no CPU is compiled |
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
| `upload [<folder>]` | the whole program as files: external sources, documents for TIA Portal V21 (SIMATIC SD; STL as `.awl`, GRAPH as SimaticML), values, PLC tags, index |
| `hardware` | hardware configuration of an S7-1200 or S7-1500 CPU: modules, IO systems, addresses, parameters, subnets, topology, connections, routes, technology objects; `--noparameters`, `--gsd=<folder>`, `--json` |
| `tags` | PLC tags with current values |
| `diag` | diagnostic buffer |
| `diag overview\|buffer\|hw\|alarms\|pn\|json\|follow\|texts` | state and memory, hardware tree, pending alarms, PROFINET interface, text lists |
| `read <variable>...` | current values of variables (`DbName.Member`, PLC tag or `%M10.0`) |
| `poll <variable>...` | reads the variables repeatedly until Ctrl+C and reconnects after an interruption; `--interval=<ms>`, `--changes`, `--count=<n>`, `--json`, `--csv=<file>` |
| `watch <variable>...` | value changes until Ctrl+C |
| `monitor <type> <number>` | program status of a code block; `--instance=`, `--path=`, `--nw=` |
| `callers <type> <number>` | call environments of a function or function block |
| `assess [<type> <number>]` | whether the program status of the code blocks can be shown; sets no measuring point |
| `write <variable>=<value>...` | writes values; only with `--allow-write` |
| `setstate run\|stop` | changes the operating state; only with `--allow-state-change` |

Switches: `--password=`, `--password-file=`, `--user=`, `--port=`, `--timeout=`, `--json`.
`OpenPEData.Cli.exe online` lists all of them, also the connection tests and the tools for the object model of a CPU.

S7-300 and S7-400 CPUs: `--protocol=s7comm` (or `--protocol=auto`, which chooses by the identification of the CPU) with
the commands `status` (`--follow`: each change of the operating state until Ctrl+C), `szl <id> [<index>]`, `blocks`, `info <type> <number>`, `block <type> <number>`,
`upload [<folder>]`, `read <address>...`, `diag`, `modules`; switches `--rack=`, `--slot=`, `--type=pg|op|basic`.
`OpenPEData.Cli.exe online --protocol=s7comm` lists them.
Exit codes: 0 ok, 1 error, 2 wrong arguments or command refused.

## Library

| Namespace | Content |
| --- | --- |
| `OpenPEData` | `OpenPEDataException` |
| `OpenPEData.Projects.Tia` | TIA Portal projects and global libraries: `TiaProject` |
| `OpenPEData.Projects.Tia.Rendering` | Screens and faceplate types as drawings: `HmiRenderer` |
| `OpenPEData.Online.S7CommPlus` | Connection to S7-1200 and S7-1500 CPUs: `S7CommPlusConnection` |
| `OpenPEData.Online.S7Comm` | Connection to S7-300 and S7-400 CPUs: `S7CommConnection` |
| `OpenPEData.Blocks.Mc7` | Compiled block code (MC7) as statements: `Mc7Block`, `Mc7Decoder` |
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
foreach (HardwareLoadData cpu in p.GetHardwareLoadData().Where(c => c.IsCompiled))
    Console.WriteLine(HardwareConfiguration.FromLoadData(cpu).ToText()); // same as --hw (namespace OpenPEData.Online.S7CommPlus)
IReadOnlyList<ParseIssue> issues = p.GetIssues();    // objects that could not be read
TiaProjectInfo? what = TiaProject.Probe(path);       // version and kind without loading
```

- Supported versions: `TiaVersion.Supported` (V16 to V21.1; WinCC Unified devices from V19, earlier ones give a warning). Other versions throw `UnsupportedVersionException` unless
  `OpenOptions.AllowUnknownVersion` is set.
- Sources are written for the project's version or for one of `TiaProject.SourceTargetVersions` (V16 to V21.1).
- `GetHardwareLoadData` returns the hardware configuration as it was compiled for loading into the CPU (`CompiledUtc`). Later
  changes are not in it (`ChangedModules` lists modules of the station that were changed later), and a CPU that was not compiled has none.
  The users and roles of the access control are not in it either; where the access level depends on them, `NotInPlainText` names both.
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
IReadOnlyList<OnlineValue> read = await plc.ReadValuesAsync(["Tag_1", "Data.Speed", "Data.Samples"]);
await foreach (OnlineSample sample in plc.PollValuesAsync(["Tag_1"], TimeSpan.FromSeconds(1), cancellationToken: stop)) { }
await foreach (OnlineValueChange change in plc.WatchAsync(["Tag_1"], cancellationToken: stop)) { }
```

- S7-1200 and S7-1500, with TLS and, for older firmware (S7-1500 before V2.9, S7-1200 before V4.5), without.
- `ReadValuesAsync` returns typed values; a one-dimensional array of numbers, bools or strings is one value. A variable that
  cannot be read carries an error. The values of one reading need not come from the same CPU cycle.
- `PollValuesAsync` reads at a fixed interval (default 1 s; `TimeSpan.Zero`: without a pause, which adds to the
  communication load of the CPU). `S7CommPlusPoller.RunAsync` opens its own connection and reconnects after an interruption.
  With `WatchAsync` the CPU reports the changes itself.
- A connection only reads. `WriteValuesAsync` needs `S7CommPlusOptions.AllowWrite`, `SetOperatingStateAsync`
  needs `S7CommPlusOptions.AllowStateChange`; otherwise they throw `PlcOperationNotAllowedException`. Writing to a fail-safe CPU
  is refused unless it is a simulation.
- Also: `UploadProgramAsync` (whole program as files), `ReadAlarmsAsync`, `ReadHardwareAsync`,
  `ReadProfinetInterfaceAsync`, `ReadCallEnvironmentsAsync`, `AssessBlockMonitoringAsync`, `ReadMonitorSafetyAsync`;
  `BlockFiles.Read` reads code blocks from a folder with their XML parts.
- `ReadHardwareConfigurationAsync` reads the hardware configuration an S7-1200 or S7-1500 CPU holds: modules with order number, firmware and
  addresses, PROFINET IO and DP master systems with their devices, network settings, subnets, topology, connections, routes,
  parameters and the settings of the technology objects. Checked with configurations of TIA Portal V16 to V21, the S7-1200 with firmware V4.7. It needs read access; with HMI access the CPU delivers names and order numbers only, and `NotDelivered` says so.
  Parameter records without a known layout are returned as bytes. `NotInPlainText` lists these and what else is not in plain text:
  encrypted settings of communication processors, the power supply 6ES7 505-0RB00, redundant CPUs and head modules, racks with
  active backplane bus, technology objects such as kinematics and, at the S7-1200, the CM 1241, the 6ES7 223-1QH32 and pulse outputs for axes. `S7CommPlusOptions.DeviceDescriptionPath` names a folder
  with GSDML and GSD files for the parameters of third-party devices.
  It also reads the certificates of the web server (TCP port 443) and of the OPC UA server, when these are activated.
- Block sources, networks, upload of code blocks and program status use the dictionary files in the folder `dictionaries`
  next to the application (third-party files under LGPL-3.0, see `THIRD-PARTY-NOTICES.md`).
  `MonitorBlockAsync` supports S7-1500 standard CPUs with firmware V2.5 or later and fail-safe CPUs: S7-1500F, TF,
  ET 200SP F and ET 200pro F with firmware V2.5 to V4.2, HF with firmware V2.9 to V4.2, ET 200SP TF with firmware
  V3.0 to V4.2 and drive controllers with firmware V2.8 to V4.2. Software controllers are supported with firmware V30.0 to
  V40.2. The fail-safe CPUs and the software controllers were tested in S7-PLCSIM Advanced only, HF without redundant
  operation. R and H CPUs and the virtual CPUs 1511V and 1517V are not supported. It uses the measuring points of the
  debug information the CPU holds for the block.
- The exceptions `PlcConnectionException`, `PlcAccessDeniedException` and `PlcOperationNotAllowedException` are in the
  namespace `OpenPEData.Online`.

### S7-300 and S7-400

```csharp
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm;

await using var cpu = await S7CommConnection.ConnectAsync("192.168.0.10", new S7CommOptions { Password = password });
S7CommStatus status = await cpu.GetStatusAsync();
IReadOnlyList<S7CommBlock> blocks = await cpu.GetBlocksAsync();
Mc7Block fc1 = await cpu.ReadBlockAsync("FC", 1);
IReadOnlyList<S7CommValue> values = await cpu.ReadValuesAsync(["MW10", "DB1.DBD4:REAL"]);
S7CommUploadResult upload = await cpu.UploadProgramAsync(@"C:\Upload");
```

- S7comm over ISO-on-TCP (port 102). Rack and slot in `S7CommOptions`; without a slot, slot 2 and then 3 are tried.
- Reads only, unless writing is switched on (below). `Family` and `Capabilities` say what the CPU offers; S7-1200 and S7-1500 over S7comm give values only
  (PUT/GET), other calls throw `PlcOperationNotSupportedException` (namespace `OpenPEData.Online`).
- A password is needed to upload blocks at protection level 3; a wrong one throws `PlcAccessDeniedException`.
- Know-how protected blocks give their head data only (`Mc7Block.IsKnowHowProtected`).
- `WatchOperatingStateAsync` gives the operating state and each change of it (polled, default every second).
- `DetectFamilyAsync` tells S7comm and S7CommPlus CPUs apart without a password.
- `WatchValuesAsync` gives values and each change of them; `ReadDataBlockAsync` reads the current data of a data block;
  `GetAlarmsAsync` reads the messages of type ALARM_S (number, state, acknowledgement, time stamps, associated values).
- `Mc7Compare.Compare` compares the blocks of the CPU (`GetBlockStampsAsync`) with those of a STEP 7 V5 project
  (`Step7Block.ToStamp`) or of an upload folder (`Mc7BlockStamp.Of`); `Mc7Compare.DiffLines` compares statements.
- With a STEP 7 V5 project: `Step7Block.WithOnlineCode` shows an uploaded block with the names, titles and comments of
  the project, `Step7Block.ValuesOf` lays out the current data of a data block along its declaration, and
  `Step7Sequence.StateOf` gives the state of an S7-GRAPH sequencer from its instance data block.

`GetStationAsync` reads what the CPU tells about its station, without a project (`S7CommStation`): the modules of the
racks with type code, addresses and state, the DP master systems with their stations and modules, PROFINET IO systems
with device name and IP address, the interfaces (PROFIBUS address and transmission rate, IP settings, device name),
system areas, block types and the system data blocks. Each value names its source (system status list or system data
block); `NotDelivered` lists what the CPU did not answer. The CPU reports type codes, not order numbers, of its modules,
and no address lengths of DP modules. `S7CommDiagram.DrawHardware` and `DrawNetwork` draw the station.

Writing needs a permission in `S7CommOptions` for each kind of action; without it the call throws
`PlcOperationNotAllowedException`:

```csharp
var options = new S7CommOptions { AllowWrite = true, Audit = S7CommAuditLog.File(@"C:\Logs\s7comm-audit.jsonl") };
await using var cpu = await S7CommConnection.ConnectAsync("192.168.0.10", options);
var results = await cpu.WriteValuesAsync(new Dictionary<string, string> { ["MW10:INT"] = "5", ["M1.0"] = "TRUE" });
```

- `AllowWrite`: `WriteValuesAsync` for bit memory, data blocks and outputs; inputs and PE/PA also need
  `AllowInputAndPeripheryWrite`. Each address is read before and after writing; a value the CPU shows differently is
  reported. Timers and counters are not written.
- `AllowStateChange`: `SetOperatingStateAsync` (STOP, warm restart, cold restart) and `SetClockAsync`.
- `AllowDownload`: `DownloadBlockAsync`/`DownloadBlocksAsync` (OB, FB, FC, DB in the load memory format; several blocks
  in the order FC, FB, DB, OB), `DeleteBlockAsync`, `CompressMemoryAsync`, `CopyRamToRomAsync`. Download and delete need
  STOP unless `inRun` confirms it; the block in the CPU is uploaded first and returned as backup.
- Fail-safe and H CPUs are refused, except S7-PLCSIM. Write jobs are not repeated.
- `Audit` receives every write action, done or refused (`S7CommAuditEntry`).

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
pwsh eng\Get-Samples.ps1
dotnet\tests\OpenPEData.Tests\bin\Release\net10.0\OpenPEData.Tests.exe [name filter] [--samples text]
```

The tests run against the test projects of the repository OpenPEData-samples, which `eng\Get-Samples.ps1` loads into
`samples\` in the version named in `samples.lock.json`, and the expected results in `baseline.json` and `golden.json`.
No test opens a network connection. `public-api.txt` holds the public API; after an intended change
`OpenPEData.Tests.exe --write-public-api` writes it anew.
