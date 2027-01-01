using System.Net.Sockets;
using System.Runtime.CompilerServices;
using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Monitoring;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Values;

namespace OpenPEData.Online.S7CommPlus;

/// <summary>
/// A connection to an S7-1200 or S7-1500 CPU (S7CommPlus over TCP port 102). It reads status, blocks, values and the
/// diagnostic buffer. Writing values and changing the operating state need <see cref="S7CommPlusOptions.AllowWrite"/> and
/// <see cref="S7CommPlusOptions.AllowStateChange"/>. Requests of one connection run one after the other.
/// </summary>
public sealed partial class S7CommPlusConnection : IAsyncDisposable, IDisposable
{
    private const uint DbValueActual = 2550;
    private const ushort EffectiveProtectionLevel = 1842;

    private readonly S7CommPlusClient _client;
    private readonly S7CommPlusOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly BlobDecompressor _dictionaries;
    private const string NoDictionaries = "The dictionary files were not found (folder \"dictionaries\" next to the application, or S7CommPlusOptions.DictionaryPath).";
    private List<BlockInfo>? _blocks;
    private bool _disposed;

    private S7CommPlusConnection(string host, S7CommPlusOptions options, S7CommPlusClient client)
    {
        Host = host;
        _options = options;
        _client = client;
        _dictionaries = BlobDecompressor.LoadFrom(options.DictionaryPath is { Length: > 0 } path ? path : BlobDecompressor.DefaultFolder);
    }

    /// <summary>Host name or IP address of the CPU.</summary>
    public string Host { get; }

    /// <summary>True if the connection is encrypted (TLS). CPUs with older firmware (S7-1500 before V2.9, S7-1200 before
    /// V4.5) have no TLS; their requests are protected by a session key.</summary>
    public bool IsEncrypted => _client.IsSecure;

