using System.Text.Json;
using System.Text.Json.Nodes;
using OpenPEData.Projects.Tia.Format;
using OpenPEData.Projects.Tia.Model;
using OpenPEData.Projects.Tia.Runtime;

namespace OpenPEData.Projects.Tia;

/// <summary>A TIA Portal project or global library, opened once: project folder, .ap21 file, .zap21 archive, library folder
/// or .zal21 archive. The records are read and hashed once in <see cref="Open"/>; each result is computed on first request
/// and kept. Results are System.Text.Json trees with the structure of the command line JSON output.
/// <para>Calls on one instance are serialized (a second thread waits); different instances run in parallel.</para></summary>
/// <example><code>
/// using var p = TiaProject.Open(@"C:\Projects\Plant.zap21");
/// JsonObject structure = p.GetStructure();
/// bool intact = p.IsIntact();
/// </code></example>
public sealed class TiaProject : IDisposable
{
    readonly Lock gate = new();
    readonly Dictionary<TiaContent, object?> results = [];
    readonly string corePath;
    readonly ReadLimits limits;
    ProjectModel? model;
    TiaProjectContent? content;
    TiaCommunicationInfo? communication;
    IReadOnlyList<HardwareLoadData>? hardwareLoadData;
    IntegrityReport? integrity;
    ReadState? readState;
    bool disposed;

    TiaProject(TiaProjectInfo info, TiaVersion version, ProjectModel model, string corePath, IReadOnlyList<string> warnings, ReadLimits limits)
    {
        this.limits = limits;
        Info = info;
        Version = version;
        this.model = model;
        this.corePath = corePath;
        Warnings = warnings;
    }

    /// <summary>The path as given to Open.</summary>
    public string Path => Info.Path;

    /// <summary>What the path is (version as detected, kind, archive or folder).</summary>
    public TiaProjectInfo Info { get; }

    /// <summary>TIA version the project is read as; differs from Info.Version only with OpenOptions.AllowUnknownVersion.</summary>
    public TiaVersion Version { get; }

    /// <summary>True if projects of this TIA Portal version can have the function; false means a result of that kind is
    /// empty because the version does not have it, not because the project leaves it out.</summary>
    public bool Supports(TiaFeature feature) => (Format.VersionProfile.ForReading(Version) ?? Format.VersionProfile.Newest).Supports(feature);

    /// <summary>Project or global library.</summary>
    public TiaProjectKind Kind => Info.Kind;

    /// <summary>Notes about the opening itself, e.g. a version read with AllowUnknownVersion. Objects that cannot be read are
    /// in <see cref="GetIssues"/>.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Recognizes a project or global library from its file names without loading it; null if the path is neither.</summary>
    public static TiaProjectInfo? Probe(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return TiaProjectInfo.Of(path);
    }

    /// <summary>Opens a project folder, .ap21 file, .zap21 archive, library folder or .zal21 archive and reads its records.</summary>
    /// <exception cref="NotATiaProjectException">The path is no TIA project or library.</exception>
    /// <exception cref="UnsupportedVersionException">TIA version not supported (see OpenOptions.AllowUnknownVersion).</exception>
    /// <exception cref="UnsupportedFormatException">TIA version cannot be told (see OpenOptions.AllowUnknownVersion).</exception>
    /// <exception cref="CorruptProjectException">The records cannot be read.</exception>
    /// <exception cref="ProjectLockedException">A file of the project is locked by another program.</exception>
    public static TiaProject Open(string path, OpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= new OpenOptions();
        cancellationToken.ThrowIfCancellationRequested();
        var info = TiaProjectInfo.Of(path)
            ?? throw new NotATiaProjectException($"No TIA Portal project or library (no folder or archive with System\\PEData.plf): {path}", path);
        var warnings = new List<string>();
        var profile = VersionProfile.Newest;
        if (info.Version is not { } v)
        {
            if (!options.AllowUnknownVersion)
                throw new UnsupportedFormatException($"The TIA Portal version cannot be told (no .apNN, .amcNN, .alsNN or .alNN file): {path}", path);
            warnings.Add($"TIA Portal version unknown, read as {profile.Version}.");
        }
        else if (!v.IsSupported)
        {
            if (!options.AllowUnknownVersion)
                throw new UnsupportedVersionException(v, path);
            // a version in preparation is read with its own profile
            if (VersionProfile.ForReading(v) is { } own)
            {
                profile = own;
                warnings.Add($"TIA Portal {v} is not supported yet; results may be incomplete or wrong.");
            }
            else
                warnings.Add($"TIA Portal {v} is not supported, read as {profile.Version}; results may be incomplete or wrong.");
        }
        else
            profile = VersionProfile.For(v)!;
        // the reader takes a folder, an .apNN file or an archive; a library file .alNN stands for its folder
        var corePath = !info.IsArchive && File.Exists(path) && !ProjectFiles.IsProjectFile(path) ? ProjectFiles.DirOf(path) : path;
        ProjectModel model;
        var limits = options.Limits;
        try
        {
            using var scope = limits.Use();
            model = new ProjectModel(new Project(corePath, true, profile));
        }
        catch (PyStopIteration e)
        {
            throw new NotATiaProjectException($"No metamodel record in System\\PEData.plf: {path}", path, e);
        }
        catch (Exception e) when (IsReaderError(e))
        {
            throw new CorruptProjectException($"The project cannot be read: {Message(e)}", path, e);
        }
        catch (IOException e) when (IsLocked(e))
        {
            throw Locked(e, path);
        }
        if (!profile.UnifiedVerified && new Model.Hmi(model).HasUnified())
            warnings.Add($"WinCC Unified devices of TIA Portal {profile.Version} are read like those of V21 and are not verified.");
        if (model.P.UncommittedRecords > 0)
            warnings.Add($"{model.P.UncommittedRecords} records behind the last commit left out (a save was in progress).");
        if (model.P.TrailingBytes > 0)
            warnings.Add($"{model.P.TrailingBytes} bytes of an incomplete record at the end of PEData.plf left out.");
        cancellationToken.ThrowIfCancellationRequested();
        return new TiaProject(info, profile.Version, model, corePath, warnings, limits);
    }

