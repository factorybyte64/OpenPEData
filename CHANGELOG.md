# Changelog

Changes of each version of the viewer and of the library it contains.

## 0.0.8 – 2026-12-31

### Viewer
- Opens projects, project archives and libraries of TIA Portal V16, V17, V18 and V21.1. WinCC Unified devices of V16 to V18 are shown with a warning.
- "Export sources…" writes the sources for the version of the project or for another TIA Portal version (V16 to V21.1).
- "Export sources…" is in the context menu of a PLC, its folders, blocks and data types, and exports that selection; for the whole project in the view "Export". For a STEP 7 project it is in the context menu of the project.
- "Go online" (before: "Connect to CPU") asks for address and password only; the protocol is found out from the CPU. For S7-300 and S7-400 CPUs the slots 2 to 5 are tried.
- Block files are opened with the option `--blocks`; the button is gone.
- S7-1200 and S7-1500 CPUs: the tabs "Monitoring rules" and "Assessment" are gone; a red dot at a block in the tree tells why its program status cannot be shown.
- A connected CPU stands in the tree with its address and the name of its station; its status is shown there instead of at a node of its own.
- The selected node in the tree is readable.
- "Open project" with a list of the projects opened last; the size of the window and the width of the tree are kept.
- While an object of a connected CPU is shown, an orange line stands above it; the status bar shows the address of the CPU.
- The language of the screen texts is chosen on the screen preview.
- A double click in the list of a folder or in the cross references opens the object.
- Lists of blocks show address, type and language. The tab "JSON" is gone; the parser result as JSON is in the view "Export".
- "Device configuration" shows only the lists with content.
- S7-1200 and S7-1500 CPUs: diagnostic buffer and alarms in local time; UTC in the settings.
- Settings with the pages General, Online, Updates and About.
- Blocks of TIA Portal projects: interface above the program; LAD and FBD networks as diagrams, GRAPH as a chart of the sequencer with the conditions in a tab of their own.
- Interfaces and data types: sections and structures open and close; check marks for the attributes.
- The interface of a code block lists all its sections with numbered lines, data type, default value and one comment, as the block editor of TIA Portal does; STEP 7 blocks too. Two buttons on the bar below it minimize or enlarge it.
- Connected CPUs: the zoom of the networks is in the line of "Monitoring on".
- S7-1200 and S7-1500 CPUs: the language of comments, titles, alarms and events is chosen on the page "CPU"; the list has the languages the CPU has texts in.
- S7-1500: the PLC tags of a connected CPU in their tag tables, with their comments.
- Connected CPUs: a block looks the same with and without monitoring; monitoring only adds the values. SCL and STL show their lines with the values beside them, GRAPH its steps and transitions.
- Program status of STL: the standard columns first (S7-1500: RLO, value, extra; S7-300/400: RLO, STA, STANDARD); a right click switches columns on and off, for S7-300/400 also accumulator 2, address registers and status word. The columns, and the values of SCL lines, are moved with the mouse.
- S7-1500: the program status of STL showed a wrong RLO at a negated operand (AN); it now shows the status bits of math instructions.
- Buttons, lists and input fields have one height.
- S7-1500 CPUs: the program status of a block that runs in every cycle showed "not executed" now and then, without values; fixed.
- S7-1500 CPUs: a message tells when a block is already monitored over another connection.
- A file that is not a project, or a missing one, gives a short message without technical details.
- When the monitoring is switched off, the program is shown without status.
- Connected CPUs: monitoring goes on while another editor is in front; glasses in the tab show it. S7-1200 and S7-1500: several blocks at once.
- Connected CPUs: PLC tags and data blocks show values only while monitoring, highlighted; the mark in the status bar moves with every answer of the CPU.
- S7-1200 and S7-1500 CPUs: one view of a code block with its interface, its program and "Monitoring on"; the tabs "Source" and "Program status" are gone.
- Program status of LAD networks: the line after a box whose ENO is not used shows the signal of EN.
- Several objects can be open at once, each with a tab: a double click in the tree keeps an object open, a click shows it in one tab that is used again.
- Inspector window below the editors with properties and cross references of the object.
- Cross-references in the inspector window with place and access: blocks, tags, elements of data blocks, data types, HMI tags and screens, also of STEP 7 projects. A double click on a line shows the place.
- Objects in programs, tables and screens can be clicked: a click shows their cross-references, a double click opens them, for example the block that is called. The context menu has both.
- Connected CPUs have cross-references too: the program is read from the CPU the first time they are shown, "Refresh" reads it again. Blocks whose program cannot be read are left out.
- Context menu of the tree with "Open", "Cross-references", "Export sources…" and "Properties".
- "Search in project" lists the hits, tags included; Enter or a click opens the object.
- The overview is shown at the project node; "Export" is in the toolbar.
- OB, FB, FC, DB and data types have icons of their own.
- "Devices & networks" shows a network view with devices, interfaces and subnets, and tables of devices, subnets, IO systems and connections.
- "Device configuration" lists modules, interfaces and ports only.
- Properties are grouped and in plain words; internal values are left out, colours are shown as swatches.
- Screen items: one list with type, layer, position and size, and the properties of the selected item.
- Connected CPUs: node "Online & diagnostics" with the diagnostic buffer and the states; "Monitor all" shows the current values of the PLC tags and data blocks.
- S7-300 and S7-400 CPUs: one view of a code block with its program and "Monitoring on"; interface and GRAPH sequencer come from the open STEP 7 project.
- The overview shows the TIA Portal version of the project.
- S7-1200 and S7-1500 CPUs: "Device configuration" shows the hardware configuration read from the CPU.
- S7-1200 and S7-1500 CPUs in projects: "Device configuration", modules and technology objects show the compiled hardware configuration with its parameters.
- Named value data types are shown under "PLC data types".
- WinCC Unified: parameter set types with their elements and parameter sets are shown under the HMI device.