    /// <summary>Connects to the CPU and logs in with <see cref="S7CommPlusOptions.Password"/>, if one is given.</summary>
    /// <exception cref="PlcConnectionException">The CPU cannot be reached or does not answer as expected.</exception>
    /// <exception cref="PlcAccessDeniedException">The CPU refused the password.</exception>
    public static async Task<S7CommPlusConnection> ConnectAsync(string host, S7CommPlusOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        options ??= new S7CommPlusOptions();
        var client = new S7CommPlusClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(options.Timeout);
        try
        {
            await client.ConnectAsync(host, options.Port, cts.Token).ConfigureAwait(false);
            await client.CreateSessionAsync(cts.Token).ConfigureAwait(false);
            await client.SessionSetupAsync(cts.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(options.Password))
            {
                try
                {
                    await client.LegitimateAutoAsync(options.Password, options.UserName ?? "", cts.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    throw new PlcAccessDeniedException("The CPU refused the login: " + e.Message, host, e);
                }
            }
            return new S7CommPlusConnection(host, options, client);
        }
        catch (Exception e)
        {
            client.Dispose();
            if (e is PlcConnectionException) throw;
            if (e is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            throw Wrap(e, host, "connect");
        }
    }

    /// <summary>Operating state, identification and cycle times of the CPU.</summary>
    public Task<PlcStatus> GetStatusAsync(CancellationToken cancellationToken = default) => RunAsync("read the status", async ct =>
    {
        var st = await _client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
        int? level = null;
        var (rv, pv) = await _client.GetVarSubStreamedAsync(_client.SessionId, EffectiveProtectionLevel, ct).ConfigureAwait(false);
        if (unchecked((long)rv) >= 0 && pv.Scalar is not null) level = Convert.ToInt32(pv.Scalar);
        static TimeSpan? Span(long? ns) => ns is long v ? TimeSpan.FromTicks(v / 100) : null;
        return new PlcStatus(st.OperatingState, st.OrderNumber, st.SerialNumber, st.Firmware, st.HardwareVersion, level,
            Span(st.LastCycleNs), Span(st.ShortestCycleNs), Span(st.LongestCycleNs));
    }, cancellationToken);

    /// <summary>The blocks in the CPU, ordered by type and number.</summary>
    /// <param name="includeSystemObjects">Also list system blocks and other objects of the program.</param>
    public Task<IReadOnlyList<OnlineBlock>> GetBlocksAsync(bool includeSystemObjects = false,
        CancellationToken cancellationToken = default) => RunAsync("read the blocks", async ct =>
    {
        var all = await LoadBlocksAsync(refresh: true, ct).ConfigureAwait(false);
        string[] order = ["OB", "FB", "FC", "DB", "UDT"];
        return (IReadOnlyList<OnlineBlock>)all.Where(b => includeSystemObjects || b.IsProgramBlock)
            .OrderBy(b => Array.IndexOf(order, b.Type) is var i and >= 0 ? i : 99).ThenBy(b => b.Type, StringComparer.Ordinal)
            .ThenBy(b => b.Number).Select(ToPublic).ToList();
    }, cancellationToken);

    /// <summary>Reads a block and creates its source text.</summary>
    /// <param name="type">OB, FB, FC, DB or UDT.</param>
    /// <param name="number">Block number.</param>
    public Task<OnlineBlockSource> ReadBlockSourceAsync(string type, int number, CancellationToken cancellationToken = default) =>
        RunAsync("read the block", async ct =>
        {
            var all = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
            var blk = Find(all, type, number);
            if (_dictionaries.DictionaryCount == 0)
                return new OnlineBlockSource(ToPublic(blk), null, NoDictionaries, false);
            var src = await BlockSourceReader.ReadAsync(_client, blk, all, _dictionaries, ct, TextLanguage).ConfigureAwait(false);
            string? error = src.SourceError;
            if (src.Source is null && src.Attributes.FirstOrDefault(a => a.Error is not null) is { } failed)
                error = failed.Error;
            return new OnlineBlockSource(ToPublic(blk), src.Source, src.Source is null ? error ?? "The source could not be created." : null,
                src.IsKnowHowProtected);
        }, cancellationToken);

    /// <summary>Reads the current values of all variables of a data block.</summary>
    public Task<OnlineDbValues> ReadDbValuesAsync(int number, CancellationToken cancellationToken = default) =>
        RunAsync("read the data block", async ct =>
        {
            var blk = Find(await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false), "DB", number);
            var res = await DbReader.ReadAsync(_client, blk, ct).ConfigureAwait(false);
            return new OnlineDbValues(ToPublic(blk),
                res.Variables.Select(v => new OnlineVariable(v.Name, v.TypeName, null, v.Value)).ToList(), res.Problems);
        }, cancellationToken);

    /// <summary>Reads the PLC tags (inputs, outputs, bit memory, timers, counters) with their addresses.</summary>
    /// <param name="withValues">Also read the current values.</param>
    public Task<IReadOnlyList<OnlineVariable>> ReadTagsAsync(bool withValues = true, CancellationToken cancellationToken = default) =>
        RunAsync("read the tags", async ct =>
        {
            var tags = await TagReader.ReadAsync(_client, withValues, ct).ConfigureAwait(false);
            return (IReadOnlyList<OnlineVariable>)tags.OrderBy(t => "IQMTC".IndexOf(t.Area[0])).ThenBy(t => t.SortKey)
                .ThenBy(t => t.Name, StringComparer.Ordinal)
                .Select(t => new OnlineVariable(t.Name, t.TypeName, t.Address, t.Value) { Key = TagTableReader.Key(t.Area, t.Lid) }).ToList();
        }, cancellationToken);

    /// <summary>Reads the tag tables and the comments of the tags; both are empty when the CPU does not hold them.</summary>
    internal Task<(List<CpuTagTable> Tables, Dictionary<string, string> Comments)> ReadTagTablesAsync(CancellationToken cancellationToken = default) =>
        RunAsync("read the tag tables", ct => TagTableReader.ReadAsync(_client, _dictionaries, TextLanguage, ct), cancellationToken);

    /// <summary>
    /// Reads the diagnostic buffer, newest entry first. The event texts come from the text lists of the CPU (English,
    /// else German, else another language the CPU holds); an event the CPU holds no text for gets the built-in text.
    /// </summary>
    public Task<IReadOnlyList<DiagnosticEntry>> GetDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        RunAsync("read the diagnostic buffer", async ct =>
        {
            var (entries, _, _) = await _client.ReadDiagnosticBufferAsync(ct).ConfigureAwait(false);
            string? chosen = TextLanguage;
            if (!_diagTextsRead || chosen != _diagTextLanguage)
            {
                _diagTexts = null;
                foreach (uint language in Lcid(chosen) is { } own ? DiagTextLanguages.Prepend((uint)own) : DiagTextLanguages)
                {
                    try
                    {
                        if (await _client.ReadTextLibraryAsync(0x8A370000 | language, ct).ConfigureAwait(false) is { Lists.Count: > 0 } lib)
                        {
                            _diagTexts = new Diagnostics.DiagTextFormatter(lib);
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not IOException) { /* no text lists in this language */ }
                }
                _diagTextsRead = true;
                _diagTextLanguage = chosen;
            }
            return (IReadOnlyList<DiagnosticEntry>)entries.Select(e => ToPublic(e, _diagTexts)).ToList();
        }, cancellationToken);

    /// <summary>A CPU holds the text lists of the project languages only: English and German first, then further languages.</summary>
    private static readonly uint[] DiagTextLanguages = [0x0409, 0x0407, 0x0809, 0x040C, 0x0410, 0x0C0A, 0x0804];

    private Diagnostics.DiagTextFormatter? _diagTexts;
    private bool _diagTextsRead;
    private string? _diagTextLanguage;

    /// <summary>Language of the texts of the CPU as a culture name, e.g. "de-DE": comments, titles, alarms and events. Where the
    /// CPU has no text in it, another language is taken. Null: the language is chosen for each kind of text.</summary>
    internal string? TextLanguage { get; set; }

    /// <summary>Reads the culture names of the project languages whose texts are in the CPU.</summary>
    internal Task<IReadOnlyList<string>> ReadTextLanguagesAsync(CancellationToken cancellationToken = default) =>
        RunAsync("read the languages of the texts", async ct =>
        {
            var (_, texts) = await _client.ExploreAsync(Hardware.TextLanguages.Root, [Hardware.TextLanguages.Language], true, ct).ConfigureAwait(false);
            return Hardware.TextLanguages.Cultures(texts);
        }, cancellationToken);

    private static int? Lcid(string? culture)
    {
        if (culture is null) return null;
        try { return System.Globalization.CultureInfo.GetCultureInfo(culture).LCID; }
        catch (System.Globalization.CultureNotFoundException) { return null; }
    }

    /// <summary>The first line of the event text is the text, further lines precede the decoded parameters.</summary>
    internal static DiagnosticEntry ToPublic(Diagnostics.DiagBufferEntry e, Diagnostics.DiagTextFormatter? texts)
    {
        string[] lines = (texts?.Format(e) ?? e.Text).Replace("\r", "").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        var details = lines.Skip(1).ToList();
        foreach (string d in e.Details())
        {
            string label = d.Split(' ', ':')[0];
            if (!lines.Any(l => l.Contains(d, StringComparison.OrdinalIgnoreCase) || (label == "SessionID" && l.Contains(label))))
                details.Add(d);
        }
        return new DiagnosticEntry(e.Index, e.TimestampUtc, e.EventId, e.Incoming, e.ClassText,
            lines.Length > 0 ? lines[0] : e.Text, details);
    }

    /// <summary>
    /// Watches variables: reports all values once and then every change until <paramref name="cancellationToken"/> is
    /// canceled. A variable is a PLC tag (name or address such as "%M10.0") or a data block variable ("DbName.Member");
    /// a structure or array reports all its elements. The connection serves no other request while it watches.
    /// </summary>
    /// <param name="variables">The variables to watch.</param>
    /// <param name="cycle">Update cycle of the CPU (default 500 ms).</param>
    public async IAsyncEnumerable<OnlineValueChange> WatchAsync(IReadOnlyList<string> variables, TimeSpan? cycle = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variables);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            uint cycleMs = (uint)Math.Clamp((cycle ?? TimeSpan.FromMilliseconds(500)).TotalMilliseconds, 100, 60_000);
            var (names, types, subscription) = await GuardAsync("start watching", async ct =>
            {
                var resolved = await ResolveAsync(variables, expand: true, ct).ConfigureAwait(false);
                uint sub = await _client.CreateSubscriptionAsync(resolved.Select(r => r.Address).ToList(), cycleMs, ct).ConfigureAwait(false);
                return (resolved.Select(r => r.Name).ToList(), resolved.Select(r => r.Softdatatype).ToList(), sub);
            }, cancellationToken).ConfigureAwait(false);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    SubscriptionNotification n;
                    try { n = await _client.ReadNotificationAsync(cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception e) { throw Wrap(e, Host, "watch"); }
                    foreach (var (refId, pv) in n.Values.OrderBy(k => k.Key))
                        if (refId >= 1 && refId <= names.Count)
                            yield return new OnlineValueChange(names[(int)refId - 1],
                                ValueFormatter.Format(pv, types[(int)refId - 1]), n.PlcTimestampUtc, null);
                    foreach (var (refId, rc) in n.Errors.OrderBy(k => k.Key))
                        if (refId >= 1 && refId <= names.Count)
                            yield return new OnlineValueChange(names[(int)refId - 1], null, n.PlcTimestampUtc, $"error 0x{rc:X2}");
                }
            }
            finally
            {
                try
                {
                    using var end = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await _client.DeleteObjectAsync(subscription, end.Token).ConfigureAwait(false);
                }
                catch (Exception) { /* the connection may already be closed */ }
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Writes values. A variable is a PLC tag (name or address) or an elementary data block variable ("DbName.Member");
    /// the value is written as in the block editors, e.g. "TRUE", "42", "1.5", "T#2s". Needs
    /// <see cref="S7CommPlusOptions.AllowWrite"/>. A fail-safe CPU is refused unless it is a simulation.
    /// </summary>
    /// <exception cref="PlcOperationNotAllowedException">Writing was not allowed, or the CPU is a fail-safe CPU.</exception>
    public Task<IReadOnlyList<OnlineWriteResult>> WriteValuesAsync(IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!_options.AllowWrite)
            throw new PlcOperationNotAllowedException("Writing values is not allowed: set S7CommPlusOptions.AllowWrite.", Host);
        return RunAsync("write values", async ct =>
        {
            var cpu = await _client.ReadCpuStatusAsync(ct).ConfigureAwait(false);
            if (MonitorSafety.IsFailSafeCpu(cpu.OrderNumber))
            {
                var evidence = await SimulatorEvidence.ReadAsync(_client, Host, cpu, ct).ConfigureAwait(false);
                if (!evidence.IsSimulated)
                    throw new PlcOperationNotAllowedException(
                        $"{cpu.OrderNumber} is a fail-safe CPU; writing is only allowed in a simulation.", Host);
            }
            var names = values.Keys.ToList();
            var resolved = await ResolveAsync(names, expand: false, ct).ConfigureAwait(false);
            var items = new List<(ItemAddress, Action<S7Writer>)>();
            for (int i = 0; i < resolved.Count; i++)
            {
                var r = resolved[i];
                PValue? current = null;
                if (ValueEncoder.NeedsCurrentValue(r.Softdatatype))
                    (await _client.GetMultiVariablesAsync([r.Address], ct).ConfigureAwait(false)).TryGetValue(1, out current);
                Action<S7Writer> encode;
                try { encode = ValueEncoder.For(r.Softdatatype, values[names[i]], current); }
                catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or NotSupportedException)
                {
                    throw new PlcConnectionException($"{names[i]}: the value \"{values[names[i]]}\" cannot be written: {e.Message}", Host, e);
                }
                items.Add((r.Address, encode));
            }
            var (rv, errors) = await _client.SetMultiVariablesAsync(items, ct).ConfigureAwait(false);
            var results = new List<OnlineWriteResult>();
            for (int i = 0; i < names.Count; i++)
                results.Add(new OnlineWriteResult(names[i], errors.TryGetValue((uint)i + 1, out var err) ? $"error 0x{err:X}"
                    : unchecked((long)rv) < 0 ? $"error 0x{rv:X}" : null));
            return (IReadOnlyList<OnlineWriteResult>)results;
        }, cancellationToken);
    }

