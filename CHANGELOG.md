# Changelog

Changes of each version of the viewer and of the library it contains.

## 0.0.7 – 2026-12-22

### Viewer
- Opens session files of multiuser projects (`.amcNN`, `.alsNN`).

### Library
- Version 0.0.6 of the library.
- S7-1200 and S7-1500 blocks: networks in the order of the program, also after a network was inserted.
- Readable source: ENO of a box or call that sets it itself is shown as a name of its own (`ENO => eno_30`); `P_TRIG` and `N_TRIG` boxes; structures of FBs and FCs; start values of arrays as a list; start values of a PLC data type are no longer shown at members of the block; `Void` for an FC without return value.
- SIMATIC SD: `S7_GenerateENO` for instructions with ENO switched on, `P_Trig` and `N_Trig`, `Rol` and `Ror`, `Calculate` with its expression.
- Upload of S7-1200 and S7-1500 blocks: the folder `sd` holds STL blocks as external source (`.awl`) and GRAPH blocks as SimaticML (`.xml`), because SIMATIC SD has no notation for them. Blocks that mix STL with other languages are named in the index instead.
- External sources: parameters of an FC have no start values; arrays with start values for single elements only are written with the default for the others.
- Program status: signal after the ENO of a box or call that sets it itself is unknown instead of the signal of EN.
- `TiaProject.Open` and `TiaProject.Probe` accept `.amcNN` and `.alsNN`; for `.alsNN` the local session is read.
- `S7CommPlusConnection.ReadValuesAsync` reads single variables, structures and whole arrays as typed values; `PollValuesAsync` reads them at a fixed interval, and `S7CommPlusPoller` also reconnects after an interruption. Command line: `read` and `poll` (`--interval`, `--changes`, `--count`, `--json`, `--csv`).
- S7-1200 and S7-1500: reading, watching and writing variables send the checksum of the symbol, so the CPU refuses a variable whose data type was changed since it was resolved. An answer that arrives after a timeout is no longer taken for the answer to the next request.

## 0.0.6 – 2026-12-21

### Viewer
- Opens STEP 7 V5 projects and libraries (project folder, `.s7p`, `.s7l`, `.zip`): S7 programs with sources, blocks and symbols; networks as statement list (international or German mnemonics), ladder diagram or function block diagram; sequencer of an S7-GRAPH block as a chart; source text of an SCL block; values of data blocks; "Export sources…" writes the sources of the project.
- STEP 7 V5 hardware and networks: stations, CPUs and subnets in the tree; rack, subsystem, interface, node, connection and topology tables; network view.
- TIA Portal projects with S7-300 and S7-400 CPUs: diagnostic and substitute addresses are no longer shown as inputs; maximum cycle time, clock memory and the head submodule of an ET 200S IM 151-3 PN are named as in TIA Portal Openness.
- Connect to CPU also reads S7-300 and S7-400 CPUs over S7comm: status with protection level, LEDs, cycle and memory; system status lists; values by address; blocks with head data and statement list; upload of all blocks to a folder; diagnostic buffer and module states (module states not checked on a real CPU). The status bar shows the current operating state. The dialog chooses the CPU type, or takes it from the identification of the CPU, and takes rack, slot and password.
- S7-300 and S7-400 CPUs: the Compare tab of the program blocks compares the blocks of the CPU with the open STEP 7 project or an upload folder, by time stamps, length and checksum; the tree marks each block. The Compare tab of a block compares its statements line by line.
- Online blocks open as statement list, ladder or function block diagram, or S7-GRAPH sequencer, with the names, titles and comments of the open STEP 7 project.
- Program status of OB, FB and FC in statement list, ladder and function block diagram, with call environment and a note when the block in the CPU differs from the project.
- The Values tab of a data block shows its current data along the declaration of the open project; Watch reads it every 500 ms and shows when each value last changed. The Sequence tab of an S7-GRAPH instance data block shows mode, active steps, errors and transitions.
- Watch in the Values tab of the status reads values every 500 ms.
- The Alarms tab of the diagnostic buffer lists the messages of type ALARM_S the CPU keeps: number, state, acknowledgement, time stamps and associated values.
- The Station node shows what the CPU tells about its station, without a project: the hardware as a rack table with the DP master systems and PROFINET IO systems, the network view, all modules with addresses and state, the interfaces with their addresses, properties and the system data blocks, each value with its source.
- Writing to S7-300 and S7-400 CPUs, switched on per kind in Settings > Online (all off by default). Modify tab for values; STOP, warm restart, cold restart and setting the clock in the CPU tab; download of .mc7 blocks, compress and RAM to ROM in the program blocks; delete in the block info. Each action asks for confirmation with the CPU and its operating state; download and delete into a running CPU ask twice and save the replaced blocks first. Write actions are recorded in an audit file.
- Settings: changelog of all versions; the About page shows the license line and the license texts.
- The software rendering option is no longer in the settings; `OPENPEDATA_SOFTWARE_RENDER=1` still turns it on.