    /// <summary>Project structure: devices, PLCs with blocks, tags and types, HMI, library (command line --json).</summary>
    /// <param name="includeKeys">Also the record key of each object (--keys).</param>
    /// <param name="cancellationToken">Checked before each block and data type.</param>
    public JsonObject GetStructure(bool includeKeys = false, CancellationToken cancellationToken = default) =>
        (JsonObject)ToNode(Raw(includeKeys ? TiaContent.StructureWithKeys : TiaContent.Structure, cancellationToken))!;

    /// <summary>Typed project content: devices, PLC software (blocks, tags, data types), HMI software (tags, screens and
    /// items), libraries and statistics. Every typed object also carries its JSON node (<see cref="TiaContentObject.Json"/>)
    /// with all details of <see cref="GetStructure"/>. Computed once per instance; later calls return the same object.</summary>
    /// <param name="cancellationToken">Checked before each block and data type.</param>
    public TiaProjectContent GetContent(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (content is null)
                content = new TiaProjectContent(GetStructure(false, cancellationToken));
            return content;
        }
    }

    /// <summary>The compiled hardware configuration of each S7-1200 and S7-1500 CPU, as it is loaded into the CPU; it can be decoded
    /// with <c>HardwareConfiguration.FromLoadData</c>. A CPU whose hardware was not compiled has no load data
    /// (<see cref="HardwareLoadData.IsCompiled"/>).</summary>
    /// <param name="cancellationToken">Checked before each object.</param>
    public IReadOnlyList<HardwareLoadData> GetHardwareLoadData(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (hardwareLoadData is not null)
                return hardwareLoadData;
            cancellationToken.ThrowIfCancellationRequested();
            var m = model!;
            try
            {
                m.Cancellation = cancellationToken;
                using var scope = limits.Use();
                return hardwareLoadData = new HardwareLoad(m, corePath).Read();
            }
            catch (IOException e) when (IsLocked(e))
            {
                throw Locked(e, Path);
            }
            catch (Exception e) when (IsReaderError(e))
            {
                throw new CorruptProjectException($"The compiled hardware configuration cannot be read: {Message(e)}", Path, e);
            }
            finally
            {
                m.Cancellation = default;
            }
        }
    }

    /// <summary>Communication data of all PLCs: network interfaces, access settings, OPC UA server and interfaces, and the
    /// symbols (PLC tags, data block members) a client can read. Configuration data only; computed once per instance.</summary>
    /// <param name="cancellationToken">Checked before each block and data type.</param>
    public TiaCommunicationInfo GetCommunication(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (communication is not null)
                return communication;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var m = model!;
                m.Cancellation = cancellationToken;
                m.Lids = true;
                using var scope = limits.Use();
                var tree = (JsonObject)ToNode(m.ToDict(false))!;
                return communication = new TiaCommunicationInfo(new TiaProjectContent(tree));
            }
            catch (IOException e) when (IsLocked(e))
            {
                throw Locked(e, Path);
            }
            catch (Exception e) when (IsReaderError(e))
            {
                throw new CorruptProjectException($"Communication data cannot be read: {Message(e)}", Path, e);
            }
            finally
            {
                if (model is { } m)
                {
                    m.Cancellation = default;
                    m.Lids = false;
                }
                if (disposed)
                    Release();
            }
        }
    }

    /// <summary>Typed integrity check (<see cref="Verify"/>): per PEData file, hash chain and signatures, index.
    /// Computed once per instance; later calls return the same object.</summary>
    public IntegrityReport GetIntegrityReport(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (integrity is null)
                integrity = new IntegrityReport(Verify(cancellationToken));
            return integrity;
        }
    }

    /// <summary>Which saved state was read: time of the last commit, save id, whether XRef.db belongs to it and what was left
    /// out of a save in progress. Computed once per instance.</summary>
    public ReadState GetReadState()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (readState is not null)
                return readState;
            var p = model!.P;
            var (xrefExpected, saveId) = Pidx.Savepoints(p.Records);
            object? xrefFile;
            try
            {
                using var scope = limits.Use();
                xrefFile = Pidx.XrefSavepoint(corePath);
            }
            catch (IOException e) when (IsLocked(e))
            {
                throw Locked(e, Path);
            }
            catch (Exception e) when (IsReaderError(e))
            {
                throw new CorruptProjectException($"XRef.db cannot be read: {Message(e)}", Path, e);
            }
            var xrefId = xrefFile?.ToString() is { Length: > 0 } x ? x : null;
            return readState = new ReadState(p.LastCommitTicks, saveId, xrefExpected, xrefId, xrefId is not null,
                p.UncommittedRecords, p.TrailingBytes);
        }
    }

    /// <summary>Objects whose content could not be read (statistics.errors of the structure); reads the structure if needed.</summary>
    public IReadOnlyList<ParseIssue> GetIssues(CancellationToken cancellationToken = default)
    {
        var d = (PyDict)Raw(TiaContent.Structure, cancellationToken)!;
        return (((PyDict)d["statistics"]!).Get("errors") as List<object?> ?? []).Cast<PyDict>()
            .Select(e => new ParseIssue(Py.Str(e["object"]), e.Get("key") as string, Py.Str(e["error"]))).ToList();
    }

    /// <summary>Integrity check without TIA Portal (--verify): header, record hashes, hash chain and RSA signatures of the
    /// commits, PEData.idx. Key "ok" is the overall result.</summary>
    public JsonObject Verify(CancellationToken cancellationToken = default) => (JsonObject)ToNode(Raw(TiaContent.Integrity, cancellationToken))!;

    /// <summary>True if the integrity check finds no problem (exit code 0 of --verify).</summary>
    public bool IsIntact(CancellationToken cancellationToken = default) => ((PyDict)Raw(TiaContent.Integrity, cancellationToken)!)["ok"] is true;

    /// <summary>Cross references from XRef\XRef.db with object names (--xref); null if the project has no XRef.db.</summary>
    public JsonObject? GetCrossReferences(CancellationToken cancellationToken = default) =>
        (JsonObject?)ToNode(Raw(TiaContent.CrossReferences, cancellationToken));

    /// <summary>Program information per PLC (--proginfo): resources, call and dependency structure, assignment list.</summary>
    public JsonObject GetProgramInfo(CancellationToken cancellationToken = default) => (JsonObject)ToNode(Raw(TiaContent.ProgramInfo, cancellationToken))!;

    /// <summary>JSON text exactly as the command line writes it with --json (indent 2; bytes as "hex:...").</summary>
    public string ToJson(TiaContent content = TiaContent.Structure, CancellationToken cancellationToken = default)
    {
        var v = Raw(content, cancellationToken);
        return content switch
        {
            TiaContent.Structure or TiaContent.StructureWithKeys => PyJson.Dumps(v, 2, ensureAscii: false, PyJson.Fallback.Hex),
            TiaContent.Integrity => PyJson.Dumps(v, 2, ensureAscii: true),
            _ => PyJson.Dumps(v, 2, ensureAscii: false),
        };
    }

    /// <summary>Text exactly as the command line writes it without --json: indented tree for the structure, report for the
    /// integrity check, JSON for cross references and program information.</summary>
    public string ToText(TiaContent content = TiaContent.Structure, CancellationToken cancellationToken = default) => content switch
    {
        TiaContent.Structure or TiaContent.StructureWithKeys => TextTree.Of((PyDict)Raw(content, cancellationToken)!),
        TiaContent.Integrity => Format.Verify.TextReport((PyDict)Raw(content, cancellationToken)!),
        _ => ToJson(content, cancellationToken),
    };

    /// <summary>LAD/FBD networks of every code block in the SimaticML form of the Openness export of the project's version
    /// (&lt;FlgNet&gt;; &lt;Graph&gt; for a GRAPH block): block name → one XML text per network, null for networks in other
    /// languages. Blocks of the same name in several PLCs: the first one.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string?>> GetLadFbdSimaticMl(CancellationToken cancellationToken = default) =>
        SimaticMlNetworks(cancellationToken).ToDictionary(kv => kv.Key,
            kv => (IReadOnlyList<string?>)kv.Value.Select(x => x?.ToString().ReplaceLineEndings("\n")).ToList());

    /// <summary>TIA Portal versions <see cref="GetSources"/> and <see cref="ExportSources"/> can write sources for.</summary>
    public static IReadOnlyList<TiaVersion> SourceTargetVersions { get; } =
        [.. VersionProfile.All.Where(p => p.WritesSources).Select(p => p.Version)];

    /// <summary>Profile of the project's version (the newest one for a version read with AllowUnknownVersion).</summary>
    VersionProfile OwnProfile => VersionProfile.ForReading(Version) ?? VersionProfile.Newest;

    /// <summary>SimaticML dialect of the project's version.</summary>
    Internal.SimaticMl.SimaticMlDialect OwnDialect => OwnProfile.SimaticMl;

    (Internal.SimaticMl.SimaticMlDialect, SourceFormat) Target(TiaVersion? target)
    {
        if (target is not { } t)
            return (OwnDialect, OwnProfile.Sources);
        if (!SourceTargetVersions.Contains(t))
            throw new ArgumentOutOfRangeException(nameof(target), t, "Sources can be written for " + string.Join(", ", SourceTargetVersions) + ".");
        var profile = VersionProfile.For(t)!;
        return (profile.SimaticMl, profile.Sources);
    }

    internal Dictionary<string, List<System.Xml.Linq.XElement?>> SimaticMlNetworks(CancellationToken ct)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var m = model!;
            using var scope = limits.Use();
            var code = new Code(m);
            var res = new Dictionary<string, List<System.Xml.Linq.XElement?>>();
            foreach (var b in m.P.OfType("CodeBlockData"))
            {
                ct.ThrowIfCancellationRequested();
                if (m.P.Name(b) is not { } name || res.ContainsKey(name))
                    continue;
                try
                {
                    var nets = code.SimaticMlNetworks(b);
                    if (nets.Any(x => x is not null))
                        res[name] = [.. nets.Select(x => x is null ? null : OwnDialect.From(x))];
                }
                catch (IOException e) when (IsLocked(e))
                {
                    throw Locked(e, Path);
                }
                catch (Exception e) when (IsReaderError(e))
                {
                    throw new CorruptProjectException($"SimaticML of {name} cannot be made: {Message(e)}", Path, e);
                }
            }
            return res;
        }
    }

    /// <summary>Every block and PLC data type of every PLC as an external source, as TIA Portal "Generate source from
    /// blocks" writes it: SCL blocks .scl, STL blocks .awl, data blocks .db, PLC data types .udt; LAD, FBD and GRAPH blocks
    /// as SimaticML block document .xml (TIA has no text source for them). Know-how protected blocks and system blocks
    /// are listed in <see cref="TiaSourceSet.Skipped"/>. Nothing is written; see <see cref="ExportSources"/>.</summary>
    /// <param name="cancellationToken">Checked before each block and data type.</param>
    /// <param name="targetVersion">TIA Portal version the sources are written for (SimaticML dialect of the .xml documents,
    /// text format of the .awl sources); null: the project's version. See <see cref="SourceTargetVersions"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">targetVersion is not one of <see cref="SourceTargetVersions"/>.</exception>
    public TiaSourceSet GetSources(TiaVersion? targetVersion = null, CancellationToken cancellationToken = default)
    {
        var (dialect, format) = Target(targetVersion);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var m = model!;
            using var scope = limits.Use();
            try
            {
                m.Cancellation = cancellationToken;
                var errors = m.Errors;
                try
                {
                    var items = SourceExport.Make(m, dialect, format, cancellationToken);
                    return new TiaSourceSet(
                        items.Where(s => s.Skipped is null)
                            .Select(s => new TiaSourceFile(s.Plc, s.Folder, s.Name, s.Extension, s.Kind, s.Language, s.Text, s.Notes)).ToList(),
                        items.Where(s => s.Skipped is not null).Select(s => new SkippedSource(s.Plc, s.Folder, s.Name, s.Skipped!)).ToList());
                }
                finally
                {
                    m.Errors = errors;
                }
            }
            catch (IOException e) when (IsLocked(e))
            {
                throw Locked(e, Path);
            }
            catch (Exception e) when (IsReaderError(e))
            {
                throw new CorruptProjectException($"Sources cannot be made: {Message(e)}", Path, e);
            }
            finally
            {
                m.Cancellation = default;
                if (disposed)
                    Release();
            }
        }
    }

    /// <summary>Writes <see cref="GetSources"/> into a folder: one file per block and data type, in
    /// folder\PLC\Program blocks\group…\name.ext and folder\PLC\PLC data types\group…\name.udt (UTF-8 with byte order
    /// mark, CRLF). Existing files of the same name are overwritten; other files in the folder stay.</summary>
    /// <param name="folder">Export folder; created if missing.</param>
    /// <param name="cancellationToken">Checked before each block, data type and file.</param>
    /// <param name="targetVersion">As for <see cref="GetSources"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">targetVersion is not one of <see cref="SourceTargetVersions"/>.</exception>
    public SourceExportResult ExportSources(string folder, TiaVersion? targetVersion = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var set = GetSources(targetVersion, cancellationToken);
        var sources = set.Files;
        var root = System.IO.Path.GetFullPath(folder);
        var paths = new List<string>(sources.Count);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enc = new System.Text.UTF8Encoding(true);
        foreach (var s in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var full = System.IO.Path.Combine(root, s.RelativePath);
            // two names that differ only in case or in replaced characters: keep both
            var stem = full[..^s.Extension.Length];
            for (var i = 2; !used.Add(full); i++)
                full = $"{stem}~{i}{s.Extension}";
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, s.Content, enc);
            paths.Add(full);
        }
        return new SourceExportResult(root, sources, paths, set.Skipped);
    }

    /// <summary>Releases the loaded records. A call still running finishes first.</summary>
    public void Dispose()
    {
        disposed = true;
        if (gate.TryEnter())
        {
            try
            {
                Release();
            }
            finally
            {
                gate.Exit();
            }
        }
    }

    void Release()
    {
        model = null;
        results.Clear();
        content = null;
        communication = null;
        integrity = null;
    }

    /// <summary>The value tree of the reader for one content, computed once; reader errors become CorruptProjectException.</summary>
    internal object? Raw(TiaContent content, CancellationToken ct)
    {
        if (!Enum.IsDefined(content))
            throw new ArgumentOutOfRangeException(nameof(content));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ct.ThrowIfCancellationRequested();
            try
            {
                if (results.TryGetValue(content, out var r))
                    return r;
                var m = model!;
                m.Cancellation = ct;
                using var scope = limits.Use();
                r = content switch
                {
                    TiaContent.Structure => m.ToDict(false),
                    TiaContent.StructureWithKeys => m.ToDict(true),
                    TiaContent.Integrity => Format.Verify.VerifyProject(corePath),
                    TiaContent.CrossReferences => Xref.Resolved(corePath, m.P),
                    _ => ProgInfo.Extract(m, corePath),
                };
                results[content] = r;
                return r;
            }
            catch (IOException e) when (IsLocked(e))
            {
                throw Locked(e, Path);
            }
            catch (Exception e) when (IsReaderError(e))
            {
                throw new CorruptProjectException($"{content} cannot be read: {Message(e)}", Path, e);
            }
            finally
            {
                if (model is { } m)
                    m.Cancellation = default;
                if (disposed)
                    Release();
            }
        }
    }

    static JsonNode? ToNode(object? value) =>
        value is null ? null : JsonNode.Parse(PyJson.DumpsStrict(value), null, new JsonDocumentOptions { MaxDepth = 1024 });

    static bool IsReaderError(Exception e) => e is not (OpenPEDataException or OperationCanceledException or OutOfMemoryException
        or ObjectDisposedException or IOException or UnauthorizedAccessException);

    static string Message(Exception e) => ProjectModel.ErrorText(e);

    /// <summary>Sharing or lock violation: another program holds the file (ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION).</summary>
    static bool IsLocked(IOException e) => e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);

    static ProjectLockedException Locked(IOException e, string path) =>
        new($"A file of the project is locked by another program: {e.Message}", path, e);
}