### Library
- Version 0.0.7 of the library.
- Reads TIA Portal V16, V17, V18 and V21.1 projects and global libraries. WinCC Unified devices of V16 to V18 give a warning in `TiaProject.Warnings`.
- `ExportSources` and `GetSources` take a target version, one of `TiaProject.SourceTargetVersions` (V16 to V21.1). Command line: `--sources=<folder> --target=Vnn`.
- `TiaProject.Supports(TiaFeature)` tells whether projects of a version can have a function.
- Sources and SimaticML follow the TIA Portal version: SimaticML namespaces, comments of STL statements.
- Sources of GRAPH blocks, technology OBs, S7-300/S7-400 OBs and blocks with an empty LAD rung can be imported into TIA Portal.
- `S7CommPlusConnection.ReadHardwareConfigurationAsync` reads the hardware configuration from an S7-1200 or S7-1500 CPU: modules, PROFINET IO and DP master systems, addresses, parameters, subnets, topology, connections, routes, languages, web server and OPC UA users, access level, access control with users and roles, certificates, syslog settings and the settings of the technology objects. `NotDelivered` and `NotInPlainText` list what is missing. Command line: `online <host> hardware`.
- `TiaProject.GetHardwareLoadData` and `HardwareConfiguration.FromLoadData` read the same configuration from a project whose hardware was compiled. Command line: `--hw`.
- Hardware identifiers of ET 200SP and ET 200S stations as TIA Portal Openness reports them.
- Named value data types of software units are read (`PlcSoftware.NamedValueTypes`) and exported as `.nvt`; sources name the values, the namespace of a data type and the publication (`Published`) as TIA Portal does.
- Sources of data blocks: `NON_RETAIN` is written only for a block that has the setting.
- Block interfaces: the members of the base type of a technology object or system type (axis at a Motion Control
  instruction, `Program_Alarm`), the members of a PLC data type behind `REF_TO`, `REF_TO` at elementary types, and no
  hidden member in the instance data block of a ProDiag function block.
- Hardware: names of TIA Portal Openness for the DHCPv6 client ID of a CPU and the collection of syslog messages at a
  PROFINET interface (firmware V4.2), and for the settings of an S7-1200 G2.
- GRAPH blocks as SimaticML: alarm texts of the supervisions and interlocks of the steps; an empty comment of the
  sequence in every project language.
- Compiled hardware configuration: origin of the NTP servers of a CPU with firmware V4.1.
- Upload from an S7-1200 or S7-1500 CPU: STL sources with the absolute operands of an opened data block (`%DBW0`,
  `%DB100`) and `S7_Pass_Registers`; `#` in front of a local constant in the documents of LAD and FBD blocks.
- Upload: system data types (`DB_ANY`, `HW_IO`, `OB_ANY` and others), named value data types with the names of their
  values, array data blocks.
- Upload: HMI access, visibility and setpoint of the members, the members of an array of structures, start values of
  timers and counters in arrays, retentive and non-retentive members in their order.
- Program status of S7-1500 CPUs: result of logic operation and value of each instruction in STL networks, calls with
  more than 50 parameters.
- Program status of fail-safe CPUs: S7-1500F, TF, ET 200SP F and ET 200pro F with firmware V2.5 to V4.2, HF with firmware
  V2.9 to V4.2, ET 200SP TF with firmware V3.0 to V4.2, drive controllers with firmware V2.8 to V4.2; tested in S7-PLCSIM
  Advanced only, HF without redundant operation.
- Program status of ET 200SP technology CPUs (1514SP T), of SIPLUS CPUs and of software controllers with firmware V30.0 to
  V40.2; tested in S7-PLCSIM Advanced only.
- Writing to a real fail-safe CPU is also refused for S7-1200 fail-safe CPUs, SIPLUS CPUs, ET 200SP TF, drive controllers,
  1511VF, 1517VF and fail-safe software controllers; over S7comm for all fail-safe S7-1200 and S7-1500 CPUs.
- Call environments and program status: call paths of up to 200 levels (CPU 1518 with firmware V4.2); the program
  status of one call path also works for paths of 20 and more levels.
- PLC tags of timers and counters are read from the CPU (`ReadTagsAsync`, `online <host> tags`, `read`, `upload`).
- WinCC Comfort: GRAPH overview and ProDiag overview of a screen are read; the preview shows their frame.
- WinCC Unified alarm classes: priority, state machine, display name, colours and flashing of every state.
- WinCC Unified parameter set types with their elements (display name, start value, limits, unit) and parameter sets.
- WinCC Unified screens: function keys of a panel (LED colour, text, tags of the pressed state) and the automatic
  resizing of V21.1; tags of the pressed state of a button.
- WinCC Unified screens: grid, stack and wrap containers of V21.1 with their settings and the layout values of the
  objects in them; the preview arranges the objects as the screen editor of TIA Portal does.
- WinCC Unified screens: font of the labels of a clock, address of a web control.
- Preview of WinCC Unified screens of V21.1: scales of gauges, clocks, sliders and bars, selection fields, touch areas and
  controls (tool bar, status bar, default columns, ruler) follow the runtime of V21.1. The tool bar symbols are own
  drawings; columns and tool bar buttons configured in the project are not shown.
- WinCC Unified: number of the common alarm classes; full names of tags in scripts when the tag does not exist; script modules that are only referenced are no longer listed; default texts of screen items in all project languages; every entry of list boxes, option groups and check box groups; check boxes and option buttons of the preview in the colour of the style.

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