### Library
- Version 0.0.5 of the library with new namespaces: `OpenPEData.Projects.Tia` (`TiaProject`), `OpenPEData.Projects.Tia.Rendering` (`HmiRenderer`), `OpenPEData.Online.S7CommPlus` (`S7CommPlusConnection`, `S7CommPlusOptions`; before: `PlcConnection`, `OnlineOptions`) and `OpenPEData.Graphics` (scene and SVG output). `OpenPEDataException` stays in `OpenPEData`, the exceptions of the connections stay in `OpenPEData.Online`.
- `OpenPEData.Projects.Step7` (`Step7Project`) reads STEP 7 V5 projects and libraries without STEP 7: S7 programs, blocks with declaration and networks, block calls with the names of their parameters, line comments, values of data blocks, symbol tables and sources. `OpenPEData.Blocks.Mc7` (`Mc7Decoder`) decodes compiled block code into statements. `Step7Diagram` draws the logic of a network as a ladder diagram or function block diagram and the sequencer of an S7-GRAPH block (`Step7Block.Sequence`: steps with actions, interlock and supervision, transitions with conditions) as a chart. A block written in SCL holds its section of the SCL source (`Step7Block.Source`).
- `Step7Project.GetHardware()`: stations, racks, modules with order number, firmware, addresses and diagnostic addresses, DP master systems and PROFINET IO systems, port interconnections (`Step7Module.PartnerPorts`) and H stations. `Step7Project.GetNetworks()`: subnets with their nodes, and connections. `Step7Project.GetConnectionUses()`: communication blocks with the connection whose ID they pass. `Step7Diagram.Draw(Step7Networks)` draws the network view.
- `OpenPEData.Online.S7Comm` (`S7CommConnection`) reads S7-300, S7-400, ET 200 CPUs and WinAC over S7comm: operating state, identification, protection level, system status lists, blocks with head data, upload with MC7 decoding, values, diagnostic buffer and module states (module states not checked on a real CPU). `WatchOperatingStateAsync` gives the operating state and each change of it. Login with the password of the protection level. `Family` and `Capabilities` tell what the CPU offers; S7-1200 and S7-1500 over S7comm give values only, other calls throw `PlcOperationNotSupportedException`. `DetectFamilyAsync` tells S7comm and S7CommPlus CPUs apart.
- `Mc7Block.IsKnowHowProtected` comes from the block security of the header; protected blocks give no statements.
- `Mc7Compare` compares blocks online and offline (`Mc7BlockStamp`, `S7CommConnection.GetBlockStampsAsync`, `Step7Block.ToStamp`) and diffs statements. The checksum of offline blocks has the byte order of the CPU.
- `S7CommConnection.MonitorBlockAsync`: program status of OB, FB and FC (RLO, status, accumulators and address registers after each statement that ran), with call environment (`S7CommCallEnvironment`); `AssessBlockMonitoringAsync` tells whether it is possible. `Step7Diagram.Draw` draws the signal flow from the status words.
- `S7CommConnection.ReadDataBlockAsync` and `WatchValuesAsync`; `Step7Block.ValuesOf`, `Step7Block.WithOnlineCode`, `Step7Block.FromMc7` and `Step7Sequence.StateOf`.
- `S7CommConnection.GetAlarmsAsync` reads the messages of type ALARM_S (SFC 17, 18, 107, 108).
- `S7CommConnection.GetStationAsync` reads the station from the CPU (`S7CommStation`: racks, modules, DP master systems with the state of their stations, PROFINET IO systems, interfaces, properties, system data blocks) from system status lists and system data blocks; `S7CommDiagram.DrawHardware` and `DrawNetwork` draw it.
- `S7CommConnection` writes when `S7CommOptions` allows it: `WriteValuesAsync` with type check and read-back, `SetOperatingStateAsync`, `SetClockAsync`, `DownloadBlockAsync`/`DownloadBlocksAsync` with backup, `DeleteBlockAsync`, `CompressMemoryAsync`, `CopyRamToRomAsync`. Fail-safe and H CPUs are refused (except S7-PLCSIM). `S7CommOptions.Audit` and `S7CommAuditLog.File` record every write action.
- The command line reads STEP 7 projects: text, `--json`, `--german`, `--sources=<folder>`, `--hw`, `--net`, `--diagrams=<folder>`.
- The command line reads S7comm CPUs: `online <host> <command> --protocol=s7comm`, or `--protocol=auto`; `status --follow` prints each change of the operating state; `compare`, `dbvalues`, `watch`, `sequence`, `alarms`, `monitor`, `block --project` and `station` (`--json`, `--svg=<folder>`); writing with `write`, `stop`, `start`, `clock`, `download`, `delete`, `compress` and `ram-to-rom`, each with its permission switch.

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