    /// <summary>Requests RUN or STOP. Needs <see cref="S7CommPlusOptions.AllowStateChange"/>.</summary>
    /// <exception cref="PlcOperationNotAllowedException">Changing the operating state was not allowed.</exception>
    public Task SetOperatingStateAsync(PlcOperatingState state, CancellationToken cancellationToken = default)
    {
        if (!_options.AllowStateChange)
            throw new PlcOperationNotAllowedException(
                "Changing the operating state is not allowed: set S7CommPlusOptions.AllowStateChange.", Host);
        if (!Enum.IsDefined(state)) throw new ArgumentOutOfRangeException(nameof(state));
        return RunAsync("change the operating state", async ct =>
        {
            ulong rv = await _client.RequestOperatingStateAsync((int)state, ct).ConfigureAwait(false);
            if (unchecked((long)rv) < 0)
                throw new PlcAccessDeniedException($"The CPU refused the operating state change (return value 0x{rv:X}).", Host);
            return true;
        }, cancellationToken);
    }

    /// <summary>The internal client, for the command line tool and the tests.</summary>
    internal S7CommPlusClient Client => _client;

    /// <summary>The loaded dictionaries, for the command line tool and the tests.</summary>
    internal BlobDecompressor Dictionaries => _dictionaries;

    /// <summary>Resolves names to item addresses; a name that is not found is an error.</summary>
    private async Task<List<ReadItem>> ResolveAsync(IReadOnlyList<string> names, bool expand, CancellationToken ct)
    {
        var found = await LookUpAsync(names, expand, wholeArrays: false, ct).ConfigureAwait(false);
        if (found.FirstOrDefault(f => f.Error is not null)?.Error is { } error) throw new PlcConnectionException(error, Host);
        return [.. found.SelectMany(f => f.Items)];
    }

