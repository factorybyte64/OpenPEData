# Changelog

Changes of each version of the viewer and of the library it contains.

## 0.0.6 – 2026-12-19

### Library
- Version 0.0.5 of the library with new namespaces: `OpenPEData.Projects.Tia` (`TiaProject`), `OpenPEData.Projects.Tia.Rendering` (`HmiRenderer`), `OpenPEData.Online.S7CommPlus` (`S7CommPlusConnection`, `S7CommPlusOptions`; before: `PlcConnection`, `OnlineOptions`) and `OpenPEData.Graphics` (scene and SVG output). `OpenPEDataException` stays in `OpenPEData`, the exceptions of the connections stay in `OpenPEData.Online`.

## 0.0.5 – 2026-12-14

### Viewer
- Block sources and program status work without a setting; the dictionary files they need are installed with the viewer.
- Stopping the program status and closing the window remove the measuring points from the CPU before the session ends.

### Library
- The dictionary files for block sources and program status are part of the library. Third-party code and data are listed in `THIRD-PARTY-NOTICES.md`.

## 0.0.4 – 2026-12-13

### Viewer
- Connect to CPU: status, blocks with source and current values, PLC tags, diagnostic buffer, pending alarms, hardware and PROFINET interface. The viewer only reads from the CPU.
- Program status of code blocks: LAD and FBD as diagrams with signal flow and values, SCL and STL with the values per line, GRAPH with steps and transitions.
- Block files: code blocks from a folder with their XML parts.
- Cross references name faceplate types with their version.

### Library
- Namespace `OpenPEData.Online`: `PlcConnection` for S7-1200 and S7-1500 CPUs, `MonitorBlockAsync` for the program status and `UploadProgramAsync` for the whole program. Read-only by default.
- One assembly, one dependency: BouncyCastle.Cryptography.
- Scripts of screens and faceplate types as in the TIA script editor, with events, dynamizations and global definition areas.

## 0.0.3 – 2026-12-05

### Viewer
- Projects that are open in TIA Portal can be read. The state of the last save is read; a save in progress is left out.
- WinCC Unified screens in screen windows are drawn inside the screen that holds the window, also when the window gets its screen from a script.

### Library
- Reads projects that are open in TIA Portal. `ProjectLockedException` reports a file held exclusively by another program, `TiaProject.GetReadState()` the save that was read.

## 0.0.2 – 2026-11-29

### Viewer
- Bar displays are drawn with scale, limits and indicators.
- Export of the HMI screens as PNG, with selection of HMIs and runtime languages and optional subfolders.

## 0.0.1 – 2026-11-22

### Viewer
- First version: project tree in the order of TIA Portal, overview, export as HTML report, CSV and JSON.
- Screen preview for WinCC Unified and for classic WinCC on TP900 Comfort, TP1200 Comfort and PC with WinCC Runtime Advanced.
- Setup and automatic updates.

### Library
- `OpenPEData.dll` reads TIA Portal V19, V20 and V21 projects and global libraries: project structure, devices, PLC blocks, PLC data types, tag tables, communication data and HMI data.
- Command-line program with JSON output, integrity check and source files.
