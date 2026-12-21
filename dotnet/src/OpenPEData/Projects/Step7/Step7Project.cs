using System.Text.Json;
using System.Text.Json.Nodes;
using OpenPEData.Blocks.Mc7;
using OpenPEData.Projects.Step7.Dbf;
using OpenPEData.Projects.Step7.Structure;

namespace OpenPEData.Projects.Step7;

/// <summary>The path is no STEP 7 project: no folder with a project file (.s7p) or library file (.s7l) and no archive
/// of one.</summary>
public sealed class NotAStep7ProjectException(string message, string? path = null, Exception? inner = null)
    : OpenPEDataException(message, path, inner);

/// <summary>A STEP 7 V5 project or library, read from its project folder or from an archive of it (.zip) without
/// STEP 7. The files are only read; a project that is open in STEP 7 can be read too.</summary>
public sealed class Step7Project : IDisposable
{
    private readonly List<Step7Issue> _issues = [];
    private readonly Lazy<Step7ProjectContent> _content;
    private readonly Lazy<Dictionary<string, List<DeclaredSection>>> _systemBlocks;
    private readonly Lazy<HardwareBuilder?> _builder;
    private readonly Lazy<Step7Hardware> _hardware;
    private readonly Lazy<Step7Networks> _networks;
    /// <summary>The folder an archive was unpacked to; removed when the project is disposed.</summary>
    private string? _unpacked;

    /// <summary>The path that was opened.</summary>
    public string Path { get; }
    public Step7ProjectInfo Info { get; }

    private Step7Project(string path, Step7ProjectInfo info)
    {
        Path = path;
        Info = info;
        _content = new Lazy<Step7ProjectContent>(Build);
        _systemBlocks = new Lazy<Dictionary<string, List<DeclaredSection>>>(SystemBlocks);
        _builder = new Lazy<HardwareBuilder?>(Builder);
        _hardware = new Lazy<Step7Hardware>(() => _builder.Value?.Build(Issue) ?? new Step7Hardware());
        _networks = new Lazy<Step7Networks>(() => _builder.Value?.BuildNetworks(Info.Folder, Issue) ?? new Step7Networks());
    }

