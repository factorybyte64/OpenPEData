# OpenPEData Viewer

Windows viewer (WPF, .NET 10) for TIA Portal projects, global libraries and STEP 7 V5 projects. It uses the library `OpenPEData.dll`.

- Project tree in the order of TIA Portal, details of the selected object, HMI screen preview
- S7-1200 and S7-1500 CPUs: modules, IO systems, addresses, parameters, topology and technology objects of the compiled
  hardware configuration
- Blocks: interface, LAD and FBD networks as diagrams, SCL and STL as text, GRAPH as a chart of the sequencer
- **Devices & networks**: network view and tables of devices, subnets, IO systems and connections
- **Editors**: several objects open at once, each with a tab; the inspector window below shows properties and cross-references with place and access, also of a connected CPU
- **Overview** at the project node: key figures, devices, integrity check, cross references
- **Export** in the toolbar: project report (HTML), all lists as CSV, block sources, parser result as JSON, HMI screens as PNG
- **Export sources…** in the context menu of a PLC, its folders, blocks and data types: the selection as source files
- **Go online**: status, blocks with source and current values, PLC tags ("Monitor all" reads the values every second),
  "Online & diagnostics" with diagnostic buffer, pending alarms,
  hardware, PROFINET interface and program status of an S7-1200 or S7-1500 CPU. LAD and FBD networks are drawn as
  diagrams, in the program status with signal flow and values; SCL and STL show the values per line, GRAPH the steps
  and transitions. A red dot marks a code block whose program status cannot be shown. The viewer only reads
  from the CPU. **Device configuration** shows the hardware configuration an S7-1200 or S7-1500 CPU holds: modules, IO systems with their
  devices, addresses, parameters, connections, topology, routes and technology objects. "Not in plain text" lists what
  cannot be shown as text.
- **Go online** with an S7-300 or S7-400 CPU (S7comm): status, system status lists, values, blocks with head data
  and statements, upload of all blocks to a folder, diagnostic buffer and module states, the station as the CPU tells it
  (hardware, network view, modules, interfaces, properties); the status bar shows the current operating state. The
  protocol is found out from the CPU.

## Run

```
dotnet run --project ui\OpenPEData.Viewer -- C:\Projects\Plant.zap21
```

Operation: `Ctrl+O` open, the arrow next to "Open project" lists the projects opened last, drag a file or
folder into the window, `F5` reload, `Ctrl+F` search in project, double click in the tree
keeps an object open, `Ctrl+F4` closes it, a click on an object in a view selects it, a double click opens it, `F11` cross references, `Alt+Enter` properties, `Ctrl+C` copies table cells. Settings: gear button in the toolbar.

Command line: `OpenPEData.Viewer.exe <project> [--select "Project/PLC_1/Program blocks/Main"] [--tab <name>]
[--verify] [--xref] [--proginfo] [--dump <file.txt>] [--snapshot <image.png>] [--connect <CPU address>] [--protocol s7commplus|s7comm|auto]
[--blocks <folder with block files>] [--monitor]`. `--blocks` shows code blocks from a folder with their XML parts, as
an upload from a CPU writes them.

## Tests

```
dotnet run --project ui\OpenPEData.Viewer.Tests -c Release
```

## Setup

```
powershell -NoProfile -ExecutionPolicy Bypass -File .\ui\scripts\Pack-OpenPEData.ps1
```

Creates `ui\artifacts\Releases\OpenPEData-Setup-V<version>.exe` (Velopack, per-user installation, installs the .NET 10
Desktop Runtime if missing). A tag `vX.Y.Z` (`X.Y.Z` = `<Version>` in `OpenPEData.Viewer.csproj`) builds the setup and
attaches it to the GitHub release via `.github/workflows/release.yml`.

## Updates

The installed viewer checks the GitHub releases of this repository at startup and every 12 hours and shows a button
when a newer version exists; nothing is installed without a click. **Settings › Updates** turns the check off and
lists all releases for installation. The environment variable `OPENPEDATA_NO_UPDATE_CHECK=1` turns it off for a
machine.
