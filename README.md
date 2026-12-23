# OpenPEData

Reads TIA Portal V19, V20 and V21 projects (project folder, `.ap19`/`.ap20`/`.ap21`, `.zap19`/`.zap20`/`.zap21`, sessions of multiuser projects `.amcNN`/`.alsNN`) and
global libraries (library folder, `.zal19`/`.zal20`/`.zal21`) without TIA Portal. Results are available as typed .NET
objects or as JSON. The library also connects to S7-1200 and S7-1500 CPUs (`OpenPEData.Online.S7CommPlus`); it only reads unless
writing is switched on explicitly. S7-300 and S7-400 CPUs are connected over S7comm (`OpenPEData.Online.S7Comm`), also
read-only unless writing is switched on.

STEP 7 V5 projects and libraries (project folder, `.s7p`, `.s7l`, archive `.zip`) are read without STEP 7
(`OpenPEData.Projects.Step7`): S7 programs, blocks with their networks as statement list, ladder diagram or function
block diagram, sequencers of S7-GRAPH blocks, the source text of SCL blocks, data block values, symbol tables and
sources.

## Parts

| Folder | Content |
| --- | --- |
| `dotnet/src/OpenPEData` | Library `OpenPEData.dll` (.NET 10, one dependency: BouncyCastle.Cryptography), NuGet package `OpenPEData` |
| `dotnet/src/OpenPEData.Cli` | Command-line program |
| `dotnet/tests/OpenPEData.Tests` | Tests of library and command-line program |
| `ui/OpenPEData.Viewer` | Windows viewer (WPF) with setup and auto-updater |
| `ui/OpenPEData.Viewer.Tests` | Viewer tests |

Details: [`dotnet/README.md`](dotnet/README.md), [`ui/README.md`](ui/README.md).

## Quick start

```
dotnet build dotnet/OpenPEData.sln -c Release
dotnet/src/OpenPEData.Cli/bin/Release/net10.0/OpenPEData.Cli.exe C:\Projects\Plant.zap21 --json
```

```csharp
using OpenPEData.Projects.Tia;

using var project = TiaProject.Open(@"C:\Projects\Plant.zap21");
TiaProjectContent content = project.GetContent();
```

## License

Mozilla Public License 2.0 (`LICENSE`, `NOTICE`). Third-party code: `THIRD-PARTY-NOTICES.md`.

OpenPEData is not affiliated with Siemens AG. SIMATIC, STEP 7, TIA Portal and WinCC are trademarks of Siemens AG.
The software is provided without warranty.
