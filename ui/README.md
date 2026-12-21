# OpenPEData Viewer

Windows viewer (WPF, .NET 10) for TIA Portal projects, global libraries and STEP 7 V5 projects. It uses the library `OpenPEData.dll`.

- Project tree in the order of TIA Portal, details of the selected object, HMI screen preview
- **Overview**: key figures, devices, integrity check, cross references
- **Export**: project report (HTML), all lists as CSV, parser result as JSON, HMI screens as PNG
- **Connect to CPU**: status, blocks with source and current values, PLC tags, diagnostic buffer, pending alarms,
  hardware, PROFINET interface and program status of an S7-1200 or S7-1500 CPU. LAD and FBD networks are drawn as
  diagrams, in the program status with signal flow and values; SCL and STL show the values per line, GRAPH the steps
  and transitions. A dot at each code block tells whether its program status can be shown. The viewer only reads from
  the CPU.
- **Connect to CPU** with an S7-300 or S7-400 CPU (S7comm): status, system status lists, values, blocks with head data
  and statements, upload of all blocks to a folder, diagnostic buffer and module states, the station as the CPU tells it
  (hardware, network view, modules, interfaces, properties); the status bar shows the current operating state. The CPU type is chosen in the
  dialog or taken from the identification of the CPU.
- **Block files**: code blocks from a folder with their XML parts, as an upload from a CPU writes them.

## Run

```
dotnet run --project ui\OpenPEData.Viewer -- C:\Projects\Plant.zap21
```

Operation: `Ctrl+O` open, drag a file or folder into the window, `F5` reload, `Ctrl+F` search in project, `Ctrl+C`
copies table cells. Settings: gear button in the toolbar.

Command line: `OpenPEData.Viewer.exe <project> [--select "Project/PLC_1/Program blocks/Main"] [--tab <name>]
[--verify] [--xref] [--proginfo] [--dump <file.txt>] [--snapshot <image.png>] [--connect <CPU address>] [--protocol s7commplus|s7comm|auto]
[--blocks <folder with block files>] [--monitor]`.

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
