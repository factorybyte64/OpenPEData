# OpenPEData

Reads TIA Portal V19, V20 and V21 projects (project folder, `.apNN`, `.zapNN`) and global libraries (library folder,
`.zalNN`) without TIA Portal. Connects to S7-1200 and S7-1500 CPUs (`OpenPEData.Online.S7CommPlus`) and reads S7-300 and S7-400 CPUs
(`OpenPEData.Online.S7Comm`). One dependency:
BouncyCastle.Cryptography.

```csharp
using OpenPEData.Projects.Tia;

using var project = TiaProject.Open(@"C:\Projects\Plant.zap21");
TiaProjectContent content = project.GetContent();

foreach (PlcSoftware plc in content.Plcs)
    foreach (PlcBlock block in plc.Blocks)
        Console.WriteLine($"{plc.Name}: {block} {block.Language}");

IntegrityReport report = project.GetIntegrityReport();
string json = project.ToJson(TiaContent.Structure);
project.ExportSources(@"C:\Export");   // blocks, PLC data types and tag tables as source files
TiaCommunicationInfo comm = project.GetCommunication();   // per PLC: interfaces, access, OPC UA, symbols
```

Every typed object also has its JSON node (`Json`) with all details. Errors derive from `OpenPEDataException`
(namespace `OpenPEData`).

## Online

```csharp
using OpenPEData.Online.S7CommPlus;

await using var plc = await S7CommPlusConnection.ConnectAsync("192.168.0.1", new S7CommPlusOptions { Password = password });
PlcStatus status = await plc.GetStatusAsync();
IReadOnlyList<OnlineBlock> blocks = await plc.GetBlocksAsync();
IReadOnlyList<OnlineVariable> tags = await plc.ReadTagsAsync();
```

A connection only reads. Writing values needs `S7CommPlusOptions.AllowWrite`, changing the operating state
`S7CommPlusOptions.AllowStateChange`. Block sources and program status use the
dictionary files in the folder `dictionaries` that the package copies next to the application (third-party files under
LGPL-3.0, see `THIRD-PARTY-NOTICES.md`).

## S7-300 and S7-400

```csharp
using OpenPEData.Blocks.Mc7;
using OpenPEData.Online.S7Comm;

await using var cpu = await S7CommConnection.ConnectAsync("192.168.0.10", new S7CommOptions { Password = password });
S7CommStatus status = await cpu.GetStatusAsync();
IReadOnlyList<S7CommBlock> blocks = await cpu.GetBlocksAsync();
Mc7Block fc1 = await cpu.ReadBlockAsync("FC", 1);   // statements: fc1.Decode()
IReadOnlyList<S7CommValue> values = await cpu.ReadValuesAsync(["MW10", "DB1.DBD4:REAL"]);
```

Reads only: operating state, identification, protection level, system status lists, blocks with head data and
statements, values, diagnostic buffer, upload of all blocks. Know-how protected blocks give their head data only.

## Screens as SVG

```csharp
using OpenPEData.Projects.Tia.Rendering;

var renderer = new HmiRenderer(project);
foreach (var s in renderer.Screens())
    renderer.RenderScreen(s.Hmi, s.Screen).Save($"{s.Hmi}_{s.Screen}.svg");
```

Draws the screens (WinCC Unified, WinCC Classic) and faceplate types of a project. `LoadScreen` returns the screen
items as a tree with their drawing. Values come from the project, not from a runtime.

## STEP 7 V5 projects

```csharp
using OpenPEData.Projects.Step7;

using var project = Step7Project.Open(@"C:\Projects\Plant\Plant.s7p");   // also the folder or an archive (.zip)
foreach (Step7Program program in project.GetContent().Programs)
    foreach (Step7Block block in program.Blocks)
        Console.WriteLine($"{block.Name} {block.Language}\n{block.ToText()}");
```

Reads the S7 programs with blocks, sources and symbol table without STEP 7. Networks are available as statements
(`Lines`), as logic (`Rungs`) and as a drawing (`Step7Diagram.Draw`); data blocks list their variables with address,
initial value and actual value (`Values`). A block written in S7-GRAPH has its sequencer (`Sequence`), a block written in
SCL its section of the SCL source (`Source`).

## License

Mozilla Public License 2.0. Not affiliated with Siemens AG. SIMATIC, STEP 7, TIA Portal and WinCC are trademarks of
Siemens AG. Provided without warranty. Third-party code: `THIRD-PARTY-NOTICES.md`.