    /// <summary>Looks up tag and data block variable names, one result per name. The addresses carry the checksum of the
    /// symbol, so the CPU refuses them after the variable was changed.</summary>
    /// <param name="expand">A structure or array stands for its elements.</param>
    /// <param name="wholeArrays">An array that can be read as one item stays one item.</param>
    private async Task<List<ReadTarget>> LookUpAsync(IReadOnlyList<string> names, bool expand, bool wholeArrays, CancellationToken ct)
    {
        var result = new List<ReadTarget>();
        List<CpuTag>? tags = null;
        var browsed = new Dictionary<string, List<DbVariable>>(StringComparer.Ordinal);
        var blocks = await LoadBlocksAsync(refresh: false, ct).ConfigureAwait(false);
        foreach (string name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                result.Add(new ReadTarget([], "A variable name is empty."));
                continue;
            }
            if (name.StartsWith('%') || !name.Contains('.'))
            {
                tags ??= await TagReader.ReadAsync(_client, false, ct).ConfigureAwait(false);
                result.Add(TagReader.Find(tags, name) is { } t
                    ? new ReadTarget([new ReadItem(name, t.TypeName, t.Softdatatype, TagReader.ItemAddressOf(t), null, null)], null)
                    : new ReadTarget([], $"{name}: PLC tag not found."));
                continue;
            }
            int dot = name.IndexOf('.');
            string dbName = name[..dot].Trim('"'), member = name[(dot + 1)..];
            if (blocks.FirstOrDefault(b => b.Type == "DB" && b.Name == dbName) is not { } db)
            {
                result.Add(new ReadTarget([], $"{name}: data block \"{dbName}\" not found."));
                continue;
            }
            if (!browsed.TryGetValue(dbName, out var vars))
                browsed[dbName] = vars = (await DbReader.BrowseAsync(_client, db, ct).ConfigureAwait(false)).vars;
            var items = new List<ReadItem>();
            DbArray? taken = null;
            foreach (var v in vars.Where(v => v.Name == member ||
                (expand && (v.Name.StartsWith(member + ".", StringComparison.Ordinal) ||
                            v.Name.StartsWith(member + "[", StringComparison.Ordinal)))))
            {
                var array = wholeArrays && v.Name != member && WireValue.ReadsAsArray(v.Softdatatype) ? v.Array : null;
                if (array is not null && ReferenceEquals(array, taken)) continue;   // a further element of the same array
                taken = array;
                var a = new ItemAddress(db.RelationId, DbValueActual) { SymbolCrc = v.SymbolCrc };
                a.Lid.AddRange(array?.Lids ?? v.Lids);
                items.Add(new ReadItem($"{dbName}.{array?.Name ?? v.Name}",
                    array is null ? v.TypeName : $"Array[{array.LowerBound}..{array.LowerBound + array.Count - 1}] of {v.TypeName}",
                    v.Softdatatype, a, array?.Count, v.StrLen));
            }
            if (items.Count == 1) items[0] = items[0] with { Name = name };
            result.Add(items.Count > 0 ? new ReadTarget(items, null) : new ReadTarget([], expand ? $"{name}: variable not found."
                : $"{name}: variable not found (only elementary variables can be written)."));
        }
        return result;
    }

    private async Task<List<BlockInfo>> LoadBlocksAsync(bool refresh, CancellationToken ct)
    {
        if (_blocks is null || refresh) _blocks = await _client.ListBlocksAsync(ct).ConfigureAwait(false);
        return _blocks;
    }

    private BlockInfo Find(List<BlockInfo> blocks, string type, int number)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        string t = type.Trim().ToUpperInvariant();
        return blocks.FirstOrDefault(b => b.Type == t && b.Number == number)
               ?? throw new PlcConnectionException($"{t}{number} was not found in the CPU.", Host);
    }

    /// <summary>The comment of a block read before, in the current language.</summary>
    internal string? CommentOf(OnlineBlock block) =>
        _blocks?.Find(b => b.Type == block.Type && b.Number == block.Number) is { } read ? ToPublic(read).Comment : block.Comment;

    private OnlineBlock ToPublic(BlockInfo b) => ToPublic(b, TextLanguage);

    internal static OnlineBlock ToPublic(BlockInfo b, string? language) => new(b.Type, b.Number, b.Name,
        (language is null ? null : CommentLanguage.Pick(b.Comments, language)) ?? (string.IsNullOrEmpty(b.Comment) ? null : b.Comment));

    private async Task<T> RunAsync<T>(string what, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await GuardAsync(what, action, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private Task<T> GuardAsync<T>(string what, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        GuardAsync(what, (ct, _) => action(ct), cancellationToken);

    /// <summary>An operation of many steps: the time limit holds for one step, <c>nextStep</c> starts it anew.</summary>
    private async Task<T> RunStepsAsync<T>(string what, Func<CancellationToken, Action, Task<T>> action, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await GuardAsync(what, action, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<T> GuardAsync<T>(string what, Func<CancellationToken, Action, Task<T>> action, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_options.Timeout);
        try { return await action(cts.Token, () => cts.CancelAfter(_options.Timeout)).ConfigureAwait(false); }
        catch (PlcConnectionException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception e) { throw Wrap(e, Host, what); }
    }

    internal static PlcConnectionException Wrap(Exception e, string host, string what) => e switch
    {
        SocketException s when NotReachable((int)s.SocketErrorCode) is { } reason => new PlcConnectionException($"Could not {what}: {reason.Replace("{host}", host, StringComparison.Ordinal)}", host, e),
        OperationCanceledException => new PlcConnectionException($"Could not {what}: the CPU {host} did not answer in time.", host, e),
        S7ReturnCodeException { ReturnValue: S7ReturnCodeException.BlockAlreadyMonitored } => new PlcConnectionException(
            "The block is already monitored over another connection, for example in another window or by the engineering software. End the monitoring there and start it again.", host, e),
        MonitorSafetyException => new PlcOperationNotAllowedException(e.Message, host, e),
        _ => new PlcConnectionException($"Could not {what} ({host}): {e.Message}", host, e),
    };

    /// <summary>Why no connection to the address was possible; null for other errors of the network.</summary>
    internal static string? NotReachable(int socketError) => socketError switch
    {
        10061 => "{host} is reachable, but refuses the connection.",
        10060 => "the CPU {host} did not answer in time.",
        10051 or 10065 => "there is no route to {host}.",
        11001 or 11004 => "the name {host} is not known.",
        _ => null,
    };

    /// <summary>Ends the session and closes the connection.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client.Dispose();
        _gate.Dispose();
    }

    /// <summary>Ends the session and closes the connection.</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