    /// <summary>Opens a project folder, the project file (.s7p, .s7l) in it, or an archive of a project (.zip). An
    /// archive is unpacked into a temporary folder that is removed when the project is disposed.</summary>
    /// <exception cref="NotAStep7ProjectException">The path is no STEP 7 project.</exception>
    public static Step7Project Open(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        string? file = null;
        string? unpacked = null;
        if (Directory.Exists(path))
            file = Directory.EnumerateFiles(path).Where(IsProjectFile).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        else if (File.Exists(path) && IsProjectFile(path))
            file = path;
        else if (File.Exists(path) && IsArchive(path))
            file = Unpack(path, out unpacked, cancellationToken);
        if (file is null)
            throw new NotAStep7ProjectException("No STEP 7 project: neither a project file (.s7p, .s7l), a folder with one nor an archive of one.", path);

        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;
        var kind = file.EndsWith(".s7l", StringComparison.OrdinalIgnoreCase) ? Step7ProjectKind.Library : Step7ProjectKind.Project;
        Step7ProjectInfo info;
        Step7Issue? issue = null;
        try
        {
            var f = ProjectFile.Read(file);
            info = new Step7ProjectInfo
            {
                Name = f.Name,
                Kind = f.IsLibrary ? Step7ProjectKind.Library : Step7ProjectKind.Project,
                Id = f.Id,
                Created = f.Created,
                Modified = f.Modified,
                Folder = folder,
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // the project file gives only the name and the time stamps; the content is in the tables
            info = new Step7ProjectInfo { Name = System.IO.Path.GetFileNameWithoutExtension(file), Kind = kind, Folder = folder };
            issue = new Step7Issue(System.IO.Path.GetFileName(file), e.Message);
        }
        var project = new Step7Project(path, info) { _unpacked = unpacked };
        if (issue is not null)
            project._issues.Add(issue);
        return project;
    }

    /// <summary>Unpacks an archive into a new temporary folder and returns the project file in it; null when the
    /// archive holds none.</summary>
    private static string? Unpack(string archivePath, out string? folder, CancellationToken cancellationToken)
    {
        folder = null;
        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(archivePath);
            // the project file nearest to the root of the archive
            var entry = archive.Entries.Where(e => IsProjectFile(e.FullName))
                .OrderBy(e => e.FullName.Count(ch => ch is '/' or '\\')).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (entry is null)
                return null;
            var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OpenPEData", "step7-" + Guid.NewGuid().ToString("N"));
            var root = System.IO.Path.GetFullPath(target) + System.IO.Path.DirectorySeparatorChar;
            Directory.CreateDirectory(target);
            folder = target;
            foreach (var e in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = System.IO.Path.GetFullPath(System.IO.Path.Combine(target, e.FullName));
                // an entry that points out of the folder is left out
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
                System.IO.Compression.ZipFileExtensions.ExtractToFile(e, destination, overwrite: true);
            }
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(target, entry.FullName));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Remove(folder);
            folder = null;
            throw new NotAStep7ProjectException("The archive cannot be read: " + e.Message, archivePath, e);
        }
        catch (OperationCanceledException)
        {
            Remove(folder);
            throw;
        }
    }

    private static void Remove(string? folder)
    {
        if (folder is null)
            return;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a file still in use stays in the temporary folder
        }
    }

    private static bool IsArchive(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the path is a STEP 7 project: a project file (.s7p, .s7l), a folder with one or an archive
    /// (.zip) that lists one. Throws nothing.</summary>
    public static bool Probe(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path))
                return false;
            if (Directory.Exists(path))
                return Directory.EnumerateFiles(path).Any(IsProjectFile);
            if (!File.Exists(path))
                return false;
            if (IsProjectFile(path))
                return true;
            if (!IsArchive(path))
                return false;
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            return archive.Entries.Any(e => IsProjectFile(e.FullName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsProjectFile(string path) =>
        path.EndsWith(".s7p", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".s7l", StringComparison.OrdinalIgnoreCase);

    /// <summary>The content as typed results.</summary>
    public Step7ProjectContent GetContent(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _content.Value;
    }

    /// <summary>The hardware configuration: stations, racks, modules with order number, firmware and addresses, the
    /// DP master systems and PROFINET IO systems with their devices.</summary>
    public Step7Hardware GetHardware(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _hardware.Value;
    }

    /// <summary>The networks of NetPro: subnets with the interfaces connected to them, and the connections.</summary>
    public Step7Networks GetNetworks(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _networks.Value;
    }

    /// <summary>The content as a JSON tree.</summary>
    public JsonObject GetStructure(CancellationToken cancellationToken = default) => GetContent(cancellationToken).ToJson();

    /// <summary>The content as JSON text.</summary>
    public string ToJson(CancellationToken cancellationToken = default) =>
        GetStructure(cancellationToken).ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>The content as an indented text tree: programs, blocks with their networks and statements, sources.</summary>
    public string ToText(Mc7Mnemonics mnemonics = Mc7Mnemonics.International, CancellationToken cancellationToken = default)
    {
        var content = GetContent(cancellationToken);
        var text = new System.Text.StringBuilder();
        text.Append(Info.Name).Append(Info.Kind == Step7ProjectKind.Library ? " (library)" : " (project)").Append('\n');
        foreach (var program in content.Programs)
        {
            text.Append("  ").Append(program.Name).Append('\n');
            foreach (var block in program.Blocks)
            {
                text.Append("    ").Append(block.Name);
                if (block.Language.Length > 0)
                    text.Append("  ").Append(block.Language);
                if (block.Title.Length > 0)
                    text.Append("  ").Append(block.Title);
                text.Append('\n');
                if (block.Sequence is not null)
                    foreach (var line in block.Sequence.ToText().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        text.Append("      ").Append(line).Append('\n');
                foreach (var network in block.Networks)
                {
                    text.Append("      Network ").Append(network.Number);
                    if (network.Title.Length > 0)
                        text.Append(": ").Append(network.Title);
                    text.Append('\n');
                    foreach (var s in network.Lines)
                    {
                        text.Append("        ").Append(s.Label.Length > 0 ? (s.Label + ":").PadRight(6) : "      ");
                        text.Append(s.Operation.Length == 0 && s.Operand.Length > 0 ? "    " : "").Append(Line(s, mnemonics, false)).Append('\n');
                        foreach (var parameter in s.Parameters)
                            text.Append("                ").Append(parameter).Append('\n');
                    }
                }
            }
            foreach (var source in program.Sources)
                text.Append("    ").Append(source.Name).Append("  ").Append(source.Language).Append(" source\n");
            if (program.Symbols.Count > 0)
                text.Append("    Symbols  ").Append(program.Symbols.Count).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>A line as text: label, statement, comment.</summary>
    internal static string Line(Mc7Statement s, Mc7Mnemonics mnemonics, bool label = true)
    {
        var text = (label && s.Label.Length > 0 ? s.Label + ": " : "") + s.ToString(mnemonics);
        if (s.Comment.Length > 0 || text.Length == 0)
            text += (text.Length > 0 ? " " : "") + "//" + s.Comment;
        return text;
    }

    /// <summary>Writes the sources of the project as files into a folder: one folder per S7 program, the files named
    /// after the sources with the extension of their language (.awl, .scl, .gr7). Existing files are overwritten.</summary>
    /// <returns>The paths of the files written.</returns>
    public IReadOnlyList<string> ExportSources(string folder, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        static string Safe(string name)
        {
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var safe = string.Concat(name.Select(ch => invalid.Contains(ch) ? '_' : ch)).Trim().TrimEnd('.');
            return safe.Length == 0 ? "_" : safe;
        }
        var written = new List<string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var program in GetContent(cancellationToken).Programs)
        {
            if (program.Sources.Count == 0)
                continue;
            var directory = System.IO.Path.Combine(System.IO.Path.GetFullPath(folder), Safe(program.Name));
            Directory.CreateDirectory(directory);
            foreach (var source in program.Sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var extension = source.Language switch { "SCL" => ".scl", "GRAPH" => ".gr7", _ => ".awl" };
                var path = System.IO.Path.Combine(directory, Safe(source.Name) + extension);
                for (var n = 2; !used.Add(path); n++)
                    path = System.IO.Path.Combine(directory, $"{Safe(source.Name)} ({n}){extension}");
                File.WriteAllText(path, source.Text, Ansi.Default);
                written.Add(path);
            }
        }
        return written;
    }

    /// <summary>The calls of the communication blocks (AG_SEND, AG_RECV, AG_LSEND, AG_LRECV, BSEND, BRCV, USEND, URCV,
    /// PUT, GET) in the programs, each with the connection of the CPU's station whose local ID the call passes as ID.
    /// Reads the content, the hardware and the networks first.</summary>
    public IReadOnlyList<Step7ConnectionUse> GetConnectionUses(CancellationToken cancellationToken = default) =>
        Structure.ConnectionUses.Find(GetContent(cancellationToken), GetHardware(cancellationToken), GetNetworks(cancellationToken));

    /// <summary>What could not be read. Reads the content, the hardware and the networks first.</summary>
    public IReadOnlyList<Step7Issue> GetIssues(CancellationToken cancellationToken = default)
    {
        GetContent(cancellationToken);
        GetHardware(cancellationToken);
        GetNetworks(cancellationToken);
        lock (_issues)
            return [.. _issues];
    }

    public void Dispose()
    {
        Remove(Interlocked.Exchange(ref _unpacked, null));
    }

    // ---- reading ---------------------------------------------------------------------------------------------------------

    private void Issue(string key, string message)
    {
        lock (_issues)
            _issues.Add(new Step7Issue(key, message));
    }

    private T? Try<T>(string key, Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Issue(key, e.Message);
            return null;
        }
    }

    private Step7ProjectContent Build()
    {
        var root = Info.Folder;
        var programs = new List<Step7Program>();
        var usedBlockFolders = new HashSet<int>();

        var programTable = ProjectFiles.Find(root, "hrs", "S7RESOFF.DBF") is { } p ? Try(@"hrs\S7RESOFF.DBF", () => DbfTable.Read(p)) : null;
        var programLinks = ProjectFiles.Find(root, "hrs", "linkhrs.lnk") is { } l ? Try(@"hrs\linkhrs.lnk", () => LinkFile.Read(l)) : null;
        foreach (var row in programTable?.Records.Where(r => !r.Deleted) ?? [])
        {
            var links = programLinks?.At(row.Number("RSRVD4_L") ?? 0) ?? [];
            var blockFolder = links.FirstOrDefault(x => x.TargetType == ObjectType.BlockFolder).TargetId;
            var sourceFolder = links.FirstOrDefault(x => x.TargetType == ObjectType.SourceFolder).TargetId;
            var symbolTable = links.FirstOrDefault(x => x.TargetType == ObjectType.SymbolTable).TargetId;
            if (blockFolder > 0)
                usedBlockFolders.Add(blockFolder);
            programs.Add(new Step7Program
            {
                Name = row.Text("NAME"),
                Id = row.Int("ID"),
                Created = Step7Time.Read(row.Bytes("CREATDATE")),
                Modified = Step7Time.Read(row.Bytes("LASTMODIF")),
                Blocks = blockFolder > 0 ? ReadBlocks(blockFolder) : [],
                Sources = sourceFolder > 0 ? ReadSources(sourceFolder) : [],
                Symbols = symbolTable > 0 ? ReadSymbols(symbolTable) : [],
            });
            SourcesOfBlocks(programs[^1]);
        }

        // block folders no program points to, e.g. when the link file is missing
        var folderTable = ProjectFiles.Find(root, "ombstx", "offline", "BSTCNTOF.DBF") is { } b ? Try(@"ombstx\offline\BSTCNTOF.DBF", () => DbfTable.Read(b)) : null;
        foreach (var row in folderTable?.Records.Where(r => !r.Deleted) ?? [])
        {
            var id = row.Int("ID");
            if (id <= 0 || !usedBlockFolders.Add(id))
                continue;
            var blocks = ReadBlocks(id);
            if (blocks.Count > 0)
                programs.Add(new Step7Program { Name = row.Text("NAME"), Blocks = blocks });
        }
        return new Step7ProjectContent { Info = Info, Programs = programs };
    }


    /// <summary>Reads the hardware tables, the catalog entries of the project and the network file once, for the
    /// hardware and the networks.</summary>
    private HardwareBuilder? Builder()
    {
        var root = Info.Folder;
        if (ProjectFiles.Find(root, "hOmSave7") is not { } folder)
            return null;
        var tables = HardwareTables.Read(folder, Issue);
        var programs = ProjectFiles.Find(root, "hrs", "S7RESOFF.DBF") is { } p ? Try(@"hrs\S7RESOFF.DBF", () => DbfTable.Read(p)) : null;
        var file = ProjectFiles.Find(root, "S7Netze", "S7NONFGX.tab");
        var network = file is null ? null : Try(@"S7Netze\S7NONFGX.tab", () => NetworkFile.Read(file));
        return new HardwareBuilder(tables, ModuleCatalog.Read(root), network, HardwareBuilder.Programs(programs));
    }

    /// <summary>Gives every block written in SCL its section of the SCL sources of the program.</summary>
    private static void SourcesOfBlocks(Step7Program program)
    {
        var sources = program.Sources.Where(s => s.Language == "SCL" && s.Text.Length > 0).ToList();
        if (sources.Count == 0)
            return;
        foreach (var block in program.Blocks.Where(b => b.Language == "SCL"))
        {
            var address = block.Type + " " + block.Number;
            string[] symbols = [.. program.Symbols.Where(s => s.Address == address).Select(s => s.Name)];
            foreach (var source in sources)
                if (SourceSections.Find(source.Text, block.Name, symbols) is { } text)
                {
                    block.Source = text;
                    block.SourceName = source.Name;
                    break;
                }
        }
    }

    private static string? FolderOf(string root, int id, params string[] parent)
    {
        var dir = ProjectFiles.Find(root, parent);
        if (dir is null)
            return null;
        return ProjectFiles.Find(dir, id.ToString("x8")) ?? ProjectFiles.Find(dir, id.ToString("d8"));
    }

    /// <summary>The declarations of the system functions and system function blocks of all block folders: a library
    /// keeps them in a folder of their own, and they are the same for every program.</summary>
    private Dictionary<string, List<DeclaredSection>> SystemBlocks()
    {
        var result = new Dictionary<string, List<DeclaredSection>>(StringComparer.Ordinal);
        try
        {
            if (ProjectFiles.Find(Info.Folder, "ombstx", "offline") is not { } offline)
                return result;
            foreach (var folder in Directory.EnumerateDirectories(offline).Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var b in BlockFolder.Read(folder).Where(b => b.TypeCode is 13 or 15 && b.Declaration is not null))
                        result.TryAdd((b.TypeCode == 13 ? "SFC " : "SFB ") + b.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            DeclarationText.Parse(Ansi.Default.GetString(b.Declaration!.Code)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
                {
                    // what is wrong with a folder is reported where the folder is read
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return result;
    }

    private static readonly string[] TypeOrder = ["SDB", "OB", "FB", "FC", "DB", "UDT", "VAT", "SFB", "SFC"];

    private IReadOnlyList<Step7Block> ReadBlocks(int folderId)
    {
        var key = $@"ombstx\offline\{folderId:x8}";
        var folder = FolderOf(Info.Folder, folderId, "ombstx", "offline");
        if (folder is null)
        {
            Issue(key, "The block folder is missing.");
            return [];
        }
        var raw = Try(key, () => BlockFolder.Read(folder));
        if (raw is null)
            return [];
        // the declarations of data types and function blocks, for variables of these types
        var declarations = new Dictionary<string, List<DeclaredSection>?>(StringComparer.Ordinal);
        List<DeclaredSection>? TypeOf(string type)
        {
            if (declarations.TryGetValue(type, out var known))
                return known;
            declarations[type] = null;   // a type that contains itself ends here
            var space = type.IndexOf(' ');
            if (space > 0 && int.TryParse(type.AsSpan(space + 1), out var number))
            {
                var code = type[..space] switch { "UDT" => 0, "DB" => 10, "FB" => 14, "SFB" => 15, "FC" => 12, "SFC" => 13, _ => -1 };
                var block = raw.FirstOrDefault(b => b.TypeCode == code && b.Number == number && b.Declaration is not null);
                if (block is not null)
                    declarations[type] = DeclarationText.Parse(Ansi.Default.GetString(block.Declaration!.Code));
                else if (code is 13 or 15)
                    declarations[type] = _systemBlocks.Value.GetValueOrDefault(type);
            }
            return declarations[type];
        }

        var blocks = new List<Step7Block>();
        foreach (var r in raw)
        {
            try
            {
                blocks.Add(ToBlock(r, TypeOf));
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                Issue($@"{key}\{r.ObjectId}", e.Message);
            }
        }
        return [.. blocks.OrderBy(x => Array.IndexOf(TypeOrder, x.Type) is var i && i < 0 ? TypeOrder.Length : i).ThenBy(x => x.Number)];
    }

    /// <summary>A block of the project, or with <paramref name="online"/> the block as the CPU holds it: code, networks
    /// and head data from the CPU, declaration, titles, comments and names from the project.</summary>
    internal static Step7Block ToBlock(RawBlock raw, Func<string, List<DeclaredSection>?> typeOf, Mc7Block? online = null)
    {
        var type = raw.TypeCode switch
        {
            8 => "OB",
            10 => "DB",
            11 => "SDB",
            12 => "FC",
            13 => "SFC",
            14 => "FB",
            15 => "SFB",
            27 => "VAT",
            0 => "UDT",
            _ => "T" + raw.TypeCode,
        };
        var head = (raw.Compiled ?? raw.Declaration ?? raw.Comments ?? raw.References)?.Row;
        var language = online is not null ? online.Language
            : type is "UDT" or "VAT" ? "" : Mc7Block.LanguageName((raw.Compiled ?? raw.Declaration)?.Language ?? 0);

        var (title, comment) = raw.Comments is null ? ("", "") : BlockFolder.BlockTitle(raw.Comments.Interface);

        var codeLengths = type is "DB" or "SDB" ? [] : online is not null ? online.NetworkLengths
            : raw.Compiled is null ? [] : BlockFolder.NetworkLengths(raw.Compiled.Additional);
        var titles = raw.Comments is null ? [] : BlockFolder.NetworkTitles(raw.Comments.Code, BlockFolder.NetworkLengths(raw.Comments.Additional));
        var declarationText = raw.Declaration is null ? "" : Ansi.Default.GetString(raw.Declaration.Code).TrimEnd('\0');
        var declaration = DeclarationText.Parse(declarationText);
        var code = online?.Code ?? raw.Compiled?.Code ?? [];
        var (names, locals, instance) = Names(type, declaration, typeOf);
        var calls = new CallContext { DeclarationOf = typeOf, Locals = locals, Instance = instance, Own = declaration };
        var labelNames = raw.Comments is null || raw.Compiled is null ? [] : BlockFolder.LabelNames(raw.Comments.Additional);
        // the label names fit the offline code only
        if (codeLengths.Count > 0 && labelNames.Count > 0 && (online is null || code.AsSpan().SequenceEqual(raw.Compiled!.Code)))
        {
            // the compiled block lists the jumps to the named labels, the comment record the names
            var jumps = BlockFolder.LabelJumps(raw.Compiled!.Additional);
            var byOffset = Mc7Decoder.Decode(code).Where(s => s.JumpTarget >= 0).ToDictionary(s => s.Offset, s => s.JumpTarget);
            var labels = new Dictionary<int, string>();
            for (var i = 0; i < jumps.Count && i < labelNames.Count; i++)
                if (byOffset.TryGetValue(jumps[i], out var target))
                    labels.TryAdd(target, labelNames[i]);
            names = new Mc7Names { Parameters = names.Parameters, Local = names.Local, Instance = names.Instance, Labels = labels };
        }
        var statements = codeLengths.Count > 0 ? Mc7Decoder.Decode(code, names) : [];
        var plain = codeLengths.Count > 0 ? Mc7Decoder.Decode(code) : [];
        var lineComments = raw.Comments is null ? [] : BlockFolder.LineComments(raw.Comments.Code, BlockFolder.NetworkLengths(raw.Comments.Additional));
        var networks = new List<Step7Network>();
        var start = 0;
        for (var i = 0; i < Math.Max(codeLengths.Count, type is "DB" or "SDB" or "UDT" or "VAT" ? 0 : titles.Count); i++)
        {
            var length = i < codeLengths.Count ? codeLengths[i] : 0;
            int from = start, to = start + length;
            networks.Add(new Step7Network
            {
                Number = i + 1,
                Title = i < titles.Count ? titles[i].Title : "",
                Comment = i < titles.Count ? titles[i].Comment : "",
                CodeOffset = start,
                CodeLength = length,
                Statements = [.. statements.Where(s => s.Offset >= from && s.Offset < to)],
            });
            networks[^1] = Lined(networks[^1], [.. plain.Where(s => s.Offset >= from && s.Offset < to)], i < lineComments.Count ? lineComments[i] : [], calls);
            start = to;
        }

        var version = head?.Int("VERSION") ?? 0;
        if (online is not null)
            return new Step7Block
            {
                Type = type,
                Number = raw.Number,
                Language = language,
                Title = title,
                Comment = comment,
                HeaderName = online.Name,
                Family = online.Family,
                Author = online.Author,
                Version = online.Version,
                Modified = online.CodeTimestamp,
                InterfaceModified = online.InterfaceTimestamp,
                IsKnowHowProtected = online.IsKnowHowProtected,
                Checksum = online.Checksum,
                Code = code,
                Declaration = declarationText,
                Interface = [.. declaration.Select(s => new Step7InterfaceSection { Name = s.Name, Variables = [.. s.Variables.Select(Variable)] })],
                Values = type == "DB" ? Values(code, declaration, typeOf) : [],
                ValueReader = type == "DB" ? data => Values(data, declaration, typeOf) : null,
                Networks = online.IsKnowHowProtected ? [] : networks,
                Sequence = language == "GRAPH" ? GraphSequence.Read(networks, declaration, typeOf) : null,
            };
        return new Step7Block
        {
            Type = type,
            Number = raw.Number,
            Language = language ?? "",
            Title = title,
            Comment = comment,
            HeaderName = raw.Compiled?.Row.Text("BLOCKNAME") ?? "",
            Family = raw.Compiled?.Row.Text("BLOCKFNAME") ?? "",
            Author = raw.Compiled?.Row.Text("USERNAME") ?? "",
            Version = raw.Compiled is null ? "" : $"{version >> 4}.{version & 15}",
            Modified = head is null ? null : Step7Time.Read(head.Bytes("TIMESTAMP1")),
            InterfaceModified = raw.Compiled is null ? null : Step7Time.Read(raw.Compiled.Row.Bytes("TIMESTAMP2")),
            IsKnowHowProtected = (raw.Compiled?.Row.Int("PASSWORD") ?? 0) != 0,
            // the table keeps the checksum with its bytes swapped against the CPU and the block header
            Checksum = raw.Compiled?.Row.Int("CHECKSUM") is { } sum ? (sum & 0xFF) << 8 | (sum >> 8) & 0xFF : 0,
            Code = code,
            Declaration = declarationText,
            Interface = [.. declaration.Select(s => new Step7InterfaceSection { Name = s.Name, Variables = [.. s.Variables.Select(Variable)] })],
            Values = type == "DB" && raw.Compiled is not null ? Values(code, declaration, typeOf) : [],
            ValueReader = type == "DB" && raw.Compiled is not null ? data => Values(data, declaration, typeOf) : null,
            OnlineReader = cpu => ToBlock(raw, typeOf, cpu),
            Networks = networks,
            Sequence = language == "GRAPH" ? GraphSequence.Read(networks, declaration, typeOf) : null,
        };
    }

    private static Step7Network Lined(Step7Network n, IReadOnlyList<Mc7Statement> plain, IReadOnlyList<LineComment> comments, CallContext calls) => new()
    {
        Number = n.Number,
        Title = n.Title,
        Comment = n.Comment,
        CodeOffset = n.CodeOffset,
        CodeLength = n.CodeLength,
        Statements = n.Statements,
        Lines = StatementLines.Build(n.Statements, plain, comments, calls) is var lines ? lines : [],
        Rungs = LogicNetwork.Read(lines, block => block.StartsWith('#')
            // a multiple instance: the block its variable is declared with
            ? calls.Own.Where(s => s.Name == "STAT").SelectMany(s => s.Variables).FirstOrDefault(v => v.Name == block[1..]) is { } instance
                ? calls.DeclarationOf(instance.Type) : null
            : calls.DeclarationOf(block)),
    };

    private static IReadOnlyList<Step7DataValue> Values(byte[] data, List<DeclaredSection> declaration, Func<string, List<DeclaredSection>?> typeOf)
    {
        var layout = new DeclarationLayout(typeOf);
        layout.Place(declaration.Where(s => s.Name != "TEMP"));
        return [.. layout.Placed.Where(DataValues.HasValue).Select(v => new Step7DataValue
        {
            Name = v.Path,
            DataType = v.Type,
            Address = $"{v.BitAddress / 8}.{v.BitAddress % 8}",
            InitialValue = v.Initial,
            ActualValue = DataValues.Read(data, v),
            Comment = v.Comment,
        })];
    }

    private static Step7Variable Variable(DeclaredVariable v) => new()
    {
        Name = v.Name,
        DataType = v.Type,
        InitialValue = v.Initial,
        Comment = v.Comment,
        Members = [.. v.Members.Select(Variable)],
    };

    /// <summary>The names the statements of a block use: the parameters of a function by their number, the variables
    /// of a function block by their address in the instance, temporary variables by their address in the local data.</summary>
    private static (Mc7Names Names, IReadOnlyList<PlacedVariable> Locals, IReadOnlyList<PlacedVariable> Instance) Names(
        string type, List<DeclaredSection> declaration, Func<string, List<DeclaredSection>?> typeOf)
    {
        static Func<int, int, string?>? Lookup(DeclarationLayout layout)
        {
            if (layout.Placed.Count == 0)
                return null;
            var byAddress = new Dictionary<(int, int), string>();
            foreach (var p in layout.Placed.Where(p => p.Bits > 0))
                byAddress.TryAdd((p.BitAddress, p.Bits), p.Path);
            return (address, bits) => byAddress.GetValueOrDefault((address, bits));
        }

        var temporary = new DeclarationLayout(typeOf);
        temporary.Place(declaration.Where(s => s.Name == "TEMP"));
        var parameters = declaration.Where(s => s.Name is "IN" or "OUT" or "IN_OUT");
        var instance = new DeclarationLayout(typeOf);
        if (type is "FB" or "SFB")
            instance.Place(declaration.Where(s => s.Name != "TEMP"));
        return (new Mc7Names
        {
            Parameters = type is "FC" or "SFC" ? [.. parameters.SelectMany(s => s.Variables).Select(v => v.Name)] : [],
            Local = Lookup(temporary),
            Instance = Lookup(instance),
        }, temporary.Placed, instance.Placed);
    }

    /// <summary>The symbol table: the list of the tables names the folder of each, the table in it holds the symbols.</summary>
    private IReadOnlyList<Step7Symbol> ReadSymbols(int tableId)
    {
        const string listKey = @"YDBs\SYMLISTS.DBF";
        if (ProjectFiles.Find(Info.Folder, "YDBs", "SYMLISTS.DBF") is not { } listPath || Try(listKey, () => DbfTable.Read(listPath)) is not { } list)
            return [];
        var entry = list.Records.FirstOrDefault(r => !r.Deleted && r.Int("_ID") == tableId);
        var name = entry?.Text("_DBPATH") ?? "";
        if (name.Length == 0 || name.IndexOfAny(['\\', '/', ':']) >= 0 || name is "." or "..")
            return [];
        var key = $@"YDBs\{name}\SYMLIST.DBF";
        if (ProjectFiles.Find(Info.Folder, "YDBs", name, "SYMLIST.DBF") is not { } path)
        {
            Issue(key, "The symbol table is missing.");
            return [];
        }
        if (Try(key, () => DbfTable.Read(path)) is not { } table)
            return [];
        return [.. table.Records.Where(r => !r.Deleted && r.Text("_SKZ").Length > 0).Select(r => new Step7Symbol
        {
            Name = r.Text("_SKZ"),
            Address = string.Join(' ', r.Text("_OPIEC").Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            DataType = string.Join(' ', r.Text("_DATATYP").Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            Comment = r.Text("_COMMENT"),
        })];
    }

    private IReadOnlyList<Step7Source> ReadSources(int folderId)
    {
        var key = $@"s7asrcom\{folderId:x8}";
        var folder = FolderOf(Info.Folder, folderId, "s7asrcom");
        var tablePath = folder is null ? null : ProjectFiles.Find(folder, "S7CONTAI.DBF");
        if (tablePath is null)
            return [];   // a program without sources has no folder
        var table = Try(key, () => DbfTable.Read(tablePath));
        var sources = new List<Step7Source>();
        foreach (var row in table?.Records.Where(r => !r.Deleted) ?? [])
        {
            var fileName = row.Text("FILENAME");
            var file = fileName.Length == 0 ? null : ProjectFiles.Find(folder!, fileName);
            var text = file is null ? null : Try($@"{key}\{fileName}", () => Ansi.Default.GetString(SharedFile.ReadAllBytes(file)));
            if (file is null)
                Issue($@"{key}\{fileName}", "The file of the source is missing.");
            sources.Add(new Step7Source
            {
                Name = row.Text("NAME"),
                Language = row.Int("TYPE") switch
                {
                    ObjectType.StlSource => "STL",
                    ObjectType.SclSource => "SCL",
                    ObjectType.GraphSource => "GRAPH",
                    var other => "T" + other,
                },
                Text = text ?? "",
            });
        }
        return sources;
    }
}
