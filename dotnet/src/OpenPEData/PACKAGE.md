# OpenPEData

Reads TIA Portal V19, V20 and V21 projects (project folder, `.apNN`, `.zapNN`) and global libraries (library folder,
`.zalNN`) without TIA Portal. Connects to S7-1200 and S7-1500 CPUs (`OpenPEData.Online`). One dependency:
BouncyCastle.Cryptography.

```csharp
using OpenPEData;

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

Every typed object also has its JSON node (`Json`) with all details. Errors derive from `OpenPEDataException`.

## Online

```csharp
using OpenPEData.Online;

await using var plc = await PlcConnection.ConnectAsync("192.168.0.1", new OnlineOptions { Password = password });
PlcStatus status = await plc.GetStatusAsync();
IReadOnlyList<OnlineBlock> blocks = await plc.GetBlocksAsync();
IReadOnlyList<OnlineVariable> tags = await plc.ReadTagsAsync();
```

A connection only reads. Writing values needs `OnlineOptions.AllowWrite`, changing the operating state
`OnlineOptions.AllowStateChange`. Block sources and program status use the
dictionary files in the folder `dictionaries` that the package copies next to the application (third-party files under
LGPL-3.0, see `THIRD-PARTY-NOTICES.md`).

## License

Mozilla Public License 2.0. Not affiliated with Siemens AG. SIMATIC, STEP 7, TIA Portal and WinCC are trademarks of
Siemens AG. Provided without warranty. Third-party code: `THIRD-PARTY-NOTICES.md`.
